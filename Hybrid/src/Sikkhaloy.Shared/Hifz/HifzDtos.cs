namespace Sikkhaloy.Shared.Hifz;

public static class HifzRoutes
{
    public const string Entry = "hifz/entry";
    public const string Progress = "hifz/progress";
    public const string Settings = "hifz/settings";
    public const string EntryPath = "/hifz/entry";
    public const string ProgressPath = "/hifz/progress";
    public const string SettingsPath = "/hifz/settings";
    public const string DailyReport = "hifz/daily-report";
    public const string DailyReportPath = "/hifz/daily-report";
    public const string TeacherEntry = "teacher/hifz/entry";
    public const string TeacherProgress = "teacher/hifz/progress";
    public const string StudentPath = "/student/hifz";
    public const string Category = "Hifz";

    public static string EntryHref(bool teacher) => teacher ? TeacherEntry : Entry;
    public static string ProgressHref(bool teacher) => teacher ? TeacherProgress : Progress;

    public static bool IsHifzRoute(string? route)
    {
        var p = (route ?? "").Trim().Trim('/').ToLowerInvariant();
        return p is Entry or Progress or Settings
            || p.StartsWith("hifz/", StringComparison.Ordinal)
            || p.StartsWith("teacher/hifz", StringComparison.Ordinal);
    }
}

public sealed class HifzAssignedDto
{
    public bool Assigned { get; set; }
    public bool SchoolAssigned { get; set; }
    public bool TeacherAllowed { get; set; }
}

public sealed class HifzClassOptionDto
{
    public int ClassID { get; set; }
    public string ClassName { get; set; } = "";
}

/// <summary>Per-school Hifz class configuration (dbo.Hifz_Class_Config). Empty selection = default name-based detection.</summary>
public sealed class HifzClassConfigDto
{
    public bool TableReady { get; set; }
    public bool CustomActive { get; set; }
    public List<HifzClassOptionDto> Classes { get; set; } = [];
    public List<int> SelectedClassIDs { get; set; } = [];
}

public sealed class SaveHifzClassConfigRequest
{
    public List<int> ClassIDs { get; set; } = [];
}

public sealed class HifzTeacherDto
{
    public int TeacherID { get; set; }
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Designation { get; set; } = "";
    public bool Allowed { get; set; }
}

public sealed class HifzTeacherAccessDto
{
    public bool SchoolAssigned { get; set; }
    public bool ScriptReady { get; set; }
    public List<HifzTeacherDto> Teachers { get; set; } = [];
}

public sealed class SaveHifzTeachersRequest
{
    public List<int> TeacherIDs { get; set; } = [];
}

public sealed class HifzResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    public int Id { get; set; }
}

