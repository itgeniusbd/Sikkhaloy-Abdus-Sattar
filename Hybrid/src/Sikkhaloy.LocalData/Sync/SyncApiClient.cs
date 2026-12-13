using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sikkhaloy.LocalData;
using Sikkhaloy.Shared.Accounts;
using Sikkhaloy.Shared.Access;
using Sikkhaloy.Shared.Attendance;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Calendar;
using Sikkhaloy.Shared.Classes;
using Sikkhaloy.Shared.Employees;
using Sikkhaloy.Shared.Exam;
using Sikkhaloy.Shared.Institution;
using Sikkhaloy.Shared.Menu;
using Sikkhaloy.Shared.Routine;
using Sikkhaloy.Shared.Committee;
using Sikkhaloy.Shared.Inventory;
using Sikkhaloy.Shared.Invoice;
using Sikkhaloy.Shared.Support;
using Sikkhaloy.Shared.Authority;
using Sikkhaloy.Shared.Sms;
using Sikkhaloy.Shared.Students;
using Sikkhaloy.Shared.Subjects;
using Sikkhaloy.Shared.Sync;
using Sikkhaloy.Shared.Teachers;
using Sikkhaloy.Shared.Hifz;

namespace Sikkhaloy.LocalData.Sync;

public interface ISyncApiClient
{
    Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default);
    Task<bool> PingAsync(CancellationToken cancellationToken = default);
    string ApiHost { get; }
    string ApiBaseUrl { get; }
    event Action? OfflineQueueChanged;
    Task<int> FlushQueuedWritesAsync(string accessToken, CancellationToken cancellationToken = default);
    /// <summary>Re-downloads the school's unpaid pay orders / cash accounts / payment roles when the cached copy is
    /// older than <paramref name="maxAge"/> (and nothing is waiting in the offline queue). True when refreshed.</summary>
    Task<bool> RefreshFeeCacheAsync(string accessToken, TimeSpan maxAge, CancellationToken cancellationToken = default);
    /// <summary>When the school's unpaid pay order list was last downloaded (UTC), null when never.</summary>
    Task<DateTime?> GetFeeCacheTimeAsync(CancellationToken cancellationToken = default);
    Task<SyncConflictListDto> GetSyncConflictsAsync(string accessToken, bool all, CancellationToken cancellationToken = default);
    /// <summary>Open conflicts on the server for this school (0 when not allowed / offline / not migrated).</summary>
    Task<int> GetSyncConflictCountAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AccountsResult> ResolveSyncConflictAsync(string accessToken, int id, ResolveSyncConflictRequest request, CancellationToken cancellationToken = default);
    /// <summary>Writes queued on THIS computer that the server refused (kept, not retried automatically).</summary>
    Task<IReadOnlyList<LocalSyncConflictDto>> GetLocalSyncConflictsAsync(CancellationToken cancellationToken = default);
    Task<bool> RetryLocalSyncConflictAsync(long outboxId, CancellationToken cancellationToken = default);
    Task<bool> DismissLocalSyncConflictAsync(long outboxId, CancellationToken cancellationToken = default);
    Task QueueOfficeSmsAsync(string phones, string text, CancellationToken cancellationToken = default);
    Task WarmOfflineCacheAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PublicInstituteDto>> GetPublicInstitutesAsync(CancellationToken cancellationToken = default);
    Task<PublicStatsDto> GetPublicStatsAsync(CancellationToken cancellationToken = default);
    Task<PublicContactResult> SendPublicContactAsync(PublicContactRequest request, CancellationToken cancellationToken = default);
    Task<PushResponse> PushAsync(string accessToken, PushRequest request, CancellationToken cancellationToken = default);
    Task<PullResponse> PullAsync(string accessToken, long since, CancellationToken cancellationToken = default);
    Task<StudentIdCheckResult> CheckStudentIdAsync(string accessToken, string studentCode, int? exceptServerId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SchoolClassDto>> GetClassesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<ClassStructureDto> GetClassStructureAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EducationYearDto>> GetYearsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<EducationYearResult> CreateYearAsync(string accessToken, SaveEducationYearRequest request, CancellationToken cancellationToken = default);
    Task<EducationYearResult> UpdateYearAsync(string accessToken, int yearId, SaveEducationYearRequest request, CancellationToken cancellationToken = default);
    Task<EducationYearResult> DeleteYearAsync(string accessToken, int yearId, CancellationToken cancellationToken = default);
    Task<OfficeProfileDto> GetProfileAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<ProfileResult> SaveHeaderColorAsync(string accessToken, HeaderColorRequest request, CancellationToken cancellationToken = default);
    Task<AdminInfoDto?> GetAdminInfoAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<ProfileResult> SaveAdminInfoAsync(string accessToken, AdminInfoDto request, CancellationToken cancellationToken = default);
    Task<ProfileResult> ChangePasswordAsync(string accessToken, ChangePasswordRequest request, CancellationToken cancellationToken = default);
    Task<MenuTreeDto> GetMenuAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<LoginResponse> SwitchYearAsync(string accessToken, int educationYearId, CancellationToken cancellationToken = default);
    /// <summary>Brothers / sisters of the signed-in student (api/auth/siblings); empty when none or the server is older.</summary>
    Task<IReadOnlyList<StudentSiblingDto>> GetStudentSiblingsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<LoginResponse> SwitchStudentAsync(string accessToken, int studentId, CancellationToken cancellationToken = default);
    /// <summary>
    /// Renews a still-valid token (api/auth/refresh; the server re-checks that the user is approved, not locked and
    /// valid). Null when the server does not offer it (older server); a failed LoginResponse when it refused.
    /// </summary>
    Task<LoginResponse?> RefreshTokenAsync(string accessToken, string? refreshToken = null, CancellationToken cancellationToken = default);
    Task LogoutAsync(string? accessToken, string? refreshToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SubAdminDto>> GetSubAdminsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<PageAccessDto> GetPageAccessAsync(string accessToken, string userName, CancellationToken cancellationToken = default);
    Task<SavePageAccessResult> SavePageAccessAsync(string accessToken, SavePageAccessRequest request, CancellationToken cancellationToken = default);
    Task<CreateSubAdminResult> CreateSubAdminAsync(string accessToken, CreateSubAdminRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SubAdminAccountDto>> GetSubAdminAccountsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<SubAdminStatusResult> SetSubAdminApprovedAsync(string accessToken, SetSubAdminApprovedRequest request, CancellationToken cancellationToken = default);
    Task<SubAdminStatusResult> UnlockSubAdminAsync(string accessToken, UnlockSubAdminRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SubjectDto>> GetSubjectsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<SubjectResult> CreateSubjectAsync(string accessToken, SaveSubjectRequest request, CancellationToken cancellationToken = default);
    Task<SubjectResult> UpdateSubjectAsync(string accessToken, int subjectId, SaveSubjectRequest request, CancellationToken cancellationToken = default);
    Task<SubjectResult> DeleteSubjectAsync(string accessToken, int subjectId, CancellationToken cancellationToken = default);
    Task<SubjectResult> SaveSubjectSerialsAsync(string accessToken, SaveSubjectSerialsRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ClassSubjectRowDto>> GetClassSubjectsAsync(string accessToken, int classId, int groupId, CancellationToken cancellationToken = default);
    Task<SubjectAssignResult> SaveClassSubjectsAsync(string accessToken, SaveClassSubjectsRequest request, CancellationToken cancellationToken = default);
    Task<SubjectAssignResult> ClearClassSubjectsAsync(string accessToken, int classId, int groupId, CancellationToken cancellationToken = default);
    Task<InstitutionDto> GetInstitutionAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<WebsiteApiKeyDto> GetWebsiteApiKeyAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<WebsiteApiKeyResult> SaveWebsiteApiKeyAsync(string accessToken, WebsiteApiKeySaveRequest request, CancellationToken cancellationToken = default);

    Task<InstitutionResult> SaveInstitutionAsync(string accessToken, InstitutionDto request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HolidayDto>> GetHolidaysAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<HolidayResult> AddWeeklyHolidaysAsync(string accessToken, WeeklyHolidayRequest request, CancellationToken cancellationToken = default);
    Task<HolidayResult> AddRangeHolidaysAsync(string accessToken, RangeHolidayRequest request, CancellationToken cancellationToken = default);
    Task<HolidayResult> AddHolidayAsync(string accessToken, SaveHolidayRequest request, CancellationToken cancellationToken = default);
    Task<HolidayResult> UpdateHolidayAsync(string accessToken, int holidayId, SaveHolidayRequest request, CancellationToken cancellationToken = default);
    Task<HolidayResult> DeleteHolidayAsync(string accessToken, int holidayId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeListDto>> GetEmployeesAsync(
        string accessToken, string? type, string? status, string? query, CancellationToken cancellationToken = default);
    Task<EmployeeResult> CreateTeacherAsync(string accessToken, CreateTeacherRequest request, CancellationToken cancellationToken = default);
    Task<EmployeeResult> CreateStaffAsync(string accessToken, CreateStaffRequest request, CancellationToken cancellationToken = default);
    Task<EmployeeResult> UpdateEmployeeAsync(string accessToken, int employeeId, UpdateEmployeeRequest request, CancellationToken cancellationToken = default);
    Task<EmployeeResult> SetEmployeeStatusAsync(string accessToken, int employeeId, SetJobStatusRequest request, CancellationToken cancellationToken = default);
    Task<EmployeeEditDto?> GetEmployeeAsync(string accessToken, int employeeId, CancellationToken cancellationToken = default);
    Task<EmployeeResult> SaveEmployeeDetailAsync(string accessToken, int employeeId, EmployeeEditDto request, CancellationToken cancellationToken = default);
    Task<EmployeeResult> SaveEmployeePhotoAsync(string accessToken, int employeeId, EmployeePhotoRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeIdCardDto>> GetEmployeeIdCardsAsync(
        string accessToken, string? type, string? query, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TeacherAccountDto>> GetTeacherAccountsAsync(
        string accessToken, string? query, CancellationToken cancellationToken = default);
    Task<TeacherAccountResult> SetTeacherApprovedAsync(
        string accessToken, SetTeacherApprovedRequest request, CancellationToken cancellationToken = default);
    Task<TeacherAccountResult> UnlockTeacherAsync(
        string accessToken, UnlockTeacherRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TeacherPickDto>> GetActiveTeachersAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TeacherSubjectRowDto>> GetTeacherSubjectsAsync(
        string accessToken, int teacherId, int classId, CancellationToken cancellationToken = default);
    Task<EmployeeResult> ToggleTeacherSubjectAsync(
        string accessToken, int teacherId, ToggleTeacherSubjectRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SalaryNameDto>> GetSalaryNamesAsync(string accessToken, string kind, CancellationToken cancellationToken = default);
    Task<SalaryResult> CreateSalaryNameAsync(string accessToken, string kind, SaveSalaryNameRequest request, CancellationToken cancellationToken = default);
    Task<SalaryResult> UpdateSalaryNameAsync(string accessToken, string kind, int id, SaveSalaryNameRequest request, CancellationToken cancellationToken = default);
    Task<SalaryResult> DeleteSalaryNameAsync(string accessToken, string kind, int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SalaryAssignRowDto>> GetSalaryAssignAsync(
        string accessToken, string kind, int nameId, string? type, CancellationToken cancellationToken = default);
    Task<SalaryResult> SaveSalaryAssignAsync(
        string accessToken, string kind, SaveSalaryAssignRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PayorderEmployeeDto>> GetPayorderEmployeesAsync(
        string accessToken, string? type, CancellationToken cancellationToken = default);
    Task<SalaryResult> AssignPayorderAsync(string accessToken, AssignPayorderRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SalaryMonthDto>> GetSalaryMonthsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<SalaryResult> GenerateSalaryAsync(string accessToken, GenerateSalaryRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MonthlyPayorderDto>> GetMonthlyPayordersAsync(
        string accessToken, int payorderNameId, string monthName, string? type, CancellationToken cancellationToken = default);
    Task<SalaryResult> UpdateBonusFineAsync(string accessToken, UpdateBonusFineRequest request, CancellationToken cancellationToken = default);
    Task<SalaryResult> DeleteMonthlyPayorderAsync(string accessToken, int employeePayorderId, CancellationToken cancellationToken = default);
    Task<SalaryResult> DeleteMonthlyPayordersAsync(string accessToken, DeleteMonthlyPayordersRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AccountOptionDto>> GetSalaryAccountsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<SalaryResult> PaySalaryAsync(string accessToken, PaySalaryRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PaidRecordDto>> GetPaidRecordsAsync(
        string accessToken, int employeeId, int employeePayorderId, CancellationToken cancellationToken = default);
    Task<SalaryResult> DeletePaidRecordAsync(string accessToken, int recordId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PaidDueRowDto>> GetPaidDueAsync(string accessToken, IReadOnlyList<int> payorderNameIds, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReAdmissionCandidateDto>> GetReAdmissionCandidatesAsync(
        string accessToken, int yearId, int classId, int sectionId, int groupId, int shiftId, CancellationToken cancellationToken = default);
    Task<ReAdmissionAssignDto> GetReAdmissionAssignAsync(
        string accessToken, int studentId, int fromYearId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReAdmissionSubjectDto>> GetReAdmissionSubjectsAsync(
        string accessToken, int classId, int groupId, CancellationToken cancellationToken = default);
    Task<ReAdmissionResult> FinishReAdmissionAsync(
        string accessToken, ReAdmissionRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReAdmissionExamDto>> GetReAdmissionExamsAsync(
        string accessToken, int yearId, int classId, bool cumulative, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReAdmissionPositionDto>> GetReAdmissionPositionsAsync(
        string accessToken, int yearId, int classId, int examId, bool cumulative, bool sectionWise, CancellationToken cancellationToken = default);
    Task<BulkReAdmissionResult> FinishBulkReAdmissionAsync(
        string accessToken, BulkReAdmissionRequest request, CancellationToken cancellationToken = default);
    Task<StudentSignupListsDto> GetStudentSignupAsync(
        string accessToken, int classId, int groupId, int sectionId, int shiftId, string? studentId,
        CancellationToken cancellationToken = default);
    Task<StudentInfoResult> CreateStudentUsersAsync(
        string accessToken, CreateStudentUsersRequest request, CancellationToken cancellationToken = default);
    Task<SmsResult> SendStudentLoginSmsAsync(
        string accessToken, StudentLoginSmsRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentAccountDto>> GetStudentAccountsAsync(
        string accessToken, int classId, int groupId, int sectionId, int shiftId, string? studentId,
        CancellationToken cancellationToken = default);
    Task<StudentAccountResult> SetStudentApprovedAsync(
        string accessToken, SetStudentApprovedRequest request, CancellationToken cancellationToken = default);
    Task<StudentAccountResult> UnlockStudentAsync(
        string accessToken, UnlockStudentRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> DeleteStudentAccountAsync(
        string accessToken, DeleteStudentAccountRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentIdCardDto>> GetStudentIdCardsAsync(
        string accessToken, int classId, int groupId, int sectionId, int shiftId, string? ids,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentPhotoDto>> GetStudentPhotosAsync(
        string accessToken, IReadOnlyList<int>? studentIds = null, CancellationToken cancellationToken = default);
    Task<StudentReportDto> GetStudentReportAsync(
        string accessToken, string studentId, string? part = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentPortalFaultReportDto>> GetStudentFaultReportsAsync(
        string accessToken, string studentId, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> SaveStudentFaultReportAsync(
        string accessToken, SaveStudentFaultReportRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> SaveStudentFaultReportsBulkAsync(
        string accessToken, SaveStudentFaultReportsBulkRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> UpdateStudentFaultReportAsync(
        string accessToken, UpdateStudentFaultReportRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> DeleteStudentFaultReportAsync(
        string accessToken, int studentFaultId, CancellationToken cancellationToken = default);
    /// <summary>শিক্ষার্থীর রিপোর্ট page: reports of the current session by class / section / search / date / title.</summary>
    Task<StudentFaultReportPageDto> SearchStudentFaultReportsAsync(
        string accessToken, int classId, int groupId, int sectionId, int shiftId, string? search, string? title,
        DateTime? from, DateTime? to, int skip, int take, CancellationToken cancellationToken = default);
    /// <summary>শিক্ষার্থীর রিপোর্ট page: student picker (class and / or ID / roll / name search).</summary>
    Task<IReadOnlyList<StudentFaultStudentDto>> GetStudentFaultReportStudentsAsync(
        string accessToken, int classId, int groupId, int sectionId, int shiftId, string? search, int take = 0,
        CancellationToken cancellationToken = default);
    /// <summary>Same report line(s) for one or many students.</summary>
    Task<StudentInfoResult> SaveStudentFaultReportsMultiAsync(
        string accessToken, SaveStudentFaultReportsMultiRequest request, CancellationToken cancellationToken = default);
    Task<StudentPlacementDto?> GetStudentPlacementAsync(
        string accessToken, string studentId, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> SaveStudentPlacementAsync(
        string accessToken, SaveStudentPlacementRequest request, CancellationToken cancellationToken = default);
    Task<StudentSubjectsDto> GetStudentSubjectsAsync(
        string accessToken, string studentId, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> SaveStudentSubjectsAsync(
        string accessToken, SaveStudentSubjectsRequest request, CancellationToken cancellationToken = default);
    Task<StudentPlacementDto?> GetStudentCertificateAsync(
        string accessToken, string studentId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SmStudentRowDto>> GetSmStudentsAsync(
        string accessToken, int classId, int groupId, int sectionId, int shiftId, string? studentId, int? subjectId,
        CancellationToken cancellationToken = default);
    Task<StudentPlacementDto?> GetSmClassChangeStudentAsync(
        string accessToken, int studentId, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> ChangeClassAsync(
        string accessToken, ChangeClassRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> BulkChangeClassAsync(
        string accessToken, BulkChangeClassRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> SaveSmPlacementAsync(
        string accessToken, BulkPlacementRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> SaveSmOneSubjectAsync(
        string accessToken, SaveOneSubjectRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> SaveSmClassSubjectsAsync(
        string accessToken, ReplaceClassSubjectsRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> SaveSmRollsAsync(
        string accessToken, SaveRollSeatRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> SaveStudentPhotoAsync(
        string accessToken, SaveStudentPhotoRequest request, CancellationToken cancellationToken = default);
    Task<TcStudentDto?> FindTcStudentAsync(
        string accessToken, string studentId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TcStudentDto>> ListTcStudentsAsync(
        string accessToken, int classId, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> GiveTcAsync(
        string accessToken, GiveTcRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> ActivateTcAsync(
        string accessToken, ActivateTcRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NoticeDto>> GetNoticesAsync(
        string accessToken, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> SaveNoticeAsync(
        string accessToken, SaveNoticeRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> DeleteNoticesAsync(
        string accessToken, DeleteNoticesRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HomeworkSubjectOptionDto>> GetHomeworkSubjectsAsync(
        string accessToken, int classId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HomeworkAssignmentDto>> GetHomeworkAssignmentsAsync(
        string accessToken, int classId = 0, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default);
    Task<HomeworkAmalResult> SaveHomeworkAssignmentAsync(
        string accessToken, SaveHomeworkAssignmentRequest request, CancellationToken cancellationToken = default);
    Task<StudentHomeworkHomeDto> GetStudentHomeworkHomeAsync(
        string accessToken, DateTime? day = null, CancellationToken cancellationToken = default);
    Task<HomeworkAmalResult> SaveHomeworkDoneAsync(
        string accessToken, HomeworkDoneRequest request, CancellationToken cancellationToken = default);
    Task<HomeworkAmalResult> SaveGuardianAmalAsync(
        string accessToken, SaveGuardianAmalRequest request, CancellationToken cancellationToken = default);
    Task<InstituteDailySheetDto> GetInstituteDailySheetAsync(
        string accessToken, int classId, DateTime? day = null, CancellationToken cancellationToken = default);
    Task<HomeworkAmalResult> SaveInstituteDailySheetAsync(
        string accessToken, SaveInstituteDailyRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyAmalClassOptionDto>> GetDailyAmalMyClassesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyAmalClassOptionDto>> GetMyHomeworkClassesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<DailyAmalTeacherAccessDto> GetDailyAmalTeacherAccessAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<HomeworkAmalResult> SaveDailyAmalTeacherAccessAsync(
        string accessToken, SaveDailyAmalTeacherAccessRequest request, CancellationToken cancellationToken = default);
    Task<RankingBoardDto> GetHomeworkRankingAsync(
        string accessToken, string scope = "class", string period = "week", int classId = 0, CancellationToken cancellationToken = default, DateTime? fromDate = null, DateTime? toDate = null);
    Task<StudentMyRankDto> GetStudentMyRankAsync(string accessToken, string period = "week", CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AttendanceScheduleDto>> GetAttendanceSchedulesAsync(
        string accessToken, CancellationToken cancellationToken = default);
    Task<AttendanceResult> CreateAttendanceScheduleAsync(
        string accessToken, SaveScheduleRequest request, CancellationToken cancellationToken = default);
    Task<AttendanceResult> RenameAttendanceScheduleAsync(
        string accessToken, int scheduleId, SaveScheduleRequest request, CancellationToken cancellationToken = default);
    Task<AttendanceResult> DeleteAttendanceScheduleAsync(
        string accessToken, int scheduleId, CancellationToken cancellationToken = default);
    Task<AttendanceResult> SaveAttendanceScheduleDaysAsync(
        string accessToken, SaveScheduleDaysRequest request, CancellationToken cancellationToken = default);
    Task<AttendanceSettingsDto> GetAttendanceSettingsAsync(
        string accessToken, CancellationToken cancellationToken = default);
    Task<AttendanceResult> SaveAttendanceSettingsAsync(
        string accessToken, AttendanceSettingsDto request, CancellationToken cancellationToken = default);
    Task<AttendanceDownloadResult> DownloadAttendanceAppAsync(
        string accessToken, CancellationToken cancellationToken = default);
    Task<AttendanceDownloadResult> DownloadAttendancePhotosAsync(
        string accessToken, CancellationToken cancellationToken = default);
    Task<AttendanceDownloadResult> DownloadAttendanceUsersAsync(
        string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentRfidRowDto>> GetStudentRfidAsync(
        string accessToken, int scheduleId, int classId, int groupId, int sectionId, int shiftId,
        CancellationToken cancellationToken = default);
    Task<AttendanceResult> SaveStudentRfidAsync(
        string accessToken, SaveStudentRfidRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeRfidRowDto>> GetEmployeeRfidAsync(
        string accessToken, int scheduleId, string? type, CancellationToken cancellationToken = default);
    Task<AttendanceResult> SaveEmployeeRfidAsync(
        string accessToken, SaveEmployeeRfidRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentManualRowDto>> GetStudentManualAsync(
        string accessToken, int scheduleId, int classId, int groupId, int sectionId, int shiftId, DateTime date,
        CancellationToken cancellationToken = default);
    Task<AttendanceResult> SaveStudentManualAsync(
        string accessToken, SaveStudentManualRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeManualRowDto>> GetEmployeeManualAsync(
        string accessToken, int scheduleId, string? type, DateTime date, CancellationToken cancellationToken = default);
    Task<AttendanceResult> SaveEmployeeManualAsync(
        string accessToken, SaveEmployeeManualRequest request, CancellationToken cancellationToken = default);
    // scheduleIds: one or more schedules (empty / null = the single scheduleId, 0 = all schedules)
    Task<IReadOnlyList<StudentAttendanceRecordDto>> GetStudentAttendanceRecordsAsync(
        string accessToken, string? status, int classId, int groupId, int sectionId, int shiftId, int scheduleId,
        DateTime from, DateTime to, IReadOnlyCollection<int>? scheduleIds = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentAttendanceSummaryDto>> GetStudentAttendanceSummaryAsync(
        string accessToken, int classId, int groupId, int sectionId, int shiftId, int scheduleId,
        DateTime from, DateTime to, IReadOnlyCollection<int>? scheduleIds = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeLeavePickDto>> GetEmployeeRecordPicksAsync(
        string accessToken, string? type, int scheduleId,
        IReadOnlyCollection<int>? scheduleIds = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeAttendanceRecordDto>> GetEmployeeAttendanceRecordsAsync(
        string accessToken, string? type, string? status, int scheduleId, int employeeId, DateTime from, DateTime to,
        IReadOnlyCollection<int>? scheduleIds = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeAttendanceSummaryDto>> GetEmployeeAttendanceSummaryAsync(
        string accessToken, string? type, int scheduleId, int employeeId, DateTime from, DateTime to,
        IReadOnlyCollection<int>? scheduleIds = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetAttendanceLeaveTypesAsync(
        string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AttendanceLeaveTypeDto>> GetAttendanceLeaveTypeRowsAsync(
        string accessToken, CancellationToken cancellationToken = default);
    Task<AttendanceResult> AddAttendanceLeaveTypeAsync(
        string accessToken, SaveLeaveTypeRequest request, CancellationToken cancellationToken = default);
    Task<AttendanceResult> DeleteAttendanceLeaveTypeAsync(
        string accessToken, int leaveTypeId, CancellationToken cancellationToken = default);
    Task<StudentLeavePersonDto?> FindStudentLeaveAsync(
        string accessToken, string id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentLeaveSuggestDto>> SuggestStudentLeaveAsync(
        string accessToken, string query, CancellationToken cancellationToken = default);
    Task<StudentLeavePrintDto?> GetStudentLeavePrintAsync(
        string accessToken, int leaveId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentLeaveRowDto>> GetStudentLeavesAsync(
        string accessToken, int studentId, CancellationToken cancellationToken = default);
    Task<AttendanceResult> SaveStudentLeaveAsync(
        string accessToken, SaveStudentLeaveRequest request, CancellationToken cancellationToken = default);
    Task<AttendanceResult> DeleteStudentLeaveAsync(
        string accessToken, int leaveId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeLeavePickDto>> GetEmployeeLeavePicksAsync(
        string accessToken, string? type, string? query, CancellationToken cancellationToken = default);
    Task<AttendanceResult> SaveEmployeeLeaveAsync(
        string accessToken, SaveEmployeeLeaveRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LeaveReportRowDto>> GetLeaveReportAsync(
        string accessToken, string? type, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<AttendanceDisplayDto> GetAttendanceDisplayAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AttendanceMonthDto>> GetAttendanceFineMonthsAsync(
        string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AttendanceFineRowDto>> GenerateAttendanceFineAsync(
        string accessToken, GenerateFineRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PaymentRoleDto>> GetPaymentRolesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AccountsResult> CreatePaymentRoleAsync(string accessToken, SavePaymentRoleRequest request, CancellationToken cancellationToken = default);
    Task<AccountsResult> UpdatePaymentRoleAsync(string accessToken, int id, SavePaymentRoleRequest request, CancellationToken cancellationToken = default);
    Task<AccountsResult> DeletePaymentRoleAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AssignedRoleDto>> GetAssignedRolesAsync(string accessToken, int classId, int roleId, CancellationToken cancellationToken = default);
    Task<AccountsResult> AssignPaymentRoleAsync(string accessToken, SaveAssignedRoleRequest request, CancellationToken cancellationToken = default);
    Task<AccountsResult> BulkAssignRolesAsync(string accessToken, BulkAssignRoleRequest request, CancellationToken cancellationToken = default);
    Task<AssignableRolesDto> GetAssignableRolesAsync(string accessToken, IReadOnlyList<int> classIds, CancellationToken cancellationToken = default);
    Task<AccountsResult> UpdateAssignedRoleAsync(string accessToken, UpdateAssignedRoleRequest request, CancellationToken cancellationToken = default);
    Task<AccountsResult> DeleteAssignedRoleAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PayOrderStudentDto>> GetPayOrderStudentsAsync(string accessToken, int classId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PayOrderStudentDto>> GetPayOrderStudentsAsync(string accessToken, int classId, string? ids, CancellationToken cancellationToken = default);
    Task<AccountsResult> CreatePayOrdersAsync(string accessToken, CreatePayOrdersRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<UnpaidPayOrderDto>> GetUnpaidPayOrdersAsync(string accessToken, int classId, int roleId, DateTime? endDate, CancellationToken cancellationToken = default, string? ids = null);
    Task<AccountsResult> RemovePayOrdersAsync(string accessToken, RemovePayOrderRequest request, CancellationToken cancellationToken = default, Func<RemovePayOrderProgress, Task>? onProgress = null);
    Task<AccountsResult> ChangePayOrderDateAsync(string accessToken, ChangePayOrderDateRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CashAccountDto>> GetCashAccountsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AccountsResult> CreateCashAccountAsync(string accessToken, SaveCashAccountRequest request, CancellationToken cancellationToken = default);
    Task<AccountsResult> SetDefaultCashAccountAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<AccountsResult> DepositCashAsync(string accessToken, AccountMoveRequest request, CancellationToken cancellationToken = default);
    Task<AccountsResult> WithdrawCashAsync(string accessToken, AccountMoveRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AccountMoveDto>> GetCashDepositsAsync(string accessToken, int accountId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AccountMoveDto>> GetCashWithdrawsAsync(string accessToken, int accountId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FeeSuggestDto>> SuggestFeeStudentsAsync(string accessToken, string query, CancellationToken cancellationToken = default);
    Task<FeeStudentBundleDto> GetFeeStudentBundleAsync(string accessToken, string id, CancellationToken cancellationToken = default);
    Task<AccountsResult> CollectPaymentAsync(string accessToken, CollectPaymentRequest request, CancellationToken cancellationToken = default);
    Task<AccountsResult> AddMorePayOrderAsync(string accessToken, AddMorePayOrderRequest request, CancellationToken cancellationToken = default);
    Task<AccountsResult> SaveConcessionAsync(string accessToken, SaveConcessionRequest request, CancellationToken cancellationToken = default);
    Task<ReceiptDetailDto?> GetMoneyReceiptAsync(string accessToken, string receiptNo, CancellationToken cancellationToken = default);
    Task<AccountsResult> UpdatePrintedReceiptAsync(string accessToken, PrintedReceiptRequest request, CancellationToken cancellationToken = default);
    Task<PaymentSmsSettingDto> GetPaymentSmsSettingAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AccountsResult> SavePaymentSmsSettingAsync(string accessToken, bool active, CancellationToken cancellationToken = default);
    Task<AccountsResult> SendReceiptSmsAsync(string accessToken, int moneyReceiptId, CancellationToken cancellationToken = default);
    Task<AccountsResult> UnpaidMoneyReceiptAsync(string accessToken, int moneyReceiptId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ExtraIncomeCategoryDto>> GetExtraIncomeCategoriesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AccountsResult> CreateExtraIncomeCategoryAsync(string accessToken, string name, CancellationToken cancellationToken = default);
    Task<AccountsResult> UpdateExtraIncomeCategoryAsync(string accessToken, int id, string name, CancellationToken cancellationToken = default);
    Task<AccountsResult> DeleteExtraIncomeCategoryAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<ExtraIncomeListDto> GetExtraIncomeAsync(string accessToken, int categoryId, DateTime? from, DateTime? to, string? receiptNo = null, CancellationToken cancellationToken = default);
    Task<AccountsResult> CreateExtraIncomeAsync(string accessToken, SaveExtraIncomeRequest request, CancellationToken cancellationToken = default);
    Task<AccountsResult> UpdateExtraIncomeAsync(string accessToken, SaveExtraIncomeRequest request, CancellationToken cancellationToken = default);
    Task<AccountsResult> DeleteExtraIncomeAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<ExtraIncomeDto?> GetExtraIncomeOneAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ExpenseCategoryDto>> GetExpenseCategoriesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AccountsResult> CreateExpenseCategoryAsync(string accessToken, string name, CancellationToken cancellationToken = default);
    Task<AccountsResult> UpdateExpenseCategoryAsync(string accessToken, int id, string name, CancellationToken cancellationToken = default);
    Task<AccountsResult> DeleteExpenseCategoryAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ExpenseSubCategoryDto>> GetExpenseSubCategoriesAsync(string accessToken, int categoryId, CancellationToken cancellationToken = default);
    Task<AccountsResult> CreateExpenseSubCategoryAsync(string accessToken, int categoryId, string name, CancellationToken cancellationToken = default);
    Task<AccountsResult> UpdateExpenseSubCategoryAsync(string accessToken, int id, string name, CancellationToken cancellationToken = default);
    Task<AccountsResult> DeleteExpenseSubCategoryAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<ExpenseListDto> GetExpenseAsync(string accessToken, int categoryId, int subCategoryId, DateTime? from, DateTime? to, string? receiptNo = null, int page = 1, int pageSize = 80, CancellationToken cancellationToken = default);
    Task<AccountsResult> CreateExpenseAsync(string accessToken, SaveExpenseRequest request, CancellationToken cancellationToken = default);
    Task<AccountsResult> UpdateExpenseAsync(string accessToken, SaveExpenseRequest request, CancellationToken cancellationToken = default);
    Task<AccountsResult> DeleteExpenseAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<ExpenseDto?> GetExpenseOneAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<AccountsSummaryDto> GetAccountsSummaryAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<MonthBasedDto> GetMonthBasedReportAsync(string accessToken, DateTime? from, DateTime? to, int classId, string? roleIds, string? sectionId = null, bool students = false, bool money = true, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NameAmountDto>> GetMonthBasedRolesAsync(string accessToken, int classId, CancellationToken cancellationToken = default);
    Task<IncomeExpenseReportDto> GetIncomeReportAsync(string accessToken, DateTime? from, DateTime? to, string? category, CancellationToken cancellationToken = default);
    Task<IncomeExpenseReportDto> GetExpenseReportAsync(string accessToken, DateTime? from, DateTime? to, string? category, CancellationToken cancellationToken = default);
    Task<NetReportDto> GetNetReportAsync(string accessToken, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<CurrentDueDto> GetCurrentDueAsync(string accessToken, int classId, string? sectionId, string? roleId, string? id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NameAmountDto>> GetDueRolesAsync(string accessToken, int classId, CancellationToken cancellationToken = default);
    Task<CurrentDueStudentDetailDto> GetDueDetailsAsync(string accessToken, string id, string? roleId, CancellationToken cancellationToken = default);
    Task<AccountsResult> SendDueSmsAsync(string accessToken, DueSmsRequest request, CancellationToken cancellationToken = default);
    Task<PayorderReportDto> GetPayorderReportAsync(string accessToken, DateTime? from, DateTime? to, int roleId, CancellationToken cancellationToken = default);
    Task<PaidDetailsDto> GetPaidDetailsAsync(string accessToken, string? yearId, int classId, string? groupId, string? sectionId, DateTime? from, DateTime? to, int? receivedBy = null, CancellationToken cancellationToken = default);
    Task<MyAccountsDto> GetMyAccountsAsync(string accessToken, int regId, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<UserAccountsSummaryDto> GetUserAccountsSummaryAsync(string accessToken, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<BalanceRemainingDto> GetMyBalanceRemainingAsync(string accessToken, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<AccountsResult> SendMyBalanceOtpAsync(string accessToken, BalanceSubmitOtpRequest request, CancellationToken cancellationToken = default);
    Task<AccountsResult> SubmitMyBalanceAsync(string accessToken, BalanceSubmitRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AccountDetailDto>> GetAccountDetailsAsync(string accessToken, string? accountId, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<AccountsLogDto> GetAccountsLogAsync(string accessToken, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NameAmountDto>> GetReportIncomeCategoriesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NameAmountDto>> GetReportExpenseCategoriesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NameAmountDto>> GetReportSectionsAsync(string accessToken, int classId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NameAmountDto>> GetReportGroupsAsync(string accessToken, int classId, CancellationToken cancellationToken = default);
    Task<SessionFilterDto> GetSessionFiltersAsync(string accessToken, int yearId, int classId, string? roleId, string? kind, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<SessionClassReportDto> GetSessionClassReportAsync(string accessToken, int yearId, DateTime? from, DateTime? to, int classId, int roleId, CancellationToken cancellationToken = default);
    Task<SessionStudentReportDto> GetSessionStudentsAsync(string accessToken, int yearId, int classId, string? sectionId, string? roleId, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<SessionStudentReportDto> GetSessionPaidAsync(string accessToken, int yearId, int classId, string? sectionId, string? roleId, string? payFor, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<SessionStudentReportDto> GetSessionDueAsync(string accessToken, int yearId, int classId, string? sectionId, string? roleId, string? payFor, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<SessionStudentReportDto> GetSessionConcessionAsync(string accessToken, int yearId, int classId, string? sectionId, string? roleId, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<SessionPaidDueDto> GetSessionPaidDueAsync(string accessToken, string? status, string? classId, string? sectionId, string? roleId, string? payFor, DateTime? from, DateTime? to, int page = 1, int pageSize = 25, CancellationToken cancellationToken = default);

    Task<DashboardOverviewDto> GetDashboardOverviewAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<DashboardOverviewDto?> PeekDashboardOverviewAsync(CancellationToken cancellationToken = default);
    Task<SmsResult> SendBirthdaySmsAsync(string accessToken, CancellationToken cancellationToken = default);

    Task<StudentPortalDashboardDto> GetStudentPortalDashboardAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<StudentPortalDashboardDto?> PeekStudentPortalDashboardAsync(CancellationToken cancellationToken = default);
    Task<StudentPortalDetailsDto> GetStudentPortalDetailsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EducationYearDto>> GetStudentPortalSessionsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<StudentPortalAttendanceDto> GetStudentPortalAttendanceAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentPortalSmsDto>> GetStudentPortalSmsAsync(string accessToken, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default);
    Task<StudentPortalAccountsBundleDto> GetStudentPortalAccountsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentPortalReceiptLineDto>> GetStudentPortalReceiptAsync(string accessToken, int moneyReceiptId, CancellationToken cancellationToken = default);
    Task<StudentPortalPayStartResult> StartStudentPortalPayAsync(string accessToken, StudentPortalPayStartRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentPortalNoticeDto>> GetStudentPortalNoticesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentPortalExamDto>> GetStudentPortalExamsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentPortalExamSubjectDto>> GetStudentPortalExamSubjectsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentPortalExamDto>> GetStudentPortalCumulativeAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentPortalExamSubjectDto>> GetStudentPortalCumulativeSubjectsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentPortalPeriodDto>> GetStudentPortalRoutineAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentPortalExamDto>> GetStudentPortalUpcomingExamsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentPortalFaultReportDto>> GetStudentPortalReportAsync(
        string accessToken, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default);
    Task<StudentPortalInboxReadsDto> GetStudentPortalInboxReadsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<StudentPortalInboxReadsDto> SaveStudentPortalInboxReadsAsync(
        string accessToken, StudentPortalInboxReadsDto reads, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentFeedbackRecipientDto>> GetStudentFeedbackRecipientsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentFeedbackItemDto>> GetStudentFeedbackAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<StudentFeedbackResult> SubmitStudentFeedbackAsync(string accessToken, SubmitStudentFeedbackRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentFeedbackItemDto>> GetOfficeFeedbackAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentFeedbackRecipientDto>> GetOfficeFeedbackRecipientsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<StudentFeedbackUnreadDto> GetOfficeFeedbackUnreadAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<StudentFeedbackResult> SetOfficeFeedbackStatusAsync(string accessToken, int feedbackId, string status, CancellationToken cancellationToken = default);
    Task<StudentFeedbackResult> AssignOfficeFeedbackAsync(string accessToken, int feedbackId, int toRegistrationId, CancellationToken cancellationToken = default);
    Task<StudentFeedbackResult> MarkOfficeFeedbackReadAsync(string accessToken, int feedbackId, CancellationToken cancellationToken = default);
    Task<StudentFeedbackResult> MarkOfficeFeedbackReadAllAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<StudentFeedbackResult> ReplyOfficeFeedbackAsync(string accessToken, int feedbackId, string body, CancellationToken cancellationToken = default);
    Task<StudentFeedbackResult> ReplyStudentFeedbackAsync(string accessToken, int feedbackId, string body, CancellationToken cancellationToken = default);
    Task<StudentFeedbackResult> MarkOfficeFeedbackRepliesReadAsync(string accessToken, int feedbackId, CancellationToken cancellationToken = default);
    Task<StudentFeedbackResult> MarkStudentFeedbackRepliesReadAsync(string accessToken, int feedbackId, CancellationToken cancellationToken = default);

    Task<TeacherPortalDashboardDto> GetTeacherPortalDashboardAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<TeacherPortalDashboardDto?> PeekTeacherPortalDashboardAsync(CancellationToken cancellationToken = default);
    Task<TeacherPortalDetailsDto> GetTeacherPortalDetailsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EducationYearDto>> GetTeacherPortalSessionsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<StudentPortalAttendanceDto> GetTeacherPortalAttendanceAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TeacherPortalPeriodDto>> GetTeacherPortalRoutineAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TeacherPortalSubjectDto>> GetTeacherPortalSubjectsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ExamNameDto>> GetTeacherPortalExamsAsync(string accessToken, int classId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SubExamDto>> GetTeacherPortalSubExamsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<ExamFilterDto> GetTeacherPortalMarksFiltersAsync(string accessToken, int examId = 0, int classId = 0, int subjectId = 0, string? groupId = null, string? sectionId = null, string? shiftId = null, CancellationToken cancellationToken = default);
    Task<InputSheetDto> GetTeacherPortalMarksAsync(string accessToken, int examId, int classId, int subjectId, int subExamId, string? groupId = null, string? sectionId = null, string? shiftId = null, CancellationToken cancellationToken = default);
    Task<ExamResult> SaveTeacherPortalMarksAsync(string accessToken, SaveInputMarksRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TeacherPortalStudentHitDto>> SearchTeacherPortalStudentsAsync(string accessToken, string query, CancellationToken cancellationToken = default);
    Task<StudentPhotoDto> GetTeacherPortalStudentPhotoAsync(string accessToken, string studentCode, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentPortalFaultReportDto>> GetTeacherPortalReportsAsync(string accessToken, string? studentCode = null, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> SaveTeacherPortalReportAsync(string accessToken, SaveStudentFaultReportRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> SaveTeacherPortalReportsBulkAsync(string accessToken, SaveStudentFaultReportsBulkRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> UpdateTeacherPortalReportAsync(string accessToken, UpdateStudentFaultReportRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> DeleteTeacherPortalReportAsync(string accessToken, int studentFaultId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NoticeDto>> GetTeacherPortalNoticesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> SaveTeacherPortalNoticeAsync(string accessToken, SaveNoticeRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TeacherPortalOptionDto>> GetTeacherPortalClassesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<TeacherPortalAttendanceMetaDto> GetTeacherPortalStudentAttendanceMetaAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentManualRowDto>> GetTeacherPortalStudentAttendanceAsync(string accessToken, int scheduleId, int classId, DateTime date, CancellationToken cancellationToken = default);
    Task<AttendanceResult> SaveTeacherPortalStudentAttendanceAsync(string accessToken, SaveStudentManualRequest request, CancellationToken cancellationToken = default);
    Task<TeacherPortalCvDto> GetTeacherPortalCvAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> AddTeacherPortalCvObjectiveAsync(string accessToken, TeacherPortalCvTextRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> AddTeacherPortalCvEducationAsync(string accessToken, TeacherPortalCvEducationRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> AddTeacherPortalCvJobAsync(string accessToken, TeacherPortalCvJobRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> AddTeacherPortalCvSkillAsync(string accessToken, TeacherPortalCvSkillRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> AddTeacherPortalCvLanguageAsync(string accessToken, TeacherPortalCvLanguageRequest request, CancellationToken cancellationToken = default);
    Task<StudentInfoResult> DeleteTeacherPortalCvAsync(string accessToken, string kind, int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StudentFeedbackItemDto>> GetTeacherFeedbackAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<StudentFeedbackUnreadDto> GetTeacherFeedbackUnreadAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<StudentFeedbackResult> SetTeacherFeedbackStatusAsync(string accessToken, int feedbackId, string status, CancellationToken cancellationToken = default);
    Task<StudentFeedbackResult> MarkTeacherFeedbackReadAsync(string accessToken, int feedbackId, CancellationToken cancellationToken = default);
    Task<StudentFeedbackResult> ReplyTeacherFeedbackAsync(string accessToken, int feedbackId, string body, CancellationToken cancellationToken = default);
    Task<StudentFeedbackResult> MarkTeacherFeedbackRepliesReadAsync(string accessToken, int feedbackId, CancellationToken cancellationToken = default);

    Task<ExamFilterDto> GetExamFiltersAsync(string accessToken, string? kind, int classId = 0, int examId = 0, string? groupId = null, string? sectionId = null, string? shiftId = null, int subjectId = 0, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ExamNameDto>> GetExamNamesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<ExamResult> CreateExamNameAsync(string accessToken, SaveExamNameRequest request, CancellationToken cancellationToken = default);
    Task<ExamResult> UpdateExamNameAsync(string accessToken, int examId, SaveExamNameRequest request, CancellationToken cancellationToken = default);
    Task<ExamResult> DeleteExamNameAsync(string accessToken, int examId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SubExamDto>> GetSubExamsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<ExamResult> CreateSubExamAsync(string accessToken, SaveSubExamRequest request, CancellationToken cancellationToken = default);
    Task<ExamResult> UpdateSubExamAsync(string accessToken, int id, SaveSubExamRequest request, CancellationToken cancellationToken = default);
    Task<ExamResult> DeleteSubExamAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GradeSystemDto>> GetExamGradingAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<ExamResult> CreateExamGradingAsync(string accessToken, SaveGradeSystemRequest request, CancellationToken cancellationToken = default);
    Task<ExamResult> RenameExamGradingAsync(string accessToken, int id, SaveGradeSystemRequest request, CancellationToken cancellationToken = default);
    Task<ExamResult> UpdateExamGradeCommentAsync(string accessToken, int gradingId, SaveGradeCommentRequest request, CancellationToken cancellationToken = default);
    Task<ExamResult> DeleteExamGradingAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PassMarkRowDto>> GetExamPassMarksAsync(string accessToken, int classId, int examId, int subExamId, CancellationToken cancellationToken = default);
    Task<ExamResult> SaveExamPassMarksAsync(string accessToken, SavePassMarksRequest request, CancellationToken cancellationToken = default);
    Task<DistSheetDto> GetExamDistributionAsync(string accessToken, int classId, int examId, CancellationToken cancellationToken = default);
    Task<ExamResult> SaveExamDistributionAsync(string accessToken, SaveDistributionRequest request, CancellationToken cancellationToken = default);
    Task<ExamResult> CopyExamDistributionAsync(string accessToken, CopyDistributionRequest request, CancellationToken cancellationToken = default);
    Task<CollectPaperDto> GetExamCollectPaperAsync(string accessToken, int examId, int classId, int subjectId, string? groupId, string? sectionId, string? shiftId, CancellationToken cancellationToken = default);
    Task<InputSheetDto> GetExamInputSheetAsync(string accessToken, int examId, int classId, int subjectId, int subExamId, string? groupId, string? sectionId, string? shiftId, CancellationToken cancellationToken = default);
    Task<ExamResult> SaveExamInputMarksAsync(string accessToken, SaveInputMarksRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MarksCheckRowDto>> GetExamMarksCheckAsync(string accessToken, int classId, int examId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ExamControlRowDto>> GetExamControlAsync(string accessToken, int examId, bool cumulative, CancellationToken cancellationToken = default);
    Task<ExamResult> SaveExamControlAsync(string accessToken, SaveExamControlRequest request, CancellationToken cancellationToken = default);
    Task<ExamPublishSettingDto> GetExamPublishSettingAsync(string accessToken, int classId, int examId, CancellationToken cancellationToken = default);
    Task<ExamResult> PublishExamResultAsync(string accessToken, ExamPublishRequest request, CancellationToken cancellationToken = default);
    Task<ExamResult> DeleteExamResultAsync(string accessToken, ExamDeleteResultRequest request, CancellationToken cancellationToken = default);
    Task<ExamMeritListDto> GetExamMeritAsync(string accessToken, int classId, int examId, string? groupId, string? sectionId, string? shiftId, string? passStatus, CancellationToken cancellationToken = default);
    Task<SmsResult> SendExamMeritSmsAsync(string accessToken, ExamMeritSmsRequest request, CancellationToken cancellationToken = default);
    Task<ExamMeritPushResult> SendExamMeritPushAsync(string accessToken, ExamMeritSmsRequest request, CancellationToken cancellationToken = default);
    Task<SmsResult> SendExamCumulativeMeritSmsAsync(string accessToken, ExamMeritSmsRequest request, CancellationToken cancellationToken = default);
    Task<ExamTopMeritSheetDto> GetExamTopMeritAsync(string accessToken, int examId, string? mode, CancellationToken cancellationToken = default);
    Task<ExamMeritListDto> GetExamMeritSubjectAsync(string accessToken, int classId, int examId, int subjectId, string? groupId, string? sectionId, string? shiftId, CancellationToken cancellationToken = default);
    Task<ExamResultCardSheetDto> GetExamResultCardsAsync(string accessToken, int classId, int examId, string? groupId, string? sectionId, string? shiftId, string? studentIds, CancellationToken cancellationToken = default);
    Task<ExamAnalyticalDto> GetExamAnalyticalAsync(string accessToken, int classId, int examId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ExamOptionDto>> GetCumulativeExamNamesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<ExamResult> CreateCumulativeExamNameAsync(string accessToken, SaveCumulativeNameRequest request, CancellationToken cancellationToken = default);
    Task<ExamResult> UpdateCumulativeExamNameAsync(string accessToken, int id, SaveCumulativeNameRequest request, CancellationToken cancellationToken = default);
    Task<CumulativePublishSettingDto> GetCumulativePublishSettingAsync(string accessToken, int classId, int examId, CancellationToken cancellationToken = default);
    Task<ExamResult> PublishCumulativeResultAsync(string accessToken, CumulativePublishRequest request, CancellationToken cancellationToken = default);
    Task<ExamMeritListDto> GetCumulativeMeritAsync(string accessToken, int classId, int examId, string? groupId, string? sectionId, string? shiftId, CancellationToken cancellationToken = default);
    Task<CumulativeResultCardSheetDto> GetCumulativeResultCardsAsync(string accessToken, int classId, int examId, string? groupId, string? sectionId, string? shiftId, string? studentIds, CancellationToken cancellationToken = default);
    Task<ExamSeatPlanSheetDto> GetExamSeatPlanAsync(string accessToken, int classId, int examId, string? groupId, string? sectionId, string? shiftId, string? studentIds, string? classIds = null, CancellationToken cancellationToken = default);
    Task<ExamResult> RandomizeExamSeatsAsync(string accessToken, RandomSeatRequest request, CancellationToken cancellationToken = default);
    Task<ExamAdmitCardSheetDto> GetExamAdmitCardsAsync(string accessToken, int classId, int examId, string? groupId, string? sectionId, string? shiftId, string? studentIds, string? paymentStatus, CancellationToken cancellationToken = default);
    Task<ExamResult> SaveExamAdmitSignAsync(string accessToken, SaveExamSignRequest request, CancellationToken cancellationToken = default);

    Task<SmsBalanceDto> GetSmsBalanceAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SmsStudentDto>> GetSmsStudentsAsync(string accessToken, int classId, int groupId, int sectionId, int shiftId, string? ids, CancellationToken cancellationToken = default);
    Task<GuardianContactPageDto> GetGuardianContactsAsync(string accessToken, int classId, int groupId, int sectionId, int shiftId, string? search, int skip, int take, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SmsTeacherDto>> GetSmsTeachersAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<SmsResult> SendOfficeSmsAsync(string accessToken, SendOfficeSmsRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SmsGroupDto>> GetSmsGroupsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<SmsResult> SaveSmsGroupAsync(string accessToken, SaveSmsGroupRequest request, CancellationToken cancellationToken = default);
    Task<SmsResult> DeleteSmsGroupAsync(string accessToken, int groupId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SmsContactDto>> GetSmsContactsAsync(string accessToken, int groupId, string? search, CancellationToken cancellationToken = default);
    Task<SmsResult> SaveSmsContactAsync(string accessToken, SaveSmsContactRequest request, CancellationToken cancellationToken = default);
    Task<SmsResult> DeleteSmsContactAsync(string accessToken, int numberId, CancellationToken cancellationToken = default);
    Task<SmsRecordsDto> GetSmsRecordsAsync(string accessToken, DateTime? from, DateTime? to, string? search, string? kind = null, int page = 1, int pageSize = 10, CancellationToken cancellationToken = default);
    Task<SmsRechargePageDto> GetSmsRechargeAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<SmsResult> StartSmsRechargeAsync(string accessToken, SmsRechargeRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SmsTemplateDto>> GetSmsTemplatesAsync(string accessToken, string? category, CancellationToken cancellationToken = default);
    Task<SmsTemplateDto> GetSmsTemplateAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<SmsTemplateResult> SaveSmsTemplateAsync(string accessToken, SaveSmsTemplateRequest request, CancellationToken cancellationToken = default);
    Task<SmsTemplateResult> DeleteSmsTemplateAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<CommitteePaymentSmsLangDto> GetCommitteePaymentSmsLangAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<SmsTemplateResult> SaveCommitteePaymentSmsLangAsync(string accessToken, CommitteePaymentSmsLangDto request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RoutineNameDto>> GetRoutineNamesAsync(string accessToken, bool unusedOnly, CancellationToken cancellationToken = default);
    Task<RoutineResult> SaveRoutineNameAsync(string accessToken, SaveRoutineNameRequest request, CancellationToken cancellationToken = default);
    Task<RoutineResult> DeleteRoutineNameAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<RoutineResult> CreateClassRoutineAsync(string accessToken, CreateClassRoutineRequest request, CancellationToken cancellationToken = default);
    Task<RoutineTemplateDto> GetRoutineTemplateAsync(string accessToken, int routineInfoId, CancellationToken cancellationToken = default);
    Task<ClassRoutineSheetDto> GetRoutineAssignAsync(string accessToken, int classId, int groupId, int sectionId, int shiftId, int routineInfoId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RoutineOptionDto>> GetRoutineTeachersAsync(string accessToken, int classId, int subjectId, string day, string start, string end, int exceptRoutineInfoId, CancellationToken cancellationToken = default);
    Task<RoutineResult> AssignClassRoutineAsync(string accessToken, AssignRoutineRequest request, CancellationToken cancellationToken = default);
    Task<ClassRoutineSheetDto> GetRoutineViewAsync(string accessToken, int classId, int groupId, int sectionId, int shiftId, int routineInfoId, bool edit, CancellationToken cancellationToken = default);
    Task<RoutineResult> UpdateClassRoutineAsync(string accessToken, AssignRoutineRequest request, CancellationToken cancellationToken = default);
    Task<RoutineResult> DeleteClassRoutineAsync(string accessToken, AssignRoutineRequest request, CancellationToken cancellationToken = default);
    Task<ExamRoutineSheetDto> GetExamRoutineAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RoutineOptionDto>> GetExamRoutineSubjectsAsync(string accessToken, int classId, CancellationToken cancellationToken = default);
    Task<RoutineResult> SaveExamRoutineAsync(string accessToken, SaveExamRoutineRequest request, CancellationToken cancellationToken = default);
    Task<RoutineResult> DeleteExamRoutineAsync(string accessToken, int id, CancellationToken cancellationToken = default);

    Task<CommitteeLookupsDto> GetCommitteeLookupsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CommitteeMemberTypeDto>> GetCommitteeTypesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<CommitteeResult> SaveCommitteeTypeAsync(string accessToken, SaveCommitteeMemberTypeRequest request, CancellationToken cancellationToken = default);
    Task<CommitteeResult> DeleteCommitteeTypeAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CommitteeMemberDto>> GetCommitteeMembersAsync(string accessToken, int typeId, string? q, CancellationToken cancellationToken = default);
    Task<string?> GetCommitteeMemberPhotoAsync(string accessToken, int memberId, CancellationToken cancellationToken = default);
    Task<CommitteeResult> SaveCommitteeMemberAsync(string accessToken, SaveCommitteeMemberRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DonationCategoryDto>> GetDonationCategoriesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<CommitteeResult> SaveDonationCategoryAsync(string accessToken, SaveDonationCategoryRequest request, CancellationToken cancellationToken = default);
    Task<CommitteeResult> DeleteDonationCategoryAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DonorSuggestDto>> SuggestDonorsAsync(string accessToken, string? q, CancellationToken cancellationToken = default);
    Task<CommitteeResult> AddDonationAsync(string accessToken, AddDonationRequest request, CancellationToken cancellationToken = default);
    Task<DonationListDto> GetDonationsAsync(string accessToken, int memberId, int categoryId, string? paid, CancellationToken cancellationToken = default);
    Task<CommitteeResult> UpdateDonationAsync(string accessToken, UpdateDonationRequest request, CancellationToken cancellationToken = default);
    Task<CommitteeResult> DeleteDonationAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<CollectPageDto> GetCollectDonationAsync(string accessToken, int memberId, CancellationToken cancellationToken = default);
    Task<CommitteeResult> CollectDonationAsync(string accessToken, CollectDonationRequest request, CancellationToken cancellationToken = default);
    Task<PaymentRecordListDto> GetCommitteePaymentsAsync(string accessToken, int yearId, int categoryId, int memberId, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<UnpaidReceiptDto> GetUnpaidReceiptAsync(string accessToken, string? sn, CancellationToken cancellationToken = default);
    Task<CommitteeResult> UnpaidReceiptAsync(string accessToken, string sn, CancellationToken cancellationToken = default);
    Task<DonationReceiptDto> GetDonationReceiptAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<AccountsResult> SendDonorReceiptSmsAsync(string accessToken, int receiptId, DonorReceiptSmsRequest? request = null, CancellationToken cancellationToken = default);
    Task<decimal?> GetDonationTemplateAmountAsync(string accessToken, int typeId, int categoryId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DonationPayOrderMonthDto>> GetDonationPayOrderMonthsAsync(string accessToken, string? q, CancellationToken cancellationToken = default);
    Task<DonationPayOrderResult> CreateDonationPayOrdersAsync(string accessToken, CreateDonationPayOrdersRequest request, CancellationToken cancellationToken = default);
    Task<DonationBulkEditListDto> GetDonationBulkEditAsync(string accessToken, int typeId, int memberId, string? name, string? phone, int categoryId, string? status, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DonorSuggestDto>> SearchDonorsBulkAsync(string accessToken, string? name, string? phone, CancellationToken cancellationToken = default);
    Task<DonationBulkEditResult> BulkUpdateDonationsAsync(string accessToken, BulkEditDonationsRequest request, CancellationToken cancellationToken = default);
    Task<DonationBulkEditResult> BulkDeleteDonationsAsync(string accessToken, BulkDeleteDonationsRequest request, CancellationToken cancellationToken = default);
    Task<DonorDueSummaryDto> GetDonorDueSummaryAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CommitteeOptionDto>> GetDonorDueCategoriesAsync(string accessToken, int typeId, CancellationToken cancellationToken = default);
    Task<DonorDueByTypeListDto> GetDonorDueByTypeAsync(string accessToken, int typeId, int categoryId, CancellationToken cancellationToken = default);
    Task<DonorDueMemberDetailDto> GetDonorDueByNameAsync(string accessToken, string? q, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DonorDueViewBlockDto>> GetDonorDueViewAsync(string accessToken, DonorDueViewRequest request, CancellationToken cancellationToken = default);
    Task<DonorDueSmsResult> SendDonorDueSmsAsync(string accessToken, DonorDueSmsRequest request, CancellationToken cancellationToken = default);
    Task<DonorLoginPageDto> GetDonorLoginPageAsync(string accessToken, int typeId, string? q, CancellationToken cancellationToken = default);
    Task<DonorLoginCreateResult> CreateDonorLoginsAsync(string accessToken, DonorLoginCreateRequest request, CancellationToken cancellationToken = default);
    Task<DonorLoginSmsResult> SendDonorLoginSmsAsync(string accessToken, DonorLoginSmsRequest request, CancellationToken cancellationToken = default);

    Task<InventoryLookupsDto> GetInventoryLookupsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<InventoryCategoryDto>> GetInventoryCategoriesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<InventoryResult> SaveInventoryCategoryAsync(string accessToken, SaveInventoryCategoryRequest request, CancellationToken cancellationToken = default);
    Task<InventoryResult> DeleteInventoryCategoryAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<InventoryItemDto>> GetInventoryItemsAsync(string accessToken, int categoryId = 0, CancellationToken cancellationToken = default);
    Task<InventoryResult> SaveInventoryItemAsync(string accessToken, SaveInventoryItemRequest request, CancellationToken cancellationToken = default);
    Task<InventoryResult> DeleteInventoryItemAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<InventorySupplierDto>> GetInventorySuppliersAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<InventoryResult> SaveInventorySupplierAsync(string accessToken, SaveInventorySupplierRequest request, CancellationToken cancellationToken = default);
    Task<InventoryResult> DeleteInventorySupplierAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<InventorySupplierLedgerDto> GetInventorySupplierLedgerAsync(string accessToken, int supplierId, CancellationToken cancellationToken = default);
    Task<InventoryResult> SaveInventorySupplierPaymentAsync(string accessToken, SaveInventorySupplierPaymentRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<InventoryStudentHitDto>> SuggestInventorySaleStudentsAsync(string accessToken, string query, CancellationToken cancellationToken = default);
    Task<InventoryCustomerDto> InventoryCustomerFromStudentAsync(string accessToken, string id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<InventoryCustomerDto>> SearchInventoryCustomersAsync(string accessToken, string? name, string? phone, CancellationToken cancellationToken = default);
    Task<InventoryResult> SaveInventoryCustomerAsync(string accessToken, SaveInventoryCustomerRequest request, CancellationToken cancellationToken = default);
    Task<InventoryDocListDto> GetInventoryPurchasesAsync(string accessToken, DateTime? from, DateTime? to, int itemId = 0, CancellationToken cancellationToken = default);
    Task<InventoryDocDto> GetInventoryPurchaseAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<InventoryResult> SaveInventoryPurchaseAsync(string accessToken, SaveInventoryDocRequest request, CancellationToken cancellationToken = default);
    Task<InventoryResult> DeleteInventoryPurchaseAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<InventoryDocListDto> GetInventorySalesAsync(string accessToken, DateTime? from, DateTime? to, int itemId = 0, CancellationToken cancellationToken = default);
    Task<InventoryDocDto> GetInventorySaleAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<AccountsResult> SendInventorySaleSmsAsync(string accessToken, int saleId, CancellationToken cancellationToken = default);
    Task<InventoryResult> SaveInventorySaleAsync(string accessToken, SaveInventoryDocRequest request, CancellationToken cancellationToken = default);
    Task<InventoryResult> DeleteInventorySaleAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<InventoryStockDto> GetInventoryStockAsync(string accessToken, int categoryId = 0, CancellationToken cancellationToken = default);

    Task<SupportPageDto> GetSupportPageAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<SupportResult> SubmitSupportTicketAsync(string accessToken, SubmitSupportRequest request, CancellationToken cancellationToken = default);

    Task<DueInvoiceDto> GetDueInvoiceAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<SubscriptionStatusDto> GetSubscriptionStatusAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<InvoiceResult> PayDueInvoiceAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<PaidInvoiceListDto> GetPaidInvoicesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<PaidInvoiceReceiptDto> GetPaidInvoiceReceiptAsync(string accessToken, int id, CancellationToken cancellationToken = default);

    Task<AuthorityDashboardDto> GetAuthorityDashboardAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AuthorityDashboardDto> GetAuthorityInstitutionsAsync(
        string accessToken, string? q, string? validation, string? live, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<LoginResponse> EnterAuthoritySchoolAsync(string accessToken, int schoolId, int educationYearId = 0, CancellationToken cancellationToken = default);
    Task<InstitutionDetailsDto> GetAuthorityInstitutionDetailsAsync(string accessToken, int schoolId, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SaveAuthorityInstitutionYearsAsync(string accessToken, SaveInstitutionYearsRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> RechargeAuthorityInstitutionSmsAsync(string accessToken, InstSmsRechargeRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SaveAuthorityDueNoticeAsync(string accessToken, InstDueNoticeRequest request, CancellationToken cancellationToken = default);
    Task<InstStudentFindDto> FindAuthorityInstitutionStudentAsync(string accessToken, int schoolId, string id, CancellationToken cancellationToken = default);
    Task<AuthorityResult> DeleteAuthorityInstitutionStudentAsync(string accessToken, InstIdRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> ChangeAuthorityInstitutionStudentIdAsync(string accessToken, InstChangeIdRequest request, CancellationToken cancellationToken = default);
    Task<InstReceiptDto> FindAuthorityInstitutionReceiptAsync(string accessToken, int schoolId, string sn, CancellationToken cancellationToken = default);
    Task<AuthorityResult> DeleteAuthorityInstitutionReceiptAsync(string accessToken, InstReceiptRequest request, CancellationToken cancellationToken = default);

    Task<SignupLookupsDto> GetAuthoritySignupLookupsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AuthorityResult> CreateAuthorityUserAsync(string accessToken, SignupUserRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> CreateAuthorityInstitutionAsync(string accessToken, SignupInstitutionRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> ResendAuthoritySignupSmsAsync(string accessToken, SignupLoginSmsRequest request, CancellationToken cancellationToken = default);
    Task<UserInfoListDto> GetAuthorityUserInfoAsync(string accessToken, string? q, string? validation, string? password, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SchoolUserDto>> GetAuthoritySchoolUsersAsync(string accessToken, int schoolId, string? category, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SetAuthorityApprovedAsync(string accessToken, SetApprovedRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> UnlockAuthorityUserAsync(string accessToken, UnlockUserRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TestimonialRowDto>> GetAuthorityTestimonialsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SaveAuthorityTestimonialAsync(string accessToken, SaveTestimonialRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SetAuthorityTestimonialShowAsync(string accessToken, SetTestimonialShowRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ResetSchoolOptionDto>> GetAuthorityResetSchoolsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ResetYearOptionDto>> GetAuthorityResetYearsAsync(string accessToken, int schoolId, CancellationToken cancellationToken = default);
    Task<ResetPreviewDto> PreviewAuthorityResetAsync(string accessToken, int schoolId, string mode, int educationYearId, CancellationToken cancellationToken = default);
    Task<ResetPreviewDto> PreviewAuthorityResetImagesAsync(string accessToken, int schoolId, IReadOnlyList<int> yearIds, CancellationToken cancellationToken = default);
    Task<ResetProgressDto> GetAuthorityResetProgressAsync(string accessToken, int schoolId, CancellationToken cancellationToken = default);
    Task<AuthorityResult> StartAuthorityResetAsync(string accessToken, ResetExecuteRequest request, CancellationToken cancellationToken = default);
    Task<ResetPreviewDto> DeleteAuthorityResetImagesAsync(string accessToken, ResetImageRequest request, CancellationToken cancellationToken = default);
    Task<AttSignupPageDto> GetAuthorityAttendanceAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AuthorityResult> RegisterAuthorityAttendanceAsync(string accessToken, AttRegisterRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SetAuthorityAttendancePasswordAsync(string accessToken, AttPasswordRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SetAuthorityAttendanceActiveAsync(string accessToken, AttActiveRequest request, CancellationToken cancellationToken = default);
    Task<SmsSettingPageDto> GetAuthoritySmsSettingAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SaveAuthoritySmsSettingAsync(string accessToken, SaveSmsSettingRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SmsSenderRowDto>> GetAuthoritySmsRecordsAsync(string accessToken, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<SmsFailedPageDto> GetAuthorityFailedSmsAsync(string accessToken, DateTime? from, DateTime? to, string? reason, int schoolId, CancellationToken cancellationToken = default);
    Task<ClientSmsPageDto> GetAuthorityClientSmsAsync(string accessToken, string? q, string? validation, CancellationToken cancellationToken = default);
    Task<SendClientSmsResult> SendAuthorityClientSmsAsync(string accessToken, SendClientSmsRequest request, CancellationToken cancellationToken = default);
    Task<AuthAccountsPageDto> GetAuthorityAccountsAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AuthUnpaidSchoolsPageDto> GetAuthorityUnpaidSchoolsAsync(string accessToken, DateTime? from, DateTime? to, string? q, int? schoolId, CancellationToken cancellationToken = default);
    Task<AuthUnpaidInvoicesPageDto> GetAuthorityUnpaidInvoicesAsync(string accessToken, int year, int month, string? q, int? schoolId, CancellationToken cancellationToken = default);
    Task<AuthProgressPageDto> GetAuthorityProgressAsync(string accessToken, string? filter, CancellationToken cancellationToken = default);
    Task<AuthCollectPageDto> GetAuthorityCollectionAsync(string accessToken, int categoryId, string? month, CancellationToken cancellationToken = default);
    Task<AuthManagePageDto> GetAuthorityManageAsync(string accessToken, string? q, string? validation, string? payment, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SaveAuthorityManageAsync(string accessToken, AuthManageSaveRequest request, CancellationToken cancellationToken = default);
    Task<AuthCreatePageDto> GetAuthorityCreateInvoiceAsync(string accessToken, string? month, int otherSchoolId, string? smsFrom, string? smsTo, string? smsQ, CancellationToken cancellationToken = default);
    Task<AuthorityResult> GenerateAuthorityStudentCountAsync(string accessToken, AuthGenerateCountRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> AutoGenerateAuthorityInvoiceAsync(string accessToken, AuthGenerateCountRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> EnableAuthorityInvoiceJobAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AuthorityResult> CreateAuthorityServiceInvoicesAsync(string accessToken, AuthCreateServiceRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> AddAuthorityInvoiceCategoryAsync(string accessToken, AuthAddCategoryRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> CreateAuthorityOtherInvoiceAsync(string accessToken, AuthCreateOtherRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> DeleteAuthorityInvoiceAsync(string accessToken, int invoiceId, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SetAuthorityGraceAsync(string accessToken, AuthGraceRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> ClearAuthorityGraceAsync(string accessToken, int schoolId, CancellationToken cancellationToken = default);
    Task<AuthPaidPageDto> GetAuthorityPaidInvoiceAsync(string accessToken, int schoolId, CancellationToken cancellationToken = default);
    Task<AuthorityResult> PayAuthorityInvoicesAsync(string accessToken, AuthPayInvoiceRequest request, CancellationToken cancellationToken = default);
    Task<AuthPrintPageDto> GetAuthorityPrintInvoiceAsync(string accessToken, int schoolId, CancellationToken cancellationToken = default);
    Task<AuthPayPrintDto> GetAuthorityPayPrintAsync(string accessToken, int schoolId, string ids, CancellationToken cancellationToken = default);
    Task<AuthReceiptPrintDto> GetAuthorityReceiptPrintAsync(string accessToken, int receiptId, CancellationToken cancellationToken = default);
    Task<AuthOnlinePayPageDto> GetAuthorityOnlinePayAsync(string accessToken, string? type, int schoolId, string? method, DateTime? from, DateTime? to, CancellationToken cancellationToken = default);
    Task<AuthLinkTreeDto> GetAuthorityLinksAsync(string accessToken, int categoryId, int subId, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SaveAuthorityLinkCategoryAsync(string accessToken, AuthLinkNameSaveRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> DeleteAuthorityLinkCategoryAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SaveAuthorityLinkSubAsync(string accessToken, AuthLinkNameSaveRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> DeleteAuthorityLinkSubAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SaveAuthorityLinkPageAsync(string accessToken, AuthLinkPageSaveRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> DeleteAuthorityLinkPageAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<AuthRoleListDto> GetAuthorityRolesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AuthorityResult> CreateAuthorityRoleAsync(string accessToken, AuthRoleSaveRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> DeleteAuthorityRoleAsync(string accessToken, AuthRoleSaveRequest request, CancellationToken cancellationToken = default);
    Task<AuthReferralPageDto> GetAuthorityReferralAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SaveAuthorityReferrerAsync(string accessToken, AuthReferrerSaveRequest request, CancellationToken cancellationToken = default);
    Task<AuthSchoolSearchPageDto> SearchAuthorityReferralSchoolsAsync(string accessToken, string? q, int refId, CancellationToken cancellationToken = default);
    Task<AuthorityResult> AssignAuthoritySchoolAsync(string accessToken, AuthAssignSchoolRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> UpdateAuthorityAssignAsync(string accessToken, AuthAssignUpdateRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> DeleteAuthorityAssignAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<AuthCommissionPageDto> GetAuthorityCommissionAsync(string accessToken, int refId, DateTime? from, DateTime? to, string? status, int detailId, CancellationToken cancellationToken = default);
    Task<AuthorityResult> PayAuthorityCommissionAsync(string accessToken, AuthCommissionPayRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> CreateAuthoritySubAsync(string accessToken, AuthSubSignupRequest request, CancellationToken cancellationToken = default);
    Task<AuthAccessPageDto> GetAuthorityPageAccessAsync(string accessToken, string? userName, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SaveAuthorityPageAccessAsync(string accessToken, AuthAccessSaveRequest request, CancellationToken cancellationToken = default);
    Task<AuthProfileDto> GetAuthorityProfileAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<ProfileResult> SaveAuthorityProfileAsync(string accessToken, AuthProfileDto request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AuthNoticeDto>> GetAdminNoticesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AuthNoticeDto>> GetAuthorityNoticesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SaveAuthorityNoticeAsync(string accessToken, AuthNoticeSaveRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> DeleteAuthorityNoticeAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<AuthUnreadDto> GetAuthorityUnreadAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AuthorityMyPagesDto> GetAuthorityMyPagesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<SchoolLinkSearchDto> SearchSchoolLinkSchoolsAsync(string accessToken, string? q, CancellationToken cancellationToken = default);
    Task<SchoolLinkPageDto> GetSchoolLinksAsync(string accessToken, int schoolId, CancellationToken cancellationToken = default);
    Task<AuthorityResult> SaveSchoolLinksAsync(string accessToken, SchoolLinkSaveRequest request, CancellationToken cancellationToken = default);
    Task<AuthMessagePageDto> GetAuthorityMessagesAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<AuthorityResult> ReadAuthorityMessageAsync(string accessToken, AuthMessageReadRequest request, CancellationToken cancellationToken = default);
    Task<AuthorityResult> DeleteAuthorityContactAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<AuthorityResult> DeleteAuthoritySupportAsync(string accessToken, int id, CancellationToken cancellationToken = default);
    Task<HifzAssignedDto> GetHifzAssignedAsync(string accessToken, int studentId = 0, CancellationToken cancellationToken = default);
    Task<HifzTeacherAccessDto> GetHifzTeachersAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<HifzResult> SaveHifzTeachersAsync(string accessToken, SaveHifzTeachersRequest request, CancellationToken cancellationToken = default);
    Task<HifzClassConfigDto> GetHifzClassConfigAsync(string accessToken, CancellationToken cancellationToken = default);
    Task<HifzResult> SaveHifzClassConfigAsync(string accessToken, SaveHifzClassConfigRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HifzStudentPickDto>> SearchHifzStudentsAsync(string accessToken, int classId, string? q, int take = 80, CancellationToken cancellationToken = default);
    Task<HifzOpeningDto> GetHifzOpeningAsync(string accessToken, int studentId, CancellationToken cancellationToken = default);
    Task<HifzResult> SaveHifzOpeningAsync(string accessToken, SaveHifzOpeningRequest request, CancellationToken cancellationToken = default);
    Task<HifzEntryDto> GetHifzEntryAsync(string accessToken, int studentId, DateTime date, CancellationToken cancellationToken = default);
    Task<HifzResult> SaveHifzEntryAsync(string accessToken, SaveHifzEntryRequest request, CancellationToken cancellationToken = default);
    Task<HifzProgressDto> GetHifzProgressAsync(string accessToken, int studentId, DateTime from, DateTime to, string? lang = null, CancellationToken cancellationToken = default);
    Task<HifzDailyReportDto> GetHifzDailyReportAsync(string accessToken, DateTime date, int classId, int sectionId = 0, int shiftId = 0, int groupId = 0, string? lang = null, CancellationToken cancellationToken = default);
}

public sealed class SyncApiClient : ISyncApiClient
{
    public const string HttpClientName = "SikkhaloySync";

    public static string NormalizeBaseUrl(string? url)
    {
        url = string.IsNullOrWhiteSpace(url) ? "http://127.0.0.1:5135/" : url.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return "http://127.0.0.1:5135/";

        var builder = new UriBuilder(uri);
        if (string.Equals(builder.Host, "localhost", StringComparison.OrdinalIgnoreCase))
            builder.Host = "127.0.0.1";
        if (!builder.Path.EndsWith('/'))
            builder.Path += "/";
        return builder.Uri.ToString();
    }

    public static SocketsHttpHandler CreateHandler() => new()
    {
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(5)
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IHttpClientFactory _httpFactory;
    private readonly OfflineApiStore _offline;
    public event Action? OfflineQueueChanged;
    public string ApiHost => Http().BaseAddress?.Host ?? "";
    public string ApiBaseUrl => (Http().BaseAddress?.ToString() ?? "http://127.0.0.1:5135/").TrimEnd('/');

    public SyncApiClient(IHttpClientFactory httpFactory, IDbContextFactory<LocalDbContext> dbFactory)
    {
        _httpFactory = httpFactory;
        _offline = new OfflineApiStore(dbFactory);
    }

    public async Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(60));
        using var response = await Http().PostAsJsonAsync("api/auth/login", request, cts.Token);
        var payload = await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions, cts.Token);
        if (payload is null)
        {
            return new LoginResponse
            {
                Succeeded = false,
                Error = $"সার্ভার উত্তর পড়া যায়নি ({(int)response.StatusCode})।"
            };
        }

        return payload;
    }

    public async Task<bool> PingAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(4));
            using var response = await Http().GetAsync("api/health", cts.Token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public async Task<int> FlushQueuedWritesAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        var pending = await _offline.LoadQueuedAsync(cancellationToken);
        var flushed = 0;
        foreach (var entry in pending)
        {
            var call = OfflineApiStore.Parse(entry);
            if (call is null || string.IsNullOrWhiteSpace(call.Url))
            {
                await _offline.RemoveAsync(entry.OutboxId, cancellationToken);
                continue;
            }

            var body = call.BodyJson;
            if (string.Equals(call.Url, "api/sync/accounts/payorder", StringComparison.OrdinalIgnoreCase))
            {
                var remapped = await _offline.RemapPayOrderBodyAsync(body, cancellationToken);
                if (remapped is not null)
                    body = remapped;
                else if (!PayOrderHasTargets(body))
                {
                    await _offline.MarkErrorAsync(entry.OutboxId, "Waiting for student sync", cancellationToken);
                    continue;
                }
            }
            else if (string.Equals(call.Url, "api/sync/accounts/collect", StringComparison.OrdinalIgnoreCase))
            {
                var remapped = await _offline.RemapCollectBodyAsync(body, cancellationToken);
                if (remapped is null)
                {
                    await _offline.MarkErrorAsync(entry.OutboxId, "Waiting for pay order sync", cancellationToken);
                    continue;
                }
                // same ClientOpId / OFF- no / collected-at on every attempt (idempotent on the server)
                body = await _offline.EnsureCollectIdentityAsync(entry, remapped, cancellationToken);
            }
            else if (string.Equals(call.Url, "api/sync/accounts/add-more", StringComparison.OrdinalIgnoreCase))
            {
                var remapped = await _offline.RemapAddMoreBodyAsync(body, cancellationToken);
                if (remapped is null)
                {
                    await _offline.MarkErrorAsync(entry.OutboxId, "Waiting for student sync", cancellationToken);
                    continue;
                }
                body = remapped;
            }

            try
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, call.Url)
                {
                    Content = new StringContent(body ?? "{}", Encoding.UTF8, "application/json")
                };
                message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
                message.Headers.TryAddWithoutValidation(QueuedWriteHeader, "1");
                using var response = await Http().SendAsync(message, cancellationToken);
                var text = await response.Content.ReadAsStringAsync(cancellationToken);
                var verdict = WriteVerdict.Read(text);
                var isCollect = string.Equals(call.Url, "api/sync/accounts/collect", StringComparison.OrdinalIgnoreCase);
                var status = (int)response.StatusCode;
                // Delete the queued write ONLY when the server confirms it was saved. A payment needs an explicit
                // Succeeded=true; other writes: a 2xx that does not say Succeeded=false.
                var saved = response.IsSuccessStatusCode
                            && (isCollect ? verdict.Succeeded == true : verdict.Succeeded != false);
                if (!saved)
                {
                    var error = verdict.Error ?? ExtractApiError(text) ?? $"sync.failed ({status})";
                    var permanent = status is 409 or 422
                                    || (response.IsSuccessStatusCode && verdict.Succeeded == false
                                        && (!isCollect || WriteVerdict.IsPermanentCollectError(verdict.Error)));
                    if (permanent)
                    {
                        // refused for good (e.g. already paid online): keep it as a conflict, never drop it silently
                        await _offline.MarkConflictAsync(entry.OutboxId,
                            verdict.Code ?? (status == 422 ? "invalid" : "conflict"), error, verdict.ConflictId, cancellationToken);
                        OfflineQueueChanged?.Invoke();
                    }
                    else
                    {
                        // 5xx / unreadable answer / login expired: try again on the next sync
                        await _offline.MarkErrorAsync(entry.OutboxId, error, cancellationToken);
                    }
                    continue;
                }

                await _offline.RemoveAsync(entry.OutboxId, cancellationToken);
                flushed++;
                if (string.Equals(call.Url, "api/sync/accounts/payorder", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(call.Url, "api/sync/accounts/add-more", StringComparison.OrdinalIgnoreCase))
                {
                    var unpaid = await GetUnpaidPayOrdersAsync(accessToken, 0, 0, null, cancellationToken);
                    await _offline.BindLocalPayOrdersAsync(unpaid, cancellationToken);
                }
            }
            catch (Exception ex) when (OfflineApiStore.IsOffline(ex))
            {
                await _offline.MarkErrorAsync(entry.OutboxId, ex.Message, cancellationToken);
                break;
            }
            catch (Exception ex)
            {
                await _offline.MarkErrorAsync(entry.OutboxId, ex.Message, cancellationToken);
            }
        }

        flushed += await FlushPendingSmsAsync(accessToken, cancellationToken);
        if (await ReconcileLocalConflictsAsync(accessToken, cancellationToken) > 0)
            flushed++;
        if (flushed > 0)
            OfflineQueueChanged?.Invoke();
        return flushed;
    }

    /// <summary>Must match SyncController.QueuedWriteHeader: tells the server this write comes from the offline queue.</summary>
    public const string QueuedWriteHeader = "X-Sikkhaloy-Queued";

    /// <summary>The answer body of a queued write (AccountsResult-like JSON); every field optional.</summary>
    private sealed class WriteVerdict
    {
        public bool? Succeeded { get; private init; }
        public string? Error { get; private init; }
        public string? Code { get; private init; }
        public int ConflictId { get; private init; }

        public static WriteVerdict Read(string? body)
        {
            if (string.IsNullOrWhiteSpace(body))
                return new WriteVerdict();
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return new WriteVerdict();
                bool? ok = null;
                string? error = null, code = null;
                var conflictId = 0;
                foreach (var prop in root.EnumerateObject())
                {
                    switch (prop.Name.ToLowerInvariant())
                    {
                        case "succeeded" when prop.Value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                            ok = prop.Value.GetBoolean();
                            break;
                        case "error" when prop.Value.ValueKind == JsonValueKind.String:
                            error = prop.Value.GetString();
                            break;
                        case "code" when prop.Value.ValueKind == JsonValueKind.String:
                            code = prop.Value.GetString();
                            break;
                        case "conflictid" when prop.Value.ValueKind == JsonValueKind.Number:
                            conflictId = prop.Value.TryGetInt32(out var n) ? n : 0;
                            break;
                    }
                }
                return new WriteVerdict
                {
                    Succeeded = ok,
                    Error = string.IsNullOrWhiteSpace(error) ? null : error,
                    Code = string.IsNullOrWhiteSpace(code) ? null : code,
                    ConflictId = conflictId
                };
            }
            catch (JsonException)
            {
                return new WriteVerdict();
            }
        }

        /// <summary>An older server answers 200 + Succeeded=false; these errors never succeed on retry.</summary>
        public static bool IsPermanentCollectError(string? error) =>
            error is "acc.overDue" or "acc.needPay" or "acc.needRows" or "acc.futureDate";
    }

    /// <summary>Clears local conflict rows the server has since saved or resolved (advance / refunded / discarded).</summary>
    private async Task<int> ReconcileLocalConflictsAsync(string accessToken, CancellationToken cancellationToken)
    {
        try
        {
            var ops = await _offline.LocalConflictOpsAsync(cancellationToken);
            if (ops.Count == 0)
                return 0;
            using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/accounts/sync-conflicts/state")
            {
                Content = JsonContent.Create(new SyncConflictStateRequest { Ops = ops.Select(x => x.Op).Take(200).ToList() })
            };
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http().SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return 0;
            var states = await response.Content.ReadFromJsonAsync<List<SyncConflictStateDto>>(JsonOptions, cancellationToken) ?? [];
            var done = states
                .Where(x => !string.Equals(x.Status, SyncConflictStatus.Open, StringComparison.OrdinalIgnoreCase))
                .Select(x => x.ClientOpId)
                .ToHashSet();
            var removed = 0;
            foreach (var (outboxId, op) in ops)
            {
                if (done.Contains(op) && await _offline.DismissConflictAsync(outboxId, cancellationToken))
                    removed++;
            }
            return removed;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    public async Task<bool> RefreshFeeCacheAsync(string accessToken, TimeSpan maxAge, CancellationToken cancellationToken = default)
    {
        var last = await _offline.SnapshotPulledUtcAsync(OfflineApiStore.UnpaidAllKey, cancellationToken);
        if (last is { } t && DateTime.UtcNow - t < maxAge)
            return false;
        // local offline pay orders / payments still waiting: a server copy would hide them, refresh after they sync
        if (await _offline.HasQueuedApiCallsAsync(cancellationToken))
            return false;
        var ok = await DownloadSnapshotAsync(accessToken, OfflineApiStore.UnpaidAllKey, cancellationToken);
        if (ok)
        {
            await DownloadSnapshotAsync(accessToken, "api/sync/accounts/cash", cancellationToken);
            await DownloadSnapshotAsync(accessToken, "api/sync/accounts/roles", cancellationToken);
        }
        return ok;
    }

    public Task<DateTime?> GetFeeCacheTimeAsync(CancellationToken cancellationToken = default) =>
        _offline.SnapshotPulledUtcAsync(OfflineApiStore.UnpaidAllKey, cancellationToken);

    /// <summary>GET a list/item and store it as the offline snapshot (awaited, so its time is reliable).</summary>
    private async Task<bool> DownloadSnapshotAsync(string accessToken, string url, CancellationToken cancellationToken)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, url);
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http().SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return false;
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(body))
                return false;
            await _offline.SaveAsync(url, body, cancellationToken);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public async Task<SyncConflictListDto> GetSyncConflictsAsync(string accessToken, bool all, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/accounts/sync-conflicts?status={(all ? "all" : "open")}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                ExtractApiError(body) ?? $"Response status code does not indicate success: {(int)response.StatusCode} ({response.ReasonPhrase}).",
                null,
                response.StatusCode);
        }
        return JsonSerializer.Deserialize<SyncConflictListDto>(body, JsonOptions) ?? new SyncConflictListDto();
    }

    public async Task<int> GetSyncConflictCountAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/accounts/sync-conflicts/count");
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http().SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return 0;
            var dto = await response.Content.ReadFromJsonAsync<SyncConflictCountDto>(JsonOptions, cancellationToken);
            return dto?.Open ?? 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    public async Task<AccountsResult> ResolveSyncConflictAsync(string accessToken, int id, ResolveSyncConflictRequest request, CancellationToken cancellationToken = default)
    {
        // never queued: a resolution needs the server's current data
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, $"api/sync/accounts/sync-conflicts/{id}/resolve")
            {
                Content = JsonContent.Create(request)
            };
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http().SendAsync(message, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.StatusCode == HttpStatusCode.Forbidden)
                return new AccountsResult { Error = "sc.forbidden" };
            try
            {
                var parsed = JsonSerializer.Deserialize<AccountsResult>(body, JsonOptions);
                if (parsed is not null)
                    return parsed;
            }
            catch (JsonException)
            {
            }
            return new AccountsResult { Error = ExtractApiError(body) ?? "acc.failed" };
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex))
        {
            return new AccountsResult { Error = "subj.needOnline" };
        }
    }

    public async Task<IReadOnlyList<LocalSyncConflictDto>> GetLocalSyncConflictsAsync(CancellationToken cancellationToken = default) =>
        await _offline.ListLocalConflictsAsync(cancellationToken);

    public async Task<bool> RetryLocalSyncConflictAsync(long outboxId, CancellationToken cancellationToken = default)
    {
        var ok = await _offline.RetryConflictAsync(outboxId, cancellationToken);
        if (ok)
            OfflineQueueChanged?.Invoke();
        return ok;
    }

    public async Task<bool> DismissLocalSyncConflictAsync(long outboxId, CancellationToken cancellationToken = default)
    {
        var ok = await _offline.DismissConflictAsync(outboxId, cancellationToken);
        if (ok)
            OfflineQueueChanged?.Invoke();
        return ok;
    }

    public Task QueueOfficeSmsAsync(string phones, string text, CancellationToken cancellationToken = default) =>
        _offline.EnqueueOfficeSmsAsync(phones, text, cancellationToken);

    private async Task<int> FlushPendingSmsAsync(string accessToken, CancellationToken cancellationToken)
    {
        var pending = await _offline.LoadPendingSmsAsync(cancellationToken);
        var flushed = 0;
        foreach (var entry in pending)
        {
            var sms = OfflineApiStore.ParseSms(entry);
            if (sms is null || string.IsNullOrWhiteSpace(sms.Phones) || string.IsNullOrWhiteSpace(sms.Text))
            {
                await _offline.RemoveAsync(entry.OutboxId, cancellationToken);
                continue;
            }

            try
            {
                var result = await SendOfficeSmsAsync(accessToken, new SendOfficeSmsRequest
                {
                    Mode = "numbers",
                    Text = sms.Text,
                    Phones = sms.Phones
                }, cancellationToken);
                if (!result.Succeeded)
                {
                    await _offline.MarkErrorAsync(entry.OutboxId, result.Error ?? "sms.fail", cancellationToken);
                    continue;
                }

                await _offline.RemoveAsync(entry.OutboxId, cancellationToken);
                flushed++;
            }
            catch (Exception ex) when (OfflineApiStore.IsOffline(ex))
            {
                await _offline.MarkErrorAsync(entry.OutboxId, ex.Message, cancellationToken);
                break;
            }
            catch (Exception ex)
            {
                await _offline.MarkErrorAsync(entry.OutboxId, ex.Message, cancellationToken);
            }
        }

        return flushed;
    }

    public async Task WarmOfflineCacheAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        try
        {
            await GetPaymentRolesAsync(accessToken, cancellationToken);
            await GetCashAccountsAsync(accessToken, cancellationToken);
            await GetPaymentSmsSettingAsync(accessToken, cancellationToken);
            await GetAttendanceSchedulesAsync(accessToken, cancellationToken);
            await GetAttendanceLeaveTypesAsync(accessToken, cancellationToken);
            await GetExamNamesAsync(accessToken, cancellationToken);
            await GetSubExamsAsync(accessToken, cancellationToken);
            await GetExamGradingAsync(accessToken, cancellationToken);
            await GetExamFiltersAsync(accessToken, "input", cancellationToken: cancellationToken);
            await GetExamFiltersAsync(accessToken, "admit", cancellationToken: cancellationToken);
            await GetExamFiltersAsync(accessToken, "collect", cancellationToken: cancellationToken);
            await GetExamFiltersAsync(accessToken, "seat", cancellationToken: cancellationToken);
            await GetExamFiltersAsync(accessToken, "distribution", cancellationToken: cancellationToken);
            await GetInventoryLookupsAsync(accessToken, cancellationToken);
            await GetUnpaidPayOrdersAsync(accessToken, 0, 0, null, cancellationToken);
            await GetClassStructureAsync(accessToken, cancellationToken);
            var exams = await GetExamNamesAsync(accessToken, cancellationToken);
            foreach (var classId in await _offline.LocalClassIdsAsync(cancellationToken))
            {
                await GetAssignedRolesAsync(accessToken, classId, 0, cancellationToken);
                await GetPayOrderStudentsAsync(accessToken, classId, cancellationToken);
                await GetExamFiltersAsync(accessToken, "input", classId, cancellationToken: cancellationToken);
                await GetExamFiltersAsync(accessToken, "admit", classId, cancellationToken: cancellationToken);
                await GetExamFiltersAsync(accessToken, "collect", classId, cancellationToken: cancellationToken);
                await GetExamFiltersAsync(accessToken, "seat", classId, cancellationToken: cancellationToken);
                await GetExamFiltersAsync(accessToken, "distribution", classId, cancellationToken: cancellationToken);
                foreach (var exam in exams.Take(8))
                {
                    await GetExamFiltersAsync(accessToken, "input", classId, exam.ExamID, cancellationToken: cancellationToken);
                    await GetExamFiltersAsync(accessToken, "collect", classId, exam.ExamID, cancellationToken: cancellationToken);
                    await GetExamDistributionAsync(accessToken, classId, exam.ExamID, cancellationToken);
                }
            }
        }
        catch (Exception)
        {
        }
    }

    public async Task<IReadOnlyList<PublicInstituteDto>> GetPublicInstitutesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            var http = Http();
            using var response = await http.GetAsync("api/public/institutes", cts.Token);
            if (!response.IsSuccessStatusCode)
                return [];

            var list = await response.Content.ReadFromJsonAsync<List<PublicInstituteDto>>(JsonOptions, cts.Token) ?? [];
            var baseUrl = http.BaseAddress?.ToString() ?? "http://127.0.0.1:5135/";
            foreach (var item in list)
            {
                if (item.HasLogo)
                    item.LogoUrl = $"{baseUrl}api/public/institutes/{item.SchoolID}/logo";
            }

            return list;
        }
        catch (Exception)
        {
            return [];
        }
    }

    public async Task<PublicStatsDto> GetPublicStatsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var response = await Http().GetAsync("api/public/stats", cts.Token);
            if (!response.IsSuccessStatusCode)
                return new PublicStatsDto();

            return await response.Content.ReadFromJsonAsync<PublicStatsDto>(JsonOptions, cts.Token)
                   ?? new PublicStatsDto();
        }
        catch (Exception)
        {
            return new PublicStatsDto();
        }
    }

    public async Task<PublicContactResult> SendPublicContactAsync(PublicContactRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(12));
            using var response = await Http().PostAsJsonAsync("api/public/contact", request, cts.Token);
            var result = await response.Content.ReadFromJsonAsync<PublicContactResult>(JsonOptions, cts.Token);
            if (result is not null)
                return result;

            return new PublicContactResult { Succeeded = false, Error = "home.pop.fail" };
        }
        catch (Exception)
        {
            return new PublicContactResult { Succeeded = false, Error = "home.pop.fail" };
        }
    }

    public async Task<PushResponse> PushAsync(string accessToken, PushRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/push")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);

        using var response = await Http().SendAsync(message, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<PushResponse>(JsonOptions, cancellationToken)
               ?? new PushResponse();
    }

    public async Task<PullResponse> PullAsync(string accessToken, long since, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/pull?since={since}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);

        using var response = await Http().SendAsync(message, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<PullResponse>(JsonOptions, cancellationToken)
               ?? new PullResponse();
    }

    public async Task<StudentIdCheckResult> CheckStudentIdAsync(
        string accessToken, string studentCode, int? exceptServerId = null, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/student-id?code={Uri.EscapeDataString(studentCode)}";
        if (exceptServerId is > 0)
            url += $"&exceptServerId={exceptServerId.Value}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<StudentIdCheckResult>(JsonOptions, cancellationToken)
               ?? new StudentIdCheckResult();
    }

    public Task<IReadOnlyList<SchoolClassDto>> GetClassesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<SchoolClassDto>(accessToken, "api/sync/classes", cancellationToken);

    public async Task<ClassStructureDto> GetClassStructureAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        try
        {
            return await GetItemAsync<ClassStructureDto>(accessToken, "api/sync/class-structure", cancellationToken);
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex))
        {
            return await _offline.ReadClassStructureAsync(cancellationToken);
        }
    }

    public Task<IReadOnlyList<EducationYearDto>> GetYearsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<EducationYearDto>(accessToken, "api/sync/years", cancellationToken);

    public async Task<EducationYearResult> CreateYearAsync(
        string accessToken, SaveEducationYearRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/years")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadYearResultAsync(response, cancellationToken);
    }

    public async Task<EducationYearResult> UpdateYearAsync(
        string accessToken, int yearId, SaveEducationYearRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Put, $"api/sync/years/{yearId}")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadYearResultAsync(response, cancellationToken);
    }

    public async Task<EducationYearResult> DeleteYearAsync(
        string accessToken, int yearId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Delete, $"api/sync/years/{yearId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadYearResultAsync(response, cancellationToken);
    }

    public async Task<OfficeProfileDto> GetProfileAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/profile");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<OfficeProfileDto>(JsonOptions, cancellationToken)
               ?? new OfficeProfileDto();
    }

    public async Task<ProfileResult> SaveHeaderColorAsync(
        string accessToken, HeaderColorRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/profile/header-color")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ProfileResult>(JsonOptions, cancellationToken)
               ?? new ProfileResult { Error = "subj.needOnline" };
    }

    public async Task<AdminInfoDto?> GetAdminInfoAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/profile/admin");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(payload) || payload == "null")
            return null;
        return JsonSerializer.Deserialize<AdminInfoDto>(payload, JsonOptions);
    }

    public async Task<ProfileResult> SaveAdminInfoAsync(
        string accessToken, AdminInfoDto request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/profile/admin")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ProfileResult>(JsonOptions, cancellationToken)
               ?? new ProfileResult { Error = "profile.needOnline" };
    }

    public async Task<ProfileResult> ChangePasswordAsync(
        string accessToken, ChangePasswordRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/profile/password")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ProfileResult>(JsonOptions, cancellationToken)
               ?? new ProfileResult { Error = "profile.needOnline" };
    }

    public async Task<MenuTreeDto> GetMenuAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/menu");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<MenuTreeDto>(JsonOptions, cancellationToken)
               ?? new MenuTreeDto();
    }

    public async Task<LoginResponse> SwitchYearAsync(string accessToken, int educationYearId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/auth/switch-year")
        {
            Content = JsonContent.Create(new SwitchYearRequest { EducationYearID = educationYearId })
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var payload = await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions, cancellationToken);
        return payload ?? new LoginResponse { Succeeded = false, Error = "login.failed" };
    }

    public async Task<IReadOnlyList<StudentSiblingDto>> GetStudentSiblingsAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/auth/siblings");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return [];
        return await response.Content.ReadFromJsonAsync<List<StudentSiblingDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<LoginResponse> SwitchStudentAsync(string accessToken, int studentId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/auth/switch-student")
        {
            Content = JsonContent.Create(new SwitchStudentRequest { StudentID = studentId })
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var payload = await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions, cancellationToken);
        return payload ?? new LoginResponse { Succeeded = false, Error = "login.failed" };
    }

    public async Task<LoginResponse?> RefreshTokenAsync(string accessToken, string? refreshToken = null, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/auth/refresh")
        {
            Content = JsonContent.Create(new RefreshRequest { RefreshToken = refreshToken })
        };
        if (!string.IsNullOrWhiteSpace(accessToken))
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cts.Token);
        if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed)
            return null;
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            return new LoginResponse { Succeeded = false, Error = "login.expired" };
        if (!response.IsSuccessStatusCode)
            return new LoginResponse { Succeeded = false, Error = $"sync.failed ({(int)response.StatusCode})" };
        return await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions, cts.Token)
               ?? new LoginResponse { Succeeded = false, Error = "login.failed" };
    }

    public async Task LogoutAsync(string? accessToken, string? refreshToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken) && string.IsNullOrWhiteSpace(refreshToken))
            return;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var message = new HttpRequestMessage(HttpMethod.Post, "api/auth/logout")
            {
                Content = JsonContent.Create(new RefreshRequest { RefreshToken = refreshToken })
            };
            if (!string.IsNullOrWhiteSpace(accessToken))
                message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            await Http().SendAsync(message, cts.Token);
        }
        catch
        {
        }
    }

    public async Task<IReadOnlyList<SubAdminDto>> GetSubAdminsAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/sub-admins");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<SubAdminDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<PageAccessDto> GetPageAccessAsync(string accessToken, string userName, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/page-access?userName={Uri.EscapeDataString(userName)}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PageAccessDto>(JsonOptions, cancellationToken) ?? new PageAccessDto();
    }

    public async Task<SavePageAccessResult> SavePageAccessAsync(string accessToken, SavePageAccessRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/page-access")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new SavePageAccessResult { Succeeded = false, Error = "Save failed." };
        return await response.Content.ReadFromJsonAsync<SavePageAccessResult>(JsonOptions, cancellationToken)
               ?? new SavePageAccessResult { Succeeded = false, Error = "Save failed." };
    }

    public async Task<CreateSubAdminResult> CreateSubAdminAsync(string accessToken, CreateSubAdminRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/sub-admins")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new CreateSubAdminResult { Succeeded = false, Error = "sub.failed" };
        return await response.Content.ReadFromJsonAsync<CreateSubAdminResult>(JsonOptions, cancellationToken)
               ?? new CreateSubAdminResult { Succeeded = false, Error = "sub.failed" };
    }

    public async Task<IReadOnlyList<SubAdminAccountDto>> GetSubAdminAccountsAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/sub-admin-accounts");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<SubAdminAccountDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<SubAdminStatusResult> SetSubAdminApprovedAsync(
        string accessToken, SetSubAdminApprovedRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/sub-admins/approved")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new SubAdminStatusResult { Succeeded = false, Error = "subact.failed" };
        return await response.Content.ReadFromJsonAsync<SubAdminStatusResult>(JsonOptions, cancellationToken)
               ?? new SubAdminStatusResult { Succeeded = false, Error = "subact.failed" };
    }

    public async Task<SubAdminStatusResult> UnlockSubAdminAsync(
        string accessToken, UnlockSubAdminRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/sub-admins/unlock")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new SubAdminStatusResult { Succeeded = false, Error = "subact.failed" };
        return await response.Content.ReadFromJsonAsync<SubAdminStatusResult>(JsonOptions, cancellationToken)
               ?? new SubAdminStatusResult { Succeeded = false, Error = "subact.failed" };
    }

    public async Task<IReadOnlyList<SubjectDto>> GetSubjectsAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/subjects");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<SubjectDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<SubjectResult> CreateSubjectAsync(
        string accessToken, SaveSubjectRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/subjects")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadSubjectResultAsync(response, cancellationToken);
    }

    public async Task<SubjectResult> UpdateSubjectAsync(
        string accessToken, int subjectId, SaveSubjectRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Put, $"api/sync/subjects/{subjectId}")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadSubjectResultAsync(response, cancellationToken);
    }

    public async Task<SubjectResult> DeleteSubjectAsync(
        string accessToken, int subjectId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Delete, $"api/sync/subjects/{subjectId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadSubjectResultAsync(response, cancellationToken);
    }

    public async Task<SubjectResult> SaveSubjectSerialsAsync(
        string accessToken, SaveSubjectSerialsRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/subjects/serials")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadSubjectResultAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<ClassSubjectRowDto>> GetClassSubjectsAsync(
        string accessToken, int classId, int groupId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/class-subjects?classId={classId}&groupId={groupId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<ClassSubjectRowDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<SubjectAssignResult> SaveClassSubjectsAsync(
        string accessToken, SaveClassSubjectsRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/class-subjects")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new SubjectAssignResult { Succeeded = false, Error = "asgn.failed" };
        return await response.Content.ReadFromJsonAsync<SubjectAssignResult>(JsonOptions, cancellationToken)
               ?? new SubjectAssignResult { Succeeded = false, Error = "asgn.failed" };
    }

    public async Task<SubjectAssignResult> ClearClassSubjectsAsync(
        string accessToken, int classId, int groupId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Delete, $"api/sync/class-subjects?classId={classId}&groupId={groupId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new SubjectAssignResult { Succeeded = false, Error = "asgn.failed" };
        return await response.Content.ReadFromJsonAsync<SubjectAssignResult>(JsonOptions, cancellationToken)
               ?? new SubjectAssignResult { Succeeded = false, Error = "asgn.failed" };
    }

    public async Task<InstitutionDto> GetInstitutionAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/institution");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<InstitutionDto>(JsonOptions, cancellationToken)
               ?? new InstitutionDto();
    }

    
    public async Task<WebsiteApiKeyDto> GetWebsiteApiKeyAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/website-api-key");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WebsiteApiKeyDto>(JsonOptions, cancellationToken)
               ?? new WebsiteApiKeyDto();
    }

    public async Task<WebsiteApiKeyResult> SaveWebsiteApiKeyAsync(
        string accessToken, WebsiteApiKeySaveRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/website-api-key")
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<WebsiteApiKeyResult>(JsonOptions, cancellationToken)
               ?? new WebsiteApiKeyResult { Succeeded = false, Error = "Empty response" };
    }
    public async Task<InstitutionResult> SaveInstitutionAsync(
        string accessToken, InstitutionDto request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Put, "api/sync/institution")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new InstitutionResult { Succeeded = false, Error = "inst.failed" };
        return await response.Content.ReadFromJsonAsync<InstitutionResult>(JsonOptions, cancellationToken)
               ?? new InstitutionResult { Succeeded = false, Error = "inst.failed" };
    }

    public async Task<IReadOnlyList<HolidayDto>> GetHolidaysAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/holidays");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<HolidayDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<HolidayResult> AddWeeklyHolidaysAsync(
        string accessToken, WeeklyHolidayRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/holidays/weekly")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadHolidayResultAsync(response, cancellationToken);
    }

    public async Task<HolidayResult> AddRangeHolidaysAsync(
        string accessToken, RangeHolidayRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/holidays/range")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadHolidayResultAsync(response, cancellationToken);
    }

    public async Task<HolidayResult> AddHolidayAsync(
        string accessToken, SaveHolidayRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/holidays")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadHolidayResultAsync(response, cancellationToken);
    }

    public async Task<HolidayResult> UpdateHolidayAsync(
        string accessToken, int holidayId, SaveHolidayRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Put, $"api/sync/holidays/{holidayId}")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadHolidayResultAsync(response, cancellationToken);
    }

    public async Task<HolidayResult> DeleteHolidayAsync(
        string accessToken, int holidayId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Delete, $"api/sync/holidays/{holidayId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadHolidayResultAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<ReAdmissionCandidateDto>> GetReAdmissionCandidatesAsync(
        string accessToken, int yearId, int classId, int sectionId, int groupId, int shiftId, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/re-admission/candidates?yearId={yearId}&classId={classId}&sectionId={sectionId}&groupId={groupId}&shiftId={shiftId}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<ReAdmissionCandidateDto>>(JsonOptions, cancellationToken)
               ?? [];
    }

    public async Task<ReAdmissionAssignDto> GetReAdmissionAssignAsync(
        string accessToken, int studentId, int fromYearId, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/re-admission/assign?studentId={studentId}&fromYearId={fromYearId}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ReAdmissionAssignDto>(JsonOptions, cancellationToken)
               ?? new ReAdmissionAssignDto { Error = "readm.failed" };
    }

    public async Task<IReadOnlyList<ReAdmissionSubjectDto>> GetReAdmissionSubjectsAsync(
        string accessToken, int classId, int groupId, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/re-admission/subjects?classId={classId}&groupId={groupId}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<ReAdmissionSubjectDto>>(JsonOptions, cancellationToken)
               ?? [];
    }

    public async Task<ReAdmissionResult> FinishReAdmissionAsync(
        string accessToken, ReAdmissionRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/re-admission")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new ReAdmissionResult { Succeeded = false, Error = "readm.failed" };
        return await response.Content.ReadFromJsonAsync<ReAdmissionResult>(JsonOptions, cancellationToken)
               ?? new ReAdmissionResult { Succeeded = false, Error = "readm.failed" };
    }

    public async Task<IReadOnlyList<ReAdmissionExamDto>> GetReAdmissionExamsAsync(
        string accessToken, int yearId, int classId, bool cumulative, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/re-admission/exams?yearId={yearId}&classId={classId}&cumulative={cumulative}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<ReAdmissionExamDto>>(JsonOptions, cancellationToken)
               ?? [];
    }

    public async Task<IReadOnlyList<ReAdmissionPositionDto>> GetReAdmissionPositionsAsync(
        string accessToken, int yearId, int classId, int examId, bool cumulative, bool sectionWise, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/re-admission/positions?yearId={yearId}&classId={classId}&examId={examId}&cumulative={cumulative}&sectionWise={sectionWise}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<ReAdmissionPositionDto>>(JsonOptions, cancellationToken)
               ?? [];
    }

    public async Task<BulkReAdmissionResult> FinishBulkReAdmissionAsync(
        string accessToken, BulkReAdmissionRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/re-admission/bulk")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new BulkReAdmissionResult { Succeeded = false, Error = "readm.failed" };
        return await response.Content.ReadFromJsonAsync<BulkReAdmissionResult>(JsonOptions, cancellationToken)
               ?? new BulkReAdmissionResult { Succeeded = false, Error = "readm.failed" };
    }

    public async Task<IReadOnlyList<EmployeeListDto>> GetEmployeesAsync(
        string accessToken, string? type, string? status, string? query, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/employees?type={Uri.EscapeDataString(type ?? "")}&status={Uri.EscapeDataString(status ?? "")}&q={Uri.EscapeDataString(query ?? "")}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<EmployeeListDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<EmployeeResult> CreateTeacherAsync(
        string accessToken, CreateTeacherRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/employees/teachers")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadEmployeeResultAsync(response, cancellationToken);
    }

    public async Task<EmployeeResult> CreateStaffAsync(
        string accessToken, CreateStaffRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/employees/staff")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadEmployeeResultAsync(response, cancellationToken);
    }

    public async Task<EmployeeResult> UpdateEmployeeAsync(
        string accessToken, int employeeId, UpdateEmployeeRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Put, $"api/sync/employees/{employeeId}")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadEmployeeResultAsync(response, cancellationToken);
    }

    public async Task<EmployeeResult> SetEmployeeStatusAsync(
        string accessToken, int employeeId, SetJobStatusRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"api/sync/employees/{employeeId}/status")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadEmployeeResultAsync(response, cancellationToken);
    }

    public async Task<EmployeeEditDto?> GetEmployeeAsync(
        string accessToken, int employeeId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/employees/{employeeId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<EmployeeEditDto>(JsonOptions, cancellationToken);
    }

    public async Task<EmployeeResult> SaveEmployeeDetailAsync(
        string accessToken, int employeeId, EmployeeEditDto request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Put, $"api/sync/employees/{employeeId}/detail")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadEmployeeResultAsync(response, cancellationToken);
    }

    public async Task<EmployeeResult> SaveEmployeePhotoAsync(
        string accessToken, int employeeId, EmployeePhotoRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"api/sync/employees/{employeeId}/photo")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadEmployeeResultAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<EmployeeIdCardDto>> GetEmployeeIdCardsAsync(
        string accessToken, string? type, string? query, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/employees/id-cards?type={Uri.EscapeDataString(type ?? "")}&q={Uri.EscapeDataString(query ?? "")}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<EmployeeIdCardDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<IReadOnlyList<TeacherAccountDto>> GetTeacherAccountsAsync(
        string accessToken, string? query, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/teachers/accounts?q={Uri.EscapeDataString(query ?? "")}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<TeacherAccountDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<TeacherAccountResult> SetTeacherApprovedAsync(
        string accessToken, SetTeacherApprovedRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/teachers/approved")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new TeacherAccountResult { Succeeded = false, Error = "emp.failed" };
        return await response.Content.ReadFromJsonAsync<TeacherAccountResult>(JsonOptions, cancellationToken)
               ?? new TeacherAccountResult { Succeeded = false, Error = "emp.failed" };
    }

    public async Task<TeacherAccountResult> UnlockTeacherAsync(
        string accessToken, UnlockTeacherRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/teachers/unlock")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new TeacherAccountResult { Succeeded = false, Error = "emp.failed" };
        return await response.Content.ReadFromJsonAsync<TeacherAccountResult>(JsonOptions, cancellationToken)
               ?? new TeacherAccountResult { Succeeded = false, Error = "emp.failed" };
    }

    public async Task<IReadOnlyList<TeacherPickDto>> GetActiveTeachersAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/teachers");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<TeacherPickDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<IReadOnlyList<TeacherSubjectRowDto>> GetTeacherSubjectsAsync(
        string accessToken, int teacherId, int classId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/teachers/{teacherId}/subjects?classId={classId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<TeacherSubjectRowDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<EmployeeResult> ToggleTeacherSubjectAsync(
        string accessToken, int teacherId, ToggleTeacherSubjectRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"api/sync/teachers/{teacherId}/subjects")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadEmployeeResultAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<SalaryNameDto>> GetSalaryNamesAsync(
        string accessToken, string kind, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/salary/names?kind={Uri.EscapeDataString(kind)}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<SalaryNameDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<SalaryResult> CreateSalaryNameAsync(
        string accessToken, string kind, SaveSalaryNameRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"api/sync/salary/names?kind={Uri.EscapeDataString(kind)}")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadSalaryResultAsync(response, cancellationToken);
    }

    public async Task<SalaryResult> UpdateSalaryNameAsync(
        string accessToken, string kind, int id, SaveSalaryNameRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Put, $"api/sync/salary/names/{id}?kind={Uri.EscapeDataString(kind)}")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadSalaryResultAsync(response, cancellationToken);
    }

    public async Task<SalaryResult> DeleteSalaryNameAsync(
        string accessToken, string kind, int id, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Delete, $"api/sync/salary/names/{id}?kind={Uri.EscapeDataString(kind)}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadSalaryResultAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<SalaryAssignRowDto>> GetSalaryAssignAsync(
        string accessToken, string kind, int nameId, string? type, CancellationToken cancellationToken = default)
    {
        var qs = $"kind={Uri.EscapeDataString(kind)}&nameId={nameId}&type={Uri.EscapeDataString(type ?? "%")}";
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/salary/assign?{qs}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<SalaryAssignRowDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<SalaryResult> SaveSalaryAssignAsync(
        string accessToken, string kind, SaveSalaryAssignRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"api/sync/salary/assign?kind={Uri.EscapeDataString(kind)}")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadSalaryResultAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<PayorderEmployeeDto>> GetPayorderEmployeesAsync(
        string accessToken, string? type, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/salary/payorder-employees?type={Uri.EscapeDataString(type ?? "%")}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<PayorderEmployeeDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<SalaryResult> AssignPayorderAsync(
        string accessToken, AssignPayorderRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/salary/payorder-employees")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadSalaryResultAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<SalaryMonthDto>> GetSalaryMonthsAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/salary/months");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<SalaryMonthDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<SalaryResult> GenerateSalaryAsync(
        string accessToken, GenerateSalaryRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/salary/generate")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadSalaryResultAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<MonthlyPayorderDto>> GetMonthlyPayordersAsync(
        string accessToken, int payorderNameId, string monthName, string? type, CancellationToken cancellationToken = default)
    {
        var qs = $"payorderNameId={payorderNameId}&monthName={Uri.EscapeDataString(monthName ?? "")}&type={Uri.EscapeDataString(type ?? "%")}";
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/salary/monthly?{qs}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<MonthlyPayorderDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<SalaryResult> UpdateBonusFineAsync(
        string accessToken, UpdateBonusFineRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/salary/bonus-fine")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadSalaryResultAsync(response, cancellationToken);
    }

    public async Task<SalaryResult> DeleteMonthlyPayorderAsync(
        string accessToken, int employeePayorderId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Delete, $"api/sync/salary/monthly/{employeePayorderId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadSalaryResultAsync(response, cancellationToken);
    }

    public async Task<SalaryResult> DeleteMonthlyPayordersAsync(
        string accessToken, DeleteMonthlyPayordersRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/salary/monthly/delete")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadSalaryResultAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<AccountOptionDto>> GetSalaryAccountsAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/salary/accounts");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<AccountOptionDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<SalaryResult> PaySalaryAsync(
        string accessToken, PaySalaryRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/salary/pay")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadSalaryResultAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<PaidRecordDto>> GetPaidRecordsAsync(
        string accessToken, int employeeId, int employeePayorderId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(
            HttpMethod.Get, $"api/sync/salary/paid-records?employeeId={employeeId}&employeePayorderId={employeePayorderId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<PaidRecordDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<SalaryResult> DeletePaidRecordAsync(
        string accessToken, int recordId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Delete, $"api/sync/salary/paid-records/{recordId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadSalaryResultAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<PaidDueRowDto>> GetPaidDueAsync(
        string accessToken, IReadOnlyList<int> payorderNameIds, CancellationToken cancellationToken = default)
    {
        var ids = payorderNameIds is { Count: > 0 } ? string.Join(",", payorderNameIds) : "";
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/salary/paid-due?ids={Uri.EscapeDataString(ids)}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<PaidDueRowDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<StudentSignupListsDto> GetStudentSignupAsync(
        string accessToken, int classId, int groupId, int sectionId, int shiftId, string? studentId,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/student-info/signup?classId={classId}&groupId={groupId}&sectionId={sectionId}&shiftId={shiftId}&id={Uri.EscapeDataString(studentId ?? "")}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<StudentSignupListsDto>(JsonOptions, cancellationToken)
               ?? new StudentSignupListsDto();
    }

    public async Task<StudentInfoResult> CreateStudentUsersAsync(
        string accessToken, CreateStudentUsersRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/student-info/signup")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadStudentInfoResultAsync(response, cancellationToken);
    }

    public Task<SmsResult> SendStudentLoginSmsAsync(
        string accessToken, StudentLoginSmsRequest request, CancellationToken cancellationToken = default) =>
        PostSmsAsync(accessToken, "api/sync/student-info/signup/sms", request, cancellationToken);

    public async Task<IReadOnlyList<StudentAccountDto>> GetStudentAccountsAsync(
        string accessToken, int classId, int groupId, int sectionId, int shiftId, string? studentId,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/student-info/accounts?classId={classId}&groupId={groupId}&sectionId={sectionId}&shiftId={shiftId}&id={Uri.EscapeDataString(studentId ?? "")}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<StudentAccountDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<StudentAccountResult> SetStudentApprovedAsync(
        string accessToken, SetStudentApprovedRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/student-info/accounts/approved")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new StudentAccountResult { Succeeded = false, Error = "si.failed" };
        return await response.Content.ReadFromJsonAsync<StudentAccountResult>(JsonOptions, cancellationToken)
               ?? new StudentAccountResult { Succeeded = false, Error = "si.failed" };
    }

    public async Task<StudentAccountResult> UnlockStudentAsync(
        string accessToken, UnlockStudentRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/student-info/accounts/unlock")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new StudentAccountResult { Succeeded = false, Error = "si.failed" };
        return await response.Content.ReadFromJsonAsync<StudentAccountResult>(JsonOptions, cancellationToken)
               ?? new StudentAccountResult { Succeeded = false, Error = "si.failed" };
    }

    public async Task<StudentInfoResult> DeleteStudentAccountAsync(
        string accessToken, DeleteStudentAccountRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/student-info/accounts/delete")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadStudentInfoResultAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<StudentIdCardDto>> GetStudentIdCardsAsync(
        string accessToken, int classId, int groupId, int sectionId, int shiftId, string? ids,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/student-info/id-cards?classId={classId}&groupId={groupId}&sectionId={sectionId}&shiftId={shiftId}&ids={Uri.EscapeDataString(ids ?? "")}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<StudentIdCardDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<IReadOnlyList<StudentPhotoDto>> GetStudentPhotosAsync(
        string accessToken, IReadOnlyList<int>? studentIds = null, CancellationToken cancellationToken = default)
    {
        if (studentIds is null || studentIds.Count == 0)
            return [];
        var ids = string.Join(",", studentIds.Where(x => x > 0).Distinct());
        if (ids.Length == 0)
            return [];
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/student-info/photos?ids=" + Uri.EscapeDataString(ids));
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<StudentPhotoDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<StudentReportDto> GetStudentReportAsync(
        string accessToken, string studentId, string? part = null, CancellationToken cancellationToken = default)
    {
        var qs = $"api/sync/student-info/report?id={Uri.EscapeDataString(studentId)}";
        if (!string.IsNullOrWhiteSpace(part))
            qs += $"&part={Uri.EscapeDataString(part.Trim())}";
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, qs);
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http().SendAsync(message, cancellationToken);
            response.EnsureSuccessStatusCode();
            var remote = await response.Content.ReadFromJsonAsync<StudentReportDto>(JsonOptions, cancellationToken)
                         ?? new StudentReportDto();
            if (string.Equals(part, "accounts", StringComparison.OrdinalIgnoreCase))
            {
                var local = await _offline.StudentAccountsFromLocalAsync(studentId, cancellationToken);
                if (local is not null && (!remote.Found || remote.Accounts.AllPayOrders.Count == 0))
                    return local;
            }
            return remote;
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex) || ex is HttpRequestException)
        {
            if (string.IsNullOrWhiteSpace(part) || string.Equals(part, "accounts", StringComparison.OrdinalIgnoreCase))
            {
                var local = await _offline.StudentAccountsFromLocalAsync(studentId, cancellationToken);
                if (local is not null)
                    return local;
            }
            throw;
        }
    }

    public Task<IReadOnlyList<StudentPortalFaultReportDto>> GetStudentFaultReportsAsync(
        string accessToken, string studentId, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default)
    {
        var qs = $"api/sync/student-info/fault-reports?id={Uri.EscapeDataString(studentId)}";
        if (from is DateTime f)
            qs += $"&from={f:yyyy-MM-dd}";
        if (to is DateTime t)
            qs += $"&to={t:yyyy-MM-dd}";
        return GetFaultReportsAsync(accessToken, qs, cancellationToken);
    }

    private async Task<IReadOnlyList<StudentPortalFaultReportDto>> GetFaultReportsAsync(
        string accessToken, string url, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                ExtractApiError(body) ?? response.ReasonPhrase,
                null,
                response.StatusCode);
        }

        return JsonSerializer.Deserialize<List<StudentPortalFaultReportDto>>(string.IsNullOrWhiteSpace(body) ? "[]" : body, JsonOptions) ?? [];
    }

    public async Task<StudentInfoResult> SaveStudentFaultReportAsync(
        string accessToken, SaveStudentFaultReportRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/student-info/fault-reports")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadFaultInfoResultAsync(response, cancellationToken);
    }

    public async Task<StudentInfoResult> SaveStudentFaultReportsBulkAsync(
        string accessToken, SaveStudentFaultReportsBulkRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/student-info/fault-reports/bulk")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadFaultInfoResultAsync(response, cancellationToken);
    }

    public async Task<StudentInfoResult> UpdateStudentFaultReportAsync(
        string accessToken, UpdateStudentFaultReportRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Put, "api/sync/student-info/fault-reports")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadFaultInfoResultAsync(response, cancellationToken);
    }

    public async Task<StudentInfoResult> DeleteStudentFaultReportAsync(
        string accessToken, int studentFaultId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Delete, $"api/sync/student-info/fault-reports/{studentFaultId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadFaultInfoResultAsync(response, cancellationToken);
    }

    public async Task<StudentFaultReportPageDto> SearchStudentFaultReportsAsync(
        string accessToken, int classId, int groupId, int sectionId, int shiftId, string? search, string? title,
        DateTime? from, DateTime? to, int skip, int take, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/student-info/fault-reports/search?classId={classId}&groupId={groupId}&sectionId={sectionId}&shiftId={shiftId}&skip={skip}&take={take}";
        if (!string.IsNullOrWhiteSpace(search))
            url += "&q=" + Uri.EscapeDataString(search.Trim());
        if (!string.IsNullOrWhiteSpace(title))
            url += "&title=" + Uri.EscapeDataString(title.Trim());
        if (from is DateTime f)
            url += $"&from={f:yyyy-MM-dd}";
        if (to is DateTime t)
            url += $"&to={t:yyyy-MM-dd}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(ExtractApiError(body) ?? response.ReasonPhrase, null, response.StatusCode);
        return JsonSerializer.Deserialize<StudentFaultReportPageDto>(string.IsNullOrWhiteSpace(body) ? "{}" : body, JsonOptions)
               ?? new StudentFaultReportPageDto();
    }

    public async Task<IReadOnlyList<StudentFaultStudentDto>> GetStudentFaultReportStudentsAsync(
        string accessToken, int classId, int groupId, int sectionId, int shiftId, string? search, int take = 0,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/student-info/fault-reports/students?classId={classId}&groupId={groupId}&sectionId={sectionId}&shiftId={shiftId}&take={take}";
        if (!string.IsNullOrWhiteSpace(search))
            url += "&q=" + Uri.EscapeDataString(search.Trim());
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(ExtractApiError(body) ?? response.ReasonPhrase, null, response.StatusCode);
        return JsonSerializer.Deserialize<List<StudentFaultStudentDto>>(string.IsNullOrWhiteSpace(body) ? "[]" : body, JsonOptions) ?? [];
    }

    public async Task<StudentInfoResult> SaveStudentFaultReportsMultiAsync(
        string accessToken, SaveStudentFaultReportsMultiRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/student-info/fault-reports/multi")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
            return new StudentInfoResult { Succeeded = false, Error = "auth.forbidden" };
        return await ReadFaultInfoResultAsync(response, cancellationToken);
    }

    public async Task<StudentPlacementDto?> GetStudentPlacementAsync(
        string accessToken, string studentId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/student-info/placement?id={Uri.EscapeDataString(studentId)}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent)
            return null;
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(payload) || payload == "null")
            return null;
        return JsonSerializer.Deserialize<StudentPlacementDto>(payload, JsonOptions);
    }

    public async Task<StudentInfoResult> SaveStudentPlacementAsync(
        string accessToken, SaveStudentPlacementRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/student-info/placement")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadStudentInfoResultAsync(response, cancellationToken);
    }

    public async Task<StudentSubjectsDto> GetStudentSubjectsAsync(
        string accessToken, string studentId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/student-info/subjects?id={Uri.EscapeDataString(studentId)}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<StudentSubjectsDto>(JsonOptions, cancellationToken)
               ?? new StudentSubjectsDto();
    }

    public async Task<StudentInfoResult> SaveStudentSubjectsAsync(
        string accessToken, SaveStudentSubjectsRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/student-info/subjects")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadStudentInfoResultAsync(response, cancellationToken);
    }

    public async Task<StudentPlacementDto?> GetStudentCertificateAsync(
        string accessToken, string studentId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/student-info/certificate?id={Uri.EscapeDataString(studentId)}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent)
            return null;
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(payload) || payload == "null")
            return null;
        return JsonSerializer.Deserialize<StudentPlacementDto>(payload, JsonOptions);
    }

    public async Task<IReadOnlyList<SmStudentRowDto>> GetSmStudentsAsync(
        string accessToken, int classId, int groupId, int sectionId, int shiftId, string? studentId, int? subjectId,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/student-mgmt/students?classId={classId}&groupId={groupId}&sectionId={sectionId}&shiftId={shiftId}&id={Uri.EscapeDataString(studentId ?? "")}&subjectId={subjectId ?? 0}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<SmStudentRowDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public async Task<StudentPlacementDto?> GetSmClassChangeStudentAsync(
        string accessToken, int studentId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/student-mgmt/class-change?studentId={studentId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent)
            return null;
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(payload) || payload == "null")
            return null;
        return JsonSerializer.Deserialize<StudentPlacementDto>(payload, JsonOptions);
    }

    public Task<StudentInfoResult> ChangeClassAsync(
        string accessToken, ChangeClassRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/student-mgmt/class-change", request, cancellationToken);

    public Task<StudentInfoResult> BulkChangeClassAsync(
        string accessToken, BulkChangeClassRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/student-mgmt/class-change/bulk", request, cancellationToken);

    public Task<StudentInfoResult> SaveSmPlacementAsync(
        string accessToken, BulkPlacementRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/student-mgmt/group-section-shift", request, cancellationToken);

    public Task<StudentInfoResult> SaveSmOneSubjectAsync(
        string accessToken, SaveOneSubjectRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/student-mgmt/subject-students", request, cancellationToken);

    public Task<StudentInfoResult> SaveSmClassSubjectsAsync(
        string accessToken, ReplaceClassSubjectsRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/student-mgmt/class-subjects", request, cancellationToken);

    public Task<StudentInfoResult> SaveSmRollsAsync(
        string accessToken, SaveRollSeatRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/student-mgmt/rolls", request, cancellationToken);

    public Task<StudentInfoResult> SaveStudentPhotoAsync(
        string accessToken, SaveStudentPhotoRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/student-mgmt/photo", request, cancellationToken);

    public async Task<TcStudentDto?> FindTcStudentAsync(
        string accessToken, string studentId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/student-mgmt/tc?id={Uri.EscapeDataString(studentId)}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent)
            return null;
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(payload) || payload == "null")
            return null;
        return JsonSerializer.Deserialize<TcStudentDto>(payload, JsonOptions);
    }

    public async Task<IReadOnlyList<TcStudentDto>> ListTcStudentsAsync(
        string accessToken, int classId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/student-mgmt/tc/list?classId={classId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<TcStudentDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public Task<StudentInfoResult> GiveTcAsync(
        string accessToken, GiveTcRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/student-mgmt/tc/give", request, cancellationToken);

    public Task<StudentInfoResult> ActivateTcAsync(
        string accessToken, ActivateTcRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/student-mgmt/tc/activate", request, cancellationToken);

    public async Task<IReadOnlyList<NoticeDto>> GetNoticesAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/student-mgmt/notices");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<NoticeDto>>(JsonOptions, cancellationToken) ?? [];
    }

    public Task<StudentInfoResult> SaveNoticeAsync(
        string accessToken, SaveNoticeRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/student-mgmt/notices", request, cancellationToken);

    public Task<StudentInfoResult> DeleteNoticesAsync(
        string accessToken, DeleteNoticesRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/student-mgmt/notices/delete", request, cancellationToken);

    public Task<IReadOnlyList<HomeworkSubjectOptionDto>> GetHomeworkSubjectsAsync(
        string accessToken, int classId, CancellationToken cancellationToken = default) =>
        GetListAsync<HomeworkSubjectOptionDto>(accessToken, $"api/sync/homework-amal/subjects?classId={classId}", cancellationToken);

    public Task<IReadOnlyList<HomeworkAssignmentDto>> GetHomeworkAssignmentsAsync(
        string accessToken, int classId = 0, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/homework-amal/assignments?classId={classId}";
        if (from is DateTime f) url += $"&from={f:yyyy-MM-dd}";
        if (to is DateTime t) url += $"&to={t:yyyy-MM-dd}";
        return GetListAsync<HomeworkAssignmentDto>(accessToken, url, cancellationToken);
    }

    public Task<HomeworkAmalResult> SaveHomeworkAssignmentAsync(
        string accessToken, SaveHomeworkAssignmentRequest request, CancellationToken cancellationToken = default) =>
        PostHomeworkAmalAsync(accessToken, "api/sync/homework-amal/assignments", request, cancellationToken);

    public Task<StudentHomeworkHomeDto> GetStudentHomeworkHomeAsync(
        string accessToken, DateTime? day = null, CancellationToken cancellationToken = default)
    {
        var url = "api/sync/homework-amal/student-home";
        if (day is DateTime d) url += $"?day={d:yyyy-MM-dd}";
        return GetItemAsync<StudentHomeworkHomeDto>(accessToken, url, cancellationToken);
    }

    public Task<HomeworkAmalResult> SaveHomeworkDoneAsync(
        string accessToken, HomeworkDoneRequest request, CancellationToken cancellationToken = default) =>
        PostHomeworkAmalAsync(accessToken, "api/sync/homework-amal/done", request, cancellationToken);

    public Task<HomeworkAmalResult> SaveGuardianAmalAsync(
        string accessToken, SaveGuardianAmalRequest request, CancellationToken cancellationToken = default) =>
        PostHomeworkAmalAsync(accessToken, "api/sync/homework-amal/amal", request, cancellationToken);

    public Task<InstituteDailySheetDto> GetInstituteDailySheetAsync(
        string accessToken, int classId, DateTime? day = null, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/homework-amal/institute-sheet?classId={classId}";
        if (day is DateTime d) url += $"&day={d:yyyy-MM-dd}";
        return GetItemAsync<InstituteDailySheetDto>(accessToken, url, cancellationToken);
    }

    public Task<HomeworkAmalResult> SaveInstituteDailySheetAsync(
        string accessToken, SaveInstituteDailyRequest request, CancellationToken cancellationToken = default) =>
        PostHomeworkAmalAsync(accessToken, "api/sync/homework-amal/institute-sheet", request, cancellationToken);

    public Task<IReadOnlyList<DailyAmalClassOptionDto>> GetDailyAmalMyClassesAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<DailyAmalClassOptionDto>(accessToken, "api/sync/homework-amal/my-classes", cancellationToken);

    public Task<IReadOnlyList<DailyAmalClassOptionDto>> GetMyHomeworkClassesAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<DailyAmalClassOptionDto>(accessToken, "api/sync/homework-amal/my-homework-classes", cancellationToken);

    public Task<DailyAmalTeacherAccessDto> GetDailyAmalTeacherAccessAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<DailyAmalTeacherAccessDto>(accessToken, "api/sync/homework-amal/teacher-class-access", cancellationToken);

    public Task<HomeworkAmalResult> SaveDailyAmalTeacherAccessAsync(
        string accessToken, SaveDailyAmalTeacherAccessRequest request, CancellationToken cancellationToken = default) =>
        PostHomeworkAmalAsync(accessToken, "api/sync/homework-amal/teacher-class-access", request, cancellationToken);

    public Task<RankingBoardDto> GetHomeworkRankingAsync(
        string accessToken, string scope = "class", string period = "week", int classId = 0, CancellationToken cancellationToken = default, DateTime? fromDate = null, DateTime? toDate = null) =>
        GetItemAsync<RankingBoardDto>(accessToken, $"api/sync/homework-amal/ranking?scope={Uri.EscapeDataString(scope)}&period={Uri.EscapeDataString(period)}&classId={classId}"
            + (fromDate is { } f ? $"&fromDate={f:yyyy-MM-dd}" : "") + (toDate is { } t ? $"&toDate={t:yyyy-MM-dd}" : ""), cancellationToken);

    public Task<StudentMyRankDto> GetStudentMyRankAsync(
        string accessToken, string period = "week", CancellationToken cancellationToken = default) =>
        GetItemAsync<StudentMyRankDto>(accessToken, $"api/sync/homework-amal/my-rank?period={Uri.EscapeDataString(period)}", cancellationToken);

    private async Task<HomeworkAmalResult> PostHomeworkAmalAsync(
        string accessToken, string url, object request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request, options: JsonOptions)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return HomeworkAmalResult.Fail("hw.failed");
        return await response.Content.ReadFromJsonAsync<HomeworkAmalResult>(JsonOptions, cancellationToken)
               ?? HomeworkAmalResult.Fail("hw.failed");
    }

    public Task<IReadOnlyList<AttendanceScheduleDto>> GetAttendanceSchedulesAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<AttendanceScheduleDto>(accessToken, "api/sync/attendance/schedules", cancellationToken);

    public Task<AttendanceResult> CreateAttendanceScheduleAsync(
        string accessToken, SaveScheduleRequest request, CancellationToken cancellationToken = default) =>
        PostAttendanceAsync(accessToken, "api/sync/attendance/schedules", request, cancellationToken);

    public Task<AttendanceResult> RenameAttendanceScheduleAsync(
        string accessToken, int scheduleId, SaveScheduleRequest request, CancellationToken cancellationToken = default) =>
        PostAttendanceAsync(accessToken, $"api/sync/attendance/schedules/{scheduleId}", request, cancellationToken);

    public Task<AttendanceResult> DeleteAttendanceScheduleAsync(
        string accessToken, int scheduleId, CancellationToken cancellationToken = default) =>
        PostAttendanceAsync(accessToken, $"api/sync/attendance/schedules/{scheduleId}/delete", new { }, cancellationToken);

    public Task<AttendanceResult> SaveAttendanceScheduleDaysAsync(
        string accessToken, SaveScheduleDaysRequest request, CancellationToken cancellationToken = default) =>
        PostAttendanceAsync(accessToken, "api/sync/attendance/schedules/days", request, cancellationToken);

    public async Task<AttendanceSettingsDto> GetAttendanceSettingsAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "api/sync/attendance/settings");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<AttendanceSettingsDto>(JsonOptions, cancellationToken)
               ?? new AttendanceSettingsDto();
    }

    public Task<AttendanceResult> SaveAttendanceSettingsAsync(
        string accessToken, AttendanceSettingsDto request, CancellationToken cancellationToken = default) =>
        PostAttendanceAsync(accessToken, "api/sync/attendance/settings", request, cancellationToken);

    public Task<AttendanceDownloadResult> DownloadAttendanceAppAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        DownloadAttendanceFileAsync(accessToken, "api/sync/attendance/settings/app", "att.noInstaller", cancellationToken);

    public Task<AttendanceDownloadResult> DownloadAttendancePhotosAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        DownloadAttendanceFileAsync(accessToken, "api/sync/attendance/settings/photos.zip", "att.noPhotos", cancellationToken);

    public Task<AttendanceDownloadResult> DownloadAttendanceUsersAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        DownloadAttendanceFileAsync(accessToken, "api/sync/attendance/settings/users.csv", "att.dlFailed", cancellationToken);

    public Task<IReadOnlyList<StudentRfidRowDto>> GetStudentRfidAsync(
        string accessToken, int scheduleId, int classId, int groupId, int sectionId, int shiftId,
        CancellationToken cancellationToken = default) =>
        GetListAsync<StudentRfidRowDto>(
            accessToken,
            $"api/sync/attendance/student/rfid?scheduleId={scheduleId}&classId={classId}&groupId={groupId}&sectionId={sectionId}&shiftId={shiftId}",
            cancellationToken);

    public Task<AttendanceResult> SaveStudentRfidAsync(
        string accessToken, SaveStudentRfidRequest request, CancellationToken cancellationToken = default) =>
        PostAttendanceAsync(accessToken, "api/sync/attendance/student/rfid", request, cancellationToken);

    public Task<IReadOnlyList<EmployeeRfidRowDto>> GetEmployeeRfidAsync(
        string accessToken, int scheduleId, string? type, CancellationToken cancellationToken = default) =>
        GetListAsync<EmployeeRfidRowDto>(
            accessToken,
            $"api/sync/attendance/employee/rfid?scheduleId={scheduleId}&type={Uri.EscapeDataString(type ?? "%")}",
            cancellationToken);

    public Task<AttendanceResult> SaveEmployeeRfidAsync(
        string accessToken, SaveEmployeeRfidRequest request, CancellationToken cancellationToken = default) =>
        PostAttendanceAsync(accessToken, "api/sync/attendance/employee/rfid", request, cancellationToken);

    public async Task<IReadOnlyList<StudentManualRowDto>> GetStudentManualAsync(
        string accessToken, int scheduleId, int classId, int groupId, int sectionId, int shiftId, DateTime date,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/attendance/student/manual?scheduleId={scheduleId}&classId={classId}&groupId={groupId}&sectionId={sectionId}&shiftId={shiftId}&date={date:yyyy-MM-dd}";
        IReadOnlyList<StudentManualRowDto> remote = [];
        try
        {
            remote = await GetListAsync<StudentManualRowDto>(accessToken, url, cancellationToken);
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex))
        {
        }

        if (remote.Count > 0)
            return remote;
        return await _offline.LocalManualRowsAsync(classId, groupId, sectionId, shiftId, cancellationToken);
    }

    public Task<AttendanceResult> SaveStudentManualAsync(
        string accessToken, SaveStudentManualRequest request, CancellationToken cancellationToken = default) =>
        PostAttendanceAsync(accessToken, "api/sync/attendance/student/manual", request, cancellationToken);

    public Task<IReadOnlyList<EmployeeManualRowDto>> GetEmployeeManualAsync(
        string accessToken, int scheduleId, string? type, DateTime date, CancellationToken cancellationToken = default) =>
        GetListAsync<EmployeeManualRowDto>(
            accessToken,
            $"api/sync/attendance/employee/manual?scheduleId={scheduleId}&type={Uri.EscapeDataString(type ?? "%")}&date={date:yyyy-MM-dd}",
            cancellationToken);

    public Task<AttendanceResult> SaveEmployeeManualAsync(
        string accessToken, SaveEmployeeManualRequest request, CancellationToken cancellationToken = default) =>
        PostAttendanceAsync(accessToken, "api/sync/attendance/employee/manual", request, cancellationToken);

    /// <summary>"&amp;scheduleIds=3,5" for the attendance report endpoints (nothing when no list is given).</summary>
    private static string ScheduleIdsQuery(IReadOnlyCollection<int>? scheduleIds)
    {
        var ids = (scheduleIds ?? Array.Empty<int>()).Where(x => x > 0).Distinct().ToList();
        return ids.Count == 0 ? "" : "&scheduleIds=" + string.Join(",", ids);
    }

    public Task<IReadOnlyList<StudentAttendanceRecordDto>> GetStudentAttendanceRecordsAsync(
        string accessToken, string? status, int classId, int groupId, int sectionId, int shiftId, int scheduleId,
        DateTime from, DateTime to, IReadOnlyCollection<int>? scheduleIds = null, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentAttendanceRecordDto>(
            accessToken,
            $"api/sync/attendance/student/records?status={Uri.EscapeDataString(status ?? "%")}&classId={classId}&groupId={groupId}&sectionId={sectionId}&shiftId={shiftId}&scheduleId={scheduleId}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}" + ScheduleIdsQuery(scheduleIds),
            cancellationToken);

    public Task<IReadOnlyList<StudentAttendanceSummaryDto>> GetStudentAttendanceSummaryAsync(
        string accessToken, int classId, int groupId, int sectionId, int shiftId, int scheduleId,
        DateTime from, DateTime to, IReadOnlyCollection<int>? scheduleIds = null, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentAttendanceSummaryDto>(
            accessToken,
            $"api/sync/attendance/student/summary?classId={classId}&groupId={groupId}&sectionId={sectionId}&shiftId={shiftId}&scheduleId={scheduleId}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}" + ScheduleIdsQuery(scheduleIds),
            cancellationToken);

    public Task<IReadOnlyList<EmployeeLeavePickDto>> GetEmployeeRecordPicksAsync(
        string accessToken, string? type, int scheduleId,
        IReadOnlyCollection<int>? scheduleIds = null, CancellationToken cancellationToken = default) =>
        GetListAsync<EmployeeLeavePickDto>(
            accessToken,
            $"api/sync/attendance/employee/record-picks?type={Uri.EscapeDataString(type ?? "%")}&scheduleId={scheduleId}" + ScheduleIdsQuery(scheduleIds),
            cancellationToken);

    public Task<IReadOnlyList<EmployeeAttendanceRecordDto>> GetEmployeeAttendanceRecordsAsync(
        string accessToken, string? type, string? status, int scheduleId, int employeeId, DateTime from, DateTime to,
        IReadOnlyCollection<int>? scheduleIds = null, CancellationToken cancellationToken = default) =>
        GetListAsync<EmployeeAttendanceRecordDto>(
            accessToken,
            $"api/sync/attendance/employee/records?type={Uri.EscapeDataString(type ?? "%")}&status={Uri.EscapeDataString(status ?? "%")}&scheduleId={scheduleId}&employeeId={employeeId}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}" + ScheduleIdsQuery(scheduleIds),
            cancellationToken);

    public Task<IReadOnlyList<EmployeeAttendanceSummaryDto>> GetEmployeeAttendanceSummaryAsync(
        string accessToken, string? type, int scheduleId, int employeeId, DateTime from, DateTime to,
        IReadOnlyCollection<int>? scheduleIds = null, CancellationToken cancellationToken = default) =>
        GetListAsync<EmployeeAttendanceSummaryDto>(
            accessToken,
            $"api/sync/attendance/employee/summary?type={Uri.EscapeDataString(type ?? "%")}&scheduleId={scheduleId}&employeeId={employeeId}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}" + ScheduleIdsQuery(scheduleIds),
            cancellationToken);

    public Task<IReadOnlyList<string>> GetAttendanceLeaveTypesAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<string>(accessToken, "api/sync/attendance/leave-types", cancellationToken);

    public Task<IReadOnlyList<AttendanceLeaveTypeDto>> GetAttendanceLeaveTypeRowsAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<AttendanceLeaveTypeDto>(accessToken, "api/sync/attendance/leave-types/rows", cancellationToken);

    public Task<AttendanceResult> AddAttendanceLeaveTypeAsync(
        string accessToken, SaveLeaveTypeRequest request, CancellationToken cancellationToken = default) =>
        PostAttendanceAsync(accessToken, "api/sync/attendance/leave-types", request, cancellationToken);

    public Task<AttendanceResult> DeleteAttendanceLeaveTypeAsync(
        string accessToken, int leaveTypeId, CancellationToken cancellationToken = default) =>
        PostAttendanceAsync(accessToken, $"api/sync/attendance/leave-types/{leaveTypeId}/delete", new { }, cancellationToken);

    public async Task<StudentLeavePersonDto?> FindStudentLeaveAsync(
        string accessToken, string id, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/attendance/student/leave/find?id={Uri.EscapeDataString(id ?? "")}";
        StudentLeavePersonDto? found = null;
        try
        {
            found = await GetItemAsync<StudentLeavePersonDto>(accessToken, url, cancellationToken);
        }
        catch (Exception)
        {
        }

        if (!string.IsNullOrWhiteSpace(found?.ID))
            return found;

        var local = await _offline.FindLocalStudentAsync(id ?? "", cancellationToken);
        return local is null ? found : _offline.ToLeavePerson(local);
    }

    public async Task<IReadOnlyList<StudentLeaveSuggestDto>> SuggestStudentLeaveAsync(
        string accessToken, string query, CancellationToken cancellationToken = default)
    {
        try
        {
            var remote = await GetListAsync<StudentLeaveSuggestDto>(
                accessToken, $"api/sync/attendance/student/leave/suggest?q={Uri.EscapeDataString(query ?? "")}", cancellationToken);
            if (remote.Count > 0)
                return remote;
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex))
        {
        }

        var local = await _offline.SuggestLocalAsync(query ?? "", cancellationToken);
        return local.Select(x => new StudentLeaveSuggestDto
        {
            ID = x.ID,
            Name = x.Name,
            ClassName = x.ClassName
        }).ToList();
    }

    public async Task<StudentLeavePrintDto?> GetStudentLeavePrintAsync(
        string accessToken, int leaveId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(
            HttpMethod.Get, $"api/sync/attendance/student/leave/print/{leaveId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent)
            return null;
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(payload) || payload == "null")
            return null;
        return JsonSerializer.Deserialize<StudentLeavePrintDto>(payload, JsonOptions);
    }

    public Task<IReadOnlyList<StudentLeaveRowDto>> GetStudentLeavesAsync(
        string accessToken, int studentId, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentLeaveRowDto>(
            accessToken, $"api/sync/attendance/student/leave?studentId={studentId}", cancellationToken);

    public Task<AttendanceResult> SaveStudentLeaveAsync(
        string accessToken, SaveStudentLeaveRequest request, CancellationToken cancellationToken = default) =>
        PostAttendanceAsync(accessToken, "api/sync/attendance/student/leave", request, cancellationToken);

    public Task<AttendanceResult> DeleteStudentLeaveAsync(
        string accessToken, int leaveId, CancellationToken cancellationToken = default) =>
        PostAttendanceAsync(accessToken, $"api/sync/attendance/student/leave/{leaveId}/delete", new { }, cancellationToken);

    public Task<IReadOnlyList<EmployeeLeavePickDto>> GetEmployeeLeavePicksAsync(
        string accessToken, string? type, string? query, CancellationToken cancellationToken = default) =>
        GetListAsync<EmployeeLeavePickDto>(
            accessToken,
            $"api/sync/attendance/employee/leave/picks?type={Uri.EscapeDataString(type ?? "%")}&q={Uri.EscapeDataString(query ?? "")}",
            cancellationToken);

    public Task<AttendanceResult> SaveEmployeeLeaveAsync(
        string accessToken, SaveEmployeeLeaveRequest request, CancellationToken cancellationToken = default) =>
        PostAttendanceAsync(accessToken, "api/sync/attendance/employee/leave", request, cancellationToken);

    public Task<IReadOnlyList<LeaveReportRowDto>> GetLeaveReportAsync(
        string accessToken, string? type, DateTime? from, DateTime? to, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/attendance/leave-report?type={Uri.EscapeDataString(type ?? "Student")}";
        if (from.HasValue)
            url += $"&from={from:yyyy-MM-dd}";
        if (to.HasValue)
            url += $"&to={to:yyyy-MM-dd}";
        return GetListAsync<LeaveReportRowDto>(accessToken, url, cancellationToken);
    }

    public Task<AttendanceDisplayDto> GetAttendanceDisplayAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<AttendanceDisplayDto>(accessToken, "api/sync/attendance/display", cancellationToken);

    public Task<IReadOnlyList<AttendanceMonthDto>> GetAttendanceFineMonthsAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<AttendanceMonthDto>(accessToken, "api/sync/attendance/fine/months", cancellationToken);

    public Task<IReadOnlyList<AttendanceFineRowDto>> GenerateAttendanceFineAsync(
        string accessToken, GenerateFineRequest request, CancellationToken cancellationToken = default) =>
        GetListPostAsync<AttendanceFineRowDto>(accessToken, "api/sync/attendance/fine", request, cancellationToken);

    public Task<IReadOnlyList<PaymentRoleDto>> GetPaymentRolesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<PaymentRoleDto>(accessToken, "api/sync/accounts/roles", cancellationToken);

    public Task<AccountsResult> CreatePaymentRoleAsync(string accessToken, SavePaymentRoleRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/roles", request, cancellationToken);

    public Task<AccountsResult> UpdatePaymentRoleAsync(string accessToken, int id, SavePaymentRoleRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, $"api/sync/accounts/roles/{id}", request, cancellationToken);

    public Task<AccountsResult> DeletePaymentRoleAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/roles/delete", new AccountsIdRequest { Id = id }, cancellationToken);

    public Task<IReadOnlyList<AssignedRoleDto>> GetAssignedRolesAsync(string accessToken, int classId, int roleId, CancellationToken cancellationToken = default) =>
        GetListAsync<AssignedRoleDto>(accessToken, $"api/sync/accounts/assigned?classId={classId}&roleId={roleId}", cancellationToken);

    public Task<AccountsResult> AssignPaymentRoleAsync(string accessToken, SaveAssignedRoleRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/assigned", request, cancellationToken);

    public Task<AccountsResult> BulkAssignRolesAsync(string accessToken, BulkAssignRoleRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/assigned/bulk", request, cancellationToken);

    public async Task<AssignableRolesDto> GetAssignableRolesAsync(
        string accessToken, IReadOnlyList<int> classIds, CancellationToken cancellationToken = default)
    {
        var qs = string.Join(",", classIds.Where(x => x > 0).Distinct());
        return await GetItemAsync<AssignableRolesDto>(
            accessToken, $"api/sync/accounts/assigned/available?classIds={Uri.EscapeDataString(qs)}", cancellationToken);
    }

    public Task<AccountsResult> UpdateAssignedRoleAsync(string accessToken, UpdateAssignedRoleRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/assigned/update", request, cancellationToken);

    public Task<AccountsResult> DeleteAssignedRoleAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, $"api/sync/accounts/assigned/{id}/delete", new { }, cancellationToken);

    public Task<IReadOnlyList<PayOrderStudentDto>> GetPayOrderStudentsAsync(string accessToken, int classId, CancellationToken cancellationToken = default) =>
        GetPayOrderStudentsAsync(accessToken, classId, null, cancellationToken);

    public async Task<IReadOnlyList<PayOrderStudentDto>> GetPayOrderStudentsAsync(string accessToken, int classId, string? ids, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<PayOrderStudentDto> remote = [];
        var url = $"api/sync/accounts/payorder/students?classId={classId}";
        if (!string.IsNullOrWhiteSpace(ids))
            url += "&ids=" + Uri.EscapeDataString(ids);
        try
        {
            remote = await GetListAsync<PayOrderStudentDto>(accessToken, url, cancellationToken);
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex))
        {
        }

        var local = await _offline.LocalPayOrderStudentsAsync(classId, cancellationToken);
        if (!string.IsNullOrWhiteSpace(ids))
            local = local.Where(x => IdListed(x.ID, ids)).ToList();
        if (local.Count == 0)
            return remote;
        var seen = new HashSet<string>(remote.Select(x => x.ID), StringComparer.OrdinalIgnoreCase);
        return remote.Concat(local.Where(x => seen.Add(x.ID))).ToList();
    }

    private static bool IdListed(string studentId, string ids)
    {
        foreach (var part in ids.Split([',', ' ', ';', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(studentId, part, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public async Task<AccountsResult> CreatePayOrdersAsync(string accessToken, CreatePayOrdersRequest request, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(request, JsonOptions);
        var remapped = await _offline.RemapPayOrderBodyAsync(json, cancellationToken);
        if (remapped is null)
        {
            if (request.StudentIDs.Any(x => !string.IsNullOrWhiteSpace(x))
                || request.StudentClassIDs.Any(x => x > 0))
            {
                return await PostAccountsAsync(accessToken, "api/sync/accounts/payorder", request, cancellationToken);
            }

            await QueueWriteAsync("api/sync/accounts/payorder", "accounts", request, cancellationToken);
            return new AccountsResult { Succeeded = true, Queued = true, Saved = request.Items.Count };
        }

        CreatePayOrdersRequest? body = request;
        try
        {
            body = JsonSerializer.Deserialize<CreatePayOrdersRequest>(remapped, JsonOptions) ?? request;
        }
        catch (JsonException)
        {
        }

        return await PostAccountsAsync(accessToken, "api/sync/accounts/payorder", body, cancellationToken);
    }

    public Task<IReadOnlyList<UnpaidPayOrderDto>> GetUnpaidPayOrdersAsync(string accessToken, int classId, int roleId, DateTime? endDate, CancellationToken cancellationToken = default, string? ids = null)
    {
        var qs = $"classId={classId}&roleId={roleId}";
        if (endDate is not null)
            qs += $"&endDate={endDate:yyyy-MM-dd}";
        if (!string.IsNullOrWhiteSpace(ids))
            qs += "&ids=" + Uri.EscapeDataString(ids);
        return GetListAsync<UnpaidPayOrderDto>(accessToken, $"api/sync/accounts/payorder/unpaid?{qs}", cancellationToken);
    }

    public async Task<AccountsResult> RemovePayOrdersAsync(
        string accessToken,
        RemovePayOrderRequest request,
        CancellationToken cancellationToken = default,
        Func<RemovePayOrderProgress, Task>? onProgress = null)
    {
        const string url = "api/sync/accounts/payorder/remove";
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(request)
            };
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http().SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream);
            AccountsResult? final = null;
            while (true)
            {
                var line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                    break;
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                RemovePayOrderProgress? row;
                try
                {
                    row = JsonSerializer.Deserialize<RemovePayOrderProgress>(line, JsonOptions);
                }
                catch (JsonException)
                {
                    continue;
                }
                if (row is null)
                    continue;

                var legacy = !row.Finished && row.Total <= 0 && row.Done <= 0 && (row.Succeeded || !string.IsNullOrEmpty(row.Error));
                if (row.Finished || legacy)
                {
                    var done = row.Done > 0 ? row.Done : row.Saved;
                    var total = row.Total > 0 ? row.Total : done;
                    final = new AccountsResult
                    {
                        Succeeded = row.Succeeded,
                        Error = row.Error,
                        Saved = row.Saved,
                        Count = row.Saved,
                        Failed = row.Failed,
                        DeletedIds = row.DeletedIds ?? []
                    };
                    if (onProgress is not null)
                    {
                        await onProgress(new RemovePayOrderProgress
                        {
                            Done = done,
                            Total = total,
                            Saved = row.Saved,
                            Finished = true,
                            Succeeded = row.Succeeded,
                            Error = row.Error
                        });
                    }
                    if (row.Finished)
                        break;
                }
                else if (onProgress is not null)
                {
                    await onProgress(row);
                }
            }

            return final ?? new AccountsResult { Error = "acc.failed" };
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex) && OfflineApiStore.CanQueue(url))
        {
            var queued = await QueueWriteAsync(url, "accounts", request, cancellationToken);
            return new AccountsResult { Succeeded = true, Queued = true, Saved = request.PayOrderIDs.Count, ReceiptNo = queued.ReceiptNo };
        }
    }

    public Task<AccountsResult> ChangePayOrderDateAsync(string accessToken, ChangePayOrderDateRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/payorder/dates", request, cancellationToken);

    public Task<IReadOnlyList<CashAccountDto>> GetCashAccountsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<CashAccountDto>(accessToken, "api/sync/accounts/cash", cancellationToken);

    public Task<AccountsResult> CreateCashAccountAsync(string accessToken, SaveCashAccountRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/cash", request, cancellationToken);

    public Task<AccountsResult> SetDefaultCashAccountAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, $"api/sync/accounts/cash/{id}/default", new { }, cancellationToken);

    public Task<AccountsResult> DepositCashAsync(string accessToken, AccountMoveRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/cash/deposit", request, cancellationToken);

    public Task<AccountsResult> WithdrawCashAsync(string accessToken, AccountMoveRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/cash/withdraw", request, cancellationToken);

    public Task<IReadOnlyList<AccountMoveDto>> GetCashDepositsAsync(string accessToken, int accountId, CancellationToken cancellationToken = default) =>
        GetListAsync<AccountMoveDto>(accessToken, $"api/sync/accounts/cash/{accountId}/deposits", cancellationToken);

    public Task<IReadOnlyList<AccountMoveDto>> GetCashWithdrawsAsync(string accessToken, int accountId, CancellationToken cancellationToken = default) =>
        GetListAsync<AccountMoveDto>(accessToken, $"api/sync/accounts/cash/{accountId}/withdraws", cancellationToken);

    public async Task<IReadOnlyList<FeeSuggestDto>> SuggestFeeStudentsAsync(string accessToken, string query, CancellationToken cancellationToken = default)
    {
        try
        {
            var remote = await GetListAsync<FeeSuggestDto>(
                accessToken, $"api/sync/accounts/students/suggest?q={Uri.EscapeDataString(query ?? "")}", cancellationToken);
            if (remote.Count > 0)
                return remote;
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex))
        {
        }

        return await _offline.SuggestLocalAsync(query ?? "", cancellationToken);
    }

    public async Task<FeeStudentBundleDto> GetFeeStudentBundleAsync(string accessToken, string id, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/accounts/students/bundle?id={Uri.EscapeDataString(id ?? "")}";
        try
        {
            // always the server's current dues when it can be reached (no silent fallback to an old copy here)
            using var message = new HttpRequestMessage(HttpMethod.Get, url);
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http().SendAsync(message, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var remote = string.IsNullOrWhiteSpace(body) || body == "null"
                    ? new FeeStudentBundleDto()
                    : JsonSerializer.Deserialize<FeeStudentBundleDto>(body, JsonOptions) ?? new FeeStudentBundleDto();
                if (remote.Student is not null)
                {
                    await _offline.SaveAsync(url, body, cancellationToken);
                    return remote;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || OfflineApiStore.IsOffline(ex))
        {
            // server not reachable / not answering: the local copy below (flagged FromCache with its age)
        }

        // offline: use the FRESHER of this student's cached bundle and the school's cached unpaid list, and say how old
        var bundleUtc = await _offline.SnapshotPulledUtcAsync(url, cancellationToken);
        var unpaidUtc = await _offline.SnapshotPulledUtcAsync(OfflineApiStore.UnpaidAllKey, cancellationToken);
        FeeStudentBundleDto? result = null;
        DateTime? cachedUtc = null;
        if (bundleUtc is not null && (unpaidUtc is null || bundleUtc >= unpaidUtc))
        {
            result = await _offline.ReadAsync<FeeStudentBundleDto>(url, cancellationToken);
            cachedUtc = bundleUtc;
        }
        if (result?.Student is null)
        {
            result = await _offline.BundleFromLocalAsync(id ?? "", cancellationToken);
            cachedUtc = unpaidUtc;
        }
        if (result?.Student is null)
        {
            result = await _offline.ReadAsync<FeeStudentBundleDto>(url, cancellationToken);
            cachedUtc = bundleUtc;
        }
        result ??= new FeeStudentBundleDto();
        result.FromCache = true;
        result.CachedUtc = cachedUtc;
        result.LastFullPullUtc = unpaidUtc;
        return result;
    }

    public async Task<AccountsResult> CollectPaymentAsync(string accessToken, CollectPaymentRequest request, CancellationToken cancellationToken = default)
    {
        // one idempotency key per receipt BEFORE the first try: if the online POST times out after the server saved it,
        // the queued copy carries the same key and the server returns that receipt instead of making a second one
        if (request.ClientOpId is null || request.ClientOpId == Guid.Empty)
            request.ClientOpId = Guid.NewGuid();
        if (request.StudentID <= 0 || request.Items.Any(x => x.PayOrderID < 0))
        {
            var queued = await QueueWriteAsync("api/sync/accounts/collect", "accounts", request, cancellationToken);
            return new AccountsResult { Succeeded = true, Queued = true, Saved = 1, ReceiptNo = queued.ReceiptNo };
        }

        return await PostAccountsAsync(accessToken, "api/sync/accounts/collect", request, cancellationToken);
    }

    public async Task<AccountsResult> AddMorePayOrderAsync(string accessToken, AddMorePayOrderRequest request, CancellationToken cancellationToken = default)
    {
        if (request.StudentID <= 0 || request.StudentClassID <= 0)
        {
            await QueueWriteAsync("api/sync/accounts/add-more", "accounts", request, cancellationToken);
            return new AccountsResult { Succeeded = true, Queued = true, Saved = 1 };
        }

        return await PostAccountsAsync(accessToken, "api/sync/accounts/add-more", request, cancellationToken);
    }

    public Task<AccountsResult> SaveConcessionAsync(string accessToken, SaveConcessionRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/concession", request, cancellationToken);

    public async Task<ReceiptDetailDto?> GetMoneyReceiptAsync(string accessToken, string receiptNo, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/accounts/receipt?no={Uri.EscapeDataString(receiptNo ?? "")}";
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, url);
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http().SendAsync(message, cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return await _offline.ReadAsync<ReceiptDetailDto>(url, cancellationToken);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(body) || body == "null")
                return await _offline.ReadAsync<ReceiptDetailDto>(url, cancellationToken);
            await _offline.SaveAsync(url, body, cancellationToken);
            return System.Text.Json.JsonSerializer.Deserialize<ReceiptDetailDto>(body, JsonOptions);
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex) || ex is HttpRequestException)
        {
            if (ex is HttpRequestException http
                && http.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw;
            return await _offline.ReadAsync<ReceiptDetailDto>(url, cancellationToken);
        }
    }

    public Task<AccountsResult> UpdatePrintedReceiptAsync(string accessToken, PrintedReceiptRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/receipt/printed", request, cancellationToken);

    public Task<PaymentSmsSettingDto> GetPaymentSmsSettingAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<PaymentSmsSettingDto>(accessToken, "api/sync/accounts/sms", cancellationToken);

    public Task<AccountsResult> SavePaymentSmsSettingAsync(string accessToken, bool active, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/sms", new PaymentSmsSettingDto { Active = active }, cancellationToken);

    public Task<AccountsResult> SendReceiptSmsAsync(string accessToken, int moneyReceiptId, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, $"api/sync/accounts/receipt/{moneyReceiptId}/sms", new { }, cancellationToken);

    public Task<AccountsResult> UnpaidMoneyReceiptAsync(string accessToken, int moneyReceiptId, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, $"api/sync/accounts/receipt/{moneyReceiptId}/unpaid", new { }, cancellationToken);

    public Task<IReadOnlyList<ExtraIncomeCategoryDto>> GetExtraIncomeCategoriesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<ExtraIncomeCategoryDto>(accessToken, "api/sync/accounts/extra/categories", cancellationToken);

    public Task<AccountsResult> CreateExtraIncomeCategoryAsync(string accessToken, string name, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/extra/categories", new SaveExtraCategoryRequest { Name = name }, cancellationToken);

    public Task<AccountsResult> UpdateExtraIncomeCategoryAsync(string accessToken, int id, string name, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/extra/categories/update", new SaveExtraCategoryRequest { ExtraIncomeCategoryID = id, Name = name }, cancellationToken);

    public Task<AccountsResult> DeleteExtraIncomeCategoryAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, $"api/sync/accounts/extra/categories/{id}/delete", new { }, cancellationToken);

    public async Task<ExtraIncomeListDto> GetExtraIncomeAsync(string accessToken, int categoryId, DateTime? from, DateTime? to, string? receiptNo = null, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/accounts/extra?categoryId={categoryId}";
        if (from is not null) url += $"&from={from:yyyy-MM-dd}";
        if (to is not null) url += $"&to={to:yyyy-MM-dd}";
        if (!string.IsNullOrWhiteSpace(receiptNo)) url += $"&receiptNo={Uri.EscapeDataString(receiptNo.Trim())}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ExtraIncomeListDto>(JsonOptions, cancellationToken) ?? new ExtraIncomeListDto();
    }

    public Task<AccountsResult> CreateExtraIncomeAsync(string accessToken, SaveExtraIncomeRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/extra", request, cancellationToken);

    public Task<AccountsResult> UpdateExtraIncomeAsync(string accessToken, SaveExtraIncomeRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/extra/update", request, cancellationToken);

    public Task<AccountsResult> DeleteExtraIncomeAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, $"api/sync/accounts/extra/{id}/delete", new { }, cancellationToken);

    public async Task<ExtraIncomeDto?> GetExtraIncomeOneAsync(string accessToken, int id, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/accounts/extra/{id}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ExtraIncomeDto>(JsonOptions, cancellationToken);
    }

    public Task<IReadOnlyList<ExpenseCategoryDto>> GetExpenseCategoriesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<ExpenseCategoryDto>(accessToken, "api/sync/accounts/expense/categories", cancellationToken);

    public Task<AccountsResult> CreateExpenseCategoryAsync(string accessToken, string name, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/expense/categories", new SaveExpenseCategoryRequest { Name = name }, cancellationToken);

    public Task<AccountsResult> UpdateExpenseCategoryAsync(string accessToken, int id, string name, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/expense/categories/update", new SaveExpenseCategoryRequest { ExpenseCategoryID = id, Name = name }, cancellationToken);

    public Task<AccountsResult> DeleteExpenseCategoryAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, $"api/sync/accounts/expense/categories/{id}/delete", new { }, cancellationToken);

    public Task<IReadOnlyList<ExpenseSubCategoryDto>> GetExpenseSubCategoriesAsync(string accessToken, int categoryId, CancellationToken cancellationToken = default) =>
        GetListAsync<ExpenseSubCategoryDto>(accessToken, $"api/sync/accounts/expense/subcategories?categoryId={categoryId}", cancellationToken);

    public Task<AccountsResult> CreateExpenseSubCategoryAsync(string accessToken, int categoryId, string name, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/expense/subcategories", new SaveExpenseSubCategoryRequest { ExpenseCategoryID = categoryId, Name = name }, cancellationToken);

    public Task<AccountsResult> UpdateExpenseSubCategoryAsync(string accessToken, int id, string name, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/expense/subcategories/update", new SaveExpenseSubCategoryRequest { ExpenseSubCategoryID = id, Name = name }, cancellationToken);

    public Task<AccountsResult> DeleteExpenseSubCategoryAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, $"api/sync/accounts/expense/subcategories/{id}/delete", new { }, cancellationToken);

    public async Task<ExpenseListDto> GetExpenseAsync(string accessToken, int categoryId, int subCategoryId, DateTime? from, DateTime? to, string? receiptNo = null, int page = 1, int pageSize = 80, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/accounts/expense?categoryId={categoryId}&subCategoryId={subCategoryId}&page={page}&pageSize={pageSize}";
        if (from is not null) url += $"&from={from:yyyy-MM-dd}";
        if (to is not null) url += $"&to={to:yyyy-MM-dd}";
        if (!string.IsNullOrWhiteSpace(receiptNo)) url += $"&receiptNo={Uri.EscapeDataString(receiptNo.Trim())}";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ExpenseListDto>(JsonOptions, cancellationToken) ?? new ExpenseListDto();
    }

    public Task<AccountsResult> CreateExpenseAsync(string accessToken, SaveExpenseRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/expense", request, cancellationToken);

    public Task<AccountsResult> UpdateExpenseAsync(string accessToken, SaveExpenseRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/expense/update", request, cancellationToken);

    public Task<AccountsResult> DeleteExpenseAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, $"api/sync/accounts/expense/{id}/delete", new { }, cancellationToken);

    public Task<AccountsSummaryDto> GetAccountsSummaryAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<AccountsSummaryDto>(accessToken, "api/sync/accounts/reports/summary", cancellationToken);

    public Task<MonthBasedDto> GetMonthBasedReportAsync(string accessToken, DateTime? from, DateTime? to, int classId, string? roleIds, string? sectionId = null, bool students = false, bool money = true, CancellationToken cancellationToken = default) =>
        GetItemAsync<MonthBasedDto>(accessToken, $"api/sync/accounts/reports/month?classId={classId}&students={students}&money={money}{QDates(from, to)}{Q("roleIds", roleIds)}{Q("sectionId", sectionId)}", cancellationToken);

    public Task<IReadOnlyList<NameAmountDto>> GetMonthBasedRolesAsync(string accessToken, int classId, CancellationToken cancellationToken = default) =>
        GetListAsync<NameAmountDto>(accessToken, $"api/sync/accounts/reports/month-roles?classId={classId}", cancellationToken);

    public Task<IncomeExpenseReportDto> GetIncomeReportAsync(string accessToken, DateTime? from, DateTime? to, string? category, CancellationToken cancellationToken = default) =>
        GetItemAsync<IncomeExpenseReportDto>(accessToken, $"api/sync/accounts/reports/income?category={Uri.EscapeDataString(category ?? "%")}{QDates(from, to)}", cancellationToken);

    public Task<IncomeExpenseReportDto> GetExpenseReportAsync(string accessToken, DateTime? from, DateTime? to, string? category, CancellationToken cancellationToken = default) =>
        GetItemAsync<IncomeExpenseReportDto>(accessToken, $"api/sync/accounts/reports/expense?category={Uri.EscapeDataString(category ?? "%")}{QDates(from, to)}", cancellationToken);

    public Task<NetReportDto> GetNetReportAsync(string accessToken, DateTime? from, DateTime? to, CancellationToken cancellationToken = default) =>
        GetItemAsync<NetReportDto>(accessToken, $"api/sync/accounts/reports/net?{QDates(from, to).TrimStart('&')}", cancellationToken);

    public Task<CurrentDueDto> GetCurrentDueAsync(string accessToken, int classId, string? sectionId, string? roleId, string? id, CancellationToken cancellationToken = default) =>
        GetItemAsync<CurrentDueDto>(accessToken, $"api/sync/accounts/reports/due?classId={classId}{Q("sectionId", sectionId)}{Q("roleId", roleId)}{Q("id", id)}", cancellationToken);

    public Task<IReadOnlyList<NameAmountDto>> GetDueRolesAsync(string accessToken, int classId, CancellationToken cancellationToken = default) =>
        GetListAsync<NameAmountDto>(accessToken, $"api/sync/accounts/reports/due-roles?classId={classId}", cancellationToken);

    public Task<CurrentDueStudentDetailDto> GetDueDetailsAsync(string accessToken, string id, string? roleId, CancellationToken cancellationToken = default) =>
        GetItemAsync<CurrentDueStudentDetailDto>(accessToken, $"api/sync/accounts/reports/due-details?id={Uri.EscapeDataString(id ?? "")}{Q("roleId", roleId)}", cancellationToken);

    public Task<AccountsResult> SendDueSmsAsync(string accessToken, DueSmsRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/reports/due-sms", request, cancellationToken);

    public Task<PayorderReportDto> GetPayorderReportAsync(string accessToken, DateTime? from, DateTime? to, int roleId, CancellationToken cancellationToken = default) =>
        GetItemAsync<PayorderReportDto>(accessToken, $"api/sync/accounts/reports/payorder?roleId={roleId}{QDates(from, to)}", cancellationToken);

    public Task<PaidDetailsDto> GetPaidDetailsAsync(string accessToken, string? yearId, int classId, string? groupId, string? sectionId, DateTime? from, DateTime? to, int? receivedBy = null, CancellationToken cancellationToken = default) =>
        GetItemAsync<PaidDetailsDto>(accessToken, $"api/sync/accounts/reports/paid?classId={classId}{Q("yearId", yearId)}{Q("groupId", groupId)}{Q("sectionId", sectionId)}{QDates(from, to)}{Q("receivedBy", receivedBy?.ToString(System.Globalization.CultureInfo.InvariantCulture))}", cancellationToken);

    public Task<UserAccountsSummaryDto> GetUserAccountsSummaryAsync(string accessToken, DateTime? from, DateTime? to, CancellationToken cancellationToken = default) =>
        GetItemAsync<UserAccountsSummaryDto>(accessToken, $"api/sync/accounts/reports/user-summary?{QDates(from, to).TrimStart('&')}", cancellationToken);

    public Task<MyAccountsDto> GetMyAccountsAsync(string accessToken, int regId, DateTime? from, DateTime? to, CancellationToken cancellationToken = default) =>
        GetItemAsync<MyAccountsDto>(accessToken, $"api/sync/accounts/reports/my?regId={regId}{QDates(from, to)}", cancellationToken);

    public Task<BalanceRemainingDto> GetMyBalanceRemainingAsync(string accessToken, DateTime? from, DateTime? to, CancellationToken cancellationToken = default) =>
        GetItemAsync<BalanceRemainingDto>(accessToken, $"api/sync/accounts/reports/my/remaining?{QDates(from, to).TrimStart('&')}", cancellationToken);

    public Task<AccountsResult> SendMyBalanceOtpAsync(string accessToken, BalanceSubmitOtpRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/reports/my/submit-otp", request, cancellationToken);

    public Task<AccountsResult> SubmitMyBalanceAsync(string accessToken, BalanceSubmitRequest request, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, "api/sync/accounts/reports/my/submit", request, cancellationToken);

    public Task<IReadOnlyList<AccountDetailDto>> GetAccountDetailsAsync(string accessToken, string? accountId, DateTime? from, DateTime? to, CancellationToken cancellationToken = default) =>
        GetListAsync<AccountDetailDto>(accessToken, $"api/sync/accounts/reports/account?accountId={Uri.EscapeDataString(accountId ?? "%")}{QDates(from, to)}", cancellationToken);

    public Task<AccountsLogDto> GetAccountsLogAsync(string accessToken, DateTime? from, DateTime? to, CancellationToken cancellationToken = default) =>
        GetItemAsync<AccountsLogDto>(accessToken, $"api/sync/accounts/reports/log?{QDates(from, to).TrimStart('&')}", cancellationToken);

    public Task<IReadOnlyList<NameAmountDto>> GetReportIncomeCategoriesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<NameAmountDto>(accessToken, "api/sync/accounts/reports/income-categories", cancellationToken);

    public Task<IReadOnlyList<NameAmountDto>> GetReportExpenseCategoriesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<NameAmountDto>(accessToken, "api/sync/accounts/reports/expense-categories", cancellationToken);

    public Task<IReadOnlyList<NameAmountDto>> GetReportSectionsAsync(string accessToken, int classId, CancellationToken cancellationToken = default) =>
        GetListAsync<NameAmountDto>(accessToken, $"api/sync/accounts/reports/sections?classId={classId}", cancellationToken);

    public Task<IReadOnlyList<NameAmountDto>> GetReportGroupsAsync(string accessToken, int classId, CancellationToken cancellationToken = default) =>
        GetListAsync<NameAmountDto>(accessToken, $"api/sync/accounts/reports/groups?classId={classId}", cancellationToken);

    public Task<SessionFilterDto> GetSessionFiltersAsync(string accessToken, int yearId, int classId, string? roleId, string? kind, DateTime? from, DateTime? to, CancellationToken cancellationToken = default) =>
        GetItemAsync<SessionFilterDto>(accessToken, $"api/sync/accounts/reports/session/filters?yearId={yearId}&classId={classId}{Q("roleId", roleId)}{Q("kind", kind)}{QDates(from, to)}", cancellationToken);

    public Task<SessionClassReportDto> GetSessionClassReportAsync(string accessToken, int yearId, DateTime? from, DateTime? to, int classId, int roleId, CancellationToken cancellationToken = default) =>
        GetItemAsync<SessionClassReportDto>(accessToken, $"api/sync/accounts/reports/session/class?yearId={yearId}&classId={classId}&roleId={roleId}{QDates(from, to)}", cancellationToken);

    public Task<SessionStudentReportDto> GetSessionStudentsAsync(string accessToken, int yearId, int classId, string? sectionId, string? roleId, DateTime? from, DateTime? to, CancellationToken cancellationToken = default) =>
        GetItemAsync<SessionStudentReportDto>(accessToken, $"api/sync/accounts/reports/session/students?yearId={yearId}&classId={classId}{Q("sectionId", sectionId)}{Q("roleId", roleId)}{QDates(from, to)}", cancellationToken);

    public Task<SessionStudentReportDto> GetSessionPaidAsync(string accessToken, int yearId, int classId, string? sectionId, string? roleId, string? payFor, DateTime? from, DateTime? to, CancellationToken cancellationToken = default) =>
        GetItemAsync<SessionStudentReportDto>(accessToken, $"api/sync/accounts/reports/session/paid?yearId={yearId}&classId={classId}{Q("sectionId", sectionId)}{Q("roleId", roleId)}{Q("payFor", payFor)}{QDates(from, to)}", cancellationToken);

    public Task<SessionStudentReportDto> GetSessionDueAsync(string accessToken, int yearId, int classId, string? sectionId, string? roleId, string? payFor, DateTime? from, DateTime? to, CancellationToken cancellationToken = default) =>
        GetItemAsync<SessionStudentReportDto>(accessToken, $"api/sync/accounts/reports/session/due?yearId={yearId}&classId={classId}{Q("sectionId", sectionId)}{Q("roleId", roleId)}{Q("payFor", payFor)}{QDates(from, to)}", cancellationToken);

    public Task<SessionStudentReportDto> GetSessionConcessionAsync(string accessToken, int yearId, int classId, string? sectionId, string? roleId, DateTime? from, DateTime? to, CancellationToken cancellationToken = default) =>
        GetItemAsync<SessionStudentReportDto>(accessToken, $"api/sync/accounts/reports/session/concession?yearId={yearId}&classId={classId}{Q("sectionId", sectionId)}{Q("roleId", roleId)}{QDates(from, to)}", cancellationToken);

    public Task<SessionPaidDueDto> GetSessionPaidDueAsync(string accessToken, string? status, string? classId, string? sectionId, string? roleId, string? payFor, DateTime? from, DateTime? to, int page = 1, int pageSize = 25, CancellationToken cancellationToken = default) =>
        GetItemAsync<SessionPaidDueDto>(accessToken, $"api/sync/accounts/reports/session/paid-due?{QDates(from, to).TrimStart('&')}{Q("status", status)}{Q("classId", classId)}{Q("sectionId", sectionId)}{Q("roleId", roleId)}{Q("payFor", payFor)}&page={page}&pageSize={pageSize}", cancellationToken);

    public Task<DashboardOverviewDto> GetDashboardOverviewAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<DashboardOverviewDto>(accessToken, "api/sync/dashboard/overview", cancellationToken);

    public Task<DashboardOverviewDto?> PeekDashboardOverviewAsync(CancellationToken cancellationToken = default) =>
        _offline.ReadAsync<DashboardOverviewDto>("api/sync/dashboard/overview", cancellationToken);

    public Task<SmsResult> SendBirthdaySmsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        PostSmsAsync(accessToken, "api/sync/dashboard/birthday-sms", new { }, cancellationToken);

    public Task<StudentPortalDashboardDto> GetStudentPortalDashboardAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<StudentPortalDashboardDto>(accessToken, "api/sync/student-portal/dashboard", cancellationToken);

    public Task<StudentPortalDashboardDto?> PeekStudentPortalDashboardAsync(CancellationToken cancellationToken = default) =>
        _offline.ReadAsync<StudentPortalDashboardDto>("api/sync/student-portal/dashboard", cancellationToken);

    public Task<StudentPortalDetailsDto> GetStudentPortalDetailsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<StudentPortalDetailsDto>(accessToken, "api/sync/student-portal/details", cancellationToken);

    public Task<IReadOnlyList<EducationYearDto>> GetStudentPortalSessionsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<EducationYearDto>(accessToken, "api/sync/student-portal/sessions", cancellationToken);

    public Task<StudentPortalAttendanceDto> GetStudentPortalAttendanceAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<StudentPortalAttendanceDto>(accessToken, "api/sync/student-portal/attendance", cancellationToken);

    public Task<IReadOnlyList<StudentPortalSmsDto>> GetStudentPortalSmsAsync(
        string accessToken, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default)
    {
        var qs = "api/sync/student-portal/sms";
        var parts = new List<string>();
        if (from is DateTime f) parts.Add($"from={Uri.EscapeDataString(f.ToString("yyyy-MM-dd"))}");
        if (to is DateTime t) parts.Add($"to={Uri.EscapeDataString(t.ToString("yyyy-MM-dd"))}");
        if (parts.Count > 0) qs += "?" + string.Join("&", parts);
        return GetListAsync<StudentPortalSmsDto>(accessToken, qs, cancellationToken);
    }

    public Task<StudentPortalAccountsBundleDto> GetStudentPortalAccountsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<StudentPortalAccountsBundleDto>(accessToken, "api/sync/student-portal/accounts", cancellationToken);

    public Task<IReadOnlyList<StudentPortalReceiptLineDto>> GetStudentPortalReceiptAsync(string accessToken, int moneyReceiptId, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentPortalReceiptLineDto>(accessToken, $"api/sync/student-portal/accounts/receipt/{moneyReceiptId}", cancellationToken);

    public async Task<StudentPortalPayStartResult> StartStudentPortalPayAsync(string accessToken, StudentPortalPayStartRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/student-portal/accounts/pay")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new StudentPortalPayStartResult { Error = ExtractApiError(body) ?? "stu.payFailed" };
        return JsonSerializer.Deserialize<StudentPortalPayStartResult>(body, JsonOptions)
               ?? new StudentPortalPayStartResult { Error = "stu.payFailed" };
    }

    public Task<IReadOnlyList<StudentPortalNoticeDto>> GetStudentPortalNoticesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentPortalNoticeDto>(accessToken, "api/sync/student-portal/notices", cancellationToken);

    public Task<IReadOnlyList<StudentPortalExamDto>> GetStudentPortalExamsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentPortalExamDto>(accessToken, "api/sync/student-portal/exams", cancellationToken);

    public Task<IReadOnlyList<StudentPortalExamSubjectDto>> GetStudentPortalExamSubjectsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentPortalExamSubjectDto>(accessToken, "api/sync/student-portal/exams/subjects", cancellationToken);

    public Task<IReadOnlyList<StudentPortalExamDto>> GetStudentPortalCumulativeAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentPortalExamDto>(accessToken, "api/sync/student-portal/cumulative", cancellationToken);

    public Task<IReadOnlyList<StudentPortalExamSubjectDto>> GetStudentPortalCumulativeSubjectsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentPortalExamSubjectDto>(accessToken, "api/sync/student-portal/cumulative/subjects", cancellationToken);

    public Task<IReadOnlyList<StudentPortalPeriodDto>> GetStudentPortalRoutineAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentPortalPeriodDto>(accessToken, "api/sync/student-portal/routine", cancellationToken);

    public Task<IReadOnlyList<StudentPortalExamDto>> GetStudentPortalUpcomingExamsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentPortalExamDto>(accessToken, "api/sync/student-portal/upcoming-exams", cancellationToken);

    public Task<IReadOnlyList<StudentPortalFaultReportDto>> GetStudentPortalReportAsync(
        string accessToken, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default)
    {
        var qs = "api/sync/student-portal/report";
        var parts = new List<string>();
        if (from is DateTime f) parts.Add($"from={Uri.EscapeDataString(f.ToString("yyyy-MM-dd"))}");
        if (to is DateTime t) parts.Add($"to={Uri.EscapeDataString(t.ToString("yyyy-MM-dd"))}");
        if (parts.Count > 0) qs += "?" + string.Join("&", parts);
        return GetListAsync<StudentPortalFaultReportDto>(accessToken, qs, cancellationToken);
    }

    public Task<StudentPortalInboxReadsDto> GetStudentPortalInboxReadsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<StudentPortalInboxReadsDto>(accessToken, "api/sync/student-portal/inbox-reads", cancellationToken);

    public async Task<StudentPortalInboxReadsDto> SaveStudentPortalInboxReadsAsync(
        string accessToken, StudentPortalInboxReadsDto reads, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Put, "api/sync/student-portal/inbox-reads")
        {
            Content = JsonContent.Create(reads)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            return reads;
        return JsonSerializer.Deserialize<StudentPortalInboxReadsDto>(body, JsonOptions) ?? reads;
    }

    public Task<IReadOnlyList<StudentFeedbackRecipientDto>> GetStudentFeedbackRecipientsAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentFeedbackRecipientDto>(accessToken, "api/sync/student-portal/feedback/recipients", cancellationToken);

    public Task<IReadOnlyList<StudentFeedbackItemDto>> GetStudentFeedbackAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentFeedbackItemDto>(accessToken, "api/sync/student-portal/feedback", cancellationToken);

    public async Task<StudentFeedbackResult> SubmitStudentFeedbackAsync(
        string accessToken, SubmitStudentFeedbackRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/student-portal/feedback")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new StudentFeedbackResult { Error = ExtractApiError(body) ?? "fb.failed" };
        return JsonSerializer.Deserialize<StudentFeedbackResult>(body, JsonOptions)
               ?? new StudentFeedbackResult { Error = "fb.failed" };
    }

    public Task RemoveSnapshotAsync(string key, CancellationToken cancellationToken = default) =>
        _offline.RemoveSnapshotAsync(key, cancellationToken);

    public async Task<IReadOnlyList<StudentFeedbackItemDto>> GetOfficeFeedbackAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        const string url = "api/sync/feedback";
        // Drop empty stale snapshots so main-admin never keeps a blank inbox after a failed earlier load.
        var stale = await _offline.ReadAsync<List<StudentFeedbackItemDto>>(url, cancellationToken);
        if (stale is { Count: 0 })
            await _offline.RemoveSnapshotAsync(url, cancellationToken);

        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, url);
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http().SendAsync(message, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    ExtractApiError(body) ?? $"Response status code does not indicate success: {(int)response.StatusCode} ({response.ReasonPhrase}).",
                    null,
                    response.StatusCode);
            }

            var listBody = string.IsNullOrWhiteSpace(body) ? "[]" : body;
            _ = Task.Run(async () =>
            {
                try { await _offline.SaveAsync(url, listBody, CancellationToken.None); }
                catch { }
            });
            var list = JsonSerializer.Deserialize<List<StudentFeedbackItemDto>>(string.IsNullOrWhiteSpace(body) ? "[]" : body, JsonOptions) ?? [];
            // Surface API diagnostics when main-admin inbox is blank.
            if (list.Count == 0
                && response.Headers.TryGetValues("X-Feedback-Count", out var counts))
            {
                var count = counts.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(count) && count != "0")
                    throw new InvalidOperationException($"feedback.mismatch:{count}");
            }
            return list;
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex) || ex is HttpRequestException)
        {
            if (ex is HttpRequestException http
                && http.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw;
            var cached = await _offline.ReadAsync<List<StudentFeedbackItemDto>>(url, cancellationToken);
            if (cached is { Count: > 0 })
                return cached;
            throw;
        }
    }

    public Task<IReadOnlyList<StudentFeedbackRecipientDto>> GetOfficeFeedbackRecipientsAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentFeedbackRecipientDto>(accessToken, "api/sync/feedback/recipients", cancellationToken);

    public Task<StudentFeedbackUnreadDto> GetOfficeFeedbackUnreadAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<StudentFeedbackUnreadDto>(accessToken, "api/sync/feedback/unread", cancellationToken);

    public Task<StudentFeedbackResult> SetOfficeFeedbackStatusAsync(
        string accessToken, int feedbackId, string status, CancellationToken cancellationToken = default) =>
        SendOfficeFeedbackAsync(accessToken, HttpMethod.Put, $"api/sync/feedback/{feedbackId}/status",
            new StudentFeedbackStatusRequest { Status = status }, cancellationToken);

    public Task<StudentFeedbackResult> AssignOfficeFeedbackAsync(
        string accessToken, int feedbackId, int toRegistrationId, CancellationToken cancellationToken = default) =>
        SendOfficeFeedbackAsync(accessToken, HttpMethod.Put, $"api/sync/feedback/{feedbackId}/assign",
            new AssignStudentFeedbackRequest { ToRegistrationID = toRegistrationId }, cancellationToken);

    public async Task<StudentFeedbackResult> MarkOfficeFeedbackReadAsync(
        string accessToken, int feedbackId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Put, $"api/sync/feedback/{feedbackId}/read");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new StudentFeedbackResult { Error = ExtractApiError(body) ?? "fb.failed" };
        return JsonSerializer.Deserialize<StudentFeedbackResult>(body, JsonOptions)
               ?? new StudentFeedbackResult { Succeeded = true, FeedbackID = feedbackId };
    }

    public async Task<StudentFeedbackResult> MarkOfficeFeedbackReadAllAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Put, "api/sync/feedback/read-all");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new StudentFeedbackResult { Error = ExtractApiError(body) ?? "fb.failed" };
        return JsonSerializer.Deserialize<StudentFeedbackResult>(body, JsonOptions)
               ?? new StudentFeedbackResult { Succeeded = true };
    }

    public Task<StudentFeedbackResult> ReplyOfficeFeedbackAsync(
        string accessToken, int feedbackId, string body, CancellationToken cancellationToken = default) =>
        SendOfficeFeedbackAsync(accessToken, HttpMethod.Post, $"api/sync/feedback/{feedbackId}/reply",
            new StudentFeedbackReplyRequest { Body = body }, cancellationToken);

    public Task<StudentFeedbackResult> ReplyStudentFeedbackAsync(
        string accessToken, int feedbackId, string body, CancellationToken cancellationToken = default) =>
        SendOfficeFeedbackAsync(accessToken, HttpMethod.Post, $"api/sync/student-portal/feedback/{feedbackId}/reply",
            new StudentFeedbackReplyRequest { Body = body }, cancellationToken);

    public Task<StudentFeedbackResult> MarkOfficeFeedbackRepliesReadAsync(
        string accessToken, int feedbackId, CancellationToken cancellationToken = default) =>
        SendOfficeFeedbackAsync(accessToken, HttpMethod.Put, $"api/sync/feedback/{feedbackId}/replies/read",
            new { }, cancellationToken);

    public Task<StudentFeedbackResult> MarkStudentFeedbackRepliesReadAsync(
        string accessToken, int feedbackId, CancellationToken cancellationToken = default) =>
        SendOfficeFeedbackAsync(accessToken, HttpMethod.Put, $"api/sync/student-portal/feedback/{feedbackId}/replies/read",
            new { }, cancellationToken);

    private async Task<StudentFeedbackResult> SendOfficeFeedbackAsync<T>(
        string accessToken, HttpMethod method, string url, T body, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(method, url)
        {
            Content = JsonContent.Create(body)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            return new StudentFeedbackResult { Error = ExtractApiError(text) ?? "fb.failed" };
        return JsonSerializer.Deserialize<StudentFeedbackResult>(text, JsonOptions)
               ?? new StudentFeedbackResult { Succeeded = true };
    }

    public Task<TeacherPortalDashboardDto> GetTeacherPortalDashboardAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<TeacherPortalDashboardDto>(accessToken, "api/sync/teacher-portal/dashboard", cancellationToken);

    public Task<TeacherPortalDashboardDto?> PeekTeacherPortalDashboardAsync(CancellationToken cancellationToken = default) =>
        _offline.ReadAsync<TeacherPortalDashboardDto>("api/sync/teacher-portal/dashboard", cancellationToken);

    public Task<TeacherPortalDetailsDto> GetTeacherPortalDetailsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<TeacherPortalDetailsDto>(accessToken, "api/sync/teacher-portal/details", cancellationToken);

    public Task<IReadOnlyList<EducationYearDto>> GetTeacherPortalSessionsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<EducationYearDto>(accessToken, "api/sync/teacher-portal/sessions", cancellationToken);

    public Task<StudentPortalAttendanceDto> GetTeacherPortalAttendanceAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<StudentPortalAttendanceDto>(accessToken, "api/sync/teacher-portal/attendance", cancellationToken);

    public Task<IReadOnlyList<TeacherPortalPeriodDto>> GetTeacherPortalRoutineAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<TeacherPortalPeriodDto>(accessToken, "api/sync/teacher-portal/routine", cancellationToken);

    public Task<IReadOnlyList<TeacherPortalSubjectDto>> GetTeacherPortalSubjectsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<TeacherPortalSubjectDto>(accessToken, "api/sync/teacher-portal/subjects", cancellationToken);

    public Task<IReadOnlyList<ExamNameDto>> GetTeacherPortalExamsAsync(string accessToken, int classId, CancellationToken cancellationToken = default) =>
        GetListAsync<ExamNameDto>(accessToken, $"api/sync/teacher-portal/exams?classId={classId}", cancellationToken);

    public Task<IReadOnlyList<SubExamDto>> GetTeacherPortalSubExamsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<SubExamDto>(accessToken, "api/sync/teacher-portal/sub-exams", cancellationToken);

    public Task<ExamFilterDto> GetTeacherPortalMarksFiltersAsync(string accessToken, int examId = 0, int classId = 0, int subjectId = 0, string? groupId = null, string? sectionId = null, string? shiftId = null, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/teacher-portal/marks-filters?examId={examId}&classId={classId}&subjectId={subjectId}";
        if (!string.IsNullOrWhiteSpace(groupId))
            url += $"&groupId={Uri.EscapeDataString(groupId)}";
        if (!string.IsNullOrWhiteSpace(sectionId))
            url += $"&sectionId={Uri.EscapeDataString(sectionId)}";
        if (!string.IsNullOrWhiteSpace(shiftId))
            url += $"&shiftId={Uri.EscapeDataString(shiftId)}";
        return GetItemAsync<ExamFilterDto>(accessToken, url, cancellationToken);
    }

    public Task<InputSheetDto> GetTeacherPortalMarksAsync(string accessToken, int examId, int classId, int subjectId, int subExamId, string? groupId = null, string? sectionId = null, string? shiftId = null, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/teacher-portal/marks?examId={examId}&classId={classId}&subjectId={subjectId}&subExamId={subExamId}";
        if (!string.IsNullOrWhiteSpace(groupId))
            url += $"&groupId={Uri.EscapeDataString(groupId)}";
        if (!string.IsNullOrWhiteSpace(sectionId))
            url += $"&sectionId={Uri.EscapeDataString(sectionId)}";
        if (!string.IsNullOrWhiteSpace(shiftId))
            url += $"&shiftId={Uri.EscapeDataString(shiftId)}";
        return GetItemAsync<InputSheetDto>(accessToken, url, cancellationToken);
    }

    public Task<ExamResult> SaveTeacherPortalMarksAsync(string accessToken, SaveInputMarksRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, "api/sync/teacher-portal/marks", request, cancellationToken);

    public Task<IReadOnlyList<TeacherPortalStudentHitDto>> SearchTeacherPortalStudentsAsync(string accessToken, string query, CancellationToken cancellationToken = default) =>
        GetListAsync<TeacherPortalStudentHitDto>(accessToken, $"api/sync/teacher-portal/students?q={Uri.EscapeDataString(query ?? "")}", cancellationToken);

    public Task<StudentPhotoDto> GetTeacherPortalStudentPhotoAsync(string accessToken, string studentCode, CancellationToken cancellationToken = default) =>
        GetItemAsync<StudentPhotoDto>(accessToken, $"api/sync/teacher-portal/students/photo?student={Uri.EscapeDataString(studentCode ?? "")}", cancellationToken);

    public Task<IReadOnlyList<StudentPortalFaultReportDto>> GetTeacherPortalReportsAsync(string accessToken, string? studentCode = null, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(studentCode))
            parts.Add("student=" + Uri.EscapeDataString(studentCode.Trim()));
        if (from is DateTime f) parts.Add($"from={Uri.EscapeDataString(f.ToString("yyyy-MM-dd"))}");
        if (to is DateTime t) parts.Add($"to={Uri.EscapeDataString(t.ToString("yyyy-MM-dd"))}");
        var url = "api/sync/teacher-portal/reports";
        if (parts.Count > 0) url += "?" + string.Join("&", parts);
        return GetListAsync<StudentPortalFaultReportDto>(accessToken, url, cancellationToken);
    }

    public Task<StudentInfoResult> SaveTeacherPortalReportAsync(string accessToken, SaveStudentFaultReportRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/teacher-portal/reports", request, cancellationToken);

    public Task<StudentInfoResult> SaveTeacherPortalReportsBulkAsync(string accessToken, SaveStudentFaultReportsBulkRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/teacher-portal/reports/bulk", request, cancellationToken);

    public async Task<StudentInfoResult> UpdateTeacherPortalReportAsync(string accessToken, UpdateStudentFaultReportRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Put, "api/sync/teacher-portal/reports")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadFaultInfoResultAsync(response, cancellationToken);
    }

    public async Task<StudentInfoResult> DeleteTeacherPortalReportAsync(string accessToken, int studentFaultId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Delete, $"api/sync/teacher-portal/reports/{studentFaultId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadFaultInfoResultAsync(response, cancellationToken);
    }

    public Task<IReadOnlyList<NoticeDto>> GetTeacherPortalNoticesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<NoticeDto>(accessToken, "api/sync/teacher-portal/notices", cancellationToken);

    public Task<StudentInfoResult> SaveTeacherPortalNoticeAsync(string accessToken, SaveNoticeRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/teacher-portal/notices", request, cancellationToken);

    public Task<IReadOnlyList<TeacherPortalOptionDto>> GetTeacherPortalClassesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<TeacherPortalOptionDto>(accessToken, "api/sync/teacher-portal/classes", cancellationToken);

    public Task<TeacherPortalAttendanceMetaDto> GetTeacherPortalStudentAttendanceMetaAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<TeacherPortalAttendanceMetaDto>(accessToken, "api/sync/teacher-portal/student-attendance/meta", cancellationToken);

    public Task<IReadOnlyList<StudentManualRowDto>> GetTeacherPortalStudentAttendanceAsync(string accessToken, int scheduleId, int classId, DateTime date, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentManualRowDto>(accessToken, $"api/sync/teacher-portal/student-attendance?scheduleId={scheduleId}&classId={classId}&date={Uri.EscapeDataString(date.ToString("yyyy-MM-dd"))}", cancellationToken);

    public Task<AttendanceResult> SaveTeacherPortalStudentAttendanceAsync(string accessToken, SaveStudentManualRequest request, CancellationToken cancellationToken = default) =>
        PostAttendanceAsync(accessToken, "api/sync/teacher-portal/student-attendance", request, cancellationToken);

    public Task<TeacherPortalCvDto> GetTeacherPortalCvAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<TeacherPortalCvDto>(accessToken, "api/sync/teacher-portal/cv", cancellationToken);

    public Task<StudentInfoResult> AddTeacherPortalCvObjectiveAsync(string accessToken, TeacherPortalCvTextRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/teacher-portal/cv/objective", request, cancellationToken);

    public Task<StudentInfoResult> AddTeacherPortalCvEducationAsync(string accessToken, TeacherPortalCvEducationRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/teacher-portal/cv/education", request, cancellationToken);

    public Task<StudentInfoResult> AddTeacherPortalCvJobAsync(string accessToken, TeacherPortalCvJobRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/teacher-portal/cv/job", request, cancellationToken);

    public Task<StudentInfoResult> AddTeacherPortalCvSkillAsync(string accessToken, TeacherPortalCvSkillRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/teacher-portal/cv/skill", request, cancellationToken);

    public Task<StudentInfoResult> AddTeacherPortalCvLanguageAsync(string accessToken, TeacherPortalCvLanguageRequest request, CancellationToken cancellationToken = default) =>
        PostStudentInfoAsync(accessToken, "api/sync/teacher-portal/cv/language", request, cancellationToken);

    public async Task<StudentInfoResult> DeleteTeacherPortalCvAsync(string accessToken, string kind, int id, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Delete, $"api/sync/teacher-portal/cv/{Uri.EscapeDataString(kind)}/{id}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadStudentInfoResultAsync(response, cancellationToken);
    }

    public Task<IReadOnlyList<StudentFeedbackItemDto>> GetTeacherFeedbackAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<StudentFeedbackItemDto>(accessToken, "api/sync/teacher-portal/feedback", cancellationToken);

    public Task<StudentFeedbackUnreadDto> GetTeacherFeedbackUnreadAsync(
        string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<StudentFeedbackUnreadDto>(accessToken, "api/sync/teacher-portal/feedback/unread", cancellationToken);

    public Task<StudentFeedbackResult> SetTeacherFeedbackStatusAsync(
        string accessToken, int feedbackId, string status, CancellationToken cancellationToken = default) =>
        SendOfficeFeedbackAsync(accessToken, HttpMethod.Put, $"api/sync/teacher-portal/feedback/{feedbackId}/status",
            new StudentFeedbackStatusRequest { Status = status }, cancellationToken);

    public Task<StudentFeedbackResult> MarkTeacherFeedbackReadAsync(
        string accessToken, int feedbackId, CancellationToken cancellationToken = default) =>
        SendOfficeFeedbackAsync(accessToken, HttpMethod.Put, $"api/sync/teacher-portal/feedback/{feedbackId}/read",
            new { }, cancellationToken);

    public Task<StudentFeedbackResult> ReplyTeacherFeedbackAsync(
        string accessToken, int feedbackId, string body, CancellationToken cancellationToken = default) =>
        SendOfficeFeedbackAsync(accessToken, HttpMethod.Post, $"api/sync/teacher-portal/feedback/{feedbackId}/reply",
            new StudentFeedbackReplyRequest { Body = body }, cancellationToken);

    public Task<StudentFeedbackResult> MarkTeacherFeedbackRepliesReadAsync(
        string accessToken, int feedbackId, CancellationToken cancellationToken = default) =>
        SendOfficeFeedbackAsync(accessToken, HttpMethod.Put, $"api/sync/teacher-portal/feedback/{feedbackId}/replies/read",
            new { }, cancellationToken);

    public async Task<ExamFilterDto> GetExamFiltersAsync(string accessToken, string? kind, int classId = 0, int examId = 0, string? groupId = null, string? sectionId = null, string? shiftId = null, int subjectId = 0, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/exam/filters?kind={Uri.EscapeDataString(kind ?? "")}&classId={classId}&examId={examId}&subjectId={subjectId}{Q("groupId", groupId)}{Q("sectionId", sectionId)}{Q("shiftId", shiftId)}";
        try
        {
            var remote = await GetItemAsync<ExamFilterDto>(accessToken, url, cancellationToken);
            if (remote.Exams.Count > 0 && remote.Classes.Count > 0 && (classId <= 0 || remote.Subjects.Count > 0 || remote.Groups.Count > 0 || remote.Sections.Count > 0))
                return remote;
            var local = await _offline.ExamFiltersFromLocalAsync(kind, classId, examId, groupId, sectionId, shiftId, subjectId, cancellationToken);
            MergeExamFilter(remote, local);
            return remote;
        }
        catch (Exception ex) when (IsOfflineRead(ex))
        {
            return await _offline.ExamFiltersFromLocalAsync(kind, classId, examId, groupId, sectionId, shiftId, subjectId, cancellationToken);
        }
    }

    public async Task<IReadOnlyList<ExamNameDto>> GetExamNamesAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        try
        {
            return await GetListAsync<ExamNameDto>(accessToken, "api/sync/exam/names", cancellationToken);
        }
        catch (Exception ex) when (IsOfflineRead(ex))
        {
            return [];
        }
    }

    public Task<ExamResult> CreateExamNameAsync(string accessToken, SaveExamNameRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, "api/sync/exam/names", request, cancellationToken);

    public Task<ExamResult> UpdateExamNameAsync(string accessToken, int examId, SaveExamNameRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, $"api/sync/exam/names/{examId}", request, cancellationToken);

    public Task<ExamResult> DeleteExamNameAsync(string accessToken, int examId, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, $"api/sync/exam/names/{examId}/delete", new { }, cancellationToken);

    public async Task<IReadOnlyList<SubExamDto>> GetSubExamsAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        try
        {
            return await GetListAsync<SubExamDto>(accessToken, "api/sync/exam/sub-exams", cancellationToken);
        }
        catch (Exception ex) when (IsOfflineRead(ex))
        {
            return [];
        }
    }

    public Task<ExamResult> CreateSubExamAsync(string accessToken, SaveSubExamRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, "api/sync/exam/sub-exams", request, cancellationToken);

    public Task<ExamResult> UpdateSubExamAsync(string accessToken, int id, SaveSubExamRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, $"api/sync/exam/sub-exams/{id}", request, cancellationToken);

    public Task<ExamResult> DeleteSubExamAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, $"api/sync/exam/sub-exams/{id}/delete", new { }, cancellationToken);

    public Task<IReadOnlyList<GradeSystemDto>> GetExamGradingAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<GradeSystemDto>(accessToken, "api/sync/exam/grading", cancellationToken);

    public Task<ExamResult> CreateExamGradingAsync(string accessToken, SaveGradeSystemRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, "api/sync/exam/grading", request, cancellationToken);

    public Task<ExamResult> RenameExamGradingAsync(string accessToken, int id, SaveGradeSystemRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, $"api/sync/exam/grading/{id}", request, cancellationToken);

    public Task<ExamResult> UpdateExamGradeCommentAsync(string accessToken, int gradingId, SaveGradeCommentRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, $"api/sync/exam/grading/{gradingId}/comment", request, cancellationToken);

    public Task<ExamResult> DeleteExamGradingAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, $"api/sync/exam/grading/{id}/delete", new { }, cancellationToken);

    public Task<IReadOnlyList<PassMarkRowDto>> GetExamPassMarksAsync(string accessToken, int classId, int examId, int subExamId, CancellationToken cancellationToken = default) =>
        GetListAsync<PassMarkRowDto>(accessToken, $"api/sync/exam/pass-marks?classId={classId}&examId={examId}&subExamId={subExamId}", cancellationToken);

    public Task<ExamResult> SaveExamPassMarksAsync(string accessToken, SavePassMarksRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, "api/sync/exam/pass-marks", request, cancellationToken);

    public async Task<DistSheetDto> GetExamDistributionAsync(string accessToken, int classId, int examId, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/exam/distribution?classId={classId}&examId={examId}";
        try
        {
            var remote = await GetItemAsync<DistSheetDto>(accessToken, url, cancellationToken);
            if (remote.Subjects.Count > 0 || remote.Grades.Count > 0)
                return remote;
        }
        catch (Exception ex) when (IsOfflineRead(ex))
        {
        }

        return await _offline.DistributionFromLocalAsync(classId, examId, cancellationToken);
    }

    public Task<ExamResult> SaveExamDistributionAsync(string accessToken, SaveDistributionRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, "api/sync/exam/distribution", request, cancellationToken);

    public Task<ExamResult> CopyExamDistributionAsync(string accessToken, CopyDistributionRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, "api/sync/exam/distribution/copy", request, cancellationToken);

    public async Task<CollectPaperDto> GetExamCollectPaperAsync(string accessToken, int examId, int classId, int subjectId, string? groupId, string? sectionId, string? shiftId, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/exam/collect-paper?examId={examId}&classId={classId}&subjectId={subjectId}{Q("groupId", groupId)}{Q("sectionId", sectionId)}{Q("shiftId", shiftId)}";
        try
        {
            var remote = await GetItemAsync<CollectPaperDto>(accessToken, url, cancellationToken);
            if (remote.Students.Count > 0)
                return remote;
        }
        catch (Exception ex) when (IsOfflineRead(ex))
        {
        }

        return await _offline.CollectPaperFromLocalAsync(examId, classId, subjectId, groupId, sectionId, shiftId, cancellationToken);
    }

    public async Task<InputSheetDto> GetExamInputSheetAsync(string accessToken, int examId, int classId, int subjectId, int subExamId, string? groupId, string? sectionId, string? shiftId, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/exam/input?examId={examId}&classId={classId}&subjectId={subjectId}&subExamId={subExamId}{Q("groupId", groupId)}{Q("sectionId", sectionId)}{Q("shiftId", shiftId)}";
        try
        {
            var remote = await GetItemAsync<InputSheetDto>(accessToken, url, cancellationToken);
            if (remote.Students.Count > 0)
                return remote;
        }
        catch (Exception ex) when (IsOfflineRead(ex))
        {
        }

        return await _offline.InputSheetFromLocalAsync(examId, classId, subjectId, subExamId, groupId, sectionId, shiftId, cancellationToken);
    }

    public Task<ExamResult> SaveExamInputMarksAsync(string accessToken, SaveInputMarksRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, "api/sync/exam/input", request, cancellationToken);

    public Task<IReadOnlyList<MarksCheckRowDto>> GetExamMarksCheckAsync(string accessToken, int classId, int examId, CancellationToken cancellationToken = default) =>
        GetListAsync<MarksCheckRowDto>(accessToken, $"api/sync/exam/marks-check?classId={classId}&examId={examId}", cancellationToken);

    public Task<IReadOnlyList<ExamControlRowDto>> GetExamControlAsync(string accessToken, int examId, bool cumulative, CancellationToken cancellationToken = default) =>
        GetListAsync<ExamControlRowDto>(accessToken, $"api/sync/exam/control?examId={examId}&cumulative={cumulative}", cancellationToken);

    public Task<ExamResult> SaveExamControlAsync(string accessToken, SaveExamControlRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, "api/sync/exam/control", request, cancellationToken);

    public Task<ExamPublishSettingDto> GetExamPublishSettingAsync(string accessToken, int classId, int examId, CancellationToken cancellationToken = default) =>
        GetItemAsync<ExamPublishSettingDto>(accessToken, $"api/sync/exam/publish?classId={classId}&examId={examId}", cancellationToken);

    public Task<ExamResult> PublishExamResultAsync(string accessToken, ExamPublishRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, "api/sync/exam/publish", request, cancellationToken);

    public Task<ExamResult> DeleteExamResultAsync(string accessToken, ExamDeleteResultRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, "api/sync/exam/delete-result", request, cancellationToken);

    public Task<ExamMeritListDto> GetExamMeritAsync(string accessToken, int classId, int examId, string? groupId, string? sectionId, string? shiftId, string? passStatus, CancellationToken cancellationToken = default) =>
        GetItemAsync<ExamMeritListDto>(accessToken, $"api/sync/exam/merit?classId={classId}&examId={examId}{Q("groupId", groupId)}{Q("sectionId", sectionId)}{Q("shiftId", shiftId)}{Q("passStatus", passStatus)}", cancellationToken);

    public Task<SmsResult> SendExamMeritSmsAsync(string accessToken, ExamMeritSmsRequest request, CancellationToken cancellationToken = default) =>
        PostSmsAsync(accessToken, "api/sync/exam/merit/sms", request, cancellationToken);

    public Task<ExamMeritPushResult> SendExamMeritPushAsync(string accessToken, ExamMeritSmsRequest request, CancellationToken cancellationToken = default) =>
        PostForAsync<ExamMeritSmsRequest, ExamMeritPushResult>(accessToken, "api/sync/exam/merit/push", request, cancellationToken);

    public Task<SmsResult> SendExamCumulativeMeritSmsAsync(string accessToken, ExamMeritSmsRequest request, CancellationToken cancellationToken = default) =>
        PostSmsAsync(accessToken, "api/sync/exam/cumulative-merit/sms", request, cancellationToken);

    public Task<ExamTopMeritSheetDto> GetExamTopMeritAsync(string accessToken, int examId, string? mode, CancellationToken cancellationToken = default) =>
        GetItemAsync<ExamTopMeritSheetDto>(accessToken, $"api/sync/exam/merit-top?examId={examId}{Q("mode", mode)}", cancellationToken);

    public Task<ExamMeritListDto> GetExamMeritSubjectAsync(string accessToken, int classId, int examId, int subjectId, string? groupId, string? sectionId, string? shiftId, CancellationToken cancellationToken = default) =>
        GetItemAsync<ExamMeritListDto>(accessToken, $"api/sync/exam/merit-subject?classId={classId}&examId={examId}&subjectId={subjectId}{Q("groupId", groupId)}{Q("sectionId", sectionId)}{Q("shiftId", shiftId)}", cancellationToken);

    public Task<ExamResultCardSheetDto> GetExamResultCardsAsync(string accessToken, int classId, int examId, string? groupId, string? sectionId, string? shiftId, string? studentIds, CancellationToken cancellationToken = default) =>
        GetItemAsync<ExamResultCardSheetDto>(accessToken, $"api/sync/exam/result-cards?classId={classId}&examId={examId}{Q("groupId", groupId)}{Q("sectionId", sectionId)}{Q("shiftId", shiftId)}{Q("studentIds", studentIds)}", cancellationToken);

    public Task<ExamAnalyticalDto> GetExamAnalyticalAsync(string accessToken, int classId, int examId, CancellationToken cancellationToken = default) =>
        GetItemAsync<ExamAnalyticalDto>(accessToken, $"api/sync/exam/analytical?classId={classId}&examId={examId}", cancellationToken);

    public Task<IReadOnlyList<ExamOptionDto>> GetCumulativeExamNamesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<ExamOptionDto>(accessToken, "api/sync/exam/cumulative/names", cancellationToken);

    public Task<ExamResult> CreateCumulativeExamNameAsync(string accessToken, SaveCumulativeNameRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, "api/sync/exam/cumulative/names", request, cancellationToken);

    public Task<ExamResult> UpdateCumulativeExamNameAsync(string accessToken, int id, SaveCumulativeNameRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, $"api/sync/exam/cumulative/names/{id}", request, cancellationToken);

    public Task<CumulativePublishSettingDto> GetCumulativePublishSettingAsync(string accessToken, int classId, int examId, CancellationToken cancellationToken = default) =>
        GetItemAsync<CumulativePublishSettingDto>(accessToken, $"api/sync/exam/cumulative/publish?classId={classId}&examId={examId}", cancellationToken);

    public Task<ExamResult> PublishCumulativeResultAsync(string accessToken, CumulativePublishRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, "api/sync/exam/cumulative/publish", request, cancellationToken);

    public Task<ExamMeritListDto> GetCumulativeMeritAsync(string accessToken, int classId, int examId, string? groupId, string? sectionId, string? shiftId, CancellationToken cancellationToken = default) =>
        GetItemAsync<ExamMeritListDto>(accessToken, $"api/sync/exam/cumulative/merit?classId={classId}&examId={examId}{Q("groupId", groupId)}{Q("sectionId", sectionId)}{Q("shiftId", shiftId)}", cancellationToken);

    public Task<CumulativeResultCardSheetDto> GetCumulativeResultCardsAsync(string accessToken, int classId, int examId, string? groupId, string? sectionId, string? shiftId, string? studentIds, CancellationToken cancellationToken = default) =>
        GetItemAsync<CumulativeResultCardSheetDto>(accessToken, $"api/sync/exam/cumulative/result-cards?classId={classId}&examId={examId}{Q("groupId", groupId)}{Q("sectionId", sectionId)}{Q("shiftId", shiftId)}{Q("studentIds", studentIds)}", cancellationToken);

    public async Task<ExamSeatPlanSheetDto> GetExamSeatPlanAsync(string accessToken, int classId, int examId, string? groupId, string? sectionId, string? shiftId, string? studentIds, string? classIds = null, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/exam/seat-plan?classId={classId}&examId={examId}{Q("groupId", groupId)}{Q("sectionId", sectionId)}{Q("shiftId", shiftId)}{Q("studentIds", studentIds)}{Q("classIds", classIds)}";
        try
        {
            var remote = await GetItemAsync<ExamSeatPlanSheetDto>(accessToken, url, cancellationToken);
            if (remote.Students.Count > 0)
                return remote;
        }
        catch (Exception ex) when (IsOfflineRead(ex))
        {
        }

        return await _offline.SeatPlanFromLocalAsync(classId, examId, groupId, sectionId, shiftId, studentIds, classIds, cancellationToken);
    }

    public Task<ExamResult> RandomizeExamSeatsAsync(string accessToken, RandomSeatRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, "api/sync/exam/seat-plan/random", request, cancellationToken);

    public async Task<ExamAdmitCardSheetDto> GetExamAdmitCardsAsync(string accessToken, int classId, int examId, string? groupId, string? sectionId, string? shiftId, string? studentIds, string? paymentStatus, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/exam/admit-cards?classId={classId}&examId={examId}{Q("groupId", groupId)}{Q("sectionId", sectionId)}{Q("shiftId", shiftId)}{Q("studentIds", studentIds)}{Q("paymentStatus", paymentStatus)}";
        try
        {
            var remote = await GetItemAsync<ExamAdmitCardSheetDto>(accessToken, url, cancellationToken);
            if (remote.Students.Count > 0)
                return remote;
        }
        catch (Exception ex) when (IsOfflineRead(ex))
        {
        }

        return await _offline.AdmitCardsFromLocalAsync(classId, examId, groupId, sectionId, shiftId, studentIds, cancellationToken);
    }

    public Task<ExamResult> SaveExamAdmitSignAsync(string accessToken, SaveExamSignRequest request, CancellationToken cancellationToken = default) =>
        PostExamAsync(accessToken, "api/sync/exam/admit-sign", request, cancellationToken);

    public Task<SmsBalanceDto> GetSmsBalanceAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<SmsBalanceDto>(accessToken, "api/sync/sms/balance", cancellationToken);

    public Task<IReadOnlyList<SmsStudentDto>> GetSmsStudentsAsync(string accessToken, int classId, int groupId, int sectionId, int shiftId, string? ids, CancellationToken cancellationToken = default) =>
        GetListAsync<SmsStudentDto>(accessToken, $"api/sync/sms/students?classId={classId}&groupId={groupId}&sectionId={sectionId}&shiftId={shiftId}{Q("ids", ids)}", cancellationToken);

    public Task<GuardianContactPageDto> GetGuardianContactsAsync(string accessToken, int classId, int groupId, int sectionId, int shiftId, string? search, int skip, int take, CancellationToken cancellationToken = default) =>
        GetItemAsync<GuardianContactPageDto>(accessToken, $"api/sync/guardian-contacts?classId={classId}&groupId={groupId}&sectionId={sectionId}&shiftId={shiftId}{Q("q", search)}&skip={skip}&take={take}", cancellationToken);

    public Task<IReadOnlyList<SmsTeacherDto>> GetSmsTeachersAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<SmsTeacherDto>(accessToken, "api/sync/sms/teachers", cancellationToken);

    public Task<SmsResult> SendOfficeSmsAsync(string accessToken, SendOfficeSmsRequest request, CancellationToken cancellationToken = default) =>
        PostSmsAsync(accessToken, "api/sync/sms/send", request, cancellationToken);

    public Task<IReadOnlyList<SmsGroupDto>> GetSmsGroupsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<SmsGroupDto>(accessToken, "api/sync/sms/groups", cancellationToken);

    public Task<SmsResult> SaveSmsGroupAsync(string accessToken, SaveSmsGroupRequest request, CancellationToken cancellationToken = default) =>
        PostSmsAsync(accessToken, "api/sync/sms/groups", request, cancellationToken);

    public Task<SmsResult> DeleteSmsGroupAsync(string accessToken, int groupId, CancellationToken cancellationToken = default) =>
        PostSmsAsync(accessToken, $"api/sync/sms/groups/{groupId}/delete", new { }, cancellationToken);

    public Task<IReadOnlyList<SmsContactDto>> GetSmsContactsAsync(string accessToken, int groupId, string? search, CancellationToken cancellationToken = default) =>
        GetListAsync<SmsContactDto>(accessToken, $"api/sync/sms/contacts?groupId={groupId}{Q("q", search)}", cancellationToken);

    public Task<SmsResult> SaveSmsContactAsync(string accessToken, SaveSmsContactRequest request, CancellationToken cancellationToken = default) =>
        PostSmsAsync(accessToken, "api/sync/sms/contacts", request, cancellationToken);

    public Task<SmsResult> DeleteSmsContactAsync(string accessToken, int numberId, CancellationToken cancellationToken = default) =>
        PostSmsAsync(accessToken, $"api/sync/sms/contacts/{numberId}/delete", new { }, cancellationToken);

    public Task<SmsRecordsDto> GetSmsRecordsAsync(string accessToken, DateTime? from, DateTime? to, string? search, string? kind = null, int page = 1, int pageSize = 10, CancellationToken cancellationToken = default) =>
        GetItemAsync<SmsRecordsDto>(accessToken, $"api/sync/sms/records?{(QDates(from, to) + Q("q", search) + Q("kind", kind)).TrimStart('&')}&page={page}&pageSize={pageSize}", cancellationToken);

    public Task<SmsRechargePageDto> GetSmsRechargeAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<SmsRechargePageDto>(accessToken, "api/sync/sms/recharge", cancellationToken);

    public Task<SmsResult> StartSmsRechargeAsync(string accessToken, SmsRechargeRequest request, CancellationToken cancellationToken = default) =>
        PostSmsAsync(accessToken, "api/sync/sms/recharge", request, cancellationToken);

    public Task<IReadOnlyList<SmsTemplateDto>> GetSmsTemplatesAsync(string accessToken, string? category, CancellationToken cancellationToken = default) =>
        GetListAsync<SmsTemplateDto>(accessToken, $"api/sync/sms/templates?{Q("category", category).TrimStart('&')}", cancellationToken);

    public Task<SmsTemplateDto> GetSmsTemplateAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        GetItemAsync<SmsTemplateDto>(accessToken, $"api/sync/sms/templates/{id}", cancellationToken);

    public Task<SmsTemplateResult> SaveSmsTemplateAsync(string accessToken, SaveSmsTemplateRequest request, CancellationToken cancellationToken = default) =>
        PostSmsTemplateAsync(accessToken, "api/sync/sms/templates", request, cancellationToken);

    public Task<SmsTemplateResult> DeleteSmsTemplateAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostSmsTemplateAsync(accessToken, $"api/sync/sms/templates/{id}/delete", new { }, cancellationToken);

    public Task<CommitteePaymentSmsLangDto> GetCommitteePaymentSmsLangAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<CommitteePaymentSmsLangDto>(accessToken, "api/sync/sms/templates/committee-payment-lang", cancellationToken);

    public Task<SmsTemplateResult> SaveCommitteePaymentSmsLangAsync(string accessToken, CommitteePaymentSmsLangDto request, CancellationToken cancellationToken = default) =>
        PostSmsTemplateAsync(accessToken, "api/sync/sms/templates/committee-payment-lang", request, cancellationToken);

    public Task<IReadOnlyList<RoutineNameDto>> GetRoutineNamesAsync(string accessToken, bool unusedOnly, CancellationToken cancellationToken = default) =>
        GetListAsync<RoutineNameDto>(accessToken, $"api/sync/routine/names?unusedOnly={unusedOnly}", cancellationToken);

    public Task<RoutineResult> SaveRoutineNameAsync(string accessToken, SaveRoutineNameRequest request, CancellationToken cancellationToken = default) =>
        PostRoutineAsync(accessToken, "api/sync/routine/names", request, cancellationToken);

    public Task<RoutineResult> DeleteRoutineNameAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostRoutineAsync(accessToken, $"api/sync/routine/names/{id}/delete", new { }, cancellationToken);

    public Task<RoutineResult> CreateClassRoutineAsync(string accessToken, CreateClassRoutineRequest request, CancellationToken cancellationToken = default) =>
        PostRoutineAsync(accessToken, "api/sync/routine/create", request, cancellationToken);

    public Task<RoutineTemplateDto> GetRoutineTemplateAsync(string accessToken, int routineInfoId, CancellationToken cancellationToken = default) =>
        GetItemAsync<RoutineTemplateDto>(accessToken, $"api/sync/routine/template?routineInfoId={routineInfoId}", cancellationToken);

    public Task<ClassRoutineSheetDto> GetRoutineAssignAsync(string accessToken, int classId, int groupId, int sectionId, int shiftId, int routineInfoId, CancellationToken cancellationToken = default) =>
        GetItemAsync<ClassRoutineSheetDto>(accessToken, $"api/sync/routine/assign?classId={classId}&groupId={groupId}&sectionId={sectionId}&shiftId={shiftId}&routineInfoId={routineInfoId}", cancellationToken);

    public Task<IReadOnlyList<RoutineOptionDto>> GetRoutineTeachersAsync(string accessToken, int classId, int subjectId, string day, string start, string end, int exceptRoutineInfoId, CancellationToken cancellationToken = default) =>
        GetListAsync<RoutineOptionDto>(accessToken, $"api/sync/routine/teachers?classId={classId}&subjectId={subjectId}&day={Uri.EscapeDataString(day ?? "")}&start={Uri.EscapeDataString(start ?? "")}&end={Uri.EscapeDataString(end ?? "")}&exceptRoutineInfoId={exceptRoutineInfoId}", cancellationToken);

    public Task<RoutineResult> AssignClassRoutineAsync(string accessToken, AssignRoutineRequest request, CancellationToken cancellationToken = default) =>
        PostRoutineAsync(accessToken, "api/sync/routine/assign", request, cancellationToken);

    public Task<ClassRoutineSheetDto> GetRoutineViewAsync(string accessToken, int classId, int groupId, int sectionId, int shiftId, int routineInfoId, bool edit, CancellationToken cancellationToken = default) =>
        GetItemAsync<ClassRoutineSheetDto>(accessToken, $"api/sync/routine/view?classId={classId}&groupId={groupId}&sectionId={sectionId}&shiftId={shiftId}&routineInfoId={routineInfoId}&edit={edit}", cancellationToken);

    public Task<RoutineResult> UpdateClassRoutineAsync(string accessToken, AssignRoutineRequest request, CancellationToken cancellationToken = default) =>
        PostRoutineAsync(accessToken, "api/sync/routine/update", request, cancellationToken);

    public Task<RoutineResult> DeleteClassRoutineAsync(string accessToken, AssignRoutineRequest request, CancellationToken cancellationToken = default) =>
        PostRoutineAsync(accessToken, "api/sync/routine/delete-class", request, cancellationToken);

    public Task<ExamRoutineSheetDto> GetExamRoutineAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        GetItemAsync<ExamRoutineSheetDto>(accessToken, $"api/sync/routine/exam?id={id}", cancellationToken);

    public Task<IReadOnlyList<RoutineOptionDto>> GetExamRoutineSubjectsAsync(string accessToken, int classId, CancellationToken cancellationToken = default) =>
        GetListAsync<RoutineOptionDto>(accessToken, $"api/sync/routine/exam/subjects?classId={classId}", cancellationToken);

    public Task<RoutineResult> SaveExamRoutineAsync(string accessToken, SaveExamRoutineRequest request, CancellationToken cancellationToken = default) =>
        PostRoutineAsync(accessToken, "api/sync/routine/exam", request, cancellationToken);

    public Task<RoutineResult> DeleteExamRoutineAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostRoutineAsync(accessToken, $"api/sync/routine/exam/{id}/delete", new { }, cancellationToken);

    public Task<CommitteeLookupsDto> GetCommitteeLookupsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<CommitteeLookupsDto>(accessToken, "api/sync/committee/lookups", cancellationToken);

    public Task<IReadOnlyList<CommitteeMemberTypeDto>> GetCommitteeTypesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<CommitteeMemberTypeDto>(accessToken, "api/sync/committee/types", cancellationToken);

    public Task<CommitteeResult> SaveCommitteeTypeAsync(string accessToken, SaveCommitteeMemberTypeRequest request, CancellationToken cancellationToken = default) =>
        PostCommitteeAsync(accessToken, "api/sync/committee/types", request, cancellationToken);

    public Task<CommitteeResult> DeleteCommitteeTypeAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostCommitteeAsync(accessToken, $"api/sync/committee/types/{id}/delete", new { }, cancellationToken);

    public Task<IReadOnlyList<CommitteeMemberDto>> GetCommitteeMembersAsync(string accessToken, int typeId, string? q, CancellationToken cancellationToken = default) =>
        GetListAsync<CommitteeMemberDto>(accessToken, $"api/sync/committee/members?typeId={typeId}{Q("q", q)}", cancellationToken);

    public async Task<string?> GetCommitteeMemberPhotoAsync(string accessToken, int memberId, CancellationToken cancellationToken = default)
    {
        var row = await GetItemAsync<CommitteeMemberDto>(accessToken, $"api/sync/committee/members/{memberId}/photo", cancellationToken);
        return row.PhotoDataUrl;
    }

    public Task<CommitteeResult> SaveCommitteeMemberAsync(string accessToken, SaveCommitteeMemberRequest request, CancellationToken cancellationToken = default) =>
        PostCommitteeAsync(accessToken, "api/sync/committee/members", request, cancellationToken);

    public Task<IReadOnlyList<DonationCategoryDto>> GetDonationCategoriesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<DonationCategoryDto>(accessToken, "api/sync/committee/categories", cancellationToken);

    public Task<CommitteeResult> SaveDonationCategoryAsync(string accessToken, SaveDonationCategoryRequest request, CancellationToken cancellationToken = default) =>
        PostCommitteeAsync(accessToken, "api/sync/committee/categories", request, cancellationToken);

    public Task<CommitteeResult> DeleteDonationCategoryAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostCommitteeAsync(accessToken, $"api/sync/committee/categories/{id}/delete", new { }, cancellationToken);

    public Task<IReadOnlyList<DonorSuggestDto>> SuggestDonorsAsync(string accessToken, string? q, CancellationToken cancellationToken = default) =>
        GetListAsync<DonorSuggestDto>(accessToken, $"api/sync/committee/donors?q={Uri.EscapeDataString(q ?? "")}", cancellationToken);

    public Task<CommitteeResult> AddDonationAsync(string accessToken, AddDonationRequest request, CancellationToken cancellationToken = default) =>
        PostCommitteeAsync(accessToken, "api/sync/committee/donations", request, cancellationToken);

    public Task<DonationListDto> GetDonationsAsync(string accessToken, int memberId, int categoryId, string? paid, CancellationToken cancellationToken = default) =>
        GetItemAsync<DonationListDto>(accessToken, $"api/sync/committee/donations?memberId={memberId}&categoryId={categoryId}{Q("paid", paid)}", cancellationToken);

    public Task<CommitteeResult> UpdateDonationAsync(string accessToken, UpdateDonationRequest request, CancellationToken cancellationToken = default) =>
        PostCommitteeAsync(accessToken, "api/sync/committee/donations/update", request, cancellationToken);

    public Task<CommitteeResult> DeleteDonationAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostCommitteeAsync(accessToken, $"api/sync/committee/donations/{id}/delete", new { }, cancellationToken);

    public Task<CollectPageDto> GetCollectDonationAsync(string accessToken, int memberId, CancellationToken cancellationToken = default) =>
        GetItemAsync<CollectPageDto>(accessToken, $"api/sync/committee/collect?memberId={memberId}", cancellationToken);

    public Task<CommitteeResult> CollectDonationAsync(string accessToken, CollectDonationRequest request, CancellationToken cancellationToken = default) =>
        PostCommitteeAsync(accessToken, "api/sync/committee/collect", request, cancellationToken);

    public Task<PaymentRecordListDto> GetCommitteePaymentsAsync(string accessToken, int yearId, int categoryId, int memberId, DateTime? from, DateTime? to, CancellationToken cancellationToken = default) =>
        GetItemAsync<PaymentRecordListDto>(accessToken, $"api/sync/committee/payments?yearId={yearId}&categoryId={categoryId}&memberId={memberId}{QDates(from, to)}", cancellationToken);

    public Task<UnpaidReceiptDto> GetUnpaidReceiptAsync(string accessToken, string? sn, CancellationToken cancellationToken = default) =>
        GetItemAsync<UnpaidReceiptDto>(accessToken, $"api/sync/committee/unpaid?sn={Uri.EscapeDataString(sn ?? "")}", cancellationToken);

    public Task<CommitteeResult> UnpaidReceiptAsync(string accessToken, string sn, CancellationToken cancellationToken = default) =>
        PostCommitteeAsync(accessToken, "api/sync/committee/unpaid", new UnpaidReceiptRequest { Sn = sn }, cancellationToken);

    public Task<DonationReceiptDto> GetDonationReceiptAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        GetItemAsync<DonationReceiptDto>(accessToken, $"api/sync/committee/receipt/{id}", cancellationToken);

    public Task<AccountsResult> SendDonorReceiptSmsAsync(string accessToken, int receiptId, DonorReceiptSmsRequest? request = null, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, $"api/sync/committee/receipt/{receiptId}/sms", request ?? new DonorReceiptSmsRequest(), cancellationToken);

    public Task<decimal?> GetDonationTemplateAmountAsync(string accessToken, int typeId, int categoryId, CancellationToken cancellationToken = default) =>
        GetItemAsync<decimal?>(accessToken, $"api/sync/committee/donation-pay-order/template?typeId={typeId}&categoryId={categoryId}", cancellationToken);

    public Task<IReadOnlyList<DonationPayOrderMonthDto>> GetDonationPayOrderMonthsAsync(string accessToken, string? q, CancellationToken cancellationToken = default) =>
        GetListAsync<DonationPayOrderMonthDto>(accessToken, $"api/sync/committee/donation-pay-order/months{Q("q", q)}", cancellationToken);

    public Task<DonationPayOrderResult> CreateDonationPayOrdersAsync(string accessToken, CreateDonationPayOrdersRequest request, CancellationToken cancellationToken = default) =>
        PostDonationPayOrderAsync(accessToken, "api/sync/committee/donation-pay-order", request, cancellationToken);

    public Task<DonationBulkEditListDto> GetDonationBulkEditAsync(string accessToken, int typeId, int memberId, string? name, string? phone, int categoryId, string? status, CancellationToken cancellationToken = default) =>
        GetItemAsync<DonationBulkEditListDto>(accessToken,
            $"api/sync/committee/donation-bulk-edit?typeId={typeId}&memberId={memberId}&categoryId={categoryId}{Q("name", name)}{Q("phone", phone)}{Q("status", status)}",
            cancellationToken);

    public Task<IReadOnlyList<DonorSuggestDto>> SearchDonorsBulkAsync(string accessToken, string? name, string? phone, CancellationToken cancellationToken = default) =>
        GetListAsync<DonorSuggestDto>(accessToken, $"api/sync/committee/donation-bulk-edit/donors{Q("name", name)}{Q("phone", phone)}", cancellationToken);

    public Task<DonationBulkEditResult> BulkUpdateDonationsAsync(string accessToken, BulkEditDonationsRequest request, CancellationToken cancellationToken = default) =>
        PostDonationBulkEditAsync(accessToken, "api/sync/committee/donation-bulk-edit/update", request, cancellationToken);

    public Task<DonationBulkEditResult> BulkDeleteDonationsAsync(string accessToken, BulkDeleteDonationsRequest request, CancellationToken cancellationToken = default) =>
        PostDonationBulkEditAsync(accessToken, "api/sync/committee/donation-bulk-edit/delete", request, cancellationToken);

    public Task<DonorDueSummaryDto> GetDonorDueSummaryAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<DonorDueSummaryDto>(accessToken, "api/sync/committee/donor-due/summary", cancellationToken);

    public Task<IReadOnlyList<CommitteeOptionDto>> GetDonorDueCategoriesAsync(string accessToken, int typeId, CancellationToken cancellationToken = default) =>
        GetListAsync<CommitteeOptionDto>(accessToken, $"api/sync/committee/donor-due/categories?typeId={typeId}", cancellationToken);

    public Task<DonorDueByTypeListDto> GetDonorDueByTypeAsync(string accessToken, int typeId, int categoryId, CancellationToken cancellationToken = default) =>
        GetItemAsync<DonorDueByTypeListDto>(accessToken, $"api/sync/committee/donor-due/by-type?typeId={typeId}&categoryId={categoryId}", cancellationToken);

    public Task<DonorDueMemberDetailDto> GetDonorDueByNameAsync(string accessToken, string? q, CancellationToken cancellationToken = default) =>
        GetItemAsync<DonorDueMemberDetailDto>(accessToken, $"api/sync/committee/donor-due/by-name{Q("q", q)}", cancellationToken);

    public Task<IReadOnlyList<DonorDueViewBlockDto>> GetDonorDueViewAsync(string accessToken, DonorDueViewRequest request, CancellationToken cancellationToken = default) =>
        PostDonorDueViewAsync(accessToken, "api/sync/committee/donor-due/view", request, cancellationToken);

    public Task<DonorDueSmsResult> SendDonorDueSmsAsync(string accessToken, DonorDueSmsRequest request, CancellationToken cancellationToken = default) =>
        PostDonorDueSmsAsync(accessToken, "api/sync/committee/donor-due/sms", request, cancellationToken);

    public Task<DonorLoginPageDto> GetDonorLoginPageAsync(string accessToken, int typeId, string? q, CancellationToken cancellationToken = default) =>
        GetItemAsync<DonorLoginPageDto>(accessToken, $"api/sync/committee/donor-login?typeId={typeId}{Q("q", q)}", cancellationToken);

    public Task<DonorLoginCreateResult> CreateDonorLoginsAsync(string accessToken, DonorLoginCreateRequest request, CancellationToken cancellationToken = default) =>
        PostDonorLoginCreateAsync(accessToken, "api/sync/committee/donor-login/create", request, cancellationToken);

    public Task<DonorLoginSmsResult> SendDonorLoginSmsAsync(string accessToken, DonorLoginSmsRequest request, CancellationToken cancellationToken = default) =>
        PostDonorLoginSmsAsync(accessToken, "api/sync/committee/donor-login/sms", request, cancellationToken);

    public Task<InventoryLookupsDto> GetInventoryLookupsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<InventoryLookupsDto>(accessToken, "api/sync/inventory/lookups", cancellationToken);

    public Task<IReadOnlyList<InventoryCategoryDto>> GetInventoryCategoriesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<InventoryCategoryDto>(accessToken, "api/sync/inventory/categories", cancellationToken);

    public Task<InventoryResult> SaveInventoryCategoryAsync(string accessToken, SaveInventoryCategoryRequest request, CancellationToken cancellationToken = default) =>
        PostInventoryAsync(accessToken, "api/sync/inventory/categories", request, cancellationToken);

    public Task<InventoryResult> DeleteInventoryCategoryAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostInventoryAsync(accessToken, $"api/sync/inventory/categories/{id}/delete", new { }, cancellationToken);

    public Task<IReadOnlyList<InventoryItemDto>> GetInventoryItemsAsync(string accessToken, int categoryId = 0, CancellationToken cancellationToken = default) =>
        GetListAsync<InventoryItemDto>(accessToken, $"api/sync/inventory/items?categoryId={categoryId}", cancellationToken);

    public Task<InventoryResult> SaveInventoryItemAsync(string accessToken, SaveInventoryItemRequest request, CancellationToken cancellationToken = default) =>
        PostInventoryAsync(accessToken, "api/sync/inventory/items", request, cancellationToken);

    public Task<InventoryResult> DeleteInventoryItemAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostInventoryAsync(accessToken, $"api/sync/inventory/items/{id}/delete", new { }, cancellationToken);

    public Task<IReadOnlyList<InventorySupplierDto>> GetInventorySuppliersAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<InventorySupplierDto>(accessToken, "api/sync/inventory/suppliers", cancellationToken);

    public Task<InventoryResult> SaveInventorySupplierAsync(string accessToken, SaveInventorySupplierRequest request, CancellationToken cancellationToken = default) =>
        PostInventoryAsync(accessToken, "api/sync/inventory/suppliers", request, cancellationToken);

    public Task<InventoryResult> DeleteInventorySupplierAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostInventoryAsync(accessToken, $"api/sync/inventory/suppliers/{id}/delete", new { }, cancellationToken);

    public Task<InventorySupplierLedgerDto> GetInventorySupplierLedgerAsync(string accessToken, int supplierId, CancellationToken cancellationToken = default) =>
        GetItemAsync<InventorySupplierLedgerDto>(accessToken, $"api/sync/inventory/suppliers/{supplierId}/ledger", cancellationToken);

    public Task<InventoryResult> SaveInventorySupplierPaymentAsync(string accessToken, SaveInventorySupplierPaymentRequest request, CancellationToken cancellationToken = default) =>
        PostInventoryAsync(accessToken, "api/sync/inventory/supplier-payments", request, cancellationToken);

    public Task<IReadOnlyList<InventoryStudentHitDto>> SuggestInventorySaleStudentsAsync(string accessToken, string query, CancellationToken cancellationToken = default) =>
        GetListAsync<InventoryStudentHitDto>(accessToken, $"api/sync/inventory/customers/students?q={Uri.EscapeDataString(query ?? "")}", cancellationToken);

    public Task<InventoryCustomerDto> InventoryCustomerFromStudentAsync(string accessToken, string id, CancellationToken cancellationToken = default) =>
        GetItemAsync<InventoryCustomerDto>(accessToken, $"api/sync/inventory/customers/from-student?id={Uri.EscapeDataString(id ?? "")}", cancellationToken);

    public Task<IReadOnlyList<InventoryCustomerDto>> SearchInventoryCustomersAsync(string accessToken, string? name, string? phone, CancellationToken cancellationToken = default) =>
        GetListAsync<InventoryCustomerDto>(accessToken, $"api/sync/inventory/customers?name={Uri.EscapeDataString(name ?? "")}&phone={Uri.EscapeDataString(phone ?? "")}", cancellationToken);

    public Task<InventoryResult> SaveInventoryCustomerAsync(string accessToken, SaveInventoryCustomerRequest request, CancellationToken cancellationToken = default) =>
        PostInventoryAsync(accessToken, "api/sync/inventory/customers", request, cancellationToken);

    public Task<InventoryDocListDto> GetInventoryPurchasesAsync(string accessToken, DateTime? from, DateTime? to, int itemId = 0, CancellationToken cancellationToken = default) =>
        GetItemAsync<InventoryDocListDto>(accessToken, $"api/sync/inventory/purchases?itemId={itemId}{QDates(from, to)}", cancellationToken);

    public Task<InventoryDocDto> GetInventoryPurchaseAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        GetItemAsync<InventoryDocDto>(accessToken, $"api/sync/inventory/purchases/{id}", cancellationToken);

    public Task<InventoryResult> SaveInventoryPurchaseAsync(string accessToken, SaveInventoryDocRequest request, CancellationToken cancellationToken = default) =>
        PostInventoryAsync(accessToken, "api/sync/inventory/purchases", request, cancellationToken);

    public Task<InventoryResult> DeleteInventoryPurchaseAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostInventoryAsync(accessToken, $"api/sync/inventory/purchases/{id}/delete", new { }, cancellationToken);

    public Task<InventoryDocListDto> GetInventorySalesAsync(string accessToken, DateTime? from, DateTime? to, int itemId = 0, CancellationToken cancellationToken = default) =>
        GetItemAsync<InventoryDocListDto>(accessToken, $"api/sync/inventory/sales?itemId={itemId}{QDates(from, to)}", cancellationToken);

    public Task<InventoryDocDto> GetInventorySaleAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        GetItemAsync<InventoryDocDto>(accessToken, $"api/sync/inventory/sales/{id}", cancellationToken);

    public Task<AccountsResult> SendInventorySaleSmsAsync(string accessToken, int saleId, CancellationToken cancellationToken = default) =>
        PostAccountsAsync(accessToken, $"api/sync/inventory/sales/{saleId}/sms", new { }, cancellationToken);

    public Task<InventoryResult> SaveInventorySaleAsync(string accessToken, SaveInventoryDocRequest request, CancellationToken cancellationToken = default) =>
        PostInventoryAsync(accessToken, "api/sync/inventory/sales", request, cancellationToken);

    public Task<InventoryResult> DeleteInventorySaleAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostInventoryAsync(accessToken, $"api/sync/inventory/sales/{id}/delete", new { }, cancellationToken);

    public Task<InventoryStockDto> GetInventoryStockAsync(string accessToken, int categoryId = 0, CancellationToken cancellationToken = default) =>
        GetItemAsync<InventoryStockDto>(accessToken, $"api/sync/inventory/stock?categoryId={categoryId}", cancellationToken);

    public Task<SupportPageDto> GetSupportPageAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<SupportPageDto>(accessToken, "api/sync/support", cancellationToken);

    public Task<SupportResult> SubmitSupportTicketAsync(string accessToken, SubmitSupportRequest request, CancellationToken cancellationToken = default) =>
        PostSupportAsync(accessToken, "api/sync/support", request, cancellationToken);

    public Task<DueInvoiceDto> GetDueInvoiceAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<DueInvoiceDto>(accessToken, "api/sync/invoice/due", cancellationToken);

    public Task<SubscriptionStatusDto> GetSubscriptionStatusAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<SubscriptionStatusDto>(accessToken, "api/sync/invoice/status", cancellationToken);

    public Task<InvoiceResult> PayDueInvoiceAsync(string accessToken, CancellationToken cancellationToken = default) =>
        PostInvoiceAsync(accessToken, "api/sync/invoice/pay", new { }, cancellationToken);

    public Task<PaidInvoiceListDto> GetPaidInvoicesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<PaidInvoiceListDto>(accessToken, "api/sync/invoice/paid", cancellationToken);

    public Task<PaidInvoiceReceiptDto> GetPaidInvoiceReceiptAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        GetItemAsync<PaidInvoiceReceiptDto>(accessToken, $"api/sync/invoice/receipt/{id}", cancellationToken);

    public Task<AuthorityDashboardDto> GetAuthorityDashboardAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthorityDashboardDto>(accessToken, "api/sync/authority/dashboard", cancellationToken);

    public Task<AuthorityDashboardDto> GetAuthorityInstitutionsAsync(
        string accessToken, string? q, string? validation, string? live, DateTime? from, DateTime? to, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthorityDashboardDto>(
            accessToken,
            $"api/sync/authority/institutions?q={Uri.EscapeDataString(q ?? "")}{Q("validation", validation)}{Q("live", live)}{QDates(from, to)}",
            cancellationToken);

    public async Task<LoginResponse> EnterAuthoritySchoolAsync(string accessToken, int schoolId, int educationYearId = 0, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/auth/enter-school")
        {
            Content = JsonContent.Create(new EnterSchoolRequest { SchoolID = schoolId, EducationYearID = educationYearId })
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var payload = await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions, cancellationToken);
        return payload ?? new LoginResponse { Succeeded = false, Error = "auth.fail" };
    }

    public Task<InstitutionDetailsDto> GetAuthorityInstitutionDetailsAsync(string accessToken, int schoolId, CancellationToken cancellationToken = default) =>
        GetItemAsync<InstitutionDetailsDto>(accessToken, $"api/sync/authority/institutions/{schoolId}", cancellationToken);

    public Task<AuthorityResult> SaveAuthorityInstitutionYearsAsync(string accessToken, SaveInstitutionYearsRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/institutions/years", request, cancellationToken);

    public Task<AuthorityResult> RechargeAuthorityInstitutionSmsAsync(string accessToken, InstSmsRechargeRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/institutions/sms-recharge", request, cancellationToken);

    public Task<AuthorityResult> SaveAuthorityDueNoticeAsync(string accessToken, InstDueNoticeRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/institutions/due-notice", request, cancellationToken);

    public Task<InstStudentFindDto> FindAuthorityInstitutionStudentAsync(string accessToken, int schoolId, string id, CancellationToken cancellationToken = default) =>
        GetItemAsync<InstStudentFindDto>(accessToken, $"api/sync/authority/institutions/{schoolId}/student?q={Uri.EscapeDataString(id ?? "")}", cancellationToken);

    public Task<AuthorityResult> DeleteAuthorityInstitutionStudentAsync(string accessToken, InstIdRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/institutions/delete-student", request, cancellationToken);

    public Task<AuthorityResult> ChangeAuthorityInstitutionStudentIdAsync(string accessToken, InstChangeIdRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/institutions/change-student-id", request, cancellationToken);

    public Task<InstReceiptDto> FindAuthorityInstitutionReceiptAsync(string accessToken, int schoolId, string sn, CancellationToken cancellationToken = default) =>
        GetItemAsync<InstReceiptDto>(accessToken, $"api/sync/authority/institutions/{schoolId}/receipt?sn={Uri.EscapeDataString(sn ?? "")}", cancellationToken);

    public Task<AuthorityResult> DeleteAuthorityInstitutionReceiptAsync(string accessToken, InstReceiptRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/institutions/delete-receipt", request, cancellationToken);

    public Task<SignupLookupsDto> GetAuthoritySignupLookupsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<SignupLookupsDto>(accessToken, "api/sync/authority/signup/lookups", cancellationToken);

    public Task<AuthorityResult> CreateAuthorityUserAsync(string accessToken, SignupUserRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/signup/user", request, cancellationToken);

    public Task<AuthorityResult> CreateAuthorityInstitutionAsync(string accessToken, SignupInstitutionRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/signup/institution", request, cancellationToken);

    public Task<AuthorityResult> ResendAuthoritySignupSmsAsync(string accessToken, SignupLoginSmsRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/signup/login-sms", request, cancellationToken);

    public Task<UserInfoListDto> GetAuthorityUserInfoAsync(string accessToken, string? q, string? validation, string? password, CancellationToken cancellationToken = default) =>
        GetItemAsync<UserInfoListDto>(
            accessToken,
            $"api/sync/authority/user-info?q={Uri.EscapeDataString(q ?? "")}{Q("validation", validation)}{Q("password", password)}",
            cancellationToken);

    public Task<IReadOnlyList<SchoolUserDto>> GetAuthoritySchoolUsersAsync(string accessToken, int schoolId, string? category, CancellationToken cancellationToken = default) =>
        GetListAsync<SchoolUserDto>(
            accessToken,
            $"api/sync/authority/user-info/users?schoolId={schoolId}{Q("category", category)}",
            cancellationToken);

    public Task<AuthorityResult> SetAuthorityApprovedAsync(string accessToken, SetApprovedRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/user-info/approve", request, cancellationToken);

    public Task<AuthorityResult> UnlockAuthorityUserAsync(string accessToken, UnlockUserRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/user-info/unlock", request, cancellationToken);

    public Task<IReadOnlyList<TestimonialRowDto>> GetAuthorityTestimonialsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<TestimonialRowDto>(accessToken, "api/sync/authority/testimonials", cancellationToken);

    public Task<AuthorityResult> SaveAuthorityTestimonialAsync(string accessToken, SaveTestimonialRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/testimonials", request, cancellationToken);

    public Task<AuthorityResult> SetAuthorityTestimonialShowAsync(string accessToken, SetTestimonialShowRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/testimonials/show", request, cancellationToken);

    public Task<IReadOnlyList<ResetSchoolOptionDto>> GetAuthorityResetSchoolsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<ResetSchoolOptionDto>(accessToken, "api/sync/authority/reset/schools", cancellationToken);

    public Task<IReadOnlyList<ResetYearOptionDto>> GetAuthorityResetYearsAsync(string accessToken, int schoolId, CancellationToken cancellationToken = default) =>
        GetListAsync<ResetYearOptionDto>(accessToken, $"api/sync/authority/reset/years?schoolId={schoolId}", cancellationToken);

    public Task<ResetPreviewDto> PreviewAuthorityResetAsync(string accessToken, int schoolId, string mode, int educationYearId, CancellationToken cancellationToken = default) =>
        GetItemAsync<ResetPreviewDto>(
            accessToken,
            $"api/sync/authority/reset/preview?schoolId={schoolId}&mode={Uri.EscapeDataString(mode)}&educationYearId={educationYearId}",
            cancellationToken);

    public Task<ResetPreviewDto> PreviewAuthorityResetImagesAsync(string accessToken, int schoolId, IReadOnlyList<int> yearIds, CancellationToken cancellationToken = default) =>
        GetItemAsync<ResetPreviewDto>(
            accessToken,
            $"api/sync/authority/reset/image-preview?schoolId={schoolId}&yearIds={Uri.EscapeDataString(string.Join(",", yearIds ?? []))}",
            cancellationToken);

    public async Task<ResetProgressDto> GetAuthorityResetProgressAsync(string accessToken, int schoolId, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/authority/reset/progress?schoolId={schoolId}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                ExtractApiError(body) ?? $"Response status code does not indicate success: {(int)response.StatusCode} ({response.ReasonPhrase}).",
                null,
                response.StatusCode);
        }
        if (string.IsNullOrWhiteSpace(body) || body == "null")
            return new ResetProgressDto();
        return JsonSerializer.Deserialize<ResetProgressDto>(body, JsonOptions) ?? new ResetProgressDto();
    }

    public Task<AuthorityResult> StartAuthorityResetAsync(string accessToken, ResetExecuteRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/reset/execute", request, cancellationToken);

    public async Task<ResetPreviewDto> DeleteAuthorityResetImagesAsync(string accessToken, ResetImageRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/authority/reset/delete-images")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ResetPreviewDto>(JsonOptions, cancellationToken)
               ?? new ResetPreviewDto { Ok = false, Message = "ab.failed" };
    }

    public Task<AttSignupPageDto> GetAuthorityAttendanceAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<AttSignupPageDto>(accessToken, "api/sync/authority/attendance", cancellationToken);

    public Task<AuthorityResult> RegisterAuthorityAttendanceAsync(string accessToken, AttRegisterRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/attendance/register", request, cancellationToken);

    public Task<AuthorityResult> SetAuthorityAttendancePasswordAsync(string accessToken, AttPasswordRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/attendance/password", request, cancellationToken);

    public Task<AuthorityResult> SetAuthorityAttendanceActiveAsync(string accessToken, AttActiveRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/attendance/active", request, cancellationToken);

    public Task<SmsSettingPageDto> GetAuthoritySmsSettingAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<SmsSettingPageDto>(accessToken, "api/sync/authority/sms-setting", cancellationToken);

    public Task<AuthorityResult> SaveAuthoritySmsSettingAsync(string accessToken, SaveSmsSettingRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/sms-setting", request, cancellationToken);

    public Task<IReadOnlyList<SmsSenderRowDto>> GetAuthoritySmsRecordsAsync(string accessToken, DateTime? from, DateTime? to, CancellationToken cancellationToken = default) =>
        GetListAsync<SmsSenderRowDto>(
            accessToken,
            $"api/sync/authority/sms-setting/records?{(QDates(from, to).TrimStart('&'))}",
            cancellationToken);

    public Task<SmsFailedPageDto> GetAuthorityFailedSmsAsync(string accessToken, DateTime? from, DateTime? to, string? reason, int schoolId, CancellationToken cancellationToken = default) =>
        GetItemAsync<SmsFailedPageDto>(
            accessToken,
            $"api/sync/authority/sms-setting/failed?{(QDates(from, to) + Q("reason", reason) + Q("schoolId", schoolId.ToString())).TrimStart('&')}",
            cancellationToken);

    public Task<ClientSmsPageDto> GetAuthorityClientSmsAsync(string accessToken, string? q, string? validation, CancellationToken cancellationToken = default) =>
        GetItemAsync<ClientSmsPageDto>(
            accessToken,
            $"api/sync/authority/client-sms?q={Uri.EscapeDataString(q ?? "")}{Q("validation", validation)}",
            cancellationToken);

    public async Task<SendClientSmsResult> SendAuthorityClientSmsAsync(string accessToken, SendClientSmsRequest request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/authority/client-sms")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            var parsed = JsonSerializer.Deserialize<SendClientSmsResult>(body, JsonOptions);
            if (parsed is not null)
                return parsed;
        }
        catch (JsonException)
        {
        }
        return new SendClientSmsResult { Error = response.IsSuccessStatusCode ? "ab.smsFail" : body };
    }

    public Task<AuthAccountsPageDto> GetAuthorityAccountsAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthAccountsPageDto>(accessToken, "api/sync/authority/accounts", cancellationToken);

        public Task<AuthUnpaidSchoolsPageDto> GetAuthorityUnpaidSchoolsAsync(
        string accessToken, DateTime? from, DateTime? to, string? q, int? schoolId, CancellationToken cancellationToken = default)
    {
        var url = "api/sync/authority/unpaid-schools?";
        if (from is not null) url += $"from={from:yyyy-MM-dd}&";
        if (to is not null) url += $"to={to:yyyy-MM-dd}&";
        if (!string.IsNullOrWhiteSpace(q)) url += $"q={Uri.EscapeDataString(q)}&";
        if (schoolId is > 0) url += $"schoolId={schoolId}&";
        return GetItemAsync<AuthUnpaidSchoolsPageDto>(accessToken, url.TrimEnd('&', '?'), cancellationToken);
    }

    public Task<AuthUnpaidInvoicesPageDto> GetAuthorityUnpaidInvoicesAsync(
        string accessToken, int year, int month, string? q, int? schoolId, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/authority/unpaid-invoices?year={year}&month={month}";
        if (!string.IsNullOrWhiteSpace(q)) url += $"&q={Uri.EscapeDataString(q)}";
        if (schoolId is > 0) url += $"&schoolId={schoolId}";
        return GetItemAsync<AuthUnpaidInvoicesPageDto>(accessToken, url, cancellationToken);
    }
public Task<AuthProgressPageDto> GetAuthorityProgressAsync(string accessToken, string? filter, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthProgressPageDto>(accessToken, $"api/sync/authority/progress?filter={Uri.EscapeDataString(filter ?? "%")}", cancellationToken);

    public Task<AuthCollectPageDto> GetAuthorityCollectionAsync(string accessToken, int categoryId, string? month, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthCollectPageDto>(accessToken, $"api/sync/authority/collection?categoryId={categoryId}{Q("month", month)}", cancellationToken);

    public Task<AuthManagePageDto> GetAuthorityManageAsync(string accessToken, string? q, string? validation, string? payment, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthManagePageDto>(
            accessToken,
            $"api/sync/authority/manage?q={Uri.EscapeDataString(q ?? "")}{Q("validation", validation)}{Q("payment", payment)}",
            cancellationToken);

    public Task<AuthorityResult> SaveAuthorityManageAsync(string accessToken, AuthManageSaveRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/manage", request, cancellationToken);

    public Task<AuthCreatePageDto> GetAuthorityCreateInvoiceAsync(
        string accessToken, string? month, int otherSchoolId, string? smsFrom, string? smsTo, string? smsQ, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthCreatePageDto>(
            accessToken,
            $"api/sync/authority/invoice/create?month={Uri.EscapeDataString(month ?? "")}&otherSchoolId={otherSchoolId}{Q("smsFrom", smsFrom)}{Q("smsTo", smsTo)}{Q("smsQ", smsQ)}",
            cancellationToken);

    public Task<AuthorityResult> GenerateAuthorityStudentCountAsync(string accessToken, AuthGenerateCountRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/invoice/generate-count", request, cancellationToken);

    public Task<AuthorityResult> AutoGenerateAuthorityInvoiceAsync(string accessToken, AuthGenerateCountRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/invoice/auto-generate", request, cancellationToken);

    public Task<AuthorityResult> EnableAuthorityInvoiceJobAsync(string accessToken, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/invoice/enable-job", new AuthIdRequest(), cancellationToken);

    public Task<AuthorityResult> CreateAuthorityServiceInvoicesAsync(string accessToken, AuthCreateServiceRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/invoice/service", request, cancellationToken);

    public Task<AuthorityResult> AddAuthorityInvoiceCategoryAsync(string accessToken, AuthAddCategoryRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/invoice/category", request, cancellationToken);

    public Task<AuthorityResult> CreateAuthorityOtherInvoiceAsync(string accessToken, AuthCreateOtherRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/invoice/other", request, cancellationToken);

    public Task<AuthorityResult> DeleteAuthorityInvoiceAsync(string accessToken, int invoiceId, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/invoice/other/delete", new AuthIdRequest { Id = invoiceId }, cancellationToken);

    public Task<AuthorityResult> SetAuthorityGraceAsync(string accessToken, AuthGraceRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/invoice/grace", request, cancellationToken);

    public Task<AuthorityResult> ClearAuthorityGraceAsync(string accessToken, int schoolId, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/invoice/grace/clear", new AuthGraceRequest { SchoolID = schoolId }, cancellationToken);

    public Task<AuthPaidPageDto> GetAuthorityPaidInvoiceAsync(string accessToken, int schoolId, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthPaidPageDto>(accessToken, $"api/sync/authority/invoice/paid?schoolId={schoolId}", cancellationToken);

    public Task<AuthorityResult> PayAuthorityInvoicesAsync(string accessToken, AuthPayInvoiceRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/invoice/pay", request, cancellationToken);

    public Task<AuthPrintPageDto> GetAuthorityPrintInvoiceAsync(string accessToken, int schoolId, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthPrintPageDto>(accessToken, $"api/sync/authority/invoice/print?schoolId={schoolId}", cancellationToken);

    public Task<AuthPayPrintDto> GetAuthorityPayPrintAsync(string accessToken, int schoolId, string ids, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthPayPrintDto>(accessToken, $"api/sync/authority/invoice/print/pay?schoolId={schoolId}&ids={Uri.EscapeDataString(ids)}", cancellationToken);

    public Task<AuthReceiptPrintDto> GetAuthorityReceiptPrintAsync(string accessToken, int receiptId, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthReceiptPrintDto>(accessToken, $"api/sync/authority/invoice/print/receipt?receiptId={receiptId}", cancellationToken);

    public Task<AuthOnlinePayPageDto> GetAuthorityOnlinePayAsync(
        string accessToken, string? type, int schoolId, string? method, DateTime? from, DateTime? to, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/authority/online-pay?type={Uri.EscapeDataString(type ?? "All")}&schoolId={schoolId}{Q("method", method)}";
        if (from is not null) url += $"&from={from:yyyy-MM-dd}";
        if (to is not null) url += $"&to={to:yyyy-MM-dd}";
        return GetItemAsync<AuthOnlinePayPageDto>(accessToken, url, cancellationToken);
    }

    public Task<AuthLinkTreeDto> GetAuthorityLinksAsync(string accessToken, int categoryId, int subId, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthLinkTreeDto>(accessToken, $"api/sync/authority/links?categoryId={categoryId}&subId={subId}", cancellationToken);

    public Task<AuthorityResult> SaveAuthorityLinkCategoryAsync(string accessToken, AuthLinkNameSaveRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/links/category", request, cancellationToken);

    public Task<AuthorityResult> DeleteAuthorityLinkCategoryAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/links/category/delete", new AuthIdRequest { Id = id }, cancellationToken);

    public Task<AuthorityResult> SaveAuthorityLinkSubAsync(string accessToken, AuthLinkNameSaveRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/links/sub", request, cancellationToken);

    public Task<AuthorityResult> DeleteAuthorityLinkSubAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/links/sub/delete", new AuthIdRequest { Id = id }, cancellationToken);

    public Task<AuthorityResult> SaveAuthorityLinkPageAsync(string accessToken, AuthLinkPageSaveRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/links/page", request, cancellationToken);

    public Task<AuthorityResult> DeleteAuthorityLinkPageAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/links/page/delete", new AuthIdRequest { Id = id }, cancellationToken);

    public Task<AuthRoleListDto> GetAuthorityRolesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthRoleListDto>(accessToken, "api/sync/authority/roles", cancellationToken);

    public Task<AuthorityResult> CreateAuthorityRoleAsync(string accessToken, AuthRoleSaveRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/roles", request, cancellationToken);

    public Task<AuthorityResult> DeleteAuthorityRoleAsync(string accessToken, AuthRoleSaveRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/roles/delete", request, cancellationToken);

    public Task<AuthReferralPageDto> GetAuthorityReferralAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthReferralPageDto>(accessToken, $"api/sync/authority/reference?id={id}", cancellationToken);

    public Task<AuthorityResult> SaveAuthorityReferrerAsync(string accessToken, AuthReferrerSaveRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/reference", request, cancellationToken);

    public Task<AuthSchoolSearchPageDto> SearchAuthorityReferralSchoolsAsync(string accessToken, string? q, int refId, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthSchoolSearchPageDto>(accessToken, $"api/sync/authority/reference/schools?q={Uri.EscapeDataString(q ?? "")}&refId={refId}", cancellationToken);

    public Task<AuthorityResult> AssignAuthoritySchoolAsync(string accessToken, AuthAssignSchoolRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/reference/assign", request, cancellationToken);

    public Task<AuthorityResult> UpdateAuthorityAssignAsync(string accessToken, AuthAssignUpdateRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/reference/assign/update", request, cancellationToken);

    public Task<AuthorityResult> DeleteAuthorityAssignAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/reference/assign/delete", new AuthIdRequest { Id = id }, cancellationToken);

    public Task<AuthCommissionPageDto> GetAuthorityCommissionAsync(
        string accessToken, int refId, DateTime? from, DateTime? to, string? status, int detailId, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/authority/commission?refId={refId}&status={Uri.EscapeDataString(status ?? "")}&detailId={detailId}";
        if (from is not null) url += $"&from={from:yyyy-MM-dd}";
        if (to is not null) url += $"&to={to:yyyy-MM-dd}";
        return GetItemAsync<AuthCommissionPageDto>(accessToken, url, cancellationToken);
    }

    public Task<AuthorityResult> PayAuthorityCommissionAsync(string accessToken, AuthCommissionPayRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/commission/pay", request, cancellationToken);

    public Task<AuthorityResult> CreateAuthoritySubAsync(string accessToken, AuthSubSignupRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/sub-authority", request, cancellationToken);

    public Task<AuthAccessPageDto> GetAuthorityPageAccessAsync(string accessToken, string? userName, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthAccessPageDto>(accessToken, $"api/sync/authority/page-access?userName={Uri.EscapeDataString(userName ?? "")}", cancellationToken);

    public Task<AuthorityResult> SaveAuthorityPageAccessAsync(string accessToken, AuthAccessSaveRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/page-access", request, cancellationToken);

    public Task<AuthProfileDto> GetAuthorityProfileAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthProfileDto>(accessToken, "api/sync/authority/profile", cancellationToken);

    public async Task<ProfileResult> SaveAuthorityProfileAsync(string accessToken, AuthProfileDto request, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/sync/authority/profile")
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await response.Content.ReadFromJsonAsync<ProfileResult>(JsonOptions, cancellationToken)
               ?? new ProfileResult { Error = "profile.needOnline" };
    }

    public Task<IReadOnlyList<AuthNoticeDto>> GetAdminNoticesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<AuthNoticeDto>(accessToken, "api/sync/admin-notices", cancellationToken);

    public Task<IReadOnlyList<AuthNoticeDto>> GetAuthorityNoticesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetListAsync<AuthNoticeDto>(accessToken, "api/sync/authority/notices", cancellationToken);

    public Task<AuthorityResult> SaveAuthorityNoticeAsync(string accessToken, AuthNoticeSaveRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/notices", request, cancellationToken);

    public Task<AuthorityResult> DeleteAuthorityNoticeAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/notices/delete", new AuthNoticeIdRequest { Id = id }, cancellationToken);

    public Task<AuthUnreadDto> GetAuthorityUnreadAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthUnreadDto>(accessToken, "api/sync/authority/messages/unread", cancellationToken);

    public Task<SchoolLinkSearchDto> SearchSchoolLinkSchoolsAsync(string accessToken, string? q, CancellationToken cancellationToken = default) =>
        GetItemAsync<SchoolLinkSearchDto>(accessToken, $"api/sync/authority/school-links/schools?q={Uri.EscapeDataString(q ?? "")}", cancellationToken);

    public Task<SchoolLinkPageDto> GetSchoolLinksAsync(string accessToken, int schoolId, CancellationToken cancellationToken = default) =>
        GetItemAsync<SchoolLinkPageDto>(accessToken, $"api/sync/authority/school-links/{schoolId}", cancellationToken);

    public Task<AuthorityResult> SaveSchoolLinksAsync(string accessToken, SchoolLinkSaveRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/school-links", request, cancellationToken);

    public Task<AuthorityMyPagesDto> GetAuthorityMyPagesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthorityMyPagesDto>(accessToken, "api/sync/authority/my-pages", cancellationToken);

    public Task<AuthMessagePageDto> GetAuthorityMessagesAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<AuthMessagePageDto>(accessToken, "api/sync/authority/messages", cancellationToken);

    public Task<AuthorityResult> ReadAuthorityMessageAsync(string accessToken, AuthMessageReadRequest request, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/messages/read", request, cancellationToken);

    public Task<AuthorityResult> DeleteAuthorityContactAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/messages/delete-contact", new AuthNoticeIdRequest { Id = id }, cancellationToken);

    public Task<AuthorityResult> DeleteAuthoritySupportAsync(string accessToken, int id, CancellationToken cancellationToken = default) =>
        PostAuthAsync(accessToken, "api/sync/authority/messages/delete-support", new AuthNoticeIdRequest { Id = id }, cancellationToken);

    private async Task<AuthorityResult> PostAuthAsync<T>(
        string accessToken, string url, T request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            var parsed = JsonSerializer.Deserialize<AuthorityResult>(body, JsonOptions);
            if (parsed is not null)
            {
                if (!response.IsSuccessStatusCode)
                    parsed.Succeeded = false;
                return parsed;
            }
        }
        catch (JsonException)
        {
        }
        return new AuthorityResult { Error = response.IsSuccessStatusCode ? "ab.failed" : body };
    }

    private async Task<SupportResult> PostSupportAsync<T>(
        string accessToken, string url, T request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            var parsed = JsonSerializer.Deserialize<SupportResult>(body, JsonOptions);
            if (parsed is not null)
            {
                if (!response.IsSuccessStatusCode)
                    parsed.Succeeded = false;
                return parsed;
            }
        }
        catch (JsonException)
        {
        }
        return new SupportResult { Error = response.IsSuccessStatusCode ? "sup.fail" : body };
    }

    private async Task<InvoiceResult> PostInvoiceAsync<T>(
        string accessToken, string url, T request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            var parsed = JsonSerializer.Deserialize<InvoiceResult>(body, JsonOptions);
            if (parsed is not null)
            {
                if (!response.IsSuccessStatusCode)
                    parsed.Succeeded = false;
                return parsed;
            }
        }
        catch (JsonException)
        {
        }
        return new InvoiceResult { Error = response.IsSuccessStatusCode ? "inv.payFail" : body };
    }

    private async Task<CommitteeResult> PostCommitteeAsync<T>(
        string accessToken, string url, T request, CancellationToken cancellationToken)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(request)
            };
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http().SendAsync(message, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            try
            {
                var parsed = JsonSerializer.Deserialize<CommitteeResult>(body, JsonOptions);
                if (parsed is not null)
                {
                    if (!response.IsSuccessStatusCode)
                        parsed.Succeeded = false;
                    return parsed;
                }
            }
            catch (JsonException)
            {
            }
            return new CommitteeResult { Error = response.IsSuccessStatusCode ? "cm.fail" : body };
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex) && OfflineApiStore.CanQueue(url))
        {
            await QueueWriteAsync(url, "committee", request, cancellationToken);
            return new CommitteeResult { Succeeded = true, Queued = true, Message = "sync.savedOffline" };
        }
    }

    private async Task<InventoryResult> PostInventoryAsync<T>(
        string accessToken, string url, T request, CancellationToken cancellationToken)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(request)
            };
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http().SendAsync(message, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            try
            {
                var parsed = JsonSerializer.Deserialize<InventoryResult>(body, JsonOptions);
                if (parsed is not null)
                {
                    if (!response.IsSuccessStatusCode)
                        parsed.Succeeded = false;
                    return parsed;
                }
            }
            catch (JsonException)
            {
            }
            return new InventoryResult { Error = response.IsSuccessStatusCode ? "inv.failed" : body };
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex) && OfflineApiStore.CanQueue(url))
        {
            var queued = await QueueWriteAsync(url, "inventory", request, cancellationToken);
            return new InventoryResult { Succeeded = true, Queued = true, Id = queued.Id, Message = "sync.savedOffline" };
        }
    }

    private async Task<DonationPayOrderResult> PostDonationPayOrderAsync(
        string accessToken, string url, CreateDonationPayOrdersRequest request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            var parsed = JsonSerializer.Deserialize<DonationPayOrderResult>(body, JsonOptions);
            if (parsed is not null)
            {
                if (!response.IsSuccessStatusCode)
                    parsed.Succeeded = false;
                return parsed;
            }
        }
        catch (JsonException)
        {
        }
        return new DonationPayOrderResult { Error = response.IsSuccessStatusCode ? "cm.fail" : body };
    }

    private async Task<DonationBulkEditResult> PostDonationBulkEditAsync<T>(
        string accessToken, string url, T request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            var parsed = JsonSerializer.Deserialize<DonationBulkEditResult>(body, JsonOptions);
            if (parsed is not null)
            {
                if (!response.IsSuccessStatusCode)
                    parsed.Succeeded = false;
                return parsed;
            }
        }
        catch (JsonException)
        {
        }
        return new DonationBulkEditResult { Error = response.IsSuccessStatusCode ? "cm.fail" : body };
    }

    private async Task<IReadOnlyList<DonorDueViewBlockDto>> PostDonorDueViewAsync(
        string accessToken, string url, DonorDueViewRequest request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            var parsed = JsonSerializer.Deserialize<List<DonorDueViewBlockDto>>(body, JsonOptions);
            if (parsed is not null) return parsed;
        }
        catch (JsonException) { }
        return [];
    }

    private async Task<DonorDueSmsResult> PostDonorDueSmsAsync(
        string accessToken, string url, DonorDueSmsRequest request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            var parsed = JsonSerializer.Deserialize<DonorDueSmsResult>(body, JsonOptions);
            if (parsed is not null)
            {
                if (!response.IsSuccessStatusCode) parsed.Succeeded = false;
                return parsed;
            }
        }
        catch (JsonException) { }
        return new DonorDueSmsResult { Error = response.IsSuccessStatusCode ? "cm.fail" : body };
    }

    private async Task<DonorLoginCreateResult> PostDonorLoginCreateAsync(
        string accessToken, string url, DonorLoginCreateRequest request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            var parsed = JsonSerializer.Deserialize<DonorLoginCreateResult>(body, JsonOptions);
            if (parsed is not null)
            {
                if (!response.IsSuccessStatusCode) parsed.Succeeded = false;
                return parsed;
            }
        }
        catch (JsonException) { }
        return new DonorLoginCreateResult { Error = response.IsSuccessStatusCode ? "cm.fail" : body };
    }

    private async Task<DonorLoginSmsResult> PostDonorLoginSmsAsync(
        string accessToken, string url, DonorLoginSmsRequest request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            var parsed = JsonSerializer.Deserialize<DonorLoginSmsResult>(body, JsonOptions);
            if (parsed is not null)
            {
                if (!response.IsSuccessStatusCode) parsed.Succeeded = false;
                return parsed;
            }
        }
        catch (JsonException) { }
        return new DonorLoginSmsResult { Error = response.IsSuccessStatusCode ? "cm.fail" : body };
    }

    private async Task<RoutineResult> PostRoutineAsync<T>(
        string accessToken, string url, T request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            var parsed = JsonSerializer.Deserialize<RoutineResult>(body, JsonOptions);
            if (parsed is not null)
            {
                if (!response.IsSuccessStatusCode)
                    parsed.Succeeded = false;
                return parsed;
            }
        }
        catch (JsonException)
        {
        }
        return new RoutineResult { Error = response.IsSuccessStatusCode ? "rt.fail" : body };
    }

    private async Task<SmsResult> PostSmsAsync<T>(
        string accessToken, string url, T request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        SmsResult? parsed = null;
        try
        {
            parsed = JsonSerializer.Deserialize<SmsResult>(body, JsonOptions);
        }
        catch (JsonException)
        {
        }
        if (parsed is not null)
        {
            if (!response.IsSuccessStatusCode)
            {
                parsed.Succeeded = false;
                if (string.IsNullOrWhiteSpace(parsed.Error))
                    parsed.Error = string.IsNullOrWhiteSpace(parsed.Message) ? "sms.fail" : parsed.Message;
            }
            return parsed;
        }
        return new SmsResult
        {
            Succeeded = false,
            Error = response.IsSuccessStatusCode || string.IsNullOrWhiteSpace(body) ? "sms.fail" : body.Trim()
        };
    }

    private async Task<SmsTemplateResult> PostSmsTemplateAsync<T>(
        string accessToken, string url, T request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            var parsed = JsonSerializer.Deserialize<SmsTemplateResult>(body, JsonOptions);
            if (parsed is not null)
            {
                if (!response.IsSuccessStatusCode)
                    parsed.Succeeded = false;
                return parsed;
            }
        }
        catch (JsonException)
        {
        }
        return new SmsTemplateResult { Error = response.IsSuccessStatusCode ? "sms.tplFail" : body };
    }

    public async Task<ExpenseDto?> GetExpenseOneAsync(string accessToken, int id, CancellationToken cancellationToken = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, $"api/sync/accounts/expense/{id}");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ExpenseDto>(JsonOptions, cancellationToken);
    }

    private async Task<AccountsResult> PostAccountsAsync<T>(
        string accessToken, string url, T request, CancellationToken cancellationToken)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(request)
            };
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http().SendAsync(message, cancellationToken);
            try
            {
                var parsed = await response.Content.ReadFromJsonAsync<AccountsResult>(JsonOptions, cancellationToken);
                if (parsed is not null)
                    return parsed;
            }
            catch (JsonException)
            {
            }
            return new AccountsResult { Error = "acc.failed" };
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex) && OfflineApiStore.CanQueue(url))
        {
            var queued = await QueueWriteAsync(url, "accounts", request, cancellationToken);
            return new AccountsResult { Succeeded = true, Queued = true, Saved = 1, ReceiptNo = queued.ReceiptNo };
        }
    }

    private static string QDates(DateTime? from, DateTime? to)
    {
        var q = "";
        if (from is not null) q += $"&from={from:yyyy-MM-dd}";
        if (to is not null) q += $"&to={to:yyyy-MM-dd}";
        return q;
    }

    private static string Q(string name, string? value) =>
        string.IsNullOrWhiteSpace(value) ? "" : $"&{name}={Uri.EscapeDataString(value.Trim())}";

    private static bool IsOfflineRead(Exception ex)
    {
        if (ex is HttpRequestException http
            && http.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return false;
        return OfflineApiStore.IsOffline(ex) || ex is HttpRequestException;
    }

    private static void MergeExamFilter(ExamFilterDto target, ExamFilterDto extra)
    {
        if (target.Classes.Count == 0) target.Classes = extra.Classes;
        if (target.Exams.Count == 0) target.Exams = extra.Exams;
        if (target.SubExams.Count == 0) target.SubExams = extra.SubExams;
        if (target.Groups.Count == 0) target.Groups = extra.Groups;
        if (target.Sections.Count == 0) target.Sections = extra.Sections;
        if (target.Shifts.Count == 0) target.Shifts = extra.Shifts;
        if (target.Subjects.Count == 0) target.Subjects = extra.Subjects;
        if (target.Grades.Count == 0) target.Grades = extra.Grades;
        if (target.CopyToExams.Count == 0) target.CopyToExams = extra.CopyToExams;
        if (target.CumulativeExams.Count == 0) target.CumulativeExams = extra.CumulativeExams;
        if (target.Schedules.Count == 0) target.Schedules = extra.Schedules;
    }


    public Task<HifzAssignedDto> GetHifzAssignedAsync(string accessToken, int studentId = 0, CancellationToken cancellationToken = default)
    {
        var url = "api/sync/hifz/assigned";
        if (studentId > 0)
            url += "?studentId=" + studentId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return GetItemAsync<HifzAssignedDto>(accessToken, url, cancellationToken);
    }

    public Task<HifzTeacherAccessDto> GetHifzTeachersAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<HifzTeacherAccessDto>(accessToken, "api/sync/hifz/teachers", cancellationToken);

    public Task<HifzResult> SaveHifzTeachersAsync(string accessToken, SaveHifzTeachersRequest request, CancellationToken cancellationToken = default) =>
        PostForAsync<SaveHifzTeachersRequest, HifzResult>(accessToken, "api/sync/hifz/teachers", request, cancellationToken);

    public Task<HifzClassConfigDto> GetHifzClassConfigAsync(string accessToken, CancellationToken cancellationToken = default) =>
        GetItemAsync<HifzClassConfigDto>(accessToken, "api/sync/hifz/class-config", cancellationToken);

    public Task<HifzResult> SaveHifzClassConfigAsync(string accessToken, SaveHifzClassConfigRequest request, CancellationToken cancellationToken = default) =>
        PostForAsync<SaveHifzClassConfigRequest, HifzResult>(accessToken, "api/sync/hifz/class-config", request, cancellationToken);

    public Task<IReadOnlyList<HifzStudentPickDto>> SearchHifzStudentsAsync(string accessToken, int classId, string? q, int take = 80, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/hifz/students?classId={classId}&take={take}";
        if (!string.IsNullOrWhiteSpace(q))
            url += "&q=" + Uri.EscapeDataString(q.Trim());
        return GetListAsync<HifzStudentPickDto>(accessToken, url, cancellationToken);
    }

    public Task<HifzOpeningDto> GetHifzOpeningAsync(string accessToken, int studentId, CancellationToken cancellationToken = default) =>
        GetItemAsync<HifzOpeningDto>(accessToken, $"api/sync/hifz/opening?studentId={studentId}", cancellationToken);

    public Task<HifzResult> SaveHifzOpeningAsync(string accessToken, SaveHifzOpeningRequest request, CancellationToken cancellationToken = default) =>
        PostForAsync<SaveHifzOpeningRequest, HifzResult>(accessToken, "api/sync/hifz/opening", request, cancellationToken);

    public Task<HifzEntryDto> GetHifzEntryAsync(string accessToken, int studentId, DateTime date, CancellationToken cancellationToken = default) =>
        GetItemAsync<HifzEntryDto>(accessToken, $"api/sync/hifz/entry?studentId={studentId}&date={date:yyyy-MM-dd}", cancellationToken);

    public Task<HifzResult> SaveHifzEntryAsync(string accessToken, SaveHifzEntryRequest request, CancellationToken cancellationToken = default) =>
        PostForAsync<SaveHifzEntryRequest, HifzResult>(accessToken, "api/sync/hifz/entry", request, cancellationToken);

    public Task<HifzProgressDto> GetHifzProgressAsync(string accessToken, int studentId, DateTime from, DateTime to, string? lang = null, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/hifz/progress?studentId={studentId}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}";
        if (!string.IsNullOrWhiteSpace(lang))
            url += "&lang=" + Uri.EscapeDataString(lang);
        return GetItemAsync<HifzProgressDto>(accessToken, url, cancellationToken);
    }

    public Task<HifzDailyReportDto> GetHifzDailyReportAsync(string accessToken, DateTime date, int classId, int sectionId = 0, int shiftId = 0, int groupId = 0, string? lang = null, CancellationToken cancellationToken = default)
    {
        var url = $"api/sync/hifz/daily-report?date={date:yyyy-MM-dd}&classId={classId}&sectionId={sectionId}&shiftId={shiftId}&groupId={groupId}";
        if (!string.IsNullOrWhiteSpace(lang))
            url += "&lang=" + Uri.EscapeDataString(lang);
        return GetItemAsync<HifzDailyReportDto>(accessToken, url, cancellationToken);
    }

    private async Task<TRes> PostForAsync<TReq, TRes>(string accessToken, string url, TReq request, CancellationToken cancellationToken)
        where TRes : new()
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        TRes? parsed = default;
        try
        {
            parsed = string.IsNullOrWhiteSpace(body) || body == "null"
                ? new TRes()
                : JsonSerializer.Deserialize<TRes>(body, JsonOptions);
        }
        catch (JsonException)
        {
        }
        if (parsed is not null)
            return parsed;
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                ExtractApiError(body) ?? $"Response status code does not indicate success: {(int)response.StatusCode} ({response.ReasonPhrase}).",
                null, response.StatusCode);
        return new TRes();
    }

    private async Task<T> GetItemAsync<T>(string accessToken, string url, CancellationToken cancellationToken) where T : new()
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, url);
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http().SendAsync(message, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    ExtractApiError(body) ?? $"Response status code does not indicate success: {(int)response.StatusCode} ({response.ReasonPhrase}).",
                    null,
                    response.StatusCode);
            }

            // Cache in background — do not await (SyncEngine SQLite writes can block 10–20s).
            var cacheBody = string.IsNullOrWhiteSpace(body) ? "{}" : body;
            _ = Task.Run(async () =>
            {
                try { await _offline.SaveAsync(url, cacheBody, CancellationToken.None); }
                catch { }
            });
            if (string.IsNullOrWhiteSpace(body) || body == "null")
                return new T();
            return JsonSerializer.Deserialize<T>(body, JsonOptions) ?? new T();
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex) || ex is HttpRequestException)
        {
            if (ex is HttpRequestException http
                && http.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw;
            var cached = await _offline.ReadAsync<T>(url, cancellationToken);
            if (cached is not null)
                return cached;
            throw;
        }
    }

    private static string? ExtractApiError(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String)
            {
                var detail = err.GetString();
                if (!string.IsNullOrWhiteSpace(detail)) return detail;
            }
        }
        catch (JsonException)
        {
        }
        return null;
    }

    private async Task<IReadOnlyList<T>> GetListAsync<T>(
        string accessToken, string url, CancellationToken cancellationToken)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, url);
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http().SendAsync(message, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    ExtractApiError(body) ?? $"Response status code does not indicate success: {(int)response.StatusCode} ({response.ReasonPhrase}).",
                    null,
                    response.StatusCode);
            }

            var listBody = string.IsNullOrWhiteSpace(body) ? "[]" : body;
            _ = Task.Run(async () =>
            {
                try { await _offline.SaveAsync(url, listBody, CancellationToken.None); }
                catch { }
            });
            return JsonSerializer.Deserialize<List<T>>(listBody, JsonOptions) ?? [];
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex) || ex is HttpRequestException)
        {
            if (ex is HttpRequestException http
                && http.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw;
            var cached = await _offline.ReadAsync<List<T>>(url, cancellationToken);
            if (cached is not null)
                return cached;
            throw;
        }
    }

    private async Task<IReadOnlyList<T>> GetListPostAsync<T>(
        string accessToken, string url, object request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<T>>(JsonOptions, cancellationToken) ?? [];
    }

    private async Task<ExamResult> PostExamAsync<T>(
        string accessToken, string url, T request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(request)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        HttpResponseMessage response;
        try
        {
            response = await Http().SendAsync(message, cancellationToken);
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex) && OfflineApiStore.CanQueue(url))
        {
            var queued = await QueueWriteAsync(url, "exam", request, cancellationToken);
            return new ExamResult { Succeeded = true, Queued = true, Id = queued.Id };
        }
        catch (Exception ex)
        {
            return new ExamResult { Succeeded = false, Error = ex.Message };
        }
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String)
                    {
                        var detail = err.GetString();
                        if (!string.IsNullOrWhiteSpace(detail))
                            return new ExamResult { Succeeded = false, Error = detail };
                    }
                }
                catch (JsonException)
                {
                }
                return new ExamResult { Succeeded = false, Error = "exam.failed" };
            }
            return JsonSerializer.Deserialize<ExamResult>(body, JsonOptions)
                   ?? new ExamResult { Succeeded = false, Error = "exam.failed" };
        }
    }

    private async Task<AttendanceResult> PostAttendanceAsync<T>(
        string accessToken, string url, T request, CancellationToken cancellationToken)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(request)
            };
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await Http().SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new AttendanceResult { Succeeded = false, Error = "att.failed" };
            return await response.Content.ReadFromJsonAsync<AttendanceResult>(JsonOptions, cancellationToken)
                   ?? new AttendanceResult { Succeeded = false, Error = "att.failed" };
        }
        catch (Exception ex) when (OfflineApiStore.IsOffline(ex) && OfflineApiStore.CanQueue(url))
        {
            await QueueWriteAsync(url, "attendance", request, cancellationToken);
            return new AttendanceResult { Succeeded = true, Queued = true, Saved = 1 };
        }
    }

    private static bool PayOrderHasTargets(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return false;
        try
        {
            var request = JsonSerializer.Deserialize<CreatePayOrdersRequest>(body, JsonOptions);
            if (request is null)
                return false;
            return request.StudentClassIDs.Any(x => x > 0)
                   || request.StudentIDs.Any(x => !string.IsNullOrWhiteSpace(x));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task<OfflineQueueResult> QueueWriteAsync<T>(string url, string kind, T request, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(request, JsonOptions);
        var queued = await _offline.EnqueueAsync(url, kind, json, cancellationToken);
        OfflineQueueChanged?.Invoke();
        return queued;
    }

    private async Task<AttendanceDownloadResult> DownloadAttendanceFileAsync(
        string accessToken, string url, string notFoundError, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return new AttendanceDownloadResult { Error = notFoundError };
        if (!response.IsSuccessStatusCode)
            return new AttendanceDownloadResult { Error = "att.dlFailed" };
        var name = response.Content.Headers.ContentDisposition?.FileNameStar
                   ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"')
                   ?? Path.GetFileName(url);
        return new AttendanceDownloadResult
        {
            Succeeded = true,
            FileName = string.IsNullOrWhiteSpace(name) ? "download" : name,
            ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream",
            Content = await response.Content.ReadAsByteArrayAsync(cancellationToken)
        };
    }

    private async Task<StudentInfoResult> PostStudentInfoAsync<T>(
        string accessToken, string url, T body, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(body)
        };
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await Http().SendAsync(message, cancellationToken);
        return await ReadStudentInfoResultAsync(response, cancellationToken);
    }

    private async Task<StudentInfoResult> ReadStudentInfoResultAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
            return new StudentInfoResult { Succeeded = false, Error = "si.failed" };
        return await response.Content.ReadFromJsonAsync<StudentInfoResult>(JsonOptions, cancellationToken)
               ?? new StudentInfoResult { Succeeded = false, Error = "si.failed" };
    }

    private async Task<StudentInfoResult> ReadFaultInfoResultAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return new StudentInfoResult { Succeeded = false, Error = "report.faultApiMissing" };
        if (!response.IsSuccessStatusCode)
            return new StudentInfoResult { Succeeded = false, Error = "report.faultFailed" };
        return await response.Content.ReadFromJsonAsync<StudentInfoResult>(JsonOptions, cancellationToken)
               ?? new StudentInfoResult { Succeeded = false, Error = "report.faultFailed" };
    }

    private async Task<SalaryResult> ReadSalaryResultAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
            return new SalaryResult { Succeeded = false, Error = "sal.failed" };
        return await response.Content.ReadFromJsonAsync<SalaryResult>(JsonOptions, cancellationToken)
               ?? new SalaryResult { Succeeded = false, Error = "sal.failed" };
    }

    private async Task<EmployeeResult> ReadEmployeeResultAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
            return new EmployeeResult { Succeeded = false, Error = "emp.failed" };
        return await response.Content.ReadFromJsonAsync<EmployeeResult>(JsonOptions, cancellationToken)
               ?? new EmployeeResult { Succeeded = false, Error = "emp.failed" };
    }

    private async Task<EducationYearResult> ReadYearResultAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
            return new EducationYearResult { Succeeded = false, Error = "sess.failed" };
        return await response.Content.ReadFromJsonAsync<EducationYearResult>(JsonOptions, cancellationToken)
               ?? new EducationYearResult { Succeeded = false, Error = "sess.failed" };
    }

    private async Task<HolidayResult> ReadHolidayResultAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
            return new HolidayResult { Succeeded = false, Error = "cal.failed" };
        return await response.Content.ReadFromJsonAsync<HolidayResult>(JsonOptions, cancellationToken)
               ?? new HolidayResult { Succeeded = false, Error = "cal.failed" };
    }

    private async Task<SubjectResult> ReadSubjectResultAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
            return new SubjectResult { Succeeded = false, Error = "subj.failed" };
        return await response.Content.ReadFromJsonAsync<SubjectResult>(JsonOptions, cancellationToken)
               ?? new SubjectResult { Succeeded = false, Error = "subj.failed" };
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var detail = TryReadError(body);
        throw new HttpRequestException(
            string.IsNullOrWhiteSpace(detail)
                ? $"Sync API returned {(int)response.StatusCode} ({response.ReasonPhrase})."
                : detail,
            null,
            response.StatusCode);
    }

    private static string? TryReadError(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
                return error.GetString();
            if (doc.RootElement.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String)
                return title.GetString();
        }
        catch (JsonException)
        {
        }

        var trimmed = body.Trim();
        return trimmed.Length is > 0 and < 400 ? trimmed : null;
    }

    private HttpClient Http() => _httpFactory.CreateClient(HttpClientName);
}

