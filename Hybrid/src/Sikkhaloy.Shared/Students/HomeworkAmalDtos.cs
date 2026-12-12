namespace Sikkhaloy.Shared.Students;

public sealed class HomeworkSubjectOptionDto
{
    public int SubjectID { get; set; }
    public string SubjectName { get; set; } = "";
}

public sealed class HomeworkAssignmentDto
{
    public int AssignmentID { get; set; }
    public int ClassID { get; set; }
    public string ClassName { get; set; } = "";
    public int SubjectID { get; set; }
    public string SubjectName { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime AssignDate { get; set; }
    public string CreatedByName { get; set; } = "";
    public DateTime? CreatedAt { get; set; }
    public bool IsDone { get; set; }
    public DateTime? DoneAt { get; set; }
}

public sealed class SaveHomeworkAssignmentRequest
{
    public int ClassID { get; set; }
    public int SubjectID { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime? AssignDate { get; set; }
    public int? SectionID { get; set; }
    public int? ShiftID { get; set; }
    public int? GroupID { get; set; }
}

public sealed class HomeworkDoneRequest
{
    public int AssignmentID { get; set; }
    public bool IsDone { get; set; } = true;
    public string? Note { get; set; }
}

public sealed class GuardianAmalDto
{
    public DateTime LogDate { get; set; }
    public bool Fajr { get; set; }
    public bool Zuhr { get; set; }
    public bool Asr { get; set; }
    public bool Maghrib { get; set; }
    public bool Isha { get; set; }
    public int AkhlaqScore { get; set; }
    public string? Note { get; set; }
    public bool Saved { get; set; }
}

public sealed class SaveGuardianAmalRequest
{
    public DateTime? LogDate { get; set; }
    public bool Fajr { get; set; }
    public bool Zuhr { get; set; }
    public bool Asr { get; set; }
    public bool Maghrib { get; set; }
    public bool Isha { get; set; }
    public int AkhlaqScore { get; set; }
    public string? Note { get; set; }
}

public sealed class InstituteDailyRowDto
{
    public int StudentID { get; set; }
    public int StudentClassID { get; set; }
    public string StudentCode { get; set; } = "";
    public string StudentsName { get; set; } = "";
    public string RollNo { get; set; } = "";
    /// <summary>0 unset; 1 very bad; 2 bad; 3 average; 4 good.</summary>
    public int StudyScore { get; set; }
    /// <summary>Kept for older clients; true when <see cref="StudyScore"/> is good (4).</summary>
    public bool StudyOk { get; set; }
    /// <summary>0 unset; 1 very bad; 2 bad; 3 average; 4 good.</summary>
    public int AkhlaqScore { get; set; }
    public string? Note { get; set; }
    public bool HasEntry { get; set; }
    /// <summary>Attendance status from হাজিরা for this date (Pre/Abs/Late/Leave/…).</summary>
    public string Attendance { get; set; } = "";
    public bool IsAbsent { get; set; }
    /// <summary>0–20 mark derived from attendance (absent 0, leave 5, late 10, present 20; several schedules = average).</summary>
    public decimal AttendanceMark { get; set; }
    /// <summary>True when the student has a Hifz entry that day with a sabak, sat sabak or amukhta.</summary>
    public bool HasHifzEntry { get; set; }
    /// <summary>Study mark 0–20 computed from the Hifz entry (sabak 8 + sat sabak 6 + amukhta 6); null when there is none.</summary>
    public decimal? HifzStudyMark { get; set; }
    public decimal HifzSabakMark { get; set; }
    public decimal HifzSatMark { get; set; }
    public decimal HifzAmukhtaMark { get; set; }
}

public sealed class InstituteDailySheetDto
{
    public int ClassID { get; set; }
    public string ClassName { get; set; } = "";
    public DateTime ReportDate { get; set; }
    public List<InstituteDailyRowDto> Students { get; set; } = [];
}

public sealed class SaveInstituteDailyRequest
{
    public int ClassID { get; set; }
    public DateTime? ReportDate { get; set; }
    public List<InstituteDailyEntryDto> Entries { get; set; } = [];
}

public sealed class InstituteDailyEntryDto
{
    public int StudentID { get; set; }
    public int StudentClassID { get; set; }
    public int StudyScore { get; set; }
    public bool StudyOk { get; set; }
    public int AkhlaqScore { get; set; }
    public string? Note { get; set; }
}

public sealed class RankingBoardDto
{
    public string Scope { get; set; } = "class"; // class | school
    public string Period { get; set; } = "week"; // day | week | month | year
    public DateTime FromDate { get; set; }
    public DateTime ToDate { get; set; }
    public int? ClassID { get; set; }
    public string ClassName { get; set; } = "";
    public int MyStudentID { get; set; }
    public int? MyRank { get; set; }
    public decimal? MyScore { get; set; }
    /// <summary>Direct marks: guardian 40/day, institute 60/day, total 100/day over the selected date range.</summary>
    public decimal MaxGuardianScore { get; set; }
    public decimal MaxInstituteScore { get; set; }
    public decimal MaxTotalScore { get; set; }
    /// <summary>Top 3 distinct positive totals across the whole institution (dense joint tiers), for the selected dates.</summary>
    public List<TopRankTierDto> TopOfInstitute { get; set; } = [];
    /// <summary>Top 3 tiers of the selected class; empty when no class is selected.</summary>
    public List<TopRankTierDto> TopOfClass { get; set; } = [];
    public List<RankingRowDto> Rows { get; set; } = [];
}

/// <summary>One prize tier: all students with the same total marks share the position (joint).</summary>
public sealed class TopRankTierDto
{
    public int Position { get; set; }
    public decimal TotalScore { get; set; }
    public decimal MaxTotalScore { get; set; }
    public string Grade { get; set; } = "";
    public bool IsJoint { get; set; }
    public List<TopRankStudentDto> Students { get; set; } = [];
}

public sealed class TopRankStudentDto
{
    public int StudentId { get; set; }
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ClassName { get; set; } = "";
}

public sealed class RankingRowDto
{
    public int Rank { get; set; }
    public int StudentID { get; set; }
    public string StudentCode { get; set; } = "";
    public string StudentsName { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string RollNo { get; set; } = "";
    public decimal GuardianScore { get; set; }
    public decimal InstituteScore { get; set; }
    public decimal CombinedScore { get; set; }
    public int HomeworkDone { get; set; }
    public int HomeworkTotal { get; set; }
    public int NamazCount { get; set; }
    public bool IsMe { get; set; }
    /// <summary>A / B / C (thirds of the maximum) from the total marks as a share of <see cref="RankingBoardDto.MaxTotalScore"/>.</summary>
    public string Grade { get; set; } = "";
}

public sealed class StudentHomeworkHomeDto
{
    public List<HomeworkAssignmentDto> Assignments { get; set; } = [];
    public List<HomeworkAssignmentDto> ArchiveNotices { get; set; } = [];
    public GuardianAmalDto Amal { get; set; } = new();
    public int? ClassRank { get; set; }
    public int? SchoolRank { get; set; }
    public decimal? CombinedScore { get; set; }
    public decimal MaxTotalScore { get; set; }
    public int ClassSize { get; set; }
    public int SchoolSize { get; set; }
    public string Grade { get; set; } = "";
    /// <summary>1–3 when the student is in the class / institution top 3 tiers (joint tiers count), otherwise null.</summary>
    public int? ClassTopPosition { get; set; }
    public int? SchoolTopPosition { get; set; }
}

/// <summary>A class a teacher can be allowed to enter daily evaluations for.</summary>
public sealed class DailyAmalClassOptionDto
{
    public int ClassID { get; set; }
    public string ClassName { get; set; } = "";
}

/// <summary>One active teacher with the classes assigned in dbo.Daily_Amal_Teacher_Class.</summary>
public sealed class DailyAmalTeacherAccessRowDto
{
    public int TeacherID { get; set; }
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Designation { get; set; } = "";
    public List<int> ClassIDs { get; set; } = [];
}

/// <summary>Admin / Sub-Admin settings view. TableReady = false until Daily_Amal_Teacher_Class.sql has been run.</summary>
public sealed class DailyAmalTeacherAccessDto
{
    public bool TableReady { get; set; }
    public List<DailyAmalClassOptionDto> Classes { get; set; } = [];
    public List<DailyAmalTeacherAccessRowDto> Teachers { get; set; } = [];
}

public sealed class DailyAmalTeacherAssignmentDto
{
    public int TeacherID { get; set; }
    public List<int> ClassIDs { get; set; } = [];
}

/// <summary>Replaces the class list of every teacher in <see cref="Teachers"/>; teachers not listed are untouched.</summary>
public sealed class SaveDailyAmalTeacherAccessRequest
{
    public List<DailyAmalTeacherAssignmentDto> Teachers { get; set; } = [];
}

public sealed class HomeworkAmalResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public int Id { get; set; }

    public static HomeworkAmalResult Ok(int id = 0) => new() { Succeeded = true, Id = id };
    public static HomeworkAmalResult Fail(string error) => new() { Succeeded = false, Error = error };
}

/// <summary>The logged-in student's own rank (student portal "Student Rank"): no other students' data.</summary>
public sealed class StudentMyRankDto
{
    public string Period { get; set; } = "week";
    public string StudentName { get; set; } = "";
    public string ClassName { get; set; } = "";
    public int? ClassRank { get; set; }
    public int ClassSize { get; set; }
    public int? SchoolRank { get; set; }
    public int SchoolSize { get; set; }
    public decimal? CombinedScore { get; set; }
    public decimal? GuardianScore { get; set; }
    public decimal? InstituteScore { get; set; }
    public decimal MaxGuardianScore { get; set; }
    public decimal MaxInstituteScore { get; set; }
    public decimal MaxTotalScore { get; set; }
    public string Grade { get; set; } = "";
    public int? ClassTopPosition { get; set; }
    public int? SchoolTopPosition { get; set; }
}
