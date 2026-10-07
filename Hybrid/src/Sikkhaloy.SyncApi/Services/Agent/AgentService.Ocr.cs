using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Exam;
using Sikkhaloy.SyncApi.Services.Agent.Llm;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Phase 3 OCR: photo of a mark sheet -> Gemini vision -> the same marks preview / confirm card as typed entry,
/// with uncertain cells highlighted. Priced as ocr_marks (default weight 2) x model multiplier, charged only when
/// the user confirms. The image lives in memory for the single provider call and is never stored or logged.
/// </summary>
public sealed partial class AgentService
{
    public const string OcrToolName = "ocr_extract";
    private const int MaxOcrColumns = 4;
    private static readonly string[] OcrMimes = ["image/jpeg", "image/png", "image/webp", "image/heic", "image/heif"];

    private int OcrDailyLimit => Math.Clamp(_config.GetValue("Agent:OcrDailyLimit", 30), 1, 1000);
    private int OcrMaxBytes => Math.Clamp(_config.GetValue("Agent:OcrMaxImageBytes", 4_000_000), 200_000, 10_000_000);

    private sealed class OcrSheet
    {
        public string Exam { get; set; } = "";
        public int ExamId { get; set; }
        public string Class { get; set; } = "";
        public int ClassId { get; set; }
        public string Subject { get; set; } = "";
        public string Section { get; set; } = "";
        public List<string> Columns { get; set; } = [];
        public List<OcrRow> Rows { get; set; } = [];
        public List<string> Warnings { get; set; } = [];
    }

    private sealed class OcrRow
    {
        public string Roll { get; set; } = "";
        public List<string> Values { get; set; } = [];
        public List<bool> Low { get; set; } = [];
    }

