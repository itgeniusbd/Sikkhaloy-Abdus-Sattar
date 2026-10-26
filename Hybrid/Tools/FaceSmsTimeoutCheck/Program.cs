using System.Reflection;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Sikkhaloy.SyncApi.Services;
using Sikkhaloy.SyncApi.Services.Face;

const int School = 1012;
var today = DateTime.Today;
DateTime At(string t) => today + TimeSpan.Parse(t);
var passed = 0; var failed = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) passed++; else failed++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(ok || detail == "" ? "" : "   -> " + detail)}");
}

var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["ConnectionStrings:EduHybrid"] = "Data Source=.; Initial Catalog=EduHybrid; Integrated Security=True; Encrypt=false; TrustServerCertificate=true; Connection Timeout=30;"
}).Build();
var svc = new FaceAttendanceService(new EduConnectionFactory(cfg), null!, null!, NullLogger<FaceAttendanceService>.Instance);
var ct = CancellationToken.None;

// ---- the pure window rule (reflection: the helper is internal)
var win = typeof(FaceAttendanceService).Assembly.GetType("Sikkhaloy.SyncApi.Services.Face.FaceSmsWindow")!;
var isWithin = win.GetMethod("IsWithin", BindingFlags.NonPublic | BindingFlags.Static)!;
bool Within(DateTime date, string sched, int timeout, DateTime now) => (bool)isWithin.Invoke(null, [date, TimeSpan.Parse(sched), timeout, now])!;
Check("window: before ScheduleTime+timeout", Within(today, "08:00", 30, At("08:29:59")));
Check("window: exactly at ScheduleTime+timeout is closed (strict >)", !Within(today, "08:00", 30, At("08:30:00")));
Check("window: after", !Within(today, "08:00", 30, At("08:45")));
Check("window: other day never sends", !Within(today.AddDays(-1), "08:00", 30, At("08:10")));
Check("window: timeout 0, schedule time already passed", !Within(today, "08:00", 0, At("08:00:01")));

await using var con = new SqlConnection(cfg.GetConnectionString("EduHybrid"));
await con.OpenAsync();
await using var tx = (SqlTransaction)await con.BeginTransactionAsync();

async Task<int> Exec(string sql, params (string, object)[] p)
{
    await using var c = new SqlCommand(sql, con, tx);
    foreach (var (n, v) in p) c.Parameters.AddWithValue(n, v);
    return await c.ExecuteNonQueryAsync();
}
async Task<object?> Scalar(string sql, params (string, object)[] p)
{
    await using var c = new SqlCommand(sql, con, tx);
    foreach (var (n, v) in p) c.Parameters.AddWithValue(n, v);
    var r = await c.ExecuteScalarAsync();
    return r is DBNull ? null : r;
}
async Task<List<int>> Ids(string sql, params (string, object)[] p)
{
    await using var c = new SqlCommand(sql, con, tx);
    foreach (var (n, v) in p) c.Parameters.AddWithValue(n, v);
    var l = new List<int>();
    await using var r = await c.ExecuteReaderAsync();
    while (await r.ReadAsync()) l.Add(r.GetInt32(0));
    return l;
}

// ---- fixtures: school 1012, SMS on for every kind, fake phone numbers, only the people a case assigns have a schedule
var year = (int)(await Scalar("SELECT TOP 1 EducationYearID FROM dbo.Education_Year WHERE SchoolID = @s AND (Status = N'True' OR IsActive = 1) ORDER BY CASE WHEN Status = N'True' THEN 0 ELSE 1 END, EducationYearID DESC", ("@s", School)))!;
await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_All_SMS_On = 1, Is_Student_All_SMS_Active = 1, Is_Student_Entry_SMS_ON = 1, Is_Student_Abs_SMS_ON = 1, Is_Student_Late_SMS_ON = 1, Is_Student_Exit_SMS_ON = 1, Is_Employee_SMS_Active = 1, Is_Employee_Abs_SMS_ON = 1, Is_Employee_Late_SMS_ON = 1, Is_Employee_SMS_OwnNumber = 0, Employee_SMS_Number = N'01700000000', Is_English_SMS = 1, SMS_TimeOut_Minute = 30, Is_Device_Attendance_Enable = 1, Is_Student_Attendance_Enable = 1, Is_Employee_Attendance_Enable = 1 WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.Attendance_Schedule_AssignStudent WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.Employee_Attendance_Schedule_Assign WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.Attendance_SMS WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.Employee_Leave WHERE SchoolID = @s AND @d BETWEEN LeaveStartDate AND LeaveEndDate", ("@s", School), ("@d", today));
await Exec("DELETE FROM dbo.Attendance_Leave WHERE SchoolID = @s AND @d BETWEEN StartDate AND EndDate", ("@s", School), ("@d", today));

