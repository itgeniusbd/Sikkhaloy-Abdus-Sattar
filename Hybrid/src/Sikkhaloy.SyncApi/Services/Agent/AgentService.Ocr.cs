using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Exam;
using Sikkhaloy.SyncApi.Services.Agent.Llm;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Photos / PDFs sent from the panel (camera or files, up to 10 in one message) -> Gemini vision, one call per file.
/// Each file is classified: mark sheet -> the same marks preview / confirm card as typed entry (pages of one sheet are
/// merged, uncertain cells yellow); exam routine / class routine -> a routine preview card built from the school's own
/// classes / subjects / teachers (unmatched cells listed in red, never saved); anything else -> answer / summary only.
/// Credits: the whole message is ONE submitted message (answer tier x the vision model's multiplier), refunded only if no
/// file got an answer. A marks card is priced as ocr_marks (tier 5) and a routine card as routine_photo /
/// exam_routine_photo (tier 4) in total, so confirming charges the rest once, refunded if the save fails.
/// Agent:OcrDailyLimit counts every file (image or PDF). Files live in memory for the provider calls only; never stored or logged.
/// </summary>
public sealed partial class AgentService
{
    public const string OcrToolName = "ocr_extract";
    private const int MaxOcrColumns = 6;
    private const int OcrParallel = 3;
    /// <summary>Parts of big routines read at the same time (all files of the message together).</summary>
    private const int OcrChunkParallel = 4;
    private const string KindMarks = "marksheet";
    private const string KindExamRoutine = "exam_routine";
    private const string KindClassRoutine = "class_routine";
    private const string KindOther = "other";
    private static readonly string[] OcrMimes = ["image/jpeg", "image/png", "image/webp", "image/heic", "image/heif", "application/pdf"];

    /// <summary>Files (images / PDFs) a user may have read per day; every file counts.</summary>
    private int OcrDailyLimit => Math.Clamp(_config.GetValue("Agent:OcrDailyLimit", 30), 1, 1000);
    private int OcrMaxBytes => Math.Clamp(_config.GetValue("Agent:OcrMaxImageBytes", 4_000_000), 200_000, 10_000_000);
    private int OcrMaxFiles => Math.Clamp(_config.GetValue("Agent:OcrMaxFiles", 10), 1, 10);
    /// <summary>All files of one message together (decoded); the endpoint accepts 8 MB of base64 JSON.</summary>
    private int OcrMaxTotalBytes => Math.Clamp(_config.GetValue("Agent:OcrMaxTotalBytes", 5_800_000), 500_000, 5_900_000);

    private sealed class OcrSheet
    {
        public string Exam { get; set; } = "";
        public int ExamId { get; set; }
        public string Class { get; set; } = "";
        public int ClassId { get; set; }
        public string Subject { get; set; } = "";
        public string Section { get; set; } = "";
        public List<string> Columns { get; set; } = [];
        /// <summary>The model's guess of the sub-exam name for each column (from the school's sub-exam list), or "".</summary>
        public List<string> ColumnHints { get; set; } = [];
        public List<OcrRow> Rows { get; set; } = [];
        public List<string> Warnings { get; set; } = [];
    }

    private sealed class OcrRow
    {
        /// <summary>1-based file number in the message (for multi-page sheets).</summary>
        public int Page { get; set; }
        public string Roll { get; set; } = "";
        public List<string> Values { get; set; } = [];
        public List<bool> Low { get; set; } = [];
    }

    /// <summary>One file of the message after the vision call.</summary>
    private sealed class OcrPage
    {
        public int No { get; init; }
        public bool Ok { get; set; }
        public string Kind { get; set; } = KindOther;
        public OcrSheet? Sheet { get; set; }
        public JsonObject? Routine { get; set; }
        public string Title { get; set; } = "";
        public string Text { get; set; } = "";
        public string Summary { get; set; } = "";
        public List<string> Warnings { get; set; } = [];
        /// <summary>Why this file produced no card although it was read (e.g. a routine above the safe size); shown as is.</summary>
        public string FailNote { get; set; } = "";
    }