    public async Task<AgentChatResponse> OcrMarksAsync(SessionSnapshot s, AgentOcrRequest? request, CancellationToken ct)
    {
        var (gate, ctx) = await GateAsync(s, needLlm: true, ct);
        if (gate is not null || ctx is null)
            return ChatFail(gate ?? "ai.disabled");
        if (!await _guard.CanUseToolAsync(s, AgentToolNames.DraftMarks, null, ct))
            return ChatFail("ai.toolForbidden");
        if (request is null || string.IsNullOrWhiteSpace(request.ImageBase64))
            return ChatFail("ai.ocrNoImage");

        var mime = (request.MimeType ?? "").Trim().ToLowerInvariant();
        if (mime == "image/jpg")
            mime = "image/jpeg";
        if (!OcrMimes.Contains(mime))
            return ChatFail("ai.ocrBadImage");
        byte[] image;
        try
        {
            var b64 = request.ImageBase64.Trim();
            var comma = b64.IndexOf(',');
            if (b64.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
                b64 = b64[(comma + 1)..];
            image = Convert.FromBase64String(b64);
        }
        catch (FormatException)
        {
            return ChatFail("ai.ocrBadImage");
        }
        finally
        {
            request.ImageBase64 = "";
        }
        if (image.Length < 100)
            return ChatFail("ai.ocrBadImage");
        if (image.Length > OcrMaxBytes)
            return ChatFail("ai.ocrTooLarge");

        try
        {
            var settings = ctx.Settings;
            var counts = await _store.GetCountsAsync(s, ct);
            if (counts.ChatLastMinute >= Math.Max(1, settings.ChatPerMinuteLimit))
                return ChatFail("ai.rateMinute");
            if (counts.DraftsToday >= Math.Max(1, settings.DailyDraftLimitPerUser))
                return ChatFail("ai.dailyDraftLimit");
            if (await _store.CountToolTodayAsync(s, OcrToolName, ct) >= OcrDailyLimit)
                return ChatFail("ai.ocrDailyLimit");

            var quote = _billing.Quote(ctx.Models, settings, ctx.Wallet, AiTaskKeys.OcrMarks);
            if (quote is null)
                return ChatFail("ai.noModel");
            if (ctx.Wallet.Available < quote.Credits)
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

            // Candidate lists so the model can map the printed header to ids (no student data is sent).
            var f0 = await _tools.MarksFiltersAsync(s, request.ExamId, request.ClassId, request.SubjectId, null, null, null, ct);
            var classCandidates = request.ExamId > 0
                ? f0.Classes
                : (await _tools.AllowedClassesAsync(s, ct)).Select(c => new ExamOptionDto { Id = c.ClassID, Name = c.Name }).ToList();
            var hint = new StringBuilder();
            hint.Append("Candidate exams: ").AppendLine(OptionList(f0.Exams));
            hint.Append("Candidate classes: ").AppendLine(OptionList(classCandidates));
            if (f0.Subjects.Count > 0)
                hint.Append("Candidate subjects: ").AppendLine(OptionList(f0.Subjects));
            if (f0.SubExams.Count > 0)
                hint.Append("Sub-exams (marks columns): ").AppendLine(OptionList(f0.SubExams));
            var note = BanglaText.MaskPhones((request.Note ?? "").Trim());
            if (note.Length > 300)
                note = note[..300];
            if (note.Length > 0)
                hint.Append("User note: ").AppendLine(note);

            var llmRequest = new LlmRequest
            {
                SystemPrompt = OcrPrompt,
                Messages = [new LlmMessage { Role = "user", Text = hint.ToString(), ImageBytes = image, ImageMimeType = mime }],
                MaxOutputTokens = 8192,
                Temperature = 0,
                JsonOutput = true
            };
            var llm = await provider.GenerateAsync(quote.Model.ProviderModelId, llmRequest, ct);
            llmRequest.Messages.Clear();
            await _billing.LogUsageAsync(s.SchoolID, s.RegistrationID, conversationId, quote.Model, llm.InputTokens, llm.OutputTokens, llm.Ok, ct);

            var sheet = llm.Ok ? ParseOcr(llm.Text) : null;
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
                Status = llm.Ok ? AgentActionStatus.Executed : AgentActionStatus.Failed,
                ModelID = quote.Model.ModelID,
                ResultJson = JsonSerializer.Serialize(new { rows = sheet?.Rows.Count ?? 0, columns = sheet?.Columns.Count ?? 0 }, AgentStore.Json),
                Error = llm.Ok ? null : AiBillingService.Trim(llm.Error ?? "provider error", 500)
            }, null, ct);

            if (!llm.Ok)
            {
                _log.LogWarning("AI OCR provider error {Kind}: {Error}", llm.ErrorKind, llm.Error);
                var fail = ChatFail(llm.ErrorKind == LlmErrorKind.NotConfigured ? "ai.notConfigured" : "ai.providerError");
                fail.ConversationId = conversationId;
                return fail;
            }
            var response = new AgentChatResponse { ConversationId = conversationId };
            if (sheet is null || sheet.Rows.Count == 0)
            {
                response.Succeeded = true;
                response.Reply = "ছবি থেকে কোনো রোল/নম্বর পড়া যায়নি। পরিষ্কার আলোতে, পুরো শিটটি সোজা করে আবার ছবি তুলুন।"
                                 + (sheet?.Warnings.Count > 0 ? " (" + string.Join("; ", sheet.Warnings.Take(2)) + ")" : "");
                response.Meter = await _billing.GetMeterAsync(s, ct);
                return response;
            }

            // ---- resolve exam / class / subject / section / sub-exam columns
            var missing = new List<string>();
            var exam = Pick(f0.Exams, request.ExamId, sheet.ExamId, sheet.Exam);
            ExamOptionDto? cls = null, subject = null, section = null;
            ExamFilterDto? f2 = null, f3 = null;
            if (exam is null)
            {
                missing.Add("পরীক্ষা");
            }
            else
            {
                var f1 = await _tools.MarksFiltersAsync(s, exam.Id, 0, 0, null, null, null, ct);
                cls = Pick(f1.Classes, request.ClassId, sheet.ClassId, sheet.Class);
                if (cls is null)
                    missing.Add("শ্রেণি");
            }
            if (exam is not null && cls is not null)
            {
                f2 = await _tools.MarksFiltersAsync(s, exam.Id, cls.Id, 0, null, null, null, ct);
                subject = Pick(f2.Subjects, request.SubjectId, 0, sheet.Subject);
                if (subject is null)
                    missing.Add("বিষয়");
                section = request.SectionId > 0
                    ? f2.Sections.FirstOrDefault(x => x.Id == request.SectionId)
                    : OcrMatch.Find(sheet.Section, f2.Sections);
            }
            if (exam is not null && cls is not null && subject is not null)
                f3 = await _tools.MarksFiltersAsync(s, exam.Id, cls.Id, subject.Id, null, null, null, ct);

            var targets = new List<(int Col, int SubExamId, string Label)>();
            if (f3 is not null)
            {
                var cols = Math.Max(1, Math.Min(MaxOcrColumns, sheet.Columns.Count));
                int Filled(int c) => sheet.Rows.Count(r => c < r.Values.Count && r.Values[c].Length > 0);
                var busiest = Enumerable.Range(0, cols).OrderByDescending(Filled).First();
                if (f3.SubExams.Count == 0)
                {
                    targets.Add((busiest, 0, ColName(sheet, busiest)));
                }
                else if (request.SubExamId > 0 && f3.SubExams.Any(x => x.Id == request.SubExamId))
                {
                    var wanted = f3.SubExams.First(x => x.Id == request.SubExamId);
                    var col = Enumerable.Range(0, cols).FirstOrDefault(c => OcrMatch.Find(ColName(sheet, c), [wanted]) is not null, -1);
                    targets.Add((col >= 0 ? col : busiest, wanted.Id, wanted.Name));
                }
                else
                {
                    for (var c = 0; c < cols; c++)
                    {
                        var m = OcrMatch.Find(ColName(sheet, c), f3.SubExams);
                        if (m is not null && targets.All(t => t.SubExamId != m.Id) && Filled(c) > 0)
                            targets.Add((c, m.Id, m.Name));
                    }
                    if (targets.Count == 0 && f3.SubExams.Count == 1)
                        targets.Add((busiest, f3.SubExams[0].Id, f3.SubExams[0].Name));
                    if (targets.Count == 0)
                        missing.Add("sub-exam (" + string.Join(", ", f3.SubExams.Select(x => x.Name)) + ")");
                }
            }

            var unreadable = sheet.Rows.Sum(r => Enumerable.Range(0, Math.Max(1, sheet.Columns.Count)).Count(c => (c >= r.Values.Count || r.Values[c].Length == 0) && c < r.Low.Count && r.Low[c]));
            await _store.AddNoteAsync(conversationId, s.SchoolID, OcrNote(sheet, exam, cls, subject, section), ct);

            if (missing.Count > 0 || targets.Count == 0)
            {
                response.Succeeded = true;
                response.Reply = $"ছবি থেকে {sheet.Rows.Count} জনের রোল/নম্বর পড়েছি, কিন্তু {string.Join(", ", missing)} নিশ্চিত হতে পারিনি"
                                 + $"{(sheet.Exam.Length + sheet.Class.Length + sheet.Subject.Length > 0 ? $" (শিটে লেখা: {string.Join(" / ", new[] { sheet.Exam, sheet.Class, sheet.Subject }.Where(x => x.Length > 0))})" : "")}। "
                                 + "কোন পরীক্ষা, শ্রেণি ও বিষয়ের নম্বর তা লিখে দিন, আমি প্রিভিউ কার্ড বানিয়ে দেব।";
                response.Meter = await _billing.GetMeterAsync(s, ct);
                return response;
            }

            var errors = new List<string>();
            foreach (var (col, subExamId, label) in targets)
            {
                var entries = new StringBuilder();
                var lowRolls = new JsonArray();
                foreach (var r in sheet.Rows)
                {
                    var v = col < r.Values.Count ? r.Values[col] : "";
                    var isLow = col < r.Low.Count && r.Low[col];
                    if (v.Length == 0)
                        continue;
                    entries.Append(r.Roll).Append(':').Append(v).Append('\n');
                    if (isLow)
                        lowRolls.Add(r.Roll);
                }
                if (entries.Length == 0)
                    continue;
                var args = new JsonObject
                {
                    ["exam_id"] = exam!.Id,
                    ["class_id"] = cls!.Id,
                    ["subject_id"] = subject!.Id,
                    ["sub_exam_id"] = subExamId,
                    ["section_id"] = section?.Id ?? 0,
                    ["entries"] = entries.ToString(),
                    ["source"] = "ocr",
                    ["low_rolls"] = lowRolls
                };
                if (counts.DraftsToday + response.Cards.Count >= Math.Max(1, settings.DailyDraftLimitPerUser))
                {
                    errors.Add(AgentMessages.Text("ai.dailyDraftLimit"));
                    break;
                }
                var (card, error) = await DraftCardAsync(s, conversationId, AgentToolNames.DraftMarks, args.ToJsonString(), ctx, counts, null, ct, supersede: response.Cards.Count == 0);
                if (card is null)
                    errors.Add((targets.Count > 1 ? label + ": " : "") + (error ?? "খসড়া তৈরি করা যায়নি।"));
                else
                    response.Cards.Add(card);
            }

            var reply = new StringBuilder();
            if (response.Cards.Count > 0)
            {
                reply.Append($"ছবি থেকে {sheet.Rows.Count} জনের নম্বর পড়েছি ({exam!.Name} · {cls!.Name} · {subject!.Name})। ");
                reply.Append("প্রিভিউ কার্ডটি কাগজের সাথে মিলিয়ে 'নিশ্চিত করুন' চাপুন; হলুদ সারিগুলো অনিশ্চিত, লাল সারি সংরক্ষণ হবে না।");
            }
            if (unreadable > 0)
                reply.Append($" {unreadable}টি ঘর পড়া যায়নি, সেগুলো বাদ রাখা হয়েছে।");
            if (errors.Count > 0)
                reply.Append(' ').Append(string.Join(" ", errors));
            response.Succeeded = response.Cards.Count > 0 || errors.Count > 0;
            response.Reply = reply.Length > 0 ? reply.ToString().Trim() : "নম্বর পড়া যায়নি।";
            response.Meter = await _billing.GetMeterAsync(s, ct);
            return response;
        }
        finally
        {
            Array.Clear(image);
        }
    }

    private const string OcrPrompt = """
You read photos of exam mark sheets from Bangladeshi schools and madrasas. The usual sheet is the Sikkhaloy "Marks Collect Paper":
a header with the institution name, the exam name, the class (sometimes section / group / shift) and "Subject: ...", then a table with
the columns ID, Name, Father's Name, Roll, one or more marks columns (one per sub-exam such as CQ / MCQ / Practical, or a single
"Marks" column), Signature and Code. Marks are handwritten. Digits may be Bengali (০-৯) or English. Other layouts are possible.

Return ONLY a JSON object of this shape:
{"exam":"","exam_id":0,"class":"","class_id":0,"subject":"","section":"","columns":["Marks"],
 "rows":[{"roll":"1","values":["45"],"low":[false]}],"warnings":[]}

Rules:
- One entry in rows per student line that has a roll number; "roll" is the Roll column as English digits.
- "values" has one string per marks column, in the same order as "columns" (use the printed column headers): the handwritten
  number in English digits (decimals allowed), "ab" when marked absent (A, Ab, Abs, Absent, অ, অনু, অনুপস্থিত, or a dash meaning absent),
  or "" when the cell is blank or unreadable.
- "low"[i] is true when you are not sure about values[i] (smudged, overwritten, ambiguous digit) or about the roll number.
- Never guess or invent a number. Leave unreadable cells "" with low = true.
- exam_id / class_id: choose from the candidate lists in the user message only when the printed header clearly matches; otherwise 0.
- Do not output student names, father's names, signatures or codes.
- If the image is not a mark sheet, return "rows": [] and explain briefly in "warnings".
""";

    private static string OptionList(IEnumerable<ExamOptionDto> list) =>
        string.Join("; ", list.Take(100).Select(o => $"{o.Id}={o.Name}"));

    private static string ColName(OcrSheet sheet, int c) => c < sheet.Columns.Count ? sheet.Columns[c] : "Marks";

    private static ExamOptionDto? Pick(List<ExamOptionDto> options, int requestedId, int ocrId, string? ocrName)
    {
        if (requestedId > 0)
            return options.FirstOrDefault(x => x.Id == requestedId);
        if (ocrId > 0 && options.FirstOrDefault(x => x.Id == ocrId) is { } byId)
            return byId;
        if (OcrMatch.Find(ocrName, options) is { } byName)
            return byName;
        return options.Count == 1 ? options[0] : null;
    }

    private static string OcrNote(OcrSheet sheet, ExamOptionDto? exam, ExamOptionDto? cls, ExamOptionDto? subject, ExamOptionDto? section)
    {
        var sb = new StringBuilder("(ব্যবহারকারী একটি মার্কশিটের ছবি দিয়েছেন। ছবি থেকে পড়া তথ্য — ");
        sb.Append($"শিটে লেখা পরীক্ষা: {Dash(sheet.Exam)}, শ্রেণি: {Dash(sheet.Class)}, বিষয়: {Dash(sheet.Subject)}, শাখা: {Dash(sheet.Section)}। ");
        if (exam is not null) sb.Append($"মিলেছে exam_id={exam.Id} ({exam.Name}). ");
        if (cls is not null) sb.Append($"class_id={cls.Id} ({cls.Name}). ");
        if (subject is not null) sb.Append($"subject_id={subject.Id} ({subject.Name}). ");
        if (section is not null) sb.Append($"section_id={section.Id} ({section.Name}). ");
        var cols = Math.Max(1, Math.Min(MaxOcrColumns, sheet.Columns.Count));
        for (var c = 0; c < cols; c++)
        {
            var entries = sheet.Rows.Where(r => c < r.Values.Count && r.Values[c].Length > 0).Select(r => $"{r.Roll}:{r.Values[c]}");
            var low = sheet.Rows.Where(r => c < r.Low.Count && r.Low[c]).Select(r => r.Roll);
            sb.Append($"কলাম '{ColName(sheet, c)}': entries=\"{string.Join(", ", entries)}\"; অনিশ্চিত রোল: [{string.Join(", ", low)}]. ");
        }
        sb.Append("এই নম্বর দিয়ে draft_marks ডাকলে source=\"ocr\" ও low_rolls দেবে; নম্বর বদলাবে না।)");
        var text = sb.ToString();
        return text.Length > 6000 ? text[..6000] + "…)" : text;
    }

    private static string Dash(string? s) => string.IsNullOrWhiteSpace(s) ? "—" : s.Trim();

    private static OcrSheet? ParseOcr(string? text)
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
        JsonObject root;
        try
        {
            root = JsonNode.Parse(t[start..(end + 1)]) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            return null;
        }
        var sheet = new OcrSheet
        {
            Exam = Str(root["exam"]),
            ExamId = IntOf(root["exam_id"]),
            Class = Str(root["class"]),
            ClassId = IntOf(root["class_id"]),
            Subject = Str(root["subject"]),
            Section = Str(root["section"])
        };
        if (root["columns"] is JsonArray cols)
            sheet.Columns = cols.Take(MaxOcrColumns + 4).Select(Str).ToList();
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