var students = await Ids("""
SELECT TOP 16 s.StudentID FROM dbo.Student AS s
INNER JOIN dbo.StudentsClass AS sc ON sc.StudentID = s.StudentID AND sc.SchoolID = s.SchoolID AND sc.EducationYearID = @y
WHERE s.SchoolID = @s AND s.Status = N'Active' AND s.StudentsName IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM dbo.Attendance_Record r WHERE r.SchoolID = s.SchoolID AND r.AttendanceDate = @d AND (r.StudentID = s.StudentID OR r.StudentClassID = sc.StudentClassID))
ORDER BY s.StudentID
""", ("@y", year), ("@s", School), ("@d", today));
var employees = await Ids("""
SELECT TOP 6 e.EmployeeID FROM dbo.VW_Emp_Info AS e
WHERE e.SchoolID = @s AND e.Job_Status = N'Active' AND e.FirstName IS NOT NULL AND e.LastName IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM dbo.Employee_Attendance_Record r WHERE r.SchoolID = e.SchoolID AND r.AttendanceDate = @d AND r.EmployeeID = e.EmployeeID)
ORDER BY e.EmployeeID
""", ("@s", School), ("@d", today));
if (students.Count < 16 || employees.Count < 6) { Console.WriteLine($"not enough fixtures: {students.Count} students, {employees.Count} employees"); return 2; }
for (var i = 0; i < students.Count; i++)
    await Exec("UPDATE dbo.Student SET SMSPhoneNo = @p WHERE StudentID = @i", ("@p", $"0171000{i:0000}"), ("@i", students[i]));

await Exec("INSERT INTO dbo.Attendance_Schedule (SchoolID, RegistrationID, ScheduleName, LateEntryTime, Date, StartTime, EndTime) VALUES (@s, 0, N'kb-sms-test', '09:00', @d, '08:00', '14:00')", ("@s", School), ("@d", today));
var schedule = (int)(await Scalar("SELECT MAX(ScheduleID) FROM dbo.Attendance_Schedule WHERE SchoolID = @s AND ScheduleName = N'kb-sms-test'", ("@s", School)))!;
await Exec("INSERT INTO dbo.Attendance_Schedule_Day (ScheduleID, SchoolID, RegistrationID, Day, LateEntryTime, StartTime, EndTime, Is_OnDay) VALUES (@sch, @s, 0, @day, '09:00', '08:00', '14:00', 1)", ("@sch", schedule), ("@s", School), ("@day", today.DayOfWeek.ToString()));

async Task Assign(bool student, int id)
{
    if (student)
        await Exec("INSERT INTO dbo.Attendance_Schedule_AssignStudent (SchoolID, RegistrationID, ScheduleID, StudentID, Entry_Confirmation, Exit_Confirmation, Date, Is_Abs_SMS, Is_Late_SMS) VALUES (@s, 0, @sch, @i, 1, 1, @d, 1, 1)", ("@s", School), ("@sch", schedule), ("@i", id), ("@d", today));
    else
        await Exec("INSERT INTO dbo.Employee_Attendance_Schedule_Assign (SchoolID, RegistrationID, EmployeeID, ScheduleID, Is_Abs_SMS, Is_Late_SMS) VALUES (@s, 0, @i, @sch, 1, 1)", ("@s", School), ("@sch", schedule), ("@i", id));
}
async Task Unassign()
{
    await Exec("DELETE FROM dbo.Attendance_Schedule_AssignStudent WHERE SchoolID = @s", ("@s", School));
    await Exec("DELETE FROM dbo.Employee_Attendance_Schedule_Assign WHERE SchoolID = @s", ("@s", School));
}
Task Timeout(int minutes) => Exec("UPDATE dbo.Attendance_Device_Setting SET SMS_TimeOut_Minute = @m WHERE SchoolID = @s", ("@m", minutes), ("@s", School));

async Task<AutoAbsentSummary> Absent(string now)
{
    var school = new AutoAbsentSchool(School, true, true, false);
    var events = new List<FaceEvent>();
    var summary = await svc.RunAutoAbsentSchoolAsync(con, tx, school, At(now), TimeSpan.FromSeconds(60), ct, events);
    // the worker hands the events to the notifier after its commit; here the same call runs inside the test transaction (no push configured)
    foreach (var e in events)
        await svc.Notifier.NotifyAsync(e, ct, con, tx, At(now));
    return summary;
}

async Task<(string Outcome, string? Reason, string? Status)> Apply(string kind, int id, string effective, string now)
{
    var o = await svc.ApplyAttendanceAsync(con, tx, School, kind, id, At(effective), ct, At(now));
    if (o.Notice is { } notice)
        await svc.Notifier.NotifyAsync(notice, ct, con, tx, At(now));   // after the commit in production
    return (o.Outcome, o.Reason, o.Status);
}
async Task<List<(string Status, TimeSpan Sched, int Timeout)>> Sms(bool student, int id)
{
    await using var c = new SqlCommand($"SELECT AttendanceStatus, ScheduleTime, ISNULL(SMS_TimeOut, -1) FROM dbo.Attendance_SMS WHERE SchoolID = @s AND {(student ? "StudentID" : "EmployeeID")} = @i AND AttendanceDate = @d ORDER BY Attendance_SMSID", con, tx);
    c.Parameters.AddWithValue("@s", School); c.Parameters.AddWithValue("@i", id); c.Parameters.AddWithValue("@d", today);
    var l = new List<(string, TimeSpan, int)>();
    await using var r = await c.ExecuteReaderAsync();
    while (await r.ReadAsync()) l.Add((r.GetString(0).Trim(), r.IsDBNull(1) ? TimeSpan.Zero : new TimeSpan(((TimeSpan)r.GetValue(1)).Hours, ((TimeSpan)r.GetValue(1)).Minutes, 0), r.GetInt32(2)));
    return l;
}
async Task<List<string>> Rows(bool student, int id)
{
    await using var c = new SqlCommand(student
        ? "SELECT Attendance FROM dbo.Attendance_Record WHERE SchoolID = @s AND StudentID = @i AND AttendanceDate = @d ORDER BY AttendanceRecordID"
        : "SELECT AttendanceStatus FROM dbo.Employee_Attendance_Record WHERE SchoolID = @s AND EmployeeID = @i AND AttendanceDate = @d ORDER BY Employee_Attendance_RecordID", con, tx);
    c.Parameters.AddWithValue("@s", School); c.Parameters.AddWithValue("@i", id); c.Parameters.AddWithValue("@d", today);
    var l = new List<string>();
    await using var r = await c.ExecuteReaderAsync();
    while (await r.ReadAsync()) l.Add(r.GetString(0).Trim());
    return l;
}
string J(IEnumerable<string> x) => string.Join(",", x);
string JS(List<(string Status, TimeSpan Sched, int Timeout)> x) => string.Join(" | ", x.Select(s => $"{s.Status}@{s.Sched:hh\\:mm}/{s.Timeout}"));

// ================= B1 auto-absent worker rows =================
Console.WriteLine("--- auto-absent: students");
await Timeout(30);
await Assign(true, students[0]);
var s1 = await Absent("09:10:30");
var smsA = await Sms(true, students[0]);
Check("within timeout: Abs row written, absent SMS queued once (ScheduleTime = late time 09:00, timeout 30)",
    J(await Rows(true, students[0])) == "Abs" && smsA.Count == 1 && smsA[0].Status == "Abs" && smsA[0].Sched == TimeSpan.Parse("09:00") && smsA[0].Timeout == 30 && s1.Absent == 1 && s1.SmsSkipped == 0, $"{J(await Rows(true, students[0]))} / {JS(smsA)} / {s1}");
var s1b = await Absent("09:11:30");
await Absent("09:20:00");
Check("two more runs: no duplicate row, no duplicate SMS", J(await Rows(true, students[0])) == "Abs" && (await Sms(true, students[0])).Count == 1 && s1b.Absent == 0);
await Unassign();