    private sealed class SheetGroup
    {
        public OcrSheet Sheet { get; set; } = new();
        public List<int> Pages { get; set; } = [];
    }

﻿    public async Task<AgentChatResponse> OcrMarksAsync(SessionSnapshot s, AgentOcrRequest? request, CancellationToken ct)
    {
        var (gate, ctx) = await GateAsync(s, needLlm: true, ct);
        if (gate is not null || ctx is null)
            return ChatFail(gate ?? "ai.disabled");
        if (request is null)
            return ChatFail("ai.ocrNoImage");

        // what the user may do with the results (a routine / marks card is only drafted when allowed)
        var canMarks = await _guard.CanUseToolAsync(s, AgentToolNames.DraftMarks, null, ct);
        var canExam = await _guard.CanUseToolAsync(s, AgentToolNames.DraftExamRoutine, null, ct);
        var canClass = await _guard.CanUseToolAsync(s, AgentToolNames.DraftClassRoutine, null, ct);
        var wanted = (request.Kind ?? "").Trim().ToLowerInvariant();
        if ((wanted == KindMarks && !canMarks) || (wanted == KindExamRoutine && !canExam) || (wanted == KindClassRoutine && !canClass))
        {
            ClearOcrRequest(request);
            return ChatFail("ai.toolForbidden");
        }

        var (files, fileError) = ReadOcrFiles(request);
        if (fileError is not null)
            return ChatFail(fileError);

        try
        {
            var settings = ctx.Settings;
            var counts = await _store.GetCountsAsync(s, ct);
            if (counts.ChatLastMinute >= Math.Max(1, settings.ChatPerMinuteLimit))
                return ChatFail("ai.rateMinute");
            var usedToday = await _store.CountToolTodayAsync(s, OcrToolName, ct);
            if (usedToday + files.Count > OcrDailyLimit)
            {
                var limited = ChatFail("ai.ocrDailyLimit");
                var left = Math.Max(0, OcrDailyLimit - usedToday);
                if (left > 0)
                    limited.Reply += $" আজ আর {left}টি ছবি/ফাইল পাঠানো যাবে।";
                return limited;
            }

            var quote = _billing.Quote(ctx.Models, settings, ctx.Wallet, AiTaskKeys.OcrMarks);
            if (quote is null)
                return ChatFail("ai.noModel");
            // the whole message (all files) is one submitted message: answer tier x the vision model's multiplier
            var turnQuote = AiModelResolver.Build(quote.Model, settings, AiTaskKeys.Answer);
            if (ctx.Wallet.Available < turnQuote.Credits)
            {
                var low = ChatFail("ai.noBalance");
                low.NeedsPack = true;
                low.Meter = AiBillingService.BuildMeter(ctx.Wallet, settings, quote);
                return low;
            }
            var provider = _llm.Get(quote.Model.Provider);
            if (provider is null)
                return ChatFail("ai.notConfigured");

            var conversationId = await _store.EnsureConversationAsync(s, request.ConversationId, ct);
            var (turnCharged, chargeError, turnActionId) = await ChargeTurnAsync(s, conversationId, turnQuote, "ocr_turn", ct);
            if (chargeError is not null)
            {
                var low = ChatFail(chargeError);
                low.ConversationId = conversationId;
                low.NeedsPack = chargeError == "ai.noBalance";
                low.Meter = await _billing.GetMeterAsync(s, ct);
                return low;
            }
            ctx.Wallet = await ReloadWalletAsync(s, settings, ct);

            // Candidate lists so the model can map printed names to ids (no student data is sent).
            var f0 = canMarks
                ? await _tools.MarksFiltersAsync(s, request.ExamId, request.ClassId, request.SubjectId, null, null, null, ct)
                : new ExamFilterDto();
            var classCandidates = canMarks && request.ExamId > 0
                ? f0.Classes
                : (await _tools.AllowedClassesAsync(s, ct)).Select(c => new ExamOptionDto { Id = c.ClassID, Name = c.Name }).ToList();
            var note = BanglaText.MaskPhones((request.Note ?? "").Trim());
            if (note.Length > 300)
                note = note[..300];
            var hint = new StringBuilder();
            var expected = KindHint(wanted, note);
            if (expected.Length > 0)
                hint.Append("Expected type (from the user): ").AppendLine(expected);
            hint.Append("Today: ").AppendLine(AiTime.DhakaToday.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            if (f0.Exams.Count > 0)
                hint.Append("Candidate exams: ").AppendLine(OptionList(f0.Exams));
            hint.Append("Candidate classes: ").AppendLine(OptionList(classCandidates));
            if (f0.Subjects.Count > 0)
                hint.Append("Candidate subjects: ").AppendLine(OptionList(f0.Subjects));
            if (f0.SubExams.Count > 0)
                hint.Append("Sub-exams (marks columns): ").AppendLine(OptionList(f0.SubExams));
            else if (canMarks && await _tools.SubExamNamesAsync(s, ct) is { Count: > 0 } subNames)
                hint.Append("Sub-exam names used by this school (possible marks columns): ").AppendLine(string.Join("; ", subNames));
            if (note.Length > 0)
                hint.Append("User note: ").AppendLine(note);
            var baseHint = hint.ToString();

            // ---- one vision call per file (a few at a time); a big routine is then read again in parts (ReadFileAsync)
            var progress = OcrProgressStart(s, request.ProgressId, files.Count);
            var reads = new OcrFileRead[files.Count];
            using (var fileSlots = new SemaphoreSlim(OcrParallel))
            using (var chunkSlots = new SemaphoreSlim(OcrChunkParallel))
            {
                await Task.WhenAll(files.Select(async (f, i) =>
                {
                    await fileSlots.WaitAsync(ct);
                    try
                    {
                        reads[i] = await ReadFileAsync(provider, quote.Model, baseHint, f, i, files.Count, chunkSlots, progress, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        reads[i] = new OcrFileRead { Page = new OcrPage { No = i + 1 } };
                        reads[i].Calls.Add(new LlmResponse { Ok = false, ErrorKind = LlmErrorKind.Other, Error = ex.GetType().Name });
                    }
                    finally
                    {
                        fileSlots.Release();
                    }
                }));
            }
            if (progress is not null)
                progress.Stage = "drafting";

            var pages = new List<OcrPage>();
            var results = new List<LlmResponse>();
            var partNotes = new List<string>();
            for (var i = 0; i < files.Count; i++)
            {
                var read = reads[i];
                foreach (var call in read.Calls)
                {
                    await _billing.LogUsageAsync(s.SchoolID, s.RegistrationID, conversationId, quote.Model, call.InputTokens, call.OutputTokens, call.Ok, ct);
                    if (!call.Ok)
                        _log.LogWarning("AI OCR provider error {Kind}: {Error}", call.ErrorKind, call.Error);
                }
                results.AddRange(read.Calls);
                var page = read.Page;
                pages.Add(page);
                var prefix = files.Count > 1 ? $"ছবি {i + 1}: " : "";
                if (read.Parts > 0)
                    partNotes.Add(prefix + $"বড় রুটিন — {read.Parts}টি অংশে পড়া হয়েছে" +
                                  (read.FailedParts.Count > 0
                                      ? $"; {read.FailedParts.Count}টি অংশ পড়া যায়নি ({string.Join("; ", read.FailedParts.Take(6))}) — ওই অংশের ঘরগুলো কার্ডে নেই, চ্যাটে লিখে বা 'সম্পাদনা'-তে যোগ করুন অথবা শুধু ওই অংশের ছবি আবার পাঠান।"
                                      : "।"));
                if (page.FailNote.Length > 0)
                    partNotes.Add(prefix + page.FailNote);
                await _store.InsertActionAsync(new AgentActionRow
                {
                    ConversationID = conversationId,
                    SchoolID = s.SchoolID,
                    EducationYearID = s.EducationYearID,
                    RegistrationID = s.RegistrationID,
                    UserName = s.UserName,
                    Role = s.Role,
                    ToolName = OcrToolName,
                    Kind = "Read",
                    Status = page.Ok ? AgentActionStatus.Executed : AgentActionStatus.Failed,
                    ModelID = quote.Model.ModelID,
                    ResultJson = JsonSerializer.Serialize(new
                    {
                        file = i + 1,
                        of = files.Count,
                        mime = files[i].Mime,
                        kind = page.Ok ? page.Kind : "",
                        rows = page.Sheet?.Rows.Count ?? 0,
                        calls = read.Calls.Count,
                        parts = read.Parts,
                        failed_parts = read.FailedParts.Count
                    }, AgentStore.Json),
                    Error = page.Ok ? null : AiBillingService.Trim(read.Calls.LastOrDefault(c => !c.Ok)?.Error ?? (page.FailNote.Length > 0 ? page.FailNote : "provider error"), 500)
                }, null, ct);
            }

            if (pages.All(p => !p.Ok) && pages.All(p => p.FailNote.Length == 0))
            {
                var kind = results.Select(r => r.ErrorKind).FirstOrDefault(k => k != LlmErrorKind.None);
                var fail = ChatFail(kind == LlmErrorKind.NotConfigured ? "ai.notConfigured" : "ai.providerError");
                fail.ConversationId = conversationId;
                await RefundTurnAsync(s, turnActionId, "OCR provider error: no answer", ct);
                fail.Meter = await _billing.GetMeterAsync(s, ct);
                return fail;
            }

            var response = new AgentChatResponse { ConversationId = conversationId, CreditsCharged = turnCharged };
            var reply = new List<string>();
            var many = files.Count > 1;
            var drafted = false;
            var draftLimit = Math.Max(1, settings.DailyDraftLimitPerUser);
            var draftsToday = counts.DraftsToday;

            // ---- mark sheets (pages of the same sheet merged)
            var marks = pages.Where(p => p.Ok && p.Kind == KindMarks && p.Sheet is not null).ToList();
            if (marks.Count > 0)
            {
                if (!canMarks)
                {
                    reply.Add($"{PagesText(marks.Select(p => p.No), many)}: মার্কশিট পেয়েছি, কিন্তু নম্বর ইনপুটের অনুমতি আপনার নেই, তাই কার্ড বানানো হয়নি।");
                }
                else
                {
                    var mergeNotes = new List<string>();
                    var groups = MergeSheets(marks, mergeNotes);
                    foreach (var g in groups)
                    {
                        var prefix = many ? PagesText(g.Pages, true) + ": " : "";
                        if (g.Sheet.Rows.Count == 0)
                        {
                            reply.Add(prefix + "কোনো রোল/নম্বর পড়া যায়নি। পরিষ্কার আলোতে, পুরো শিটটি সোজা করে আবার ছবি তুলুন।"
                                      + (g.Sheet.Warnings.Count > 0 ? " (" + string.Join("; ", g.Sheet.Warnings.Take(2)) + ")" : ""));
                            continue;
                        }
                        var (cards, text) = await MarksFromSheetAsync(s, ctx, counts with { DraftsToday = draftsToday }, conversationId, request, g.Sheet, f0, !drafted, ct);
                        if (cards.Count > 0)
                        {
                            drafted = true;
                            draftsToday += cards.Count;
                            response.Cards.AddRange(cards);
                        }
                        var lowPages = g.Pages.Count > 1
                            ? g.Sheet.Rows.Where(r => r.Low.Any(x => x)).GroupBy(r => r.Page).OrderBy(x => x.Key).Select(x => $"ছবি {x.Key}: {x.Count()}").ToList()
                            : [];
                        reply.Add(prefix + text + (lowPages.Count > 0 ? $" অনিশ্চিত রোল — {string.Join(", ", lowPages)}।" : ""));
                    }
                    reply.AddRange(mergeNotes);
                }
            }

            // ---- routines (all pages of one kind -> one card)
            foreach (var (kind, tool, allowed, what, page) in new[]
                     {
                         (KindExamRoutine, AgentToolNames.DraftExamRoutine, canExam, "পরীক্ষার রুটিন", "Exam Routine"),
                         (KindClassRoutine, AgentToolNames.DraftClassRoutine, canClass, "ক্লাস রুটিন", "Routine Create/Assign")
                     })
            {
                var list = pages.Where(p => p.Ok && p.Kind == kind && p.Routine is not null).ToList();
                if (list.Count == 0)
                    continue;
                var prefix = PagesText(list.Select(p => p.No), many) + $" ({what}): ";
                if (!allowed)
                {
                    reply.Add(prefix + $"{page} পেজের অনুমতি আপনার নেই, তাই রুটিন সংরক্ষণের কার্ড বানানো হয়নি।");
                    continue;
                }
                if (draftsToday >= draftLimit)
                {
                    reply.Add(prefix + AgentMessages.Text("ai.dailyDraftLimit"));
                    continue;
                }
                var mergeNotes = new List<string>();
                var args = MergeRoutineArgs(list, kind == KindClassRoutine, mergeNotes);
                if (kind == KindExamRoutine && request.ExamId > 0)
                    args["exam_id"] = request.ExamId;
                if (kind == KindClassRoutine && request.ClassId > 0)
                    args["class_id"] = request.ClassId;
                var (card, error) = await DraftCardAsync(s, conversationId, tool, args.ToJsonString(), ctx, counts with { DraftsToday = draftsToday }, null, ct, !drafted);
                if (card is null)
                {
                    reply.Add(prefix + (error ?? "খসড়া তৈরি করা যায়নি।"));
                    continue;
                }
                drafted = true;
                draftsToday++;
                card.Warnings.InsertRange(0, mergeNotes.Concat(list.SelectMany(p => p.Warnings)).Distinct().Take(6));
                response.Cards.Add(card);
                reply.Add(prefix + $"\"{card.Title}\" এর প্রিভিউ বানিয়েছি। ছবির সাথে মিলিয়ে নিন — কোনো ঘর ভুল হলে কার্ডের 'সম্পাদনা' চেপে ঘরেই ঠিক করুন, " +
                          "অথবা চ্যাটে লিখুন (যেমন \"বৃহস্পতিবার ৩য় পিরিয়ড গণিত করো\"); ছবি আবার পড়া হবে না। হলুদ ঘর অনিশ্চিত, লাল ঘর ঠিক না করলে সংরক্ষণ হবে না। তারপর 'নিশ্চিত করুন' চাপুন।");
                await _store.AddNoteAsync(conversationId, s.SchoolID,
                    $"(ব্যবহারকারী {what}ের ছবি দিয়েছেন; ছবি থেকে \"{card.Title}\" কার্ড #{card.ActionId} তৈরি হয়েছে (এখনো সংরক্ষণ হয়নি)। " +
                    "ঘর বদলাতে/মুছতে/যোগ করতে বললে edit_photo_routine ডাকবে (ছবি আবার চাইবে না)। কার্ডের বর্তমান রুটিন: " +
                    AiBillingService.Trim(card.Summary, 3000) + ")", ct);
            }

            // ---- anything else: answer / summarize / draft text only, no action
            var others = pages.Where(p => p.Ok && (p.Kind == KindOther || (p.Kind == KindMarks && p.Sheet is null)
                                                   || ((p.Kind is KindExamRoutine or KindClassRoutine) && p.Routine is null))).ToList();
            if (others.Count > 0)
            {
                var docText = string.Join("\n\n", others.Select(p => (many ? $"[ছবি {p.No}] " : "") + (p.Title.Length > 0 ? p.Title + "\n" : "") + p.Text)).Trim();
                if (docText.Length > 0)
                    await _store.AddNoteAsync(conversationId, s.SchoolID, AiBillingService.Trim("(ব্যবহারকারী ছবি/ফাইল দিয়েছেন; ছবি থেকে পড়া লেখা:\n" + docText + ")", 4000), ct);
                string? answer = null;
                if (note.Length == 0 && others.Count == 1 && others[0].Summary.Length > 0)
                    answer = others[0].Summary;
                else if (docText.Length > 0)
                    answer = await AnswerFromTextAsync(s, conversationId, provider, quote.Model, docText, note, ct);
                answer ??= string.Join("\n", others.Select(p => p.Summary).Where(x => x.Length > 0));
                reply.Add(answer.Length > 0 ? (many && others.Count < files.Count ? PagesText(others.Select(p => p.No), true) + ": " : "") + answer
                                            : "ছবিতে পড়ার মতো লেখা পাওয়া যায়নি।");
            }

            reply.AddRange(partNotes);
            var failed = pages.Where(p => !p.Ok && p.FailNote.Length == 0).Select(p => p.No).ToList();
            if (failed.Count > 0)
                reply.Add($"{PagesText(failed, true)} পড়া যায়নি (AI উত্তর দেয়নি) — শুধু ওগুলো আবার পাঠান।");

            response.Succeeded = true;
            response.Reply = reply.Count > 0 ? string.Join("\n\n", reply) : "ছবি থেকে কিছু পড়া যায়নি।";
            response.Meter = await _billing.GetMeterAsync(s, ct);
            return response;
        }
        finally
        {
            foreach (var f in files)
                Array.Clear(f.Bytes);
            OcrProgressEnd(request.ProgressId);
        }
    }

    private static void ClearOcrRequest(AgentOcrRequest request)
    {
        request.ImageBase64 = "";
        foreach (var f in request.Files ?? [])
        {
            if (f is not null)
                f.Base64 = "";
        }
    }

    /// <summary>Decodes and validates every file (count, type, size, total) before anything is charged.</summary>
    private (List<(byte[] Bytes, string Mime)> Files, string? Error) ReadOcrFiles(AgentOcrRequest request)
    {
        var raw = new List<(string B64, string? Mime)>();
        foreach (var f in request.Files ?? [])
        {
            if (f is not null && !string.IsNullOrWhiteSpace(f.Base64))
                raw.Add((f.Base64, f.MimeType));
        }
        if (raw.Count == 0 && !string.IsNullOrWhiteSpace(request.ImageBase64))
            raw.Add((request.ImageBase64, request.MimeType)); // older apps: one photo
        ClearOcrRequest(request);
        if (raw.Count == 0)
            return ([], "ai.ocrNoImage");
        if (raw.Count > OcrMaxFiles)
            return ([], "ai.ocrTooMany");

        var list = new List<(byte[] Bytes, string Mime)>();
        long total = 0;
        string? error = null;
        foreach (var (b64Raw, mimeRaw) in raw)
        {
            var mime = (mimeRaw ?? "").Trim().ToLowerInvariant();
            if (mime == "image/jpg")
                mime = "image/jpeg";
            if (!OcrMimes.Contains(mime))
            {
                error = "ai.ocrBadImage";
                break;
            }
            byte[] bytes;
            try
            {
                var b64 = b64Raw.Trim();
                var comma = b64.IndexOf(',');
                if (b64.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
                    b64 = b64[(comma + 1)..];
                bytes = Convert.FromBase64String(b64);
            }
            catch (FormatException)
            {
                error = "ai.ocrBadImage";
                break;
            }
            if (bytes.Length < 100 || (mime == "application/pdf" && !(bytes[0] == '%' && bytes[1] == 'P' && bytes[2] == 'D' && bytes[3] == 'F')))
                error = "ai.ocrBadImage";
            else if (bytes.Length > OcrMaxBytes)
                error = "ai.ocrTooLarge";
            else if ((total += bytes.Length) > OcrMaxTotalBytes)
                error = "ai.ocrTotalTooLarge";
            if (error is not null)
            {
                Array.Clear(bytes);
                break;
            }
            list.Add((bytes, mime));
        }
        if (error is null)
            return (list, null);
        foreach (var f in list)
            Array.Clear(f.Bytes);
        return ([], error);
    }

    /// <summary>The kind the user asked for (picker) or clearly named in the note; "" = let the model decide.</summary>
    internal static string KindHint(string wanted, string note)
    {
        if (wanted is KindMarks or KindExamRoutine or KindClassRoutine or KindOther)
            return wanted;
        var n = note.ToLowerInvariant();
        if (n.Contains("পরীক্ষার রুটিন") || n.Contains("পরীক্ষার সময়সূচি") || n.Contains("exam routine") || n.Contains("exam schedule"))
            return KindExamRoutine;
        if (n.Contains("ক্লাস রুটিন") || n.Contains("শ্রেণি রুটিন") || n.Contains("class routine") || n.Contains("timetable"))
            return KindClassRoutine;
        if (n.Contains("মার্কশিট") || n.Contains("মার্ক শিট") || n.Contains("নম্বর ইনপুট") || n.Contains("marksheet") || n.Contains("mark sheet"))
            return KindMarks;
        return "";
    }

    private static string PagesText(IEnumerable<int> pages, bool many) =>
        many ? "ছবি " + string.Join(", ", pages.Order()) : "ছবি";

    private static OcrPage ParsePage(string? text, int no)
    {
        var page = new OcrPage { No = no, Ok = true };
        var root = ParseJson(text);
        if (root is null)
        {
            page.Kind = KindOther;
            return page;
        }
        if (root["warnings"] is JsonArray warns)
            page.Warnings = warns.Take(5).Select(Str).Where(x => x.Length > 0).Select(x => BanglaText.MaskPhones(x.Length > 200 ? x[..200] : x)).ToList();
        var kind = Str(root["kind"]).ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        if (kind.Length == 0 && root["rows"] is JsonArray)
            kind = KindMarks; // the old marks-only shape
        switch (kind)
        {
            case KindMarks or "mark_sheet" or "marks":
                page.Kind = KindMarks;
                page.Sheet = ParseSheet(root["marksheet"] as JsonObject ?? root);
                if (page.Sheet.Warnings.Count == 0)
                    page.Sheet.Warnings.AddRange(page.Warnings);
                break;
            case KindExamRoutine:
                page.Kind = KindExamRoutine;
                page.Routine = root["exam_routine"] as JsonObject;
                break;
            case KindClassRoutine:
                page.Kind = KindClassRoutine;
                page.Routine = root["class_routine"] as JsonObject;
                break;
            default:
                page.Kind = KindOther;
                break;
        }
        var other = root["other"] as JsonObject;
        page.Title = HeaderText(other?["title"] ?? (page.Routine?["title"]));
        page.Text = BanglaText.MaskPhones(Str(other?["text"]));
        if (page.Text.Length > 3000)
            page.Text = page.Text[..3000];
        page.Summary = BanglaText.MaskPhones(Str(other?["summary"]));
        if (page.Summary.Length > 1500)
            page.Summary = page.Summary[..1500];
        return page;
    }

    /// <summary>Pages with a compatible header (exam / class / subject / section, blank = any) become one sheet.</summary>
    private static List<SheetGroup> MergeSheets(List<OcrPage> pages, List<string> notes)
    {
        var groups = new List<SheetGroup>();
        var conflicts = 0;
        foreach (var p in pages)
        {
            var sh = p.Sheet!;
            foreach (var r in sh.Rows)
                r.Page = p.No;
            var g = groups.FirstOrDefault(x => SameSheet(x.Sheet, sh));
            if (g is null)
            {
                groups.Add(new SheetGroup { Sheet = sh, Pages = [p.No] });
                continue;
            }
            g.Pages.Add(p.No);
            var t = g.Sheet;
            if (t.Exam.Length == 0) t.Exam = sh.Exam;
            if (t.ExamId == 0) t.ExamId = sh.ExamId;
            if (t.Class.Length == 0) t.Class = sh.Class;
            if (t.ClassId == 0) t.ClassId = sh.ClassId;
            if (t.Subject.Length == 0) t.Subject = sh.Subject;
            if (t.Section.Length == 0) t.Section = sh.Section;
            if (t.Columns.Count == 0 && sh.Columns.Count > 0)
            {
                t.Columns = sh.Columns;
                t.ColumnHints = sh.ColumnHints;
            }
            t.Warnings.AddRange(sh.Warnings.Where(w => !t.Warnings.Contains(w)));
            foreach (var r in sh.Rows)
            {
                var old = t.Rows.FirstOrDefault(x => x.Roll == r.Roll);
                if (old is null)
                {
                    if (t.Rows.Count < MarksEntryParser.MaxEntries)
                        t.Rows.Add(r);
                    continue;
                }
                if (old.Values.SequenceEqual(r.Values))
                    continue;
                // the same roll on two pages with different marks: keep the first, mark it uncertain
                for (var i = 0; i < Math.Max(old.Values.Count, 1); i++)
                {
                    while (old.Low.Count <= i)
                        old.Low.Add(false);
                    old.Low[i] = true;
                }
                if (++conflicts <= 5)
                    notes.Add($"রোল {r.Roll}: ছবি {old.Page} ও ছবি {r.Page} এ আলাদা নম্বর — প্রথমটি রাখা হয়েছে (হলুদ), মিলিয়ে নিন।");
            }
        }
        if (conflicts > 5)
            notes.Add($"আরও {conflicts - 5}টি রোল দুই ছবিতে আলাদা নম্বরে আছে।");
        return groups;
    }

    private static bool SameSheet(OcrSheet a, OcrSheet b)
    {
        static bool Same(string x, string y) => x.Length == 0 || y.Length == 0 || NameMatch.Key(x) == NameMatch.Key(y);
        var columnsOk = a.Columns.Count == 0 || b.Columns.Count == 0 || a.Columns.Count == b.Columns.Count;
        return Same(a.Exam, b.Exam) && Same(a.Class, b.Class) && Same(a.Subject, b.Subject) && Same(a.Section, b.Section) && columnsOk;
    }

    /// <summary>Routine pages of one kind -> draft arguments (source = photo) for draft_exam_routine / draft_class_routine.</summary>
    private static JsonObject MergeRoutineArgs(List<OcrPage> pages, bool classRoutine, List<string> notes)
    {
        var args = new JsonObject { ["source"] = AgentTools.PhotoSource };
        var items = new JsonArray();
        JsonArray? periods = null;
        var periodsKey = "";
        var top = classRoutine ? new[] { "title", "class", "section", "shift" } : new[] { "title", "exam", "year" };
        foreach (var p in pages)
        {
            var r = p.Routine!;
            foreach (var key in top.Where(k => args[k] is null && Str(r[k]).Length > 0))
                args[key] = HeaderText(r[key]);
            if (!classRoutine)
            {
                if (r["entries"] is JsonArray es)
                {
                    foreach (var e in es.OfType<JsonObject>().Where(_ => items.Count <= AgentTools.MaxPhotoCells))
                        items.Add(e.DeepClone());
                }
                continue;
            }
            // several class pages: the page's class / section goes into its cells
            var pageClass = HeaderText(r["class"]);
            var pageSection = HeaderText(r["section"]);
            if (r["periods"] is JsonArray ps && ps.Count > 0)
            {
                var key = string.Join("|", ps.OfType<JsonObject>().Select(x => Str(x["start"]) + "-" + Str(x["end"])));
                if (periods is null)
                {
                    periods = (JsonArray)ps.DeepClone();
                    periodsKey = key;
                }
                else if (key != periodsKey)
                {
                    notes.Add($"ছবি {p.No} এর পিরিয়ডের সময় প্রথম ছবির থেকে আলাদা; প্রথম ছবির সময় ধরা হয়েছে।");
                }
            }
            if (r["cells"] is JsonArray cs)
            {
                foreach (var c in cs.OfType<JsonObject>().Where(_ => items.Count <= AgentTools.MaxPhotoCells))
                {
                    var copy = (JsonObject)c.DeepClone();
                    if (Str(copy["class"]).Length == 0 && pageClass.Length > 0)
                    {
                        copy["class"] = pageClass;
                        if (Str(copy["section"]).Length == 0 && pageSection.Length > 0)
                            copy["section"] = pageSection;
                    }
                    items.Add(copy);
                }
            }
        }
        if (classRoutine && pages.Count > 1)
        {
            // cells now carry their own class; keep the top-level class only as a fallback
            args.Remove("section");
        }
        args[classRoutine ? "cells" : "entries"] = items;
        if (classRoutine)
            args["periods"] = periods ?? new JsonArray();
        // more than MaxPhotoCells: the draft refuses with a clear "send it in parts" message (nothing is cut silently)
        return args;
    }

    /// <summary>Text-only follow-up for "other" files: answer the user's note (or summarize) from the extracted text. No action.</summary>
    private async Task<string?> AnswerFromTextAsync(SessionSnapshot s, Guid conversationId, ILlmProvider provider, AiModelRow model,
        string docText, string note, CancellationToken ct)
    {
        var request = new LlmRequest
        {
            SystemPrompt = OtherPrompt,
            Messages =
            [
                new LlmMessage
                {
                    Role = "user",
                    Text = "Text read from the file(s):\n" + AiBillingService.Trim(docText, 6000) +
                           "\n\nUser request: " + (note.Length > 0 ? note : "(none — summarize the file(s) and suggest what can be done in the app)")
                }
            ],
            MaxOutputTokens = 2048,
            Temperature = 0.3
        };
        var llm = await provider.GenerateAsync(model.ProviderModelId, request, ct);
        await _billing.LogUsageAsync(s.SchoolID, s.RegistrationID, conversationId, model, llm.InputTokens, llm.OutputTokens, llm.Ok, ct);
        if (!llm.Ok || string.IsNullOrWhiteSpace(llm.Text))
            return null;
        var answer = BanglaText.MaskPhones(llm.Text.Trim());
        return answer.Length > 4000 ? answer[..4000] + "…" : answer;
    }

    private const string OtherPrompt = """
You are the assistant of Sikkhaloy, a school / madrasa management app in Bangladesh. The user sent photos or PDFs that are not
mark sheets or routines; their printed text is given. Answer the user's request from that text in Bengali (English only if the
user wrote English): summarize, explain, extract facts (dates, amounts, names of events), or draft a short notice / SMS / reply
when asked. Be brief and use short lines or bullets. You cannot save, send or change anything from here — if the user wants an
action (send SMS, publish a notice, add homework), tell them to ask for it in the chat. Never invent facts that are not in the text.
""";

    /// <summary>One (merged) mark sheet -> resolve exam / class / subject / section and sub-exam columns -> a marks card or questions.</summary>
    private async Task<(List<AgentConfirmCard> Cards, string Reply)> MarksFromSheetAsync(
        SessionSnapshot s, Ctx ctx, AgentStore.UserCounts counts, Guid conversationId, AgentOcrRequest request,
        OcrSheet sheet, ExamFilterDto f0, bool supersede, CancellationToken ct)
    {
        var settings = ctx.Settings;
        var response = new AgentChatResponse();
        // ---- resolve exam / class / subject / section (tolerant names), then sub-exam columns
        var questions = new List<string>();
        var exam = Pick(f0.Exams, request.ExamId, sheet.ExamId, sheet.Exam);
        ExamOptionDto? cls = null, subject = null, section = null;
        ExamFilterDto? f2 = null, f3 = null;
        if (exam is null)
        {
            questions.Add(Ask("পরীক্ষা", sheet.Exam, f0.Exams));
        }
        else
        {
            var f1 = await _tools.MarksFiltersAsync(s, exam.Id, 0, 0, null, null, null, ct);
            cls = Pick(f1.Classes, request.ClassId, sheet.ClassId, sheet.Class);
            if (cls is null)
                questions.Add(Ask("শ্রেণি", sheet.Class, f1.Classes));
        }
        if (exam is not null && cls is not null)
        {
            f2 = await _tools.MarksFiltersAsync(s, exam.Id, cls.Id, 0, null, null, null, ct);
            subject = Pick(f2.Subjects, request.SubjectId, 0, sheet.Subject, subject: true);
            if (subject is null)
                questions.Add(Ask("বিষয়", sheet.Subject, f2.Subjects));
            section = request.SectionId > 0
                ? f2.Sections.FirstOrDefault(x => x.Id == request.SectionId)
                : OcrMatch.Find(sheet.Section, f2.Sections);
        }
        if (exam is not null && cls is not null && subject is not null)
            f3 = await _tools.MarksFiltersAsync(s, exam.Id, cls.Id, subject.Id, null, null, null, ct);

        var cols = Math.Max(1, Math.Min(MaxOcrColumns, sheet.Columns.Count));
        int Filled(int c) => sheet.Rows.Count(r => c < r.Values.Count && r.Values[c].Length > 0);
        var dataCols = Enumerable.Range(0, cols).Where(c => Filled(c) > 0 && !SubExamMatcher.IsIgnored(ColName(sheet, c))).ToList();
        if (dataCols.Count == 0)
            dataCols = Enumerable.Range(0, cols).Where(c => Filled(c) > 0).ToList();
        var busiest = dataCols.Count > 0 ? dataCols.OrderByDescending(Filled).First() : 0;

        // targets: (sheet column, sub-exam id or 0, sub-exam name, header, guessed)
        var targets = new List<(int Col, int SubExamId, string Label, bool Guessed)>();
        if (f3 is not null)
        {
            if (f3.SubExams.Count == 0)
            {
                targets.Add((busiest, 0, ColName(sheet, busiest), false));
            }
            else if (request.SubExamId > 0 && f3.SubExams.FirstOrDefault(x => x.Id == request.SubExamId) is { } wanted)
            {
                var m1 = SubExamMatcher.Map(dataCols.Select(c => (c, ColName(sheet, c), (string?)ColHint(sheet, c))).ToList(), [wanted]);
                var col = m1.Assigned.Count > 0 ? m1.Assigned[0].Col : busiest;
                targets.Add((col, wanted.Id, wanted.Name, false));
            }
            else
            {
                var map = SubExamMatcher.Map(dataCols.Select(c => (c, ColName(sheet, c), (string?)ColHint(sheet, c))).ToList(), f3.SubExams);
                if (map.Unmapped.Count == 0 && map.Assigned.Count > 0)
                {
                    targets.AddRange(map.Assigned.Select(a => (a.Col, a.Sub.Id, a.Sub.Name, a.Guessed)));
                }
                else
                {
                    var subList = string.Join(" / ", f3.SubExams.Select(x => x.Name));
                    var unmapped = map.Unmapped.Select(c => $"'{ColName(sheet, c)}'").ToList();
                    questions.Add(map.Unmapped.Count == 1
                        ? $"শিটের {unmapped[0]} কলামটি কোন sub-exam এর ({subList})?"
                        : $"শিটের নম্বর-কলামগুলো ({string.Join(", ", unmapped)}) বাম থেকে ক্রমানুসারে কোন কোন sub-exam এর ({subList})?");
                }
            }
        }

        var unreadable = sheet.Rows.Sum(r => Enumerable.Range(0, cols).Count(c => (c >= r.Values.Count || r.Values[c].Length == 0) && c < r.Low.Count && r.Low[c]));
        await _store.AddNoteAsync(conversationId, s.SchoolID, OcrNote(sheet, exam, cls, subject, section, f3?.SubExams, targets.Select(t => (t.Col, t.SubExamId, t.Label)).ToList()), ct);

        if (questions.Count > 0 || targets.Count == 0)
        {
            if (questions.Count == 0)
                questions.Add("কোন পরীক্ষা, শ্রেণি ও বিষয়ের নম্বর তা লিখে দিন।");
            response.Succeeded = true;
            response.Reply = $"ছবি থেকে {sheet.Rows.Count} জনের রোল/নম্বর পড়েছি"
                             + $"{(sheet.Exam.Length + sheet.Class.Length + sheet.Subject.Length > 0 ? $" (শিটে লেখা: {string.Join(" / ", new[] { sheet.Exam, sheet.Class, sheet.Subject }.Where(x => x.Length > 0))})" : "")}। "
                             + string.Join(" ", questions) + " উত্তর দিলে আমি প্রিভিউ কার্ড বানিয়ে দেব।";
            return (response.Cards, response.Reply);
        }

        // ---- one card with every sub-exam column (or the single Marks column)
        var errors = new List<string>();
        var multi = targets.Count > 1;
        var entries = new StringBuilder();
        var lowRolls = new JsonArray();
        if (multi)
            entries.Append("\u09B0\u09CB\u09B2:").Append(string.Join("/", targets.Select(t => t.Label.Replace("/", " ").Replace(":", " ")))).Append('\n');
        foreach (var r in sheet.Rows)
        {
            var values = targets.Select(t => t.Col < r.Values.Count ? r.Values[t.Col] : "").ToList();
            if (values.All(v => v.Length == 0))
                continue;
            entries.Append(r.Roll).Append(':').Append(string.Join("/", values.Select(v => v.Length == 0 ? "_" : v))).Append('\n');
            for (var j = 0; j < targets.Count; j++)
            {
                var col = targets[j].Col;
                if (col < r.Low.Count && r.Low[col])
                    lowRolls.Add(multi ? $"{r.Roll}#{j + 1}" : r.Roll);
            }
        }
        var args = new JsonObject
        {
            ["exam_id"] = exam!.Id,
            ["class_id"] = cls!.Id,
            ["subject_id"] = subject!.Id,
            ["sub_exam_ids"] = new JsonArray(targets.Where(t => t.SubExamId > 0).Select(t => (JsonNode)JsonValue.Create(t.SubExamId)!).ToArray()),
            ["section_id"] = section?.Id ?? 0,
            ["entries"] = entries.ToString(),
            ["source"] = "ocr",
            ["low_rolls"] = lowRolls
        };
        if (counts.DraftsToday >= Math.Max(1, settings.DailyDraftLimitPerUser))
        {
            errors.Add(AgentMessages.Text("ai.dailyDraftLimit"));
        }
        else
        {
            var (card, error) = await DraftCardAsync(s, conversationId, AgentToolNames.DraftMarks, args.ToJsonString(), ctx, counts, null, ct, supersede);
            if (card is null)
                errors.Add(error ?? "খসড়া তৈরি করা যায়নি।");
            else
            {
                foreach (var g in targets.Where(t => t.Guessed))
                    card.Warnings.Insert(0, $"শিটের '{ColName(sheet, g.Col)}' কলামকে {g.Label} ধরা হয়েছে — ঠিক কিনা দেখে নিন।");
                response.Cards.Add(card);
            }
        }

        var reply = new StringBuilder();
        if (response.Cards.Count > 0)
        {
            reply.Append($"ছবি থেকে {sheet.Rows.Count} জনের নম্বর পড়েছি ({exam.Name} · {cls.Name} · {subject.Name}");
            if (targets.Any(t => t.SubExamId > 0))
                reply.Append(" · ").Append(string.Join(" + ", targets.Select(t => $"{ColName(sheet, t.Col)} → {t.Label}")));
            reply.Append(")। প্রিভিউ কার্ডটি কাগজের সাথে মিলিয়ে 'নিশ্চিত করুন' চাপুন; হলুদ ঘর অনিশ্চিত, লাল ঘর (যেমন পূর্ণমানের বেশি) সংরক্ষণ হবে না।");
        }
        if (unreadable > 0)
            reply.Append($" {unreadable}টি ঘর পড়া যায়নি, সেগুলো বাদ রাখা হয়েছে।");
        if (errors.Count > 0)
            reply.Append(' ').Append(string.Join(" ", errors));
        response.Succeeded = response.Cards.Count > 0 || errors.Count > 0;
        response.Reply = reply.Length > 0 ? reply.ToString().Trim() : "নম্বর পড়া যায়নি।";
        return (response.Cards, response.Reply);
    }

﻿    private const string OcrPrompt = """
You read photos / scans / PDF pages sent to Sikkhaloy, a school and madrasa management app in Bangladesh. First decide what the file is:
- "marksheet": an exam mark sheet with roll numbers and (usually handwritten) marks, often the Sikkhaloy "Marks Collect Paper"
  ("মার্ক সংগ্রহ পত্র").
- "exam_routine": an exam schedule (পরীক্ষার রুটিন / সময়সূচি): dates, days, times and the subject each class sits.
- "class_routine": a weekly class timetable (ক্লাস রুটিন): days x periods with subjects (often teachers too).
- "other": anything else (notice, letter, circular, list, book page, receipt, ...).
If the user message names an expected type, prefer it unless the file is clearly something else.

Return ONLY one JSON object:
{"kind":"marksheet","marksheet":{...},"exam_routine":{...},"class_routine":{...},"other":{...},"warnings":[]}
Fill only the object of the chosen kind (omit the others). "warnings": short notes in English about problems (blur, cut-off part).

=== marksheet
The usual sheet has a header with the institution name, the exam name, the class (sometimes section / group / shift) and
"Subject: ..." / "বিষয়: ...", then a table with the columns ID, Name, Father's Name, Roll, one or more marks columns, Signature and
Code. A subject with sub-exams has one marks column per sub-exam, e.g. "নম্বর (সাবজেক্টিভ)", "নম্বর (অবজেক্টিভ)",
"নম্বর (প্র্যাক্টিক্যাল)", CQ / MCQ / Practical / Written / Oral; otherwise there is a single "Marks" / "নম্বর" column. Digits may be
Bengali (০-৯) or English. Other layouts are possible.
Shape:
{"exam":"","exam_id":0,"class":"","class_id":0,"subject":"","section":"",
 "columns":[{"header":"নম্বর (সাবজেক্টিভ)","sub_exam":"Sub"},{"header":"নম্বর (অবজেক্টিভ)","sub_exam":"Obj"}],
 "rows":[{"roll":"1","values":["46","25"],"low":[false,false]}]}
Rules:
- "exam", "class", "subject", "section": copy the printed header text exactly as written (even if misspelled).
- "columns": one object per MARKS column only, left to right. "header" is the printed header text verbatim (keep the words in
  brackets). "sub_exam" is the matching name from the sub-exam list in the user message when the header clearly means it
  (সাবজেক্টিভ/CQ/সৃজনশীল/লিখিত = subjective, অবজেক্টিভ/MCQ/বহুনির্বাচনী = objective, প্র্যাক্টিক্যাল/প্রাকটিক্যাল/ব্যবহারিক = practical),
  otherwise "". Never list ID, Name, Father's Name, Roll, Signature, Code, Total or Grade columns.
- One entry in rows per student line that has a roll number; "roll" is the Roll column as English digits.
- "values" has one string per entry of "columns", in the same order: the handwritten number in English digits (decimals allowed),
  "ab" when marked absent (A, Ab, Abs, Absent, অ, অনু, অনুপস্থিত, or a dash meaning absent), or "" when the cell is blank or unreadable.
  Copy numbers exactly as written even if they look larger than the full marks.
- "low"[i] is true when you are not sure about values[i] (smudged, overwritten, ambiguous digit) or about the roll number.
- Never guess or invent a number. Leave unreadable cells "" with low = true.
- exam_id / class_id: choose from the candidate lists in the user message only when the printed header clearly matches; otherwise 0.
- Do not output student names, father's names, IDs, phone numbers, signatures or codes.

=== exam_routine
Shape:
{"title":"","exam":"","year":"","entries":[{"date":"15/11/2026","day":"রবিবার","start":"10:00 AM","end":"1:00 PM","class":"ষষ্ঠ","subject":"বাংলা ১ম পত্র","low":false}]}
Rules:
- One entry per (date, time, class) that has a subject. When one row gives a subject for several classes, or for a class range
  ("৬ষ্ঠ-৮ম", "Six to Eight", "সকল শ্রেণি" with the classes listed elsewhere), write one entry per class.
- When the time is printed once for the whole routine (e.g. "সময়: সকাল ১০টা - দুপুর ১টা"), repeat it in every entry; when rows or
  columns have their own times, use those. Write times like "10:00 AM". Leave "end" "" if no end time is printed.
- Copy class and subject names exactly as printed (Bengali or English). "date": as printed (day/month/year) in English digits;
  "day": the printed weekday, or "".
- "exam": the exam name from the title (e.g. "অর্ধবার্ষিক পরীক্ষা"); "title": the whole title line; "year": the year in the title, or "".
- "low": true when you are not sure about that entry. Skip cells with no exam ("—", blank, "ছুটি").

=== class_routine
Shape:
{"title":"","class":"","section":"","shift":"",
 "periods":[{"no":1,"start":"10:00 AM","end":"10:45 AM","break":false},{"no":0,"start":"12:15 PM","end":"12:45 PM","break":true}],
 "cells":[{"day":"শনিবার","period":1,"class":"","section":"","subject":"বাংলা","teacher":"","low":false}]}
Rules:
- "periods": every column of the timetable left to right with its start and end time ("10:00 AM"). Breaks (টিফিন / বিরতি / Tiffin /
  Recess) have "break": true and "no": 0. Teaching periods are numbered 1, 2, 3 ... from the left.
- If the sheet shows no times but the user note gives them (e.g. "first period 10 am, 45 minutes each, tiffin after 3rd for 30
  minutes"), compute every period's start / end from the note. If neither gives times, leave start / end "".
- "cells": one per (day, teaching period) that has a subject; "period" = that period's "no". "day": the printed day name.
  When a row says every day ("প্রতিদিন", "Sat-Thu", "শনি-বৃহস্পতি"), write one cell per day. Copy the subject and the teacher
  (name or initials, "" if none) exactly as printed.
- Put "class" / "section" / "shift" at the top when the whole sheet is for one class. When the sheet has rows or blocks for several
  classes or sections, put "class" and "section" in every cell instead and leave the top ones "".
- "low": true when you are not sure about that cell.

=== big routines
If an exam_routine or class_routine has more than about 150 entries / cells, do NOT list the entries / cells (the answer would be
cut off). Return the routine object with its header fields, "too_big": true and a "layout" instead:
- exam_routine: {"title":"","exam":"","year":"","too_big":true,"layout":{"dates":["15/11/2026", ... every exam date in order],
  "classes":["ষষ্ঠ", ... every class / class column in order]}}
- class_routine: {"title":"","class":"","section":"","shift":"","too_big":true,"periods":[... as usual],
  "layout":{"blocks":["ষষ্ঠ ক", ... every class / section block or column in order],"days":["শনিবার", ... in order]}}
The app then asks for the routine in parts. When the user message says "PART k/n", never set too_big: list every entry / cell of
exactly that part (dates / classes / blocks / days named there), with the same rules as above.

=== other
Shape: {"title":"","text":"","summary":""}
- "text": the important printed text (about 2500 characters at most), keeping line breaks; skip decorations and repeated headers.
- "summary": 1-3 short sentences in Bengali: what the document is and its key facts (dates, amounts, event names).

General: never invent text you cannot read (leave it "" and set "low": true); use English digits for numbers, dates and times;
do not output phone numbers, national ID numbers or signatures.
""";

    private static string OptionList(IEnumerable<ExamOptionDto> list) =>
        string.Join("; ", list.Take(100).Select(o => $"{o.Id}={o.Name}"));

    private static string ColName(OcrSheet sheet, int c) => c < sheet.Columns.Count && sheet.Columns[c].Length > 0 ? sheet.Columns[c] : "Marks";

    private static string ColHint(OcrSheet sheet, int c) => c < sheet.ColumnHints.Count ? sheet.ColumnHints[c] : "";

    private static ExamOptionDto? Pick(List<ExamOptionDto> options, int requestedId, int ocrId, string? ocrName, bool subject = false)
    {
        if (requestedId > 0)
            return options.FirstOrDefault(x => x.Id == requestedId);
        if (ocrId > 0 && options.FirstOrDefault(x => x.Id == ocrId) is { } byId)
            return byId;
        if (NameMatch.Find(ocrName, options, digitsMustAgree: subject) is { } byName)
            return byName;
        return options.Count == 1 ? options[0] : null;
    }

    /// <summary>A specific question when a header name did not match: what was printed and the closest choices.</summary>
    private static string Ask(string what, string? printed, IReadOnlyList<ExamOptionDto> options)
    {
        var choices = NameMatch.Suggest(printed, options).Select(x => x.Name).ToList();
        var shown = string.IsNullOrWhiteSpace(printed) ? $"{what} পড়া যায়নি" : $"{what} '{printed.Trim()}' নিশ্চিতভাবে মেলেনি";
        return choices.Count == 0 ? $"{shown}।" : $"{shown} — কোনটি: {string.Join(", ", choices)}?";
    }

    private static string OcrNote(OcrSheet sheet, ExamOptionDto? exam, ExamOptionDto? cls, ExamOptionDto? subject, ExamOptionDto? section,
        IReadOnlyList<ExamOptionDto>? subExams, IReadOnlyList<(int Col, int SubExamId, string Label)> targets)
    {
        var sb = new StringBuilder("(ব্যবহারকারী একটি মার্কশিটের ছবি দিয়েছেন। ছবি থেকে পড়া তথ্য — ");
        sb.Append($"শিটে লেখা পরীক্ষা: {Dash(sheet.Exam)}, শ্রেণি: {Dash(sheet.Class)}, বিষয়: {Dash(sheet.Subject)}, শাখা: {Dash(sheet.Section)}। ");
        if (exam is not null) sb.Append($"মিলেছে exam_id={exam.Id} ({exam.Name}). ");
        if (cls is not null) sb.Append($"class_id={cls.Id} ({cls.Name}). ");
        if (subject is not null) sb.Append($"subject_id={subject.Id} ({subject.Name}). ");
        if (section is not null) sb.Append($"section_id={section.Id} ({section.Name}). ");
        if (subExams is { Count: > 0 })
            sb.Append($"এই বিষয়ের sub-exam: {string.Join(", ", subExams.Select(x => $"{x.Id}={x.Name}"))}. ");
        var cols = Math.Max(1, Math.Min(MaxOcrColumns, sheet.Columns.Count));
        var markCols = Enumerable.Range(0, cols).Where(c => !SubExamMatcher.IsIgnored(ColName(sheet, c))).ToList();
        if (markCols.Count == 0)
            markCols = Enumerable.Range(0, cols).ToList();
        sb.Append($"নম্বর-কলাম (বাম থেকে): {string.Join(", ", markCols.Select((c, i) => $"{i + 1}='{ColName(sheet, c)}'" + (targets.FirstOrDefault(t => t.Col == c) is { Label.Length: > 0 } t ? $"→{t.Label}" : "")))}. ");
        var lines = new List<string>();
        var low = new List<string>();
        foreach (var r in sheet.Rows)
        {
            var values = markCols.Select(c => c < r.Values.Count ? r.Values[c] : "").ToList();
            if (values.All(v => v.Length == 0))
                continue;
            lines.Add($"{r.Roll}:{string.Join("/", values.Select(v => v.Length == 0 ? "_" : v))}");
            for (var j = 0; j < markCols.Count; j++)
            {
                if (markCols[j] < r.Low.Count && r.Low[markCols[j]])
                    low.Add(markCols.Count > 1 ? $"{r.Roll}#{j + 1}" : r.Roll);
            }
        }
        sb.Append($"entries (কলামের ক্রমে, _ = ফাঁকা)=\"{string.Join("; ", lines)}\"; অনিশ্চিত: [{string.Join(", ", low)}]. ");
        sb.Append(markCols.Count > 1
            ? "draft_marks ডাকলে এই entries হুবহু, sub_exam_ids = প্রতিটি কলামের sub-exam id একই ক্রমে (ব্যবহারকারী যা বলেছেন সেই অনুযায়ী), source=\"ocr\" ও low_rolls দেবে; নম্বর বদলাবে না। "
              + "কোনো কলাম বাদ দিতে হলে সেই কলামের মান entries থেকে সরিয়ে দেবে।)"
            : "draft_marks ডাকলে এই entries, source=\"ocr\" ও low_rolls দেবে; নম্বর বদলাবে না।)");
        var text = sb.ToString();
        return text.Length > 8000 ? text[..8000] + "…)" : text;
    }

    private static string Dash(string? s) => string.IsNullOrWhiteSpace(s) ? "—" : s.Trim();

    private static JsonObject? ParseJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var t = text.Trim();
        if (t.StartsWith("```", StringComparison.Ordinal))
        {
            var first = t.IndexOf('\n');
            var last = t.LastIndexOf("```", StringComparison.Ordinal);
            if (first > 0 && last > first)
                t = t[(first + 1)..last];
        }
        var start = t.IndexOf('{');
        var end = t.LastIndexOf('}');
        if (start < 0 || end <= start)
            return null;
        try
        {
            return JsonNode.Parse(t[start..(end + 1)]) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static OcrSheet ParseSheet(JsonObject root)
    {
        var sheet = new OcrSheet
        {
            Exam = HeaderText(root["exam"]),
            ExamId = IntOf(root["exam_id"]),
            Class = HeaderText(root["class"]),
            ClassId = IntOf(root["class_id"]),
            Subject = HeaderText(root["subject"]),
            Section = HeaderText(root["section"])
        };
        if (root["columns"] is JsonArray cols)
        {
            // either ["Marks", ...] or [{"header": "...", "sub_exam": "..."}, ...]
            foreach (var c in cols.Take(MaxOcrColumns + 4))
            {
                if (c is JsonObject co)
                {
                    sheet.Columns.Add(HeaderText(co["header"] ?? co["name"]));
                    sheet.ColumnHints.Add(HeaderText(co["sub_exam"]));
                }
                else
                {
                    sheet.Columns.Add(HeaderText(c));
                    sheet.ColumnHints.Add("");
                }
            }
        }
        if (root["warnings"] is JsonArray warns)
            sheet.Warnings = warns.Take(5).Select(Str).Where(x => x.Length > 0).Select(x => x.Length > 200 ? x[..200] : x).ToList();
        if (root["rows"] is JsonArray rows)
        {
            foreach (var node in rows.Take(MarksEntryParser.MaxEntries).OfType<JsonObject>())
            {
                var roll = MarksEntryParser.RollKey(Str(node["roll"]));
                if (roll.Length == 0 || roll.Length > 8 || !roll.All(char.IsAsciiDigit))
                    continue;
                var row = new OcrRow { Roll = roll };
                if (node["values"] is JsonArray vals)
                    row.Values = vals.Take(MaxOcrColumns + 4).Select(v => CleanValue(Str(v))).ToList();
                else if (node["value"] is not null)
                    row.Values = [CleanValue(Str(node["value"]))];
                if (node["low"] is JsonArray lows)
                    row.Low = lows.Take(MaxOcrColumns + 4).Select(l => l is JsonValue lv && lv.TryGetValue<bool>(out var b) && b).ToList();
                sheet.Rows.Add(row);
            }
        }
        return sheet;
    }

    /// <summary>Printed header text: phone-masked and length-limited (it goes into the conversation note for the LLM).</summary>
    private static string HeaderText(JsonNode? n)
    {
        var t = BanglaText.MaskPhones(Str(n)).Replace('\n', ' ').Trim();
        return t.Length > 80 ? t[..80] : t;
    }

    /// <summary>Keeps a cell only if it is a plain number or an absent marker (anything else becomes blank).</summary>
    private static string CleanValue(string raw)
    {
        var v = BanglaText.NormalizeDigits(raw).Trim().ToLowerInvariant();
        if (v.Length == 0)
            return "";
        if (v is "ab" or "a" or "abs" or "absent" or "-" or "x" || v.StartsWith('\u0985'))
            return "ab";
        return double.TryParse(v, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var d) && d >= 0 && d < 1000
            ? MarksEntryParser.Num(d)
            : "";
    }

    private static string Str(JsonNode? n)
    {
        if (n is JsonValue v)
        {
            if (v.TryGetValue<string>(out var s))
                return (s ?? "").Trim();
            if (v.TryGetValue<double>(out var d))
                return MarksEntryParser.Num(d);
            return v.ToString().Trim();
        }
        return "";
    }

    private static int IntOf(JsonNode? n)
    {
        if (n is JsonValue v)
        {
            if (v.TryGetValue<int>(out var i))
                return i;
            if (v.TryGetValue<double>(out var d) && d is > 0 and < int.MaxValue)
                return (int)d;
            if (v.TryGetValue<string>(out var s) && int.TryParse(BanglaText.NormalizeDigits(s), out var p))
                return p;
        }
        return 0;
    }
}

/// <summary>Loose name matching for OCR headers (exam / class / section); see <see cref="NameMatch"/>.</summary>
internal static class OcrMatch
{
    public static ExamOptionDto? Find(string? text, IReadOnlyList<ExamOptionDto> options) => NameMatch.Find(text, options);
}