/// <summary>Loose name matching for OCR headers (exam / class / subject / section / sub-exam).</summary>
internal static class OcrMatch
{
    private static readonly string[] Noise = ["class", "subject", "exam", "section", "\u09B6\u09CD\u09B0\u09C7\u09A3\u09BF", "\u09B6\u09CD\u09B0\u09C7\u09A3\u09C0", "\u09AC\u09BF\u09B7\u09AF\u09BC", "\u09AA\u09B0\u09C0\u0995\u09CD\u09B7\u09BE", "\u09B6\u09BE\u0996\u09BE"];

    public static string Norm(string? s)
    {
        var t = BanglaText.NormalizeDigits(s ?? "").ToLowerInvariant();
        foreach (var w in Noise)
            t = t.Replace(w, " ", StringComparison.Ordinal);
        return new string(t.Where(char.IsLetterOrDigit).ToArray());
    }

    private static string Digits(string s) => new(s.Where(char.IsAsciiDigit).ToArray());

    public static ExamOptionDto? Find(string? text, IReadOnlyList<ExamOptionDto> options)
    {
        var n = Norm(text);
        if (n.Length == 0 || options.Count == 0)
            return null;
        var exact = options.Where(o => Norm(o.Name) == n).ToList();
        if (exact.Count == 1)
            return exact[0];
        var contains = options.Where(o => Norm(o.Name) is { Length: > 0 } on && (on.Contains(n, StringComparison.Ordinal) || n.Contains(on, StringComparison.Ordinal))).ToList();
        if (contains.Count == 1)
            return contains[0];
        var d = Digits(n);
        if (d.Length > 0)
        {
            var byDigits = options.Where(o => Digits(Norm(o.Name)) == d).ToList();
            if (byDigits.Count == 1)
                return byDigits[0];
        }
        return null;
    }
}