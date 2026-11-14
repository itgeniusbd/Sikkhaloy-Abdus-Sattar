using System.Collections.Concurrent;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Exam;
using Sikkhaloy.Shared.Push;
using Sikkhaloy.SyncApi.Services.Push;

namespace Sikkhaloy.SyncApi.Services;

public sealed partial class SmsOfficeService
{
    public async Task<ExamMeritPushResult> SendExamMeritPushAsync(SessionSnapshot session, ExamMeritSmsRequest? request, CancellationToken ct)
    {
        try
        {
            var ids = (request?.StudentResultIDs ?? []).Where(x => x > 0).Distinct().ToList();
            if (ids.Count == 0)
                return PushFail("exam.smsNeedSelect");
            if (request is null || request.ExamID <= 0)
                return PushFail("exam.selectExam");
            var push = _push;
            if (push is null)
                return PushFail("push.notConfigured");

            var settings = await push.ActiveSettingsAsync(session.SchoolID, ct);
            if (settings is null)
                return PushFail("push.off");
            if (!settings.Result)
                return PushFail("push.resultOff");

            await using var con = _connections.Create();
            await con.OpenAsync(ct);

            var examName = await ScalarTextAsync(con, """
SELECT ExamName FROM dbo.Exam_Name
WHERE ExamID = @ExamID AND SchoolID = @SchoolID
""", session, request.ExamID, ct) ?? "";
            if (string.IsNullOrWhiteSpace(examName))
                return PushFail("exam.selectExam");

            var school = await SessionSchool.ResolveNameAsync(session, con, ct);
            var rows = await LoadMeritSmsRowsAsync(con, session, request.ExamID, ids, ct);
            if (rows.Count == 0)
                return PushFail("exam.smsNeedSelect");

            var mode = PushModes.Normalize(settings.ResultMode);
            var students = 0;
            var targets = 0;
            var sent = 0;
            var failed = 0;
            var noDevice = 0;
            var voiceReasons = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);

            await Parallel.ForEachAsync(rows, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
                async (row, token) =>
                {
                    var body = BuildMeritPushBody(row, examName, school, row.ClassName);
                    var payload = new PushPayload
                    {
                        Title = school,
                        Body = PushNotifier.Clean(body, 900),
                        Url = "/student/exam",
                        Tag = $"result-{request.ExamID}-{row.StudentResultID}",
                        TtlSeconds = 7 * 24 * 3600,
                        Urgent = PushModes.WantsVoice(mode),
                        VoiceMode = mode
                    };
                    var audience = new PushAudienceSpec { SchoolID = session.SchoolID, StudentIds = [row.StudentID] };
                    var refKey = $"merit:{request.ExamID}:{row.StudentResultID}:{DateTime.Now:yyyyMMddHHmmssfff}";
                    var result = await push.DeliverNowAsync(audience, PushKinds.Result, payload, refKey, token);
                    Interlocked.Increment(ref students);
                    Interlocked.Add(ref targets, result.Targets);
                    if (result.VoiceFailure is { Length: > 0 })
                        voiceReasons.AddOrUpdate(result.VoiceFailure, 1, (_, n) => n + 1);
                    if (result.Targets == 0)
                        Interlocked.Increment(ref noDevice);
                    else if (result.Sent > 0)
                        Interlocked.Increment(ref sent);
                    else
                        Interlocked.Increment(ref failed);
                });

            var voice = voiceReasons.Count == 0
                ? null
                : string.Join(", ", voiceReasons.OrderByDescending(x => x.Value).Select(x => x.Key + (x.Value > 1 ? " ×" + x.Value : "")));
            return new ExamMeritPushResult
            {
                Succeeded = sent > 0,
                Students = students,
                Targets = targets,
                Sent = sent,
                Failed = failed,
                NoDevice = noDevice,
                Mode = mode,
                VoiceFailure = voice,
                Error = sent > 0 ? null : (noDevice == students ? "push.noDevice" : "push.fail")
            };
        }
        catch (Exception ex)
        {
            return new ExamMeritPushResult { Error = ex.Message };
        }
    }

    private static ExamMeritPushResult PushFail(string error) => new() { Error = error };

    private static string BuildMeritPushBody(MeritSmsRow row, string examName, string school, string className)
    {
        var who = string.IsNullOrWhiteSpace(row.ID) ? row.Name.Trim() : $"{row.Name.Trim()} (আইডি: {row.ID.Trim()})";
        var parts = new List<string> { "আসসালামু আলাইকুম।" };
        if (who.Length > 0)
            parts.Add(who + "।");
        if (!string.IsNullOrWhiteSpace(className))
            parts.Add(className.Trim() + " শ্রেণি।");
        if (!string.IsNullOrWhiteSpace(examName))
            parts.Add(examName.Trim() + " পরীক্ষার ফলাফল:");
        parts.Add($"মোট নম্বর {TrimNumber(row.Total)}।");
        var grade = (row.Grade ?? "").Trim();
        if (grade.Length > 0 || row.Point != 0)
        {
            var gpa = row.Point == 0 ? "" : "জিপিএ " + TrimNumber(row.Point);
            parts.Add(grade.Length > 0 && gpa.Length > 0 ? $"গ্রেড {grade}, {gpa}।" : (grade.Length > 0 ? $"গ্রেড {grade}।" : gpa + "।"));
        }
        if (!string.IsNullOrWhiteSpace(row.PositionClass))
            parts.Add($"ক্লাসে স্থান {row.PositionClass.Trim()}।");
        if (!string.IsNullOrWhiteSpace(row.PositionSection) && row.PositionSection.Trim() != row.PositionClass.Trim())
            parts.Add($"শাখায় স্থান {row.PositionSection.Trim()}।");
        if (!string.IsNullOrWhiteSpace(school))
            parts.Add(school.Trim() + "।");
        return string.Join(" ", parts);
    }

    private static string TrimNumber(decimal value) =>
        value == decimal.Truncate(value) ? decimal.Truncate(value).ToString("0") : value.ToString("0.##");
}
