using Sikkhaloy.Shared.Push;

namespace Sikkhaloy.SyncApi.Services.Push;

/// <summary>Push for the face / kiosk / phone attendance (kept in its own file; the rest of <see cref="PushNotifier"/> is untouched).</summary>
public sealed partial class PushNotifier
{
    /// <summary>
    /// One attendance push (entry, exit, late, late absent, absent) for one student and one schedule, sent NOW so the caller learns whether
    /// a device took it. True = at least one device of the student's guardians accepted it, so the SMS for the same event must not go.
    /// False = no active subscription, push switched off for the school, the push service refused / timed out, or push is not configured:
    /// the caller then sends the SMS. Once per student, day, kind and schedule (log key), so a retry never pushes twice; a retry of an event
    /// that was already delivered answers True again. Never throws and logs no names, numbers or keys.
    /// <paramref name="kind"/>: entry | exit | late | lateabs | abs.
    /// </summary>
    public async Task<bool> DeliverFaceAttendanceAsync(int schoolId, string? schoolName, int studentId, string? code, string? name,
        string kind, DateTime date, int scheduleId, CancellationToken ct)
    {
        try
        {
            var settings = await ActiveSettingsAsync(schoolId, ct);
            if (settings is null || !settings.Attendance || studentId <= 0)
                return false;
            var refKey = $"att:{studentId}:{date:yyyyMMdd}:{kind}:s{scheduleId}";
            var prior = await _store.FindLogByRefAsync(schoolId, PushKinds.Attendance, refKey, ct);
            if (prior is not null)
                return prior.Sent > 0;

            var school = await _store.SchoolNameAsync(schoolId, schoolName, ct);
            var who = string.IsNullOrWhiteSpace(code) ? Clean(name, 60) : $"{Clean(name, 60)} (\u0986\u0987\u09a1\u09bf: {code!.Trim()})";
            var payload = new PushPayload
            {
                Title = school,
                Body = Clean($"\u0986\u09b8\u09b8\u09be\u09b2\u09be\u09ae\u09c1 \u0986\u09b2\u09be\u0987\u0995\u09c1\u09ae\u0964 {who} {date:dd/MM/yyyy} \u09a4\u09be\u09b0\u09bf\u0996\u09c7 {FaceKindLabel(kind)}\u0964 {school}", 500),
                Url = "/student/attendance",
                Tag = $"att-{studentId}-{date:yyyyMMdd}-{kind}-{scheduleId}",
                TtlSeconds = 24 * 3600,
                Urgent = true,
                VoiceMode = settings.AttendanceMode
            };
            var audience = new PushAudienceSpec { SchoolID = schoolId, StudentIds = [studentId] };
            var result = await DeliverNowAsync(audience, PushKinds.Attendance, payload, refKey, ct);
            return result.Sent > 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogWarning("Push: face attendance push failed ({Type}).", ex.GetType().Name);
            return false;
        }
    }

    private static string FaceKindLabel(string kind) => kind switch
    {
        "entry" => "\u09aa\u09cd\u09b0\u09a4\u09bf\u09b7\u09cd\u09a0\u09be\u09a8\u09c7 \u09aa\u09cd\u09b0\u09ac\u09c7\u09b6 \u0995\u09b0\u09c7\u099b\u09c7",
        "exit" => "\u09aa\u09cd\u09b0\u09a4\u09bf\u09b7\u09cd\u09a0\u09be\u09a8 \u09a5\u09c7\u0995\u09c7 \u09ac\u09c7\u09b0 \u09b9\u09af\u09bc\u09c7\u099b\u09c7",
        "late" => "\u09a6\u09c7\u09b0\u09bf\u09a4\u09c7 \u098f\u09b8\u09c7\u099b\u09c7",
        "lateabs" => "\u09b2\u09c7\u099f \u0985\u09cd\u09af\u09be\u09ac\u09b8\u09c7\u09a8\u09cd\u099f \u09b9\u09af\u09bc\u09c7\u099b\u09c7",
        _ => "\u0985\u09a8\u09c1\u09aa\u09b8\u09cd\u09a5\u09bf\u09a4"
    };
}