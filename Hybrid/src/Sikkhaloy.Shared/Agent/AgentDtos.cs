namespace Sikkhaloy.Shared.Agent;

/// <summary>Chat turn sent from the AI assistant panel. School / session always come from the JWT, never from here.</summary>
public sealed class AgentChatRequest
{
    public Guid? ConversationId { get; set; }
    public string Message { get; set; } = "";
    /// <summary>The page open in the app right now (route, title, its controls) so "select class 4" / "search" / "print" apply to it.</summary>
    public AgentPageContext? Page { get; set; }
    /// <summary>
    /// One-time token from an open_page action with a "then" part: the follow-up turn the app sends once the page is
    /// open belongs to the same user message and is not charged again.
    /// </summary>
    public string? ContinueToken { get; set; }
    /// <summary>Conversation mode: the reply will be spoken, so the model answers in short spoken Bangla sentences (no tables / markdown).</summary>
    public bool Voice { get; set; }
}

public sealed class AgentChatResponse
{
    public bool Succeeded { get; set; }
    /// <summary>Error key (ai.*) or plain message.</summary>
    public string? Error { get; set; }
    public Guid ConversationId { get; set; }
    public string Reply { get; set; } = "";
    public List<AgentConfirmCard> Cards { get; set; } = [];
    public List<AgentLinkDto> Links { get; set; } = [];
    /// <summary>Things the app does itself after the reply: open a page, or apply steps to the controls of the current page.</summary>
    public List<AgentClientAction> Actions { get; set; } = [];
    /// <summary>True when free quota + purchased balance cannot cover the next AI call: show the "buy pack" card.</summary>
    public bool NeedsPack { get; set; }
    public int CreditsCharged { get; set; }
    public AiMeterDto? Meter { get; set; }
    /// <summary>Workflow roadmaps (workflow_guide): ordered steps with status, page links and "let AI do it" prompts.</summary>
    public List<AgentRoadmapDto> Roadmaps { get; set; } = [];
}

/// <summary>Charge one submitted message that the app answered itself (local "open X page" shortcut).</summary>
public sealed class AgentChargeTurnRequest
{
    public Guid? ConversationId { get; set; }
    /// <summary>open_page (local page-open shortcut).</summary>
    public string Kind { get; set; } = "open_page";
}

/// <summary>Ordered roadmap for a workflow (e.g. exam / result) with the school's current state per step.</summary>
public sealed class AgentRoadmapDto
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public List<AgentRoadmapStep> Steps { get; set; } = [];
    /// <summary>Extra lines (e.g. steps hidden because the user has no access to their pages).</summary>
    public List<string> Notes { get; set; } = [];
}

public sealed class AgentRoadmapStep
{
    public int No { get; set; }
    public string Title { get; set; } = "";
    /// <summary>done / partial / todo / unknown</summary>
    public string Status { get; set; } = "unknown";
    public string Detail { get; set; } = "";
    public bool Optional { get; set; }
    /// <summary>Page to open (only a page the user may open), or empty.</summary>
    public string Route { get; set; } = "";
    public string RouteTitle { get; set; } = "";
    /// <summary>Message sent to the assistant for "AI করে দিক" (empty = the assistant cannot do this step).</summary>
    public string AgentPrompt { get; set; } = "";
    /// <summary>Total credits when the assistant does this step (tier x model multiplier).</summary>
    public int Credits { get; set; }
}

public sealed class AgentLinkDto
{
    public string Title { get; set; } = "";
    public string Route { get; set; } = "";
}

/// <summary>
/// Confirmation card for a write action (notice / homework / SMS). Nothing is saved or sent until the user confirms.
/// The token is single-use and expires (default 10 minutes).
/// </summary>
public sealed class AgentConfirmCard
{
    public long ActionId { get; set; }
    public string Token { get; set; } = "";
    public string ToolName { get; set; } = "";
    /// <summary>notice / homework / sms</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public List<int> ClassIds { get; set; } = [];
    public List<string> ClassNames { get; set; } = [];

