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
/// with uncertain cells highlighted. The photo is a submitted message: 1 credit (answer tier) x the OCR model's
/// multiplier right away (refunded only if the provider gives no answer); the marks card is priced as ocr_marks
/// (tier 5) in total, so confirming it charges the rest (4 x multiplier), refunded if the save fails.
/// The image lives in memory for the single provider call and is never stored or logged.
/// </summary>
public sealed partial class AgentService
{
    public const string OcrToolName = "ocr_extract";
    private const int MaxOcrColumns = 6;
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
        /// <summary>The model's guess of the sub-exam name for each column (from the school's sub-exam list), or "".</summary>
        public List<string> ColumnHints { get; set; } = [];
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
            // the photo message itself: answer tier x the OCR model's multiplier, charged now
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
            else if (await _tools.SubExamNamesAsync(s, ct) is { Count: > 0 } subNames)
                hint.Append("Sub-exam names used by this school (possible marks columns): ").AppendLine(string.Join("; ", subNames));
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
                await RefundTurnAsync(s, turnActionId, "OCR provider error: no answer", ct);
                fail.Meter = await _billing.GetMeterAsync(s, ct);
                return fail;
            }
            var response = new AgentChatResponse { ConversationId = conversationId, CreditsCharged = turnCharged };
            if (sheet is null || sheet.Rows.Count == 0)
            {
                response.Succeeded = true;
                response.Reply = "ছবি থেকে কোনো রোল/নম্বর পড়া যায়নি। পরিষ্কার আলোতে, পুরো শিটটি সোজা করে আবার ছবি তুলুন।"
                                 + (sheet?.Warnings.Count > 0 ? " (" + string.Join("; ", sheet.Warnings.Take(2)) + ")" : "");
                response.Meter = await _billing.GetMeterAsync(s, ct);
                return response;
            }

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
                response.Meter = await _billing.GetMeterAsync(s, ct);
                return response;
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
                var (card, error) = await DraftCardAsync(s, conversationId, AgentToolNames.DraftMarks, args.ToJsonString(), ctx, counts, null, ct);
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
            response.Meter = await _billing.GetMeterAsync(s, ct);
            return response;
        }
        finally
        {
            Array.Clear(image);
        }
    }

    private const string OcrPrompt = """
You read photos of exam mark sheets from Bangladeshi schools and madrasas. The usual sheet is the Sikkhaloy "Marks Collect Paper"
("মার্ক সংগ্রহ পত্র"): a header with the institution name, the exam name, the class (sometimes section / group / shift) and
"Subject: ..." / "বিষয়: ...", then a table with the columns ID, Name, Father's Name, Roll, one or more marks columns, Signature and Code.
A subject with sub-exams has one marks column per sub-exam, e.g. "নম্বর (সাবজেক্টিভ)", "নম্বর (অবজেক্টিভ)", "নম্বর (প্র্যাক্টিক্যাল)",
CQ / MCQ / Practical / Written / Oral; otherwise there is a single "Marks" / "নম্বর" column. Marks are handwritten. Digits may be
Bengali (০-৯) or English. Other layouts are possible.

Return ONLY a JSON object of this shape:
{"exam":"","exam_id":0,"class":"","class_id":0,"subject":"","section":"",
 "columns":[{"header":"নম্বর (সাবজেক্টিভ)","sub_exam":"Sub"},{"header":"নম্বর (অবজেক্টিভ)","sub_exam":"Obj"}],
 "rows":[{"roll":"1","values":["46","25"],"low":[false,false]}],"warnings":[]}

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
- If the image is not a mark sheet, return "rows": [] and explain briefly in "warnings".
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