await Assign(true, students[1]);
var s2 = await Absent("10:00:00");
Check("after timeout (restart / downtime catch-up): Abs row exists, NO SMS, counted as skipped",
    J(await Rows(true, students[1])) == "Abs" && (await Sms(true, students[1])).Count == 0 && s2.Absent == 1 && s2.SmsSkipped == 1, $"{J(await Rows(true, students[1]))} / {JS(await Sms(true, students[1]))} / {s2}");
await Absent("10:01:00");
Check("catch-up run again: still one row, still no SMS", J(await Rows(true, students[1])) == "Abs" && (await Sms(true, students[1])).Count == 0);
await Unassign();

await Timeout(0);
await Assign(true, students[2]);
await Absent("09:10:30");
Check("timeout 0: Abs row exists, no SMS (same as desktop: such a school needs a real value)", J(await Rows(true, students[2])) == "Abs" && (await Sms(true, students[2])).Count == 0, JS(await Sms(true, students[2])));
await Unassign();
await Timeout(30);

await Assign(true, students[3]);
await Absent("09:30:00");
Check("exactly at late time + timeout: no SMS (strict, like the sender)", J(await Rows(true, students[3])) == "Abs" && (await Sms(true, students[3])).Count == 0, JS(await Sms(true, students[3])));
await Unassign();

Console.WriteLine("--- auto-absent: employees");
await Assign(false, employees[0]);
await Absent("09:10:30");
var smsE = await Sms(false, employees[0]);
Check("employee within timeout: Abs row + one SMS", J(await Rows(false, employees[0])) == "Abs" && smsE.Count == 1 && smsE[0].Sched == TimeSpan.Parse("09:00"), $"{J(await Rows(false, employees[0]))} / {JS(smsE)}");
await Unassign();
await Assign(false, employees[1]);
var e2 = await Absent("10:00:00");
Check("employee after timeout: Abs row, no SMS", J(await Rows(false, employees[1])) == "Abs" && (await Sms(false, employees[1])).Count == 0 && e2.SmsSkipped == 1, $"{J(await Rows(false, employees[1]))} / {JS(await Sms(false, employees[1]))}");
await Unassign();

// ================= B2 punches =================
Console.WriteLine("--- punches (kiosk / phone path = ApplyAttendanceAsync, live and offline-queued)");
var P = 4; // students[4..]
await Assign(true, students[P]);
var r1 = await Apply("S", students[P], "07:55:10", "07:55:20");
var m1 = await Sms(true, students[P]);
Check("Pre punch within timeout: row + entry SMS, ScheduleTime = punch time", r1.Status == "Pre" && m1.Count == 1 && m1[0].Sched == TimeSpan.Parse("07:55"), $"{r1} / {JS(m1)}");
var r1d = await Apply("S", students[P], "07:56:10", "07:56:20");
Check("second punch is a Duplicate, no second SMS", r1d.Outcome == "Duplicate" && (await Sms(true, students[P])).Count == 1, r1d.ToString());
var r1x = await Apply("S", students[P], "14:05:10", "14:05:20");
var m1x = await Sms(true, students[P]);
Check("exit punch within timeout: exit SMS queued (ScheduleTime = exit time), once", r1x.Reason == "Exit" && m1x.Count == 2 && m1x[1].Status == "Exit" && m1x[1].Sched == TimeSpan.Parse("14:05"), $"{r1x} / {JS(m1x)}");

await Assign(true, students[P + 1]);
var r2 = await Apply("S", students[P + 1], "07:55:10", "08:40:00");
Check("Pre punch that arrives after the timeout (offline queue): attendance saved, NO SMS", r2.Outcome == "Applied" && r2.Status == "Pre" && J(await Rows(true, students[P + 1])) == "Pre" && (await Sms(true, students[P + 1])).Count == 0, $"{r2} / {JS(await Sms(true, students[P + 1]))}");

await Assign(true, students[P + 2]);
var r3 = await Apply("S", students[P + 2], "08:30:10", "08:30:20");
var m3 = await Sms(true, students[P + 2]);
Check("Late punch within timeout: late SMS queued with the punch time", r3.Status == "Late" && m3.Count == 1 && m3[0].Status == "Late" && m3[0].Sched == TimeSpan.Parse("08:30"), $"{r3} / {JS(m3)}");
await Assign(true, students[P + 3]);
var r4 = await Apply("S", students[P + 3], "08:30:10", "09:20:00");
Check("Late punch that arrives after the timeout: row saved, NO SMS", r4.Status == "Late" && J(await Rows(true, students[P + 3])) == "Late" && (await Sms(true, students[P + 3])).Count == 0, $"{r4} / {JS(await Sms(true, students[P + 3]))}");