public sealed class HifzStudentPickDto
{
    public int StudentID { get; set; }
    public int StudentClassID { get; set; }
    public int ClassID { get; set; }
    public string ID { get; set; } = "";
    public string Name { get; set; } = "";
    public string RollNo { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string? Section { get; set; }
}

public sealed class HifzOpeningDto
{
    public int OpeningID { get; set; }
    public int StudentID { get; set; }
    public List<int> CompletedParas { get; set; } = [];
    public int? CurrentPara { get; set; }
    public int? CurrentPage { get; set; }
    public int? CurrentLine { get; set; }
    public string? Notes { get; set; }
    public string? SetBy { get; set; }
    public string? SetAt { get; set; }
}

public sealed class SaveHifzOpeningRequest
{
    public int StudentID { get; set; }
    public List<int> CompletedParas { get; set; } = [];
    public int? CurrentPara { get; set; }
    public int? CurrentPage { get; set; }
    public int? CurrentLine { get; set; }
    public string? Notes { get; set; }
}

public sealed class HifzSabakPageDto
{
    public int PageNo { get; set; }
    /// <summary>Full, FirstHalf, or SecondHalf.</summary>
    public string Portion { get; set; } = "Full";
}

public sealed class HifzSabakDto
{
    public int ParaNo { get; set; }
    public List<HifzSabakPageDto> Pages { get; set; } = [];
    public int StartPara { get; set; }
    public int StartPage { get; set; }
    public int StartLine { get; set; }
    public int EndPara { get; set; }
    public int EndPage { get; set; }
    public int EndLine { get; set; }
    public int TotalLines { get; set; }
    public string Quality { get; set; } = "Uttam";
}

public sealed class HifzSatSabakDto
{
    public int ParaNo { get; set; }
    public List<int> Pages { get; set; } = [];
    public string Quality { get; set; } = "Uttam";
}

public sealed class HifzRevisionDto
{
    public string Kind { get; set; } = "";
    public int ParaNo { get; set; }
    public string Portion { get; set; } = "Full";
}

public sealed class HifzEntryDto
{
    public int HifzEntryID { get; set; }
    public int StudentID { get; set; }
    public string StudentName { get; set; } = "";
    public string StudentCode { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string RollNo { get; set; } = "";
    public DateTime EntryDate { get; set; }
    public string? Notes { get; set; }
    public string? NoSabakReason { get; set; }
    public string? NoAmukhtaReason { get; set; }
    public string? NoTilawatReason { get; set; }
    public string? NoSatReason { get; set; }
    public HifzSabakDto? Sabak { get; set; }
    public HifzSatSabakDto? SatSabak { get; set; }
    public List<HifzRevisionDto> Revisions { get; set; } = [];
    public HifzSabakDto? LastSabak { get; set; }
    public int CurrentPara { get; set; }
    public int CurrentPage { get; set; }
    public int CompletedParas { get; set; }
    /// <summary>Paras this student has fully memorized (opening setup + completed through daily sabak).</summary>
    public List<int> CompletedParaNos { get; set; } = [];
    /// <summary>The running para chosen in «পূর্বের হিফজ সেটআপ» (any order), if any.</summary>
    public int? OpeningCurrentPara { get; set; }
    /// <summary>Para -> lines already covered (setup + sabak). Lets each para's reached page be read on its own, whatever order the paras were memorized in.</summary>
    public Dictionary<int, int> CoveredLinesByPara { get; set; } = [];
    /// <summary>Para -> lines covered before the entry date (setup + earlier days' sabak), so today's own sabak is not counted as read earlier.</summary>
    public Dictionary<int, int> PriorCoveredLinesByPara { get; set; } = [];
    /// <summary>Para -> last date (before the entry date) this student recited that para in Amukhta.</summary>
    public Dictionary<int, DateTime> LastAmukhtaByPara { get; set; } = [];
}

public sealed class SaveHifzEntryRequest
{
    public int StudentID { get; set; }
    public int StudentClassID { get; set; }
    public int ClassID { get; set; }
    public DateTime EntryDate { get; set; }
    public string? Notes { get; set; }
    public string? NoSabakReason { get; set; }
    public string? NoAmukhtaReason { get; set; }
    public string? NoTilawatReason { get; set; }
    public string? NoSatReason { get; set; }
    public HifzSabakDto? Sabak { get; set; }
    public HifzSatSabakDto? SatSabak { get; set; }
    public List<HifzRevisionDto> Revisions { get; set; } = [];
}

public sealed class HifzParaStatusDto
{
    public int ParaNo { get; set; }
    /// <summary>Complete, InProgress, Remaining, Weak.</summary>
    public string Status { get; set; } = "Remaining";
    /// <summary>Opening, Sabak, Both, or empty.</summary>
    public string Source { get; set; } = "";
    public int CoveredLines { get; set; }
}

public sealed class HifzDayPointDto
{
    public DateTime Date { get; set; }
    public int SabakLines { get; set; }
    public string? NoSabakReason { get; set; }
    public int SatPages { get; set; }
    public string? SatQuality { get; set; }
    public string? NoSatReason { get; set; }
    public double AmukhtaParas { get; set; }
    public string? NoAmukhtaReason { get; set; }
    public double TilawatParas { get; set; }
    public string? NoTilawatReason { get; set; }
    public string? Notes { get; set; }
}

public sealed class HifzWeekPointDto
{
    public string Label { get; set; } = "";
    public double AmukhtaParas { get; set; }
}

public sealed class HifzDayRowDto
{
    public DateTime Date { get; set; }
    public string Weekday { get; set; } = "";
    public int SabakLines { get; set; }
    public string SabakText { get; set; } = "";
    public string? NoSabakReason { get; set; }
    public int SatPages { get; set; }
    public string? SatQuality { get; set; }
    public string? NoSatReason { get; set; }
    public double AmukhtaParas { get; set; }
    public string AmukhtaText { get; set; } = "";
    public string? NoAmukhtaReason { get; set; }
    public double TilawatParas { get; set; }
    public string TilawatText { get; set; } = "";
    public string? NoTilawatReason { get; set; }
    public string SabinaText { get; set; } = "";
    public string? Notes { get; set; }
}

public sealed class HifzProgressDto
{
    public bool Assigned { get; set; }
    public bool Found { get; set; }
    public int StudentID { get; set; }
    public string StudentName { get; set; } = "";
    public string StudentCode { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string RollNo { get; set; } = "";
    public int Year { get; set; }
    public int Month { get; set; }
    public DateTime FromDate { get; set; }
    public DateTime ToDate { get; set; }
    public string RangeText { get; set; } = "";
    public int CoveredLines { get; set; }
    public int CompleteParas { get; set; }
    public int CompletionPercent { get; set; }
    public string CoveredText { get; set; } = "";
    public string CoveredLinesText { get; set; } = "";
    public int CurrentPara { get; set; }
    public int CurrentPage { get; set; }
    public int CurrentLine { get; set; }
    public int MonthSabakLines { get; set; }
    public string MonthSabakText { get; set; } = "";
    public string MonthSabakLinesText { get; set; } = "";
    public int MonthEntryDays { get; set; }
    public string MonthAverageText { get; set; } = "";
    public double MonthAmukhtaParas { get; set; }
    public int UttamDays { get; set; }
    public int MadhyamDays { get; set; }
    public int PunorabrittiDays { get; set; }
    public string OpeningSummary { get; set; } = "";
    public string SabakAddedSummary { get; set; } = "";
    public List<HifzParaStatusDto> Paras { get; set; } = [];
    public List<HifzDayPointDto> Daily { get; set; } = [];
    public List<HifzWeekPointDto> WeeklyAmukhta { get; set; } = [];
    public List<HifzDayRowDto> LastDays { get; set; } = [];
}

/// <summary>One class/section/date view for Admin and Sub-Admin: every student with what was entered and who entered it.</summary>
public sealed class HifzDailyReportDto
{
    public DateTime Date { get; set; }
    public string Weekday { get; set; } = "";
    public int ClassID { get; set; }
    public int SectionID { get; set; }
    public int ShiftID { get; set; }
    public int GroupID { get; set; }
    public string ClassName { get; set; } = "";
    public int TotalStudents { get; set; }
    public int EnteredStudents { get; set; }
    public int MissingStudents { get; set; }
    public List<HifzDailyTeacherCountDto> Teachers { get; set; } = [];
    public List<HifzDailyStudentRowDto> Rows { get; set; } = [];
}

public sealed class HifzDailyTeacherCountDto
{
    public int RegistrationID { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Registration.Category: Teacher, Admin or Sub-Admin.</summary>
    public string Role { get; set; } = "";
    public int Count { get; set; }
}

public sealed class HifzDailyStudentRowDto
{
    public int StudentID { get; set; }
    public string Code { get; set; } = "";
    public string RollNo { get; set; } = "";
    public string Name { get; set; } = "";
    public string Section { get; set; } = "";
    /// <summary>Class of the student (shown when the report covers every Hifz class together).</summary>
    public string ClassName { get; set; } = "";
    public bool HasEntry { get; set; }
    /// <summary>Who saved this student's entry for the day (Hifz_Daily_Entry.RegistrationID). One person per entry, not per field.</summary>
    public int EntryRegistrationID { get; set; }
    public string TeacherName { get; set; } = "";
    public string TeacherRole { get; set; } = "";
    public HifzDailyCellDto Sabak { get; set; } = new();
    public HifzDailyCellDto SatSabak { get; set; } = new();
    public HifzDailyCellDto Amukhta { get; set; } = new();
    public HifzDailyCellDto Tilawat { get; set; } = new();
    public HifzDailyCellDto Sabina { get; set; } = new();
}

public sealed class HifzDailyCellDto
{
    /// <summary>"ok" (something was entered), "skip" (a reason such as absent / on leave) or "none" (nothing entered for this type).</summary>
    public string Kind { get; set; } = "none";
    public string Text { get; set; } = "";
    /// <summary>Small second line, e.g. the quality (উত্তম / মধ্যম / পুনরাবৃত্তি).</summary>
    public string? Note { get; set; }
}