    // SMS only
    /// <summary>students / teachers / contacts</summary>
    public string Audience { get; set; } = "";
    public int RecipientCount { get; set; }
    public List<string> SampleNames { get; set; } = [];
    public int InvalidPhones { get; set; }
    public int SmsParts { get; set; }
    public int SmsTotal { get; set; }
    public int SmsBalance { get; set; }
    public int SmsBalanceAfter { get; set; }

    // Student report only (RecipientCount / SampleNames = the students)
    /// <summary>yyyy-MM-dd</summary>
    public string ReportDate { get; set; } = "";
    public bool SmsLow { get; set; }
    public bool SmsLocalMode { get; set; }

    // AI credits (quoted at proposal time; never charged more than this)
    public string ModelName { get; set; } = "";
    public string TierLabel { get; set; } = "";
    public int TaskWeight { get; set; } = 1;
    public int Multiplier { get; set; } = 1;
    /// <summary>Charged on confirm (the action's tier minus the 1 credit already charged for the message), x multiplier.</summary>
    public int Credits { get; set; } = 1;
    /// <summary>Total for the whole action (tier x multiplier), including the message credit.</summary>
    public int CreditsTotal { get; set; }
    /// <summary>Already charged for the message that produced this card.</summary>
    public int CreditsTurn { get; set; }
    public int FreeLeft { get; set; }
    public int FreeQuota { get; set; }
    public int PaidBalance { get; set; }
    public bool CreditsLow { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
    public List<string> Warnings { get; set; } = [];
    /// <summary>Tool arguments (JSON, no phone numbers) so the panel can offer "Edit" and re-propose.</summary>
    public string ArgsJson { get; set; } = "{}";
    /// <summary>Proposed / Executed / Cancelled / Failed / Expired (client-side display state).</summary>
    public string Status { get; set; } = "Proposed";

    /// <summary>Marks entry preview (Kind = marks). Null for other cards.</summary>
    public AgentMarksPreview? Marks { get; set; }

    /// <summary>Fee collection preview (Kind = fee). Null for other cards.</summary>
    public AgentFeePreview? Fee { get; set; }

    /// <summary>Timetable previews (Kind = routine: one grid per class/section; Kind = examroutine: one grid of dates x classes).</summary>
    public List<AgentGrid> Grids { get; set; } = [];

    /// <summary>Short plain-text summary of the draft for the assistant (used for follow-up edits by chat). No phone numbers.</summary>
    public string Summary { get; set; } = "";

    /// <summary>Photo routines only: every read cell (incl. red / yellow ones) with the school's own option lists, so
    /// the panel can edit cells inline before saving. Null for other cards.</summary>
    public AgentRoutineEditor? RoutineEdit { get; set; }
}

/// <summary>
/// Inline editor model of a photo routine card. Items are the cells exactly as they will be re-proposed (ids from the
/// school's lists only; the server validates everything again). Red items (<see cref="AgentRoutineItem.Error"/>) are
/// not saved until fixed; yellow items (<see cref="AgentRoutineItem.Low"/>) are saved but should be checked.
/// </summary>
public sealed class AgentRoutineEditor
{
    /// <summary>exam / class</summary>
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public List<AgentRoutineItem> Items { get; set; } = [];
    public List<AgentOption> Classes { get; set; } = [];
    /// <summary>Subjects per class (Key = ClassID).</summary>
    public List<AgentOptionGroup> Subjects { get; set; } = [];
    /// <summary>Class routine: sections per class (Key = ClassID).</summary>
    public List<AgentOptionGroup> Sections { get; set; } = [];
    /// <summary>Class routine: shifts per class (Key = ClassID).</summary>
    public List<AgentOptionGroup> Shifts { get; set; } = [];
    /// <summary>Class routine: teachers allowed for a class + subject (Teacher-Subject assignments).</summary>
    public List<AgentTeacherGroup> Teachers { get; set; } = [];
    /// <summary>Class routine: teaching periods (No = 1-based) and breaks (No = 0).</summary>
    public List<AgentRoutineSlot> Periods { get; set; } = [];
    /// <summary>Class routine: day codes (Sat..Fri) with Bangla labels.</summary>
    public List<AgentOptionText> Days { get; set; } = [];
    /// <summary>Extra top-level arguments kept on re-propose (exam name, year, title...).</summary>
    public string BaseArgsJson { get; set; } = "{}";
}

public sealed class AgentRoutineItem
{
    /// <summary>Exam: yyyy-MM-dd.</summary>
    public string Date { get; set; } = "";
    /// <summary>Exam: "h:mm tt" (invariant).</summary>
    public string Start { get; set; } = "";
    public string End { get; set; } = "";
    /// <summary>Class routine: Sat..Fri.</summary>
    public string Day { get; set; } = "";
    /// <summary>Class routine: 1-based teaching period.</summary>
    public int Period { get; set; }
    public int ClassId { get; set; }
    public int SectionId { get; set; }
    public int ShiftId { get; set; }
    public int SubjectId { get; set; }
    public int TeacherId { get; set; }
    /// <summary>Text as read from the photo (shown while no id is picked).</summary>
    public string ClassText { get; set; } = "";
    public string SectionText { get; set; } = "";
    public string ShiftText { get; set; } = "";
    public string SubjectText { get; set; } = "";
    public string TeacherText { get; set; } = "";
    /// <summary>Uncertain reading (yellow): saved, but check it.</summary>
    public bool Low { get; set; }
    /// <summary>Why this item will NOT be saved (red); empty = will be saved.</summary>
    public string Error { get; set; } = "";
    /// <summary>Hint shown on a saved item (e.g. "teacher not matched: saved without teacher").</summary>
    public string Note { get; set; } = "";
    /// <summary>The red error comes from saved data (e.g. the teacher already teaches in another routine): the panel
    /// cannot re-check it locally, so it stays until the item is changed; the server checks it again on apply.</summary>
    public bool Outside { get; set; }
}

public sealed class AgentOption
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class AgentOptionText
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class AgentOptionGroup
{
    public int Key { get; set; }
    public List<AgentOption> Options { get; set; } = [];
}

public sealed class AgentTeacherGroup
{
    public int ClassId { get; set; }
    public int SubjectId { get; set; }
    public List<AgentOption> Options { get; set; } = [];
}

public sealed class AgentRoutineSlot
{
    public int No { get; set; }
    public string Start { get; set; } = "";
    public string End { get; set; } = "";
    public bool Break { get; set; }
}

/// <summary>Progress of a long photo read (big routines are read in parts).</summary>
public sealed class AgentOcrProgressDto
{
    public bool Found { get; set; }
    public int Done { get; set; }
    public int Total { get; set; }
    /// <summary>reading / parts / drafting</summary>
    public string Stage { get; set; } = "";
}

/// <summary>Fee collection preview: rows are the student's due pay orders picked for this receipt (oldest first).</summary>
public sealed class AgentFeePreview
{
    public string StudentCode { get; set; } = "";
    public string StudentName { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string RollNo { get; set; } = "";
    public List<AgentFeeRow> Rows { get; set; } = [];
    /// <summary>Total due of the picked rows before the new discount.</summary>
    public decimal TotalDue { get; set; }
    /// <summary>New discount given now (added to any existing concession).</summary>
    public decimal TotalDiscount { get; set; }
    /// <summary>Cash received now (receipt total).</summary>
    public decimal TotalPay { get; set; }
    /// <summary>Still due on the picked rows after this payment.</summary>
    public decimal Remaining { get; set; }
    /// <summary>The student's total due (all rows) before this payment.</summary>
    public decimal StudentTotalDue { get; set; }
    public string AccountName { get; set; } = "";
    public bool SendSms { get; set; }
    /// <summary>The school's saved payment-SMS setting (the default for SendSms).</summary>
    public bool SmsSetting { get; set; }
    /// <summary>The user asked for the receipt to be printed: the app opens the receipt page's own print after a confirmed save.</summary>
    public bool PrintReceipt { get; set; }
}

/// <summary>A simple preview table: column headers and labelled rows (cell text may contain line breaks).</summary>
public sealed class AgentGrid
{
    public string Title { get; set; } = "";
    public string Corner { get; set; } = "";
    public List<string> Columns { get; set; } = [];
    public List<AgentGridRow> Rows { get; set; } = [];
    /// <summary>Red table: items that could not be matched and will NOT be saved (photo routines).</summary>
    public bool Danger { get; set; }
}

public sealed class AgentGridRow
{
    public string Label { get; set; } = "";
    public List<string> Cells { get; set; } = [];
    /// <summary>Optional per-cell flag (same order as <see cref="Cells"/>): true = uncertain reading, check it (yellow).</summary>
    public List<bool> Flags { get; set; } = [];
}

public sealed class AgentFeeRow
{
    public string Fee { get; set; } = "";
    public string PayFor { get; set; } = "";
    public string YearName { get; set; } = "";
    public DateTime EndDate { get; set; }
    public bool Overdue { get; set; }
    public decimal Due { get; set; }
    public decimal Discount { get; set; }
    public decimal Pay { get; set; }
    public decimal Remaining { get; set; }
}

/// <summary>Validated marks preview shown on a marks confirm card (typed, pasted or OCR input).</summary>
public sealed class AgentMarksPreview
{
    public string ExamName { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string SubjectName { get; set; } = "";
    public string SubExamName { get; set; } = "";
    /// <summary>Section / group / shift labels joined, if a filter was used.</summary>
    public string FilterName { get; set; } = "";
    public double FullMark { get; set; }
    public double PassMark { get; set; }
    /// <summary>Students on the sheet (after filters).</summary>
    public int SheetStudents { get; set; }
    /// <summary>Rows that will be saved (marks or absent).</summary>
    public int ToSave { get; set; }
    public int Absent { get; set; }
    /// <summary>Saved rows that replace an existing different value.</summary>
    public int Overwrites { get; set; }
    /// <summary>Rows with an error (not saved).</summary>
    public int Errors { get; set; }
    /// <summary>Rows flagged by OCR as uncertain: check them against the paper.</summary>
    public int LowConfidence { get; set; }
    /// <summary>"text" (typed / pasted) or "ocr" (photo).</summary>
    public string Source { get; set; } = "text";
    /// <summary>
    /// Sub-exam columns (Subjective / Objective / Practical ...) when the subject has sub-exams; each row then carries
    /// one <see cref="AgentMarksRow.Cells"/> entry per column. Empty for a subject without sub-exams (single Marks column).
    /// </summary>
    public List<AgentMarksColumn> Columns { get; set; } = [];
    public List<AgentMarksRow> Rows { get; set; } = [];
}

public sealed class AgentMarksColumn
{
    public int SubExamId { get; set; }
    public string Name { get; set; } = "";
    public double FullMark { get; set; }
    public double PassMark { get; set; }
    /// <summary>Header printed on the photo / typed by the user that was mapped to this sub-exam (info only).</summary>
    public string Header { get; set; } = "";
    /// <summary>True when the column was matched by elimination (the only column / sub-exam left); check it.</summary>
    public bool Guessed { get; set; }
}

/// <summary>One sub-exam cell of a marks preview row.</summary>
public sealed class AgentMarksCell
{
    public double? Marks { get; set; }
    public bool Absent { get; set; }
    /// <summary>No value given: the old value stays unchanged.</summary>
    public bool Blank { get; set; }
    public double? OldMarks { get; set; }
    public bool OldAbsent { get; set; }
    public bool HasOld { get; set; }
    public bool Below { get; set; }
    public bool LowConfidence { get; set; }
    /// <summary>Bengali error (e.g. above full marks); this cell is not saved.</summary>
    public string? Error { get; set; }
}

public sealed class AgentMarksRow
{
    public string Roll { get; set; } = "";
    public string Name { get; set; } = "";
    public double? Marks { get; set; }
    public bool Absent { get; set; }
    public double? OldMarks { get; set; }
    public bool OldAbsent { get; set; }
    public bool HasOld { get; set; }
    /// <summary>Below pass mark (info only).</summary>
    public bool Below { get; set; }
    public bool LowConfidence { get; set; }
    /// <summary>Bengali error text; row is not saved when set.</summary>
    public string? Error { get; set; }
    /// <summary>Per sub-exam cells, same order as <see cref="AgentMarksPreview.Columns"/> (empty without sub-exams).</summary>
    public List<AgentMarksCell> Cells { get; set; } = [];
}

/// <summary>Re-propose an action from the panel (e.g. after "Edit") without an LLM call. Free; abuse-limited.</summary>
public sealed class AgentProposeRequest
{
    public Guid? ConversationId { get; set; }
    public long ReplacesActionId { get; set; }
    public string? ReplacesToken { get; set; }
    public string ToolName { get; set; } = "";
    public string ArgsJson { get; set; } = "{}";
}

/// <summary>
/// Photos / PDFs sent from the AI panel (camera or files): mark sheets (marks entry), exam routines, class routines or
/// any other document (answer / summary only). Processed in memory only and never stored. Optional ids pin the exam /
/// class / subject / sub-exam / section of a mark sheet.
/// </summary>
public sealed class AgentOcrRequest
{
    public Guid? ConversationId { get; set; }
    /// <summary>Single photo (older apps). New apps send <see cref="Files"/>.</summary>
    public string ImageBase64 { get; set; } = "";
    public string MimeType { get; set; } = "image/jpeg";
    /// <summary>Up to 10 photos / PDFs in one message (one message credit).</summary>
    public List<AgentOcrFile> Files { get; set; } = [];
    /// <summary>auto (default) / marksheet / exam_routine / class_routine / other.</summary>
    public string? Kind { get; set; }
    /// <summary>Optional hint typed by the user, e.g. "Half-yearly, Class 7, Math".</summary>
    public string? Note { get; set; }
    public int ExamId { get; set; }
    public int ClassId { get; set; }
    public int SubjectId { get; set; }
    public int SubExamId { get; set; }
    public int SectionId { get; set; }
    /// <summary>Optional client id (GUID text) to poll the reading progress of a long request.</summary>
    public string? ProgressId { get; set; }
}

public sealed class AgentOcrFile
{
    public string Base64 { get; set; } = "";
    /// <summary>image/jpeg, image/png, image/webp, image/heic, image/heif or application/pdf.</summary>
    public string MimeType { get; set; } = "image/jpeg";
    public string? Name { get; set; }
}

public sealed class AgentConfirmRequest
{
    public long ActionId { get; set; }
    public string Token { get; set; } = "";
}

public sealed class AgentCancelRequest
{
    public long ActionId { get; set; }
    public string? Token { get; set; }
}

public sealed class AgentActionResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    public int CreditsCharged { get; set; }
    public int Sent { get; set; }
    public int Failed { get; set; }
    public bool NeedsPack { get; set; }
    public AgentConfirmCard? Card { get; set; }
    public AiMeterDto? Meter { get; set; }
    /// <summary>Links to open after an executed action (e.g. the money receipt). Only routes the user may open.</summary>
    public List<AgentLinkDto> Links { get; set; } = [];
}

/// <summary>Panel bootstrap: is the assistant available for this user right now?</summary>
public sealed class AgentStatusDto
{
    public bool Enabled { get; set; }
    public bool Configured { get; set; }
    public bool Allowed { get; set; }
    public bool CanBuy { get; set; }
    public string? Reason { get; set; }
    public AiMeterDto? Meter { get; set; }
    public List<AiNotificationDto> Notifications { get; set; } = [];
}
// ---------------------------------------------------------------------- visual (on-page) execution

/// <summary>
/// Visual mode: instead of saving in the background, the assistant opens the real page and fills its own form step by
/// step; the page's normal validation and save path run. Built server-side from the confirmed card's payload (ids
/// only, never phone numbers). Credits: same as the background confirm (charged at "Yes", refunded on failure).
/// </summary>
public sealed class AgentPagePlan
{
    public long ActionId { get; set; }
    public string ToolName { get; set; } = "";
    /// <summary>marks / sms / fee / notice / homework</summary>
    public string Kind { get; set; } = "";
    /// <summary>Page route without query, e.g. "/exam/input" (always a page the user may open).</summary>
    public string Route { get; set; } = "";
    public List<AgentPageStep> Steps { get; set; } = [];
    /// <summary>Fee: open the page's own receipt print after a successful save (only when the user asked).</summary>
    public bool PrintAfter { get; set; }
    public int Credits { get; set; }
    /// <summary>Extra line under "Submit?" (e.g. multi-page routines: what will be saved after Yes).</summary>
    public string AskNote { get; set; } = "";
}

/// <summary>One page action. The page applies it through its own state / handlers.</summary>
public sealed class AgentPageStep
{
    /// <summary>select / row / pick / text / check / find / new / days / period / page / submit</summary>
    public string Op { get; set; } = "";
    /// <summary>Which control (exam, class, section, group, shift, subject, subExam, mode, findIds, title, body, sms, due, ...).</summary>
    public string Field { get; set; } = "";
    public string Value { get; set; } = "";
    /// <summary>Row id (StudentClassID / StudentID / EmployeeID / PayOrderID / ClassID).</summary>
    public int Id { get; set; }
    public decimal Amount { get; set; }
    public decimal Discount { get; set; }
    public bool Flag { get; set; }
    /// <summary>Marks cells for a "row" step (one per sub-exam; SubExamId 0 = no sub-exam).</summary>
    public List<AgentPageCell> Cells { get; set; } = [];
    /// <summary>Second / third value (routine rows: start / end time).</summary>
    public string Value2 { get; set; } = "";
    public string Value3 { get; set; } = "";
    /// <summary>Routine rows: per-column / per-period picks (exam: Index = class column; class routine: Text = period start).</summary>
    public List<AgentPageSlot> Slots { get; set; } = [];
    /// <summary>Status-line phase: filter / marks / recipients / text / fee / classes / submit.</summary>
    public string Phase { get; set; } = "";
    /// <summary>data-agent key of the element to highlight / scroll to.</summary>
    public string Target { get; set; } = "";
}

public sealed class AgentPageSlot
{
    public int Index { get; set; }
    public string Text { get; set; } = "";
    public int Id { get; set; }
    public int Id2 { get; set; }
}

public sealed class AgentPageCell
{
    public int SubExamId { get; set; }
    public double? Marks { get; set; }
    public bool Absent { get; set; }
}

public sealed class AgentVisualRequest
{
    public long ActionId { get; set; }
    public string Token { get; set; } = "";
}

public sealed class AgentVisualPlanResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    public AgentPagePlan? Plan { get; set; }
}

/// <summary>Reported by the client after the page's own save ran (after a successful visual commit).</summary>
public sealed class AgentVisualFinishRequest
{
    public long ActionId { get; set; }
    public bool Ok { get; set; }
    public bool Partial { get; set; }
    public string? Message { get; set; }
    public string? ReceiptNo { get; set; }
}

// ------------------------------------------------------------------ open any page / act on the current page

/// <summary>
/// The page open in the app, collected from the DOM by ai-drive.js (labels and option texts only; no table rows, no
/// phone / password / e-mail inputs, short values only). Sent with each chat turn; never stored in the history.
/// </summary>
public sealed class AgentPageContext
{
    public string Route { get; set; } = "";
    public string Title { get; set; } = "";
    public List<string> Headings { get; set; } = [];
    public List<AgentPageControl> Controls { get; set; } = [];
    /// <summary>Rows in the visible tables (a hint that a report is shown).</summary>
    public int TableRows { get; set; }
    public bool Truncated { get; set; }
}

public sealed class AgentPageControl
{
    /// <summary>Short id assigned by the scan (data-ai-id), e.g. "c4".</summary>
    public string Id { get; set; } = "";
    /// <summary>select / text / search / number / date / month / time / checkbox / radio / textarea / button / tab</summary>
    public string Kind { get; set; } = "";
    public string Label { get; set; } = "";
    public string? Value { get; set; }
    public List<string> Options { get; set; } = [];
    public int MoreOptions { get; set; }
    public bool Disabled { get; set; }
    /// <summary>Button that saves / sends / pays: the app asks "সাবমিট করবো?" before pressing it.</summary>
    public bool Write { get; set; }
    /// <summary>Delete / remove / reset style button: needs an explicit red confirm, never pressed automatically.</summary>
    public bool Danger { get; set; }
    public bool Print { get; set; }
    /// <summary>Button inside the page's filter / search bar (a plain "Submit" / "Go" there only loads the report).</summary>
    public bool Filter { get; set; }
}

/// <summary>open_page: open a page of the app (resolved against the user's own page catalog in the app). page_steps: act on the current page.</summary>
public sealed class AgentClientAction
{
    /// <summary>open_page / page_steps</summary>
    public string Type { get; set; } = "";
    public string? Query { get; set; }
    public string? Route { get; set; }
    /// <summary>open_page extras: student / receipt id to search on the opened page, date range for report pages.</summary>
    public string? StudentId { get; set; }
    public string? ReceiptNo { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
    public List<AgentUiStep> Steps { get; set; } = [];
    /// <summary>open_page with a "then" part: pass back as <see cref="AgentChatRequest.ContinueToken"/> (not charged again).</summary>
    public string? ContinueToken { get; set; }
    /// <summary>
    /// page_steps that press a save / print button: the action row charged when the user says "Yes" (rest of the tier),
    /// finished after the click (refund when the click could not be done). 0 = nothing extra to charge.
    /// </summary>
    public long ChargeActionId { get; set; }
    public string? ChargeToken { get; set; }
    public int ChargeCredits { get; set; }
    public int ChargeTotal { get; set; }
}

public sealed class AgentUiStep
{
    /// <summary>set (text / date / number) / choose (select option) / check / uncheck / click / print</summary>
    public string Op { get; set; } = "";
    /// <summary>Control id from the page context (e.g. "c4").</summary>
    public string Control { get; set; } = "";
    /// <summary>Label of that control when the step was planned (used if the id changed after a re-render).</summary>
    public string? Label { get; set; }
    public string? Value { get; set; }
}

// ------------------------------------------------------------------ conversation mode (voice)

public sealed class AgentSpeakRequest
{
    public string Text { get; set; } = "";
}

/// <summary>The reply as audio parts (played in order) in the school's voice, or UseBrowser = let the browser speak <see cref="SpeechText"/>.</summary>
public sealed class AgentSpeakResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public bool UseBrowser { get; set; }
    public string SpeechText { get; set; } = "";
    public List<string> Parts { get; set; } = [];
    public string ContentType { get; set; } = "audio/mpeg";
    public string? Provider { get; set; }
    public bool Fallback { get; set; }
}

public sealed class AgentTranscribeRequest
{
    public string AudioBase64 { get; set; } = "";
    public string? Mime { get; set; }
    public int DurationMs { get; set; }
}

public sealed class AgentTranscribeResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public string Text { get; set; } = "";
}