// Abs -> Late Abs, live, within timeout
await Assign(true, students[P + 4]);
await Absent("09:10:30");
Check("setup: Abs row + Abs SMS exist", J(await Rows(true, students[P + 4])) == "Abs" && (await Sms(true, students[P + 4])).Count == 1);
var r5 = await Apply("S", students[P + 4], "09:20:10", "09:20:20");
var m5 = await Sms(true, students[P + 4]);
Check("Abs -> Late Abs within timeout: one row, unsent Abs SMS cancelled, late-absent SMS queued at punch time",
    r5.Status == "Late Abs" && J(await Rows(true, students[P + 4])) == "Late Abs" && m5.Count == 1 && m5[0].Status == "Late Abs" && m5[0].Sched == TimeSpan.Parse("09:20"), $"{r5} / {J(await Rows(true, students[P + 4]))} / {JS(m5)}");

// Abs -> Late Abs, offline punch arriving after the timeout
await Assign(true, students[P + 5]);
await Absent("09:10:30");
var r6 = await Apply("S", students[P + 5], "09:20:10", "10:10:00");
Check("Abs -> Late Abs punch arriving after the timeout: row converted, NO late-absent SMS, Abs SMS cancelled",
    r6.Status == "Late Abs" && J(await Rows(true, students[P + 5])) == "Late Abs" && (await Sms(true, students[P + 5])).Count == 0, $"{r6} / {JS(await Sms(true, students[P + 5]))}");

// auto-absent after the timeout, then a (live) punch
await Assign(true, students[P + 6]);
await Absent("10:00:00");
var r7 = await Apply("S", students[P + 6], "10:05:10", "10:05:20");
var m7 = await Sms(true, students[P + 6]);
Check("catch-up Abs (no SMS), later live punch: Late Abs SMS follows the punch time (live punch is inside its own window)", r7.Status == "Late Abs" && m7.Count == 1 && m7[0].Sched == TimeSpan.Parse("10:05"), $"{r7} / {JS(m7)}");

// timeout 0
await Timeout(0);
await Assign(true, students[P + 7]);
var r8 = await Apply("S", students[P + 7], "08:30:10", "08:30:20");
Check("timeout 0: Late punch saved, no SMS", r8.Status == "Late" && J(await Rows(true, students[P + 7])) == "Late" && (await Sms(true, students[P + 7])).Count == 0, $"{r8} / {JS(await Sms(true, students[P + 7]))}");
await Timeout(30);

Console.WriteLine("--- punches: staff");
await Assign(false, employees[2]);
var q1 = await Apply("E", employees[2], "08:30:10", "08:30:20");
var n1 = await Sms(false, employees[2]);
Check("staff Late within timeout: SMS queued", q1.Status == "Late" && n1.Count == 1 && n1[0].Sched == TimeSpan.Parse("08:30"), $"{q1} / {JS(n1)}");
await Assign(false, employees[3]);
var q2 = await Apply("E", employees[3], "08:30:10", "09:20:00");
Check("staff Late arriving after the timeout: row saved, NO SMS", q2.Status == "Late" && J(await Rows(false, employees[3])) == "Late" && (await Sms(false, employees[3])).Count == 0, $"{q2} / {JS(await Sms(false, employees[3]))}");
await Assign(false, employees[4]);
await Absent("09:10:30");
var q3 = await Apply("E", employees[4], "09:20:10", "10:10:00");
Check("staff Abs -> Late Abs after the timeout: converted, NO SMS, Abs SMS cancelled", q3.Status == "Late Abs" && J(await Rows(false, employees[4])) == "Late Abs" && (await Sms(false, employees[4])).Count == 0, $"{q3} / {JS(await Sms(false, employees[4]))}");

await tx.RollbackAsync();
Console.WriteLine($"\nrolled back. passed={passed} failed={failed}");
return failed == 0 ? 0 : 1;