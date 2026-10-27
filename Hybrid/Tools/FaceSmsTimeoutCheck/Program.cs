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
var year = (int)(await Scalar("SELECT TOP 1 EducationYearID FROM dbo.Education_Year WHERE SchoolID = @s AND (Status = N'True' OR IsActive = 1 OR StartDate <= CONVERT(date, GETDATE())) ORDER BY CASE WHEN StartDate <= CONVERT(date, GETDATE()) AND ISNULL(EndDate, '9999-12-31') >= CONVERT(date, GETDATE()) THEN 0 WHEN IsActive = 1 THEN 1 WHEN Status = N'True' THEN 2 ELSE 3 END, StartDate DESC, EducationYearID DESC", ("@s", School)))!;
await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_All_SMS_On = 1, Is_Student_All_SMS_Active = 1, Is_Student_Entry_SMS_ON = 1, Is_Student_Abs_SMS_ON = 1, Is_Student_Late_SMS_ON = 1, Is_Student_Exit_SMS_ON = 1, Is_Employee_SMS_Active = 1, Is_Employee_Abs_SMS_ON = 1, Is_Employee_Late_SMS_ON = 1, Is_Employee_SMS_OwnNumber = 0, Employee_SMS_Number = N'01700000000', Is_English_SMS = 1, SMS_TimeOut_Minute = 30, Is_Device_Attendance_Enable = 1, Is_Student_Attendance_Enable = 1, Is_Employee_Attendance_Enable = 1 WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.Attendance_Schedule_AssignStudent WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.Employee_Attendance_Schedule_Assign WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.Attendance_SMS WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.Employee_Leave WHERE SchoolID = @s AND @d BETWEEN LeaveStartDate AND LeaveEndDate", ("@s", School), ("@d", today));
await Exec("DELETE FROM dbo.Attendance_Leave WHERE SchoolID = @s AND @d BETWEEN StartDate AND EndDate", ("@s", School), ("@d", today));

// real rows of today (somebody used the local database today) must not use up the fixtures: removed inside the rolled-back test transaction only
await Exec("DELETE FROM dbo.Employee_Attendance_Record WHERE SchoolID = @s AND AttendanceDate = @d", ("@s", School), ("@d", today));
await Exec("DELETE FROM dbo.Attendance_Record WHERE SchoolID = @s AND AttendanceDate = @d", ("@s", School), ("@d", today));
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

// ================= B3 DropTriggerQueuedAsync only removes the row of the insert it follows =================
Console.WriteLine("--- DropTriggerQueuedAsync: status + schedule minute of the row just inserted");
{
    var dropM = win.GetMethod("DropTriggerQueuedAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
    var markM = win.GetMethod("MarkAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
    async Task<int> Drop(int id, int mark, string status, string trig, string sched) =>
        await (Task<int>)dropM.Invoke(null, [con, tx, true, School, id, today, mark, status, TimeSpan.Parse(trig), TimeSpan.Parse(sched), At("08:31"), ct])!;
    var who = students[14];
    await Assign(true, who);
    var cls = await Ids("SELECT TOP 1 sc.ClassID FROM dbo.StudentsClass sc WHERE sc.StudentID = @i AND sc.EducationYearID = @y", ("@i", who), ("@y", year));
    var scid = await Ids("SELECT TOP 1 sc.StudentClassID FROM dbo.StudentsClass sc WHERE sc.StudentID = @i AND sc.EducationYearID = @y", ("@i", who), ("@y", year));
    async Task Raw(string status, string entry) => await Exec("INSERT INTO dbo.Attendance_Record (SchoolID, RegistrationID, EducationYearID, StudentID, ClassID, StudentClassID, Attendance_ScheduleID, Attendance, AttendanceDate, EntryTime, Is_OUT, IsFromDevice) VALUES (@s, 0, @y, @i, @c, @sc, @sch, @st, @d, @e, 0, 1)",
        ("@s", School), ("@y", year), ("@i", who), ("@c", cls[0]), ("@sc", scid[0]), ("@sch", schedule), ("@st", status), ("@d", today), ("@e", TimeSpan.Parse(entry)));
    var mark0 = (int)await (Task<int>)markM.Invoke(null, [con, tx, ct])!;
    await Raw("Pre", "07:40");                                                     // old trigger queues Pre@07:40
    await Exec("DELETE FROM dbo.Attendance_Record WHERE SchoolID = @s AND StudentID = @i AND AttendanceDate = @d", ("@s", School), ("@i", who), ("@d", today));
    await Raw("Late", "08:30");                                                    // old trigger queues Late@08:30
    var before = await Sms(true, who);
    Check("setup: the old trigger queued two SMS (Pre@07:40, Late@08:30) for the person", before.Count == 2 && before[0].Status == "Pre" && before[1].Status == "Late", JS(before));
    var d1 = await Drop(who, mark0, "Late", "08:31", "08:31");
    Check("other minute: nothing removed", d1 == 0 && (await Sms(true, who)).Count == 2, JS(await Sms(true, who)));
    await Drop(who, mark0, "Abs", "08:30", "08:30");
    Check("other status: nothing removed", (await Sms(true, who)).Count == 2, JS(await Sms(true, who)));
    await Drop(who, mark0, "Late", "08:30", "08:30");
    var left = await Sms(true, who);
    Check("same status + minute: only that row removed, the other writer's SMS stays", left.Count == 1 && left[0].Status == "Pre", JS(left));
    await Drop(who, mark0, "Pre", "07:40", "07:40");
    Check("its own row is removed with its own status/minute", (await Sms(true, who)).Count == 0, JS(await Sms(true, who)));
}

// ================= B4 LoadRecordsAsync: key seeks, no table lock, same rows as the old OR query =================
Console.WriteLine("--- LoadRecordsAsync on the biggest local school (no lock escalation, same rows as the old query)");
if (Environment.GetEnvironmentVariable("FACECHECK_SKIP_BIG") != "1")   // the biggest-school scan takes minutes; set FACECHECK_SKIP_BIG=1 for a quick run
{
    var load = typeof(FaceAttendanceService).GetMethod("LoadRecordsAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
    const int Big = 1002;
    var sample = new List<(int Id, int Scid, int Cls, DateTime D)>();
    await using (var c = new SqlCommand("SELECT TOP 40 StudentID, StudentClassID, ClassID, AttendanceDate FROM dbo.Attendance_Record TABLESAMPLE (1 PERCENT) WHERE SchoolID = @s AND AttendanceDate >= '20260101' AND StudentClassID IS NOT NULL AND ClassID IS NOT NULL", con, tx))
    {
        c.Parameters.AddWithValue("@s", Big);
        await using var r = await c.ExecuteReaderAsync();
        while (await r.ReadAsync()) sample.Add((r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetDateTime(3)));
    }
    Check("sample of persons of the biggest school found", sample.Count >= 10, sample.Count.ToString());
    int differ = 0, tableLocks = 0, maxKeys = 0; double ms = 0;
    foreach (var s in sample)
    {
        await using (var sp = new SqlCommand("SAVE TRANSACTION kbLoad", con, tx)) await sp.ExecuteNonQueryAsync();
        var baseKeys = Convert.ToInt32(await Scalar("SELECT COUNT(*) FROM sys.dm_tran_locks WHERE request_session_id = @@SPID AND resource_type = 'KEY' AND resource_associated_entity_id IN (SELECT hobt_id FROM sys.partitions WHERE object_id = OBJECT_ID(N'dbo.Attendance_Record'))"));
        var baseTable = Convert.ToInt32(await Scalar("SELECT COUNT(*) FROM sys.dm_tran_locks WHERE request_session_id = @@SPID AND resource_type = 'OBJECT' AND resource_associated_entity_id = OBJECT_ID(N'dbo.Attendance_Record') AND request_mode IN ('S','U','X','SIX')"));
        var t0 = DateTime.UtcNow;
        var rows = await (Task<List<ScheduleRecord>>)load.Invoke(null, [con, tx, true, Big, s.Id, s.Cls, s.Scid, s.D, ct])!;
        ms += (DateTime.UtcNow - t0).TotalMilliseconds;
        // only the locks of Attendance_Record, and only the ones this call took (the test's own earlier writes are not counted)
        const string mine = "request_session_id = @@SPID AND ((resource_type = 'OBJECT' AND resource_associated_entity_id = OBJECT_ID(N'dbo.Attendance_Record')) OR (resource_type IN ('KEY','PAGE') AND resource_associated_entity_id IN (SELECT hobt_id FROM sys.partitions WHERE object_id = OBJECT_ID(N'dbo.Attendance_Record'))))";
        var keys = Convert.ToInt32(await Scalar($"SELECT COUNT(*) FROM sys.dm_tran_locks WHERE {mine} AND resource_type = 'KEY'")) - baseKeys;
        tableLocks += Convert.ToInt32(await Scalar($"SELECT COUNT(*) FROM sys.dm_tran_locks WHERE {mine} AND resource_type = 'OBJECT' AND request_mode IN ('S','U','X','SIX')")) - baseTable;
        maxKeys = Math.Max(maxKeys, keys);
        var oldIds = await Ids("SELECT AttendanceRecordID FROM dbo.Attendance_Record WHERE SchoolID = @s AND AttendanceDate = @d AND (StudentID = @i OR StudentClassID = @c) ORDER BY AttendanceRecordID", ("@s", Big), ("@d", s.D), ("@i", s.Id), ("@c", s.Scid));
        if (!rows.Select(x => x.Id).OrderBy(x => x).SequenceEqual(oldIds)) differ++;
        await using (var rb = new SqlCommand("ROLLBACK TRANSACTION kbLoad", con, tx)) await rb.ExecuteNonQueryAsync();
    }
    Check($"same rows as the old OR query for all {sample.Count} sampled persons", differ == 0, $"{differ} differ");
    Check("no table-level S/U/X lock (no lock escalation)", tableLocks == 0, $"{tableLocks}");
    Check("only key locks of the person's own rows are held", maxKeys < 1000, $"max {maxKeys} key locks");
    Check("about a few ms per call", ms / Math.Max(1, sample.Count) < 50, $"{ms / Math.Max(1, sample.Count):0.0} ms average over {sample.Count} calls (old query: ~57 ms with a table lock)");
}

// ================= B5 auto-absent school selection: four modes =================
Console.WriteLine("--- auto-absent school selection (AUTO / forced on / forced off, desktop activity, mixed grace)");
{
    async Task<AutoAbsentSchool?> Pick(AutoAbsentPolicy? p, int school = School) => (await svc.LoadAutoAbsentSchoolsAsync(con, ct, tx, p)).FirstOrDefault(x => x.SchoolId == school);
    var auto = new AutoAbsentPolicy();                                       // production default: DefaultForFaceSchools = true
    var autoOff = new AutoAbsentPolicy(DefaultForFaceSchools: false);         // config switch FaceAutoAbsent:DefaultForFaceSchools = false
    // the earlier checks of this run wrote punch rows without a Hybrid_Face_Punch: start from a school with no attendance in the lookback window
    await Exec("DELETE FROM dbo.Attendance_Record WHERE SchoolID = @s AND AttendanceDate >= DATEADD(DAY, -8, @d)", ("@s", School), ("@d", today));
    await Exec("DELETE FROM dbo.Employee_Attendance_Record WHERE SchoolID = @s AND AttendanceDate >= DATEADD(DAY, -8, @d)", ("@s", School), ("@d", today));
    await Exec("DELETE FROM dbo.Attendance_Record_Device WHERE SchoolID = @s", ("@s", School));
    await Exec("UPDATE dbo.Device_Institution_Mapping SET IsActive = 0 WHERE SchoolID = @s", ("@s", School));

    // ---- mode AUTO, the column is not there yet (live today) / a school with no history at all
    var hadColumn = Convert.ToInt32(await Scalar("SELECT CASE WHEN COL_LENGTH(N'dbo.Hybrid_Face_Setting', N'AutoAbsent') IS NULL THEN 0 ELSE 1 END")) == 1;
    if (!hadColumn)
    {
        Check("AUTO, no column, tablet-only school: ON, not mixed", await Pick(auto) is { Mixed: false });
        Check("AUTO switched off by config (DefaultForFaceSchools = false): OFF", await Pick(autoOff) is null);
        await Exec("ALTER TABLE dbo.Hybrid_Face_Setting ADD AutoAbsent bit NULL");
    }
    else
        await Exec("UPDATE dbo.Hybrid_Face_Setting SET AutoAbsent = NULL WHERE SchoolID = @s", ("@s", School));
    Check("AUTO (NULL), tablet-only school: ON, not mixed", await Pick(auto) is { Mixed: false });
    Check("AUTO (NULL) + config AUTO switch off: OFF", await Pick(autoOff) is null);

    const int NewSchool = 99991;   // a face school with zero history: no year, no attendance, no devices
    await Exec("INSERT INTO dbo.Hybrid_Face_Setting (SchoolID, KioskEnabled, TeacherPhoneEnabled) VALUES (@s, 1, 0)", ("@s", NewSchool));
    var fresh = await Pick(auto, NewSchool);
    Check("brand-new face school with no history: treated as tablet-only = ON (not mixed)", fresh is { Mixed: false }, $"{fresh}");

    // ---- forced on / forced off
    await Exec("UPDATE dbo.Hybrid_Face_Setting SET AutoAbsent = 0 WHERE SchoolID = @s", ("@s", School));
    Check("forced OFF (0), tablet-only school: OFF", await Pick(auto) is null);
    Check("forced OFF stays off with every config", await Pick(autoOff) is null);
    await Exec("UPDATE dbo.Hybrid_Face_Setting SET AutoAbsent = 1 WHERE SchoolID = @s", ("@s", School));
    Check("forced ON (1), tablet-only school: ON, not mixed", await Pick(auto) is { Mixed: false });
    Check("forced ON also works with the AUTO switch off in config", await Pick(autoOff) is { Mixed: false });

    // ---- a desktop-style punch row (IsFromDevice = 1, nobody in Hybrid_Face_Punch points at it)
    var who = students[15];
    var cls = (await Ids("SELECT TOP 1 sc.ClassID FROM dbo.StudentsClass sc WHERE sc.StudentID = @i AND sc.EducationYearID = @y", ("@i", who), ("@y", year)))[0];
    var scid = (await Ids("SELECT TOP 1 sc.StudentClassID FROM dbo.StudentsClass sc WHERE sc.StudentID = @i AND sc.EducationYearID = @y", ("@i", who), ("@y", year)))[0];
    await Exec("INSERT INTO dbo.Attendance_Record (SchoolID, RegistrationID, EducationYearID, StudentID, ClassID, StudentClassID, Attendance_ScheduleID, Attendance, AttendanceDate, EntryTime, Is_OUT, IsFromDevice) VALUES (@s, 0, @y, @i, @c, @sc, @sch, N'Pre', @d, '07:50', 0, 1)",
        ("@s", School), ("@y", year), ("@i", who), ("@c", cls), ("@sc", scid), ("@sch", schedule), ("@d", today.AddDays(-1)));
    var recId = (int)(await Scalar("SELECT MAX(AttendanceRecordID) FROM dbo.Attendance_Record WHERE SchoolID = @s AND StudentID = @i", ("@s", School), ("@i", who)))!;
    Check("a desktop-style punch row yesterday = desktop activity", await svc.HasDesktopActivityAsync(con, tx, School, today, 7, ct));
    var mixed = await Pick(auto);
    Check("forced ON + desktop activity: served, flagged Mixed", mixed is { Mixed: true }, $"{mixed}");
    Check("mixed school waits the longer grace (10 min); a normal school the normal one; a longer normal grace is kept",
        FaceAttendanceService.GraceFor(mixed!, TimeSpan.FromSeconds(60), auto) == TimeSpan.FromMinutes(10) && FaceAttendanceService.GraceFor(mixed! with { Mixed = false }, TimeSpan.FromSeconds(60), auto) == TimeSpan.FromSeconds(60)
        && FaceAttendanceService.GraceFor(mixed!, TimeSpan.FromMinutes(12), auto) == TimeSpan.FromMinutes(12));
    await Exec("UPDATE dbo.Hybrid_Face_Setting SET AutoAbsent = 0 WHERE SchoolID = @s", ("@s", School));
    Check("forced OFF + desktop activity: OFF", await Pick(auto) is null);
    await Exec("UPDATE dbo.Hybrid_Face_Setting SET AutoAbsent = NULL WHERE SchoolID = @s", ("@s", School));
    Check("AUTO (NULL) + a desktop punch only YESTERDAY: ON (only today counts now), not mixed", await Pick(auto) is { Mixed: false });
    Check("AUTO + yesterday-only desktop punch: the today-only window sees nothing, the 7-day window does", !await svc.HasDesktopActivityAsync(con, tx, School, today, 0, ct) && await svc.HasDesktopActivityAsync(con, tx, School, today, 7, ct));
    Check("AUTO switched off in config stays off whatever the activity", await Pick(autoOff) is null);
    await Exec("INSERT INTO dbo.Attendance_Record (SchoolID, RegistrationID, EducationYearID, StudentID, ClassID, StudentClassID, Attendance_ScheduleID, Attendance, AttendanceDate, EntryTime, Is_OUT, IsFromDevice) VALUES (@s, 0, @y, @i, @c, @sc, @sch, N'Pre', @d, '07:50', 0, 1)",
        ("@s", School), ("@y", year), ("@i", who), ("@c", cls), ("@sc", scid), ("@sch", schedule), ("@d", today));
    var recToday = (int)(await Scalar("SELECT MAX(AttendanceRecordID) FROM dbo.Attendance_Record WHERE SchoolID = @s AND StudentID = @i AND AttendanceDate = @d", ("@s", School), ("@i", who), ("@d", today)))!;
    Check("a desktop-style punch row TODAY = desktop activity in the today-only window", await svc.HasDesktopActivityAsync(con, tx, School, today, 0, ct));
    Check("AUTO (NULL) + desktop punch today: OFF (the desktop software makes the absent rows today)", await Pick(auto) is null && await Pick(autoOff) is null);
    Check("the same row looked at from TOMORROW: no activity (every day starts fresh)", !await svc.HasDesktopActivityAsync(con, tx, School, today.AddDays(1), 0, ct));
    await Exec("DELETE FROM dbo.Attendance_Record WHERE AttendanceRecordID = @r", ("@r", recToday));
    Check("today's desktop punch gone: AUTO is ON again", await Pick(auto) is { Mixed: false });

    // the same row, but a face punch points at it: that is the face flow itself, not a desktop
    await Exec("INSERT INTO dbo.Hybrid_Face_Punch (SchoolID, UserType, PersonID, Source, Outcome, RecordID) VALUES (@s, 'S', @i, N'kiosk', N'Applied', @r)", ("@s", School), ("@i", who), ("@r", recId));
    Check("the same row pointed at by a Hybrid_Face_Punch is a face row, not desktop activity", !await svc.HasDesktopActivityAsync(con, tx, School, today, 7, ct));
    Check("AUTO: that school is ON again (tablet-only)", await Pick(auto) is { Mixed: false });
    await Exec("DELETE FROM dbo.Hybrid_Face_Punch WHERE SchoolID = @s AND RecordID = @r", ("@s", School), ("@r", recId));
    await Exec("DELETE FROM dbo.Attendance_Record WHERE AttendanceRecordID = @r", ("@r", recId));
    Check("desktop row gone: AUTO is ON again", await Pick(auto) is { Mixed: false });

    // ---- hardware / raw device log and the device registry also count
    await Exec("INSERT INTO dbo.Attendance_Record_Device (ID, EntryDateTime, ServerUp_Status, EntryDate, Stu_Emp_ID, DeviceID, Category, SchoolID, Insert_Date) VALUES (1, GETDATE(), 0, @d, 1, 1, N'S', @s, GETDATE())", ("@s", School), ("@d", today));
    Check("a raw device log row today = desktop / hardware activity -> AUTO is OFF", await svc.HasDesktopActivityAsync(con, tx, School, today, 7, ct) && await Pick(auto) is null);
    await Exec("DELETE FROM dbo.Attendance_Record_Device WHERE SchoolID = @s", ("@s", School));
    Check("... and ON again once it is gone", await Pick(auto) is { Mixed: false });

    // ---- a tablet-only school that later gets a desktop device: AUTO turns off within the 30-minute cache window
    var clock = DateTime.UtcNow;
    svc.DesktopClock = () => clock;
    var before = await svc.HasDesktopActivityAsync(con, tx, School, today, 7, ct, useCache: true);
    await Exec("INSERT INTO dbo.Attendance_Record_Device (ID, EntryDateTime, ServerUp_Status, EntryDate, Stu_Emp_ID, DeviceID, Category, SchoolID, Insert_Date) VALUES (1, GETDATE(), 0, @d, 1, 1, N'S', @s, GETDATE())", ("@s", School), ("@d", today));
    clock = clock.AddMinutes(29);
    var within = await svc.HasDesktopActivityAsync(con, tx, School, today, 7, ct, useCache: true);
    clock = clock.AddMinutes(2);   // 31 minutes after the first look
    var after = await svc.HasDesktopActivityAsync(con, tx, School, today, 7, ct, useCache: true);
    Check("device added later: the cached answer holds for 29 min (still tablet-only), is 'desktop' after 31 min", !before && !within && after, $"before={before} at29={within} at31={after}");
    // the today-only window (AUTO): a "no" is reused for 1 minute, a "yes" until midnight
    await Exec("DELETE FROM dbo.Attendance_Record_Device WHERE SchoolID = @s", ("@s", School));
    var clock2 = DateTime.UtcNow;
    svc.DesktopClock = () => clock2;
    var t0 = await svc.HasDesktopActivityAsync(con, tx, School, today, 0, ct, useCache: true);
    await Exec("INSERT INTO dbo.Attendance_Record_Device (ID, EntryDateTime, ServerUp_Status, EntryDate, Stu_Emp_ID, DeviceID, Category, SchoolID, Insert_Date) VALUES (1, GETDATE(), 0, @d, 1, 1, N'S', @s, GETDATE())", ("@s", School), ("@d", today));
    clock2 = clock2.AddSeconds(50);
    var t50 = await svc.HasDesktopActivityAsync(con, tx, School, today, 0, ct, useCache: true);
    clock2 = clock2.AddSeconds(15);   // 65 s after the first look
    var t65 = await svc.HasDesktopActivityAsync(con, tx, School, today, 0, ct, useCache: true);
    await Exec("DELETE FROM dbo.Attendance_Record_Device WHERE SchoolID = @s", ("@s", School));
    clock2 = clock2.AddMinutes(20);
    var tLater = await svc.HasDesktopActivityAsync(con, tx, School, today, 0, ct, useCache: true);
    var tTomorrow = await svc.HasDesktopActivityAsync(con, tx, School, today.AddDays(1), 0, ct, useCache: true);
    Check("today-only AUTO check: a desktop punch is noticed within a minute (50 s still cached 'no', 65 s 'yes'), stays 'yes' for the rest of the day, and tomorrow starts fresh",
        !t0 && !t50 && t65 && tLater && !tTomorrow, $"t0={t0} t50={t50} t65={t65} later={tLater} tomorrow={tTomorrow}");
    svc.DesktopClock = () => DateTime.UtcNow;
}
// ================= B6 settings page: read / save / resolved state of the auto-absent choice =================
Console.WriteLine("--- settings page: auto-absent choice (read, save, resolved state)");
{
    var policy = new AutoAbsentPolicy();
    var policyOff = new AutoAbsentPolicy(DefaultForFaceSchools: false);
    await Exec("DELETE FROM dbo.Attendance_Record_Device WHERE SchoolID = @s", ("@s", School));
    await Exec("DELETE FROM dbo.Attendance_Record WHERE SchoolID = @s AND AttendanceDate >= DATEADD(DAY, -8, @d)", ("@s", School), ("@d", today));
    await Exec("UPDATE dbo.Hybrid_Face_Setting SET KioskEnabled = 1, TeacherPhoneEnabled = 1 WHERE SchoolID = @s", ("@s", School));
    async Task<Sikkhaloy.Shared.Face.FaceSettingsDto> Page(AutoAbsentPolicy p)
    {
        var dto = await FaceAttendanceService.LoadSettingsAsync(con, tx, School, ct);
        await svc.FillAutoAbsentAsync(con, tx, dto, School, p, ct);
        return dto;
    }
    async Task<bool> InJob(AutoAbsentPolicy p) => (await svc.LoadAutoAbsentSchoolsAsync(con, ct, tx, p)).Any(x => x.SchoolId == School);

    // the pure decision table
    var T = (bool On, bool Mixed, string Reason) (int? f, bool desk, bool face, AutoAbsentPolicy p) => { var d = FaceAutoAbsentRules.Resolve(f, desk, face, p); return (d.On, d.Mixed, d.Reason); };
    Check("decision: NULL, tablet-only -> on (auto-tablet)", T(null, false, true, policy) == (true, false, "auto-tablet"));
    Check("decision: NULL, desktop activity -> off (auto-desktop)", T(null, true, true, policy) == (false, false, "auto-desktop"));
    Check("decision: NULL, AUTO switched off in config -> off (auto-config-off)", T(null, false, true, policyOff) == (false, false, "auto-config-off"));
    Check("decision: 1 -> on (forced-on), mixed when desktop activity", T(1, false, true, policy) == (true, false, "forced-on") && T(1, true, true, policy) == (true, true, "forced-on"));
    Check("decision: 0 -> off (forced-off) whatever else", T(0, false, true, policy) == (false, false, "forced-off") && T(0, true, false, policyOff) == (false, false, "forced-off"));
    Check("decision: face attendance off for the school -> off (face-off), also for 1 and NULL", T(null, false, false, policy) == (false, false, "face-off") && T(1, false, false, policy) == (false, false, "face-off"));
    Check("an older client that sends no AutoAbsentMode leaves the stored value alone (null, not 'auto')", new Sikkhaloy.Shared.Face.FaceSettingsDto().AutoAbsentMode is null);

    // a database that has no column yet
    if (await FaceAttendanceService.AutoAbsentColumnExistsAsync(con, tx, ct))
        await Exec("ALTER TABLE dbo.Hybrid_Face_Setting DROP COLUMN AutoAbsent");
    var noCol = await Page(policy);
    Check("no column: page reads 'auto', column flag false, resolved ON (auto-tablet)", noCol is { AutoAbsentColumn: false, AutoAbsentMode: "auto", AutoAbsentActive: true, AutoAbsentReason: "auto-tablet", DesktopActivity: false }, $"{noCol.AutoAbsentColumn}/{noCol.AutoAbsentMode}/{noCol.AutoAbsentActive}/{noCol.AutoAbsentReason}");
    await FaceAttendanceService.SaveAutoAbsentAsync(con, tx, School, "auto", ct);
    Check("no column: saving 'auto' needs nothing and does not fail", !await FaceAttendanceService.AutoAbsentColumnExistsAsync(con, tx, ct));
    Check("no column: the column is added on demand (same shape as the migration: bit NULL, no default)",
        await FaceAttendanceService.EnsureAutoAbsentColumnAsync(con, tx, ct)
        && Convert.ToInt32(await Scalar("SELECT COLUMNPROPERTY(OBJECT_ID(N'dbo.Hybrid_Face_Setting'), N'AutoAbsent', 'AllowsNull')")) == 1
        && Convert.ToInt32(await Scalar("SELECT COUNT(*) FROM sys.default_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.Hybrid_Face_Setting') AND parent_column_id = COLUMNPROPERTY(OBJECT_ID(N'dbo.Hybrid_Face_Setting'), N'AutoAbsent', 'ColumnId')")) == 0);
    Check("adding it again is harmless", await FaceAttendanceService.EnsureAutoAbsentColumnAsync(con, tx, ct));

    // the three choices, saved and read back, and the job agrees with the page every time
    var auto = await Page(policy);
    Check("column present, nothing stored: 'auto', resolved ON; the job serves the school", auto is { AutoAbsentColumn: true, AutoAbsentMode: "auto", AutoAbsentActive: true } && await InJob(policy));
    await FaceAttendanceService.SaveAutoAbsentAsync(con, tx, School, "off", ct);
    var off = await Page(policy);
    Check("save 'off' -> reads back 'off', resolved OFF (forced-off); the job skips the school", off is { AutoAbsentMode: "off", AutoAbsentActive: false, AutoAbsentReason: "forced-off" } && !await InJob(policy));
    await FaceAttendanceService.SaveAutoAbsentAsync(con, tx, School, "on", ct);
    var on = await Page(policy);
    Check("save 'on' -> reads back 'on', resolved ON (forced-on); the job serves the school", on is { AutoAbsentMode: "on", AutoAbsentActive: true, AutoAbsentReason: "forced-on" } && await InJob(policy));
    await FaceAttendanceService.SaveAutoAbsentAsync(con, tx, School, "auto", ct);
    var back = await Page(policy);
    Check("save 'auto' -> stored NULL again", back.AutoAbsentMode == "auto" && await Scalar("SELECT AutoAbsent FROM dbo.Hybrid_Face_Setting WHERE SchoolID = @s", ("@s", School)) is null);

    // desktop activity changes the answer for auto, not for the forced choices
    await Exec("INSERT INTO dbo.Attendance_Record_Device (ID, EntryDateTime, ServerUp_Status, EntryDate, Stu_Emp_ID, DeviceID, Category, SchoolID, Insert_Date) VALUES (1, GETDATE(), 0, @d, 1, 1, N'S', @s, GETDATE())", ("@s", School), ("@d", today));
    var autoDesk = await Page(policy);
    Check("auto + desktop / device activity: resolved OFF with reason auto-desktop and the 7-day window; the job skips the school",
        autoDesk is { AutoAbsentMode: "auto", AutoAbsentActive: false, AutoAbsentReason: "auto-desktop", DesktopActivity: true, AutoAbsentLookbackDays: 7 } && !await InJob(policy));
    await FaceAttendanceService.SaveAutoAbsentAsync(con, tx, School, "on", ct);
    var onDesk = await Page(policy);
    Check("always on + desktop activity: ON (forced-on), the page knows about the activity (for its warning) and the 10-minute wait; the job serves it as mixed",
        onDesk is { AutoAbsentActive: true, AutoAbsentReason: "forced-on", DesktopActivity: true, AutoAbsentMixedMinutes: 10 } && (await svc.LoadAutoAbsentSchoolsAsync(con, ct, tx, policy)).Any(x => x.SchoolId == School && x.Mixed));
    Check("the page also reports recent activity (for the Always-on warning)", onDesk.DesktopRecent);
    await FaceAttendanceService.SaveAutoAbsentAsync(con, tx, School, "off", ct);
    var offDesk = await Page(policy);
    Check("always off + desktop activity: OFF (forced-off)", offDesk is { AutoAbsentActive: false, AutoAbsentReason: "forced-off" });
    await FaceAttendanceService.SaveAutoAbsentAsync(con, tx, School, "auto", ct);
    var autoCfg = await Page(policyOff);
    Check("config DefaultForFaceSchools = false: auto shows OFF with reason auto-config-off", autoCfg is { AutoAbsentActive: false, AutoAbsentReason: "auto-config-off" });

    // desktop / device attendance only 5 days ago: AUTO stays ON (only today counts), the page still knows the school used it recently
    await Exec("DELETE FROM dbo.Attendance_Record_Device WHERE SchoolID = @s", ("@s", School));
    await Exec("INSERT INTO dbo.Attendance_Record_Device (ID, EntryDateTime, ServerUp_Status, EntryDate, Stu_Emp_ID, DeviceID, Category, SchoolID, Insert_Date) VALUES (1, DATEADD(DAY, -5, GETDATE()), 0, DATEADD(DAY, -5, @d), 1, 1, N'S', @s, DATEADD(DAY, -5, GETDATE()))", ("@s", School), ("@d", today));
    await FaceAttendanceService.SaveAutoAbsentAsync(con, tx, School, "auto", ct);
    var old5 = await Page(policy);
    Check("auto + a desktop / device log only 5 days ago: resolved ON (auto-tablet), DesktopActivity (today) false, DesktopRecent true; the job serves it unmixed",
        old5 is { AutoAbsentActive: true, AutoAbsentReason: "auto-tablet", DesktopActivity: false, DesktopRecent: true } && await InJob(policy) && (await svc.LoadAutoAbsentSchoolsAsync(con, ct, tx, policy)).Any(x => x.SchoolId == School && !x.Mixed));
    await Exec("DELETE FROM dbo.Attendance_Record_Device WHERE SchoolID = @s", ("@s", School));

    // face attendance switched off for the school
    await Exec("DELETE FROM dbo.Attendance_Record_Device WHERE SchoolID = @s", ("@s", School));
    await Exec("UPDATE dbo.Hybrid_Face_Setting SET KioskEnabled = 0, TeacherPhoneEnabled = 0 WHERE SchoolID = @s", ("@s", School));
    await Exec("UPDATE dbo.Hybrid_Face_Device SET IsActive = 0 WHERE SchoolID = @s", ("@s", School));
    var faceOff = await Page(policy);
    Check("face attendance off (no kiosk, no phone punch, no active gate device): resolved OFF with reason face-off", faceOff is { AutoAbsentActive: false, AutoAbsentReason: "face-off" } && !await InJob(policy));
    await Exec("UPDATE dbo.Hybrid_Face_Setting SET KioskEnabled = 0, TeacherPhoneEnabled = 0 WHERE SchoolID = @s", ("@s", School));
    await Exec("UPDATE dbo.Hybrid_Face_Device SET IsActive = 1 WHERE SchoolID = @s AND DeviceID = (SELECT MIN(DeviceID) FROM dbo.Hybrid_Face_Device WHERE SchoolID = @s)", ("@s", School));
    var gate = await Page(policy);
    Check("an active gate device alone counts as face attendance on", gate.AutoAbsentReason != "face-off", gate.AutoAbsentReason);
}

// ================= B7 auto-absent: enabled late = catch-up, today-only desktop rule, idempotency =================
Console.WriteLine("--- auto-absent catch-up: enabled after the late time, today-only desktop rule, idempotency");
{
    var policy = new AutoAbsentPolicy();
    await Exec("UPDATE dbo.Hybrid_Face_Setting SET KioskEnabled = 1, TeacherPhoneEnabled = 0 WHERE SchoolID = @s", ("@s", School));
    await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_Holiday_As_Offday = 0 WHERE SchoolID = @s", ("@s", School));
    await Exec("DELETE FROM dbo.Attendance_Record_Device WHERE SchoolID = @s", ("@s", School));
    await Exec("UPDATE dbo.Device_Institution_Mapping SET IsActive = 0 WHERE SchoolID = @s", ("@s", School));
    await Timeout(30);
    var late1 = students[12]; var punched = students[13]; var deskGuy = students[15]; var staff1 = employees[4];
    async Task Clean()
    {
        await Exec("DELETE FROM dbo.Attendance_Record WHERE SchoolID = @s AND AttendanceDate >= DATEADD(DAY, -8, @d)", ("@s", School), ("@d", today));
        await Exec("DELETE FROM dbo.Employee_Attendance_Record WHERE SchoolID = @s AND AttendanceDate >= DATEADD(DAY, -8, @d)", ("@s", School), ("@d", today));
        await Exec("DELETE FROM dbo.Attendance_SMS WHERE SchoolID = @s", ("@s", School));
        await Exec("DELETE FROM dbo.Hybrid_Face_Punch WHERE SchoolID = @s", ("@s", School));
        await Exec("DELETE FROM dbo.Attendance_Record_Device WHERE SchoolID = @s", ("@s", School));
        await Unassign();
        await Assign(true, late1); await Assign(true, punched); await Assign(false, staff1);
    }
    async Task Mode(string flag) => await Exec($"UPDATE dbo.Hybrid_Face_Setting SET AutoAbsent = {flag} WHERE SchoolID = @s", ("@s", School));
    async Task<(int Cls, int Scid)> ClassOf(int id) => ((await Ids("SELECT TOP 1 sc.ClassID FROM dbo.StudentsClass sc WHERE sc.StudentID = @i AND sc.EducationYearID = @y", ("@i", id), ("@y", year)))[0],
                                                       (await Ids("SELECT TOP 1 sc.StudentClassID FROM dbo.StudentsClass sc WHERE sc.StudentID = @i AND sc.EducationYearID = @y", ("@i", id), ("@y", year)))[0]);
    // a row like the desktop software / a face punch writes; asFace = a Hybrid_Face_Punch points at it (then it is NOT desktop activity)
    async Task Punch(int id, string status, string entry, DateTime date, bool asFace)
    {
        var (c, sc) = await ClassOf(id);
        await Exec("INSERT INTO dbo.Attendance_Record (SchoolID, RegistrationID, EducationYearID, StudentID, ClassID, StudentClassID, Attendance_ScheduleID, Attendance, AttendanceDate, EntryTime, Is_OUT, IsFromDevice) VALUES (@s, 0, @y, @i, @c, @sc, @sch, @st, @d, @e, 0, 1)",
            ("@s", School), ("@y", year), ("@i", id), ("@c", c), ("@sc", sc), ("@sch", schedule), ("@st", status), ("@d", date), ("@e", TimeSpan.Parse(entry)));
        if (asFace)
        {
            var rec = (int)(await Scalar("SELECT MAX(AttendanceRecordID) FROM dbo.Attendance_Record WHERE SchoolID = @s AND StudentID = @i AND AttendanceDate = @d", ("@s", School), ("@i", id), ("@d", date)))!;
            await Exec("INSERT INTO dbo.Hybrid_Face_Punch (SchoolID, UserType, PersonID, Source, Outcome, RecordID) VALUES (@s, 'S', @i, N'kiosk', N'Applied', @r)", ("@s", School), ("@i", id), ("@r", rec));
        }
    }
    async Task<(AutoAbsentSummary Summary, int Events)> CatchUp(string now, AutoAbsentPolicy? p = null)
    {
        var events = new List<FaceEvent>();
        var summary = await svc.RunAutoAbsentForSchoolAsync(con, tx, School, At(now), TimeSpan.FromSeconds(60), p ?? policy, ct, events);
        foreach (var e in events)
            await svc.Notifier.NotifyAsync(e, ct, con, tx, At(now));
        return (summary, events.Count);
    }
    async Task<string> All() => $"late={J(await Rows(true, late1))} punched={J(await Rows(true, punched))} staff={J(await Rows(false, staff1))}";

    // 1. 'Always on' switched on three hours after the late time (09:00): everybody without a punch is marked now
    await Clean();
    await Punch(punched, "Late", "08:50", today, asFace: true);
    await Mode("1");
    var c1 = await CatchUp("11:40:00");
    Check("always on, enabled 2h40m after the late time: the student and the staff member with no punch get Abs, the punched student is left alone",
        await All() == "late=Abs punched=Late staff=Abs" && c1.Summary.Absent == 2 && c1.Events == 2, $"{await All()} / {c1.Summary} / events {c1.Events}");
    Check("... past the SMS timeout: rows written, NO SMS, counted as SmsSkipped", c1.Summary.SmsSkipped == 2 && (await Sms(true, late1)).Count == 0 && (await Sms(false, staff1)).Count == 0, $"{c1.Summary} / {JS(await Sms(true, late1))}");
    var c1b = await CatchUp("11:41:00"); var c1c = await CatchUp("11:55:00");
    Check("idempotent: two more runs add no row, no notification", await All() == "late=Abs punched=Late staff=Abs" && c1b.Summary.Absent == 0 && c1c.Summary.Absent == 0 && c1b.Events == 0 && c1c.Events == 0, $"{await All()} / {c1b.Summary} / {c1c.Summary}");
    var late2 = await Apply("S", late1, "11:45:10", "11:45:20");
    Check("a punch after the catch-up still replaces the Abs row (Late Abs), one row", late2.Status == "Late Abs" && J(await Rows(true, late1)) == "Late Abs", $"{late2} / {J(await Rows(true, late1))}");

    // 2. within the timeout: the catch-up sends the absent message (once)
    await Clean();
    await Mode("1");
    var c2 = await CatchUp("09:10:30");
    Check("enabled 10 minutes after the late time (inside the SMS timeout): rows + exactly one absent SMS each", await All() == "late=Abs punched=Abs staff=Abs" && c2.Summary.Absent == 3 && c2.Summary.SmsSkipped == 0 && (await Sms(true, late1)).Count == 1 && (await Sms(false, staff1)).Count == 1, $"{await All()} / {c2.Summary} / {JS(await Sms(true, late1))}");
    await CatchUp("09:11:30");
    Check("idempotent inside the timeout too: still one SMS", (await Sms(true, late1)).Count == 1 && (await Sms(false, staff1)).Count == 1);

    // 3. a forced-on school that also uses desktop software (recent activity) waits the 10-minute grace, then catches up
    await Clean();
    await Punch(deskGuy, "Pre", "07:50", today.AddDays(-1), asFace: false);
    await Mode("1");
    var c3a = await CatchUp("09:05:00");
    var c3b = await CatchUp("09:12:00");
    Check("always on + desktop activity yesterday (mixed): nothing at late+5 min, absent at late+12 min", c3a.Summary.Absent == 0 && c3b.Summary.Absent == 3, $"{c3a.Summary} / {c3b.Summary}");

    // 4. AUTO + a desktop punch only 5 days ago = no punch today: catches up
    await Clean();
    await Punch(deskGuy, "Pre", "07:50", today.AddDays(-5), asFace: false);
    await Mode("NULL");
    var c4 = await CatchUp("11:40:00");
    Check("AUTO + desktop punch only 5 days ago: treated as 'no desktop punch today', everybody without a punch is marked absent", c4.Summary.Schools == 1 && c4.Summary.Absent == 3 && await All() == "late=Abs punched=Abs staff=Abs", $"{c4.Summary} / {await All()}");
    // ... and when a desktop punch arrives later today, the job stops (no duplicate, nothing removed)
    await Punch(deskGuy, "Pre", "10:00", today, asFace: false);
    var c4b = await CatchUp("11:50:00");
    Check("AUTO: a desktop punch arrives later today -> the job no longer serves the school, existing rows untouched, no duplicates", c4b.Summary.Schools == 0 && c4b.Summary.Absent == 0 && c4b.Events == 0 && await All() == "late=Abs punched=Abs staff=Abs", $"{c4b.Summary} / {await All()}");

    // 5. AUTO + a desktop punch today: nothing is marked from the start
    await Clean();
    await Punch(deskGuy, "Pre", "07:50", today, asFace: false);
    var c5 = await CatchUp("11:40:00");
    Check("AUTO + desktop / device punch today: skipped (desktop software is responsible), no row added", c5.Summary.Schools == 0 && await All() == "late= punched= staff=", $"{c5.Summary} / {await All()}");
    var c5f = await CatchUp("11:40:00", new AutoAbsentPolicy(DefaultForFaceSchools: false));
    Check("AUTO switched off in config: skipped as well", c5f.Summary.Schools == 0 && await All() == "late= punched= staff=");

    // 6. today's desktop punch does not stop 'Always on', and 'Always off' always stops
    await Mode("1");
    var c6 = await CatchUp("11:40:00");
    Check("always on + desktop punch today: still marks (its own choice), everybody without a row of their own", c6.Summary.Schools == 1 && c6.Summary.Absent == 3 && await All() == "late=Abs punched=Abs staff=Abs", $"{c6.Summary} / {await All()}");
    await Clean();
    await Mode("0");
    var c7 = await CatchUp("11:40:00");
    Check("always off: nothing, however late", c7.Summary.Schools == 0 && await All() == "late= punched= staff=", $"{c7.Summary} / {await All()}");

    // 8. a device-pushed or raw-log punch of today counts as desktop activity for AUTO, too
    await Mode("NULL");
    await Exec("INSERT INTO dbo.Attendance_Record_Device (ID, EntryDateTime, ServerUp_Status, EntryDate, Stu_Emp_ID, DeviceID, Category, SchoolID, Insert_Date) VALUES (1, GETDATE(), 0, @d, 1, 1, N'S', @s, GETDATE())", ("@s", School), ("@d", today));
    var c8 = await CatchUp("11:40:00");
    Check("AUTO + raw device log row today: skipped", c8.Summary.Schools == 0 && await All() == "late= punched= staff=", $"{c8.Summary} / {await All()}");
    await Exec("DELETE FROM dbo.Attendance_Record_Device WHERE SchoolID = @s", ("@s", School));
    var c9 = await CatchUp("11:41:00");
    Check("... the log row gone: catches up", c9.Summary.Absent == 3, $"{c9.Summary}");

    // 9. D: auto absent no longer depends on the desktop 'Device attendance' toggle; a push device that takes attendance makes the school eligible
    Console.WriteLine("--- auto-absent vs the desktop 'Device attendance' toggle and Device push devices");
    await Exec("UPDATE dbo.Hybrid_Face_Setting SET KioskEnabled = 0, TeacherPhoneEnabled = 0 WHERE SchoolID = @s", ("@s", School));
    await Exec("UPDATE dbo.Hybrid_Face_Device SET IsActive = 0 WHERE SchoolID = @s", ("@s", School));
    await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_Device_Attendance_Enable = 0, Is_Student_Attendance_Enable = 1, Is_Employee_Attendance_Enable = 1 WHERE SchoolID = @s", ("@s", School));
    await Exec("DELETE FROM dbo.Hybrid_DevicePush_Log WHERE SchoolID = @s", ("@s", School));
    await Exec("DELETE FROM dbo.Hybrid_DevicePush_Device WHERE SchoolID = @s", ("@s", School));
    var hasTake = Convert.ToInt32(await Scalar("SELECT CASE WHEN COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'TakeAttendance') IS NULL THEN 0 ELSE 1 END")) == 1;
    Check("setup: the local database has the per-device TakeAttendance column (Device_Push_Migration.sql item 7)", hasTake);
    async Task<int> PushDevice(bool take, bool pushedToday, bool active = true)
    {
        await Exec("DELETE FROM dbo.Hybrid_DevicePush_Log WHERE SchoolID = @s", ("@s", School));
        await Exec("DELETE FROM dbo.Hybrid_DevicePush_Device WHERE SchoolID = @s", ("@s", School));
        await Exec("INSERT INTO dbo.Hybrid_DevicePush_Device (SchoolID, SerialNumber, Name, AuthMode, IsActive, TakeAttendance, LastPushAt) VALUES (@s, @sn, N'AA test device', 1, @a, @t, CASE WHEN @p = 1 THEN GETDATE() ELSE NULL END)",
            ("@s", School), ("@sn", "AATEST" + Guid.NewGuid().ToString("N")[..12]), ("@a", active), ("@t", take), ("@p", pushedToday ? 1 : 0));
        return (int)(await Scalar("SELECT MAX(DeviceID) FROM dbo.Hybrid_DevicePush_Device WHERE SchoolID = @s", ("@s", School)))!;
    }
    // a student punch the push path applied: a normal device-style attendance row plus the push log row that points at it (no Hybrid_Face_Punch)
    async Task PushPunch(int deviceId, int person, string entry)
    {
        await Punch(person, "Pre", entry, today, asFace: false);
        var rec = (int)(await Scalar("SELECT MAX(AttendanceRecordID) FROM dbo.Attendance_Record WHERE SchoolID = @s AND StudentID = @i AND AttendanceDate = @d", ("@s", School), ("@i", person), ("@d", today)))!;
        await Exec("INSERT INTO dbo.Hybrid_DevicePush_Log (SchoolID, DeviceID, Pin, DeviceTime, SchoolTime, VerifyType, InOut, Result, UserType, PersonID, RecordID) VALUES (@s, @dv, N'9', GETDATE(), GETDATE(), 1, 0, N'Applied', 'S', @i, @r)",
            ("@s", School), ("@dv", deviceId), ("@i", person), ("@r", rec));
    }
    async Task<AutoAbsentSchool?> Served() => (await svc.LoadAutoAbsentSchoolsAsync(con, ct, tx, policy, today)).FirstOrDefault(x => x.SchoolId == School);

    await Mode("NULL");
    await Clean();
    var cA = await CatchUp("11:40:00");
    Check("desktop toggle OFF + no push device (and no face): skipped as before", cA.Summary.Schools == 0 && await All() == "late= punched= staff=", $"{cA.Summary} / {await All()}");

    var dev = await PushDevice(take: true, pushedToday: false);
    await Clean();
    var served = await Served();
    Check("desktop toggle OFF + active push device that takes attendance: the school is eligible (students + staff, not mixed)", served is { Students: true, Staff: true, Mixed: false }, $"{served}");
    var cB = await CatchUp("11:40:00");
    Check("... AUTO runs: everybody without a punch is marked Abs (late-time passed)", cB.Summary.Schools == 1 && await All() == "late=Abs punched=Abs staff=Abs", $"{cB.Summary} / {await All()}");
    Check("... SMS timeout guard still applies (11:40 is past late 09:00 + 30 min): rows written, no SMS", cB.Summary.SmsSkipped == 3 && (await Sms(true, late1)).Count == 0 && (await Sms(false, staff1)).Count == 0, $"{cB.Summary}");
    var cB2 = await CatchUp("11:41:00");
    Check("... idempotent: a second run adds nothing", cB2.Summary.Absent == 0 && cB2.Events == 0 && await All() == "late=Abs punched=Abs staff=Abs", $"{cB2.Summary}");

    await PushDevice(take: false, pushedToday: false);
    await Clean();
    var cC = await CatchUp("11:40:00");
    Check("push device with its own switch OFF (desktop reads it): not a push attendance school -> skipped", cC.Summary.Schools == 0 && await All() == "late= punched= staff=", $"{cC.Summary}");
    await PushDevice(take: true, pushedToday: true, active: false);
    await Clean();
    Check("inactive push device: skipped", (await CatchUp("11:40:00")).Summary.Schools == 0);

    // AUTO + only push punches today: the push path takes attendance, so auto absent keeps running for everybody else
    dev = await PushDevice(take: true, pushedToday: true);
    await Clean();
    await PushPunch(dev, deskGuy, "07:50");
    Check("a push-applied punch is NOT desktop activity (today-only window)", !await svc.HasDesktopActivityAsync(con, tx, School, today, 0, ct, useCache: false));
    Check("a taking push device that pushed today is NOT desktop activity (7-day window)", !await svc.HasDesktopActivityAsync(con, tx, School, today, 7, ct, useCache: false));
    var cD = await CatchUp("11:40:00");
    Check("AUTO + only push punches today: still runs; the pushed student is left alone, the others are marked Abs",
        cD.Summary.Schools == 1 && await All() == "late=Abs punched=Abs staff=Abs" && J(await Rows(true, deskGuy)) == "Pre", $"{cD.Summary} / {await All()} / {J(await Rows(true, deskGuy))}");

    // a real desktop punch (no push log row, no face punch) still means the desktop software handles absent
    await Clean();
    await Punch(deskGuy, "Pre", "07:50", today, asFace: false);
    var cE = await CatchUp("11:40:00");
    Check("AUTO + a desktop-software punch today (even with a push device): skipped, the desktop marks absent", cE.Summary.Schools == 0 && await All() == "late= punched= staff=", $"{cE.Summary}");
    await Mode("1");
    var cE2 = await CatchUp("11:40:00");
    Check("... always on: runs anyway, mixed", cE2.Summary.Schools == 1 && cE2.Summary.Absent >= 3, $"{cE2.Summary}");

    // a push device that does NOT take attendance but pushes = desktop reads the same device = desktop activity
    await PushDevice(take: false, pushedToday: true);
    await Clean();
    Check("a push device with its switch OFF that pushed today IS desktop activity", await svc.HasDesktopActivityAsync(con, tx, School, today, 0, ct, useCache: false));

    // student / employee toggles and the forced-off switch still apply
    await PushDevice(take: true, pushedToday: false);
    await Clean();
    await Mode("NULL");
    await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_Student_Attendance_Enable = 0 WHERE SchoolID = @s", ("@s", School));
    var cF = await CatchUp("11:40:00");
    Check("student attendance OFF: only staff are marked", cF.Summary.Schools == 1 && await All() == "late= punched= staff=Abs", $"{cF.Summary} / {await All()}");
    await Clean();
    await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_Student_Attendance_Enable = 1, Is_Employee_Attendance_Enable = 0 WHERE SchoolID = @s", ("@s", School));
    var cG = await CatchUp("11:40:00");
    Check("employee attendance OFF: only students are marked", cG.Summary.Schools == 1 && await All() == "late=Abs punched=Abs staff=", $"{cG.Summary} / {await All()}");
    await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_Employee_Attendance_Enable = 1 WHERE SchoolID = @s", ("@s", School));
    await Clean();
    await Mode("0");
    Check("auto absent forced OFF + push device: skipped", (await CatchUp("11:40:00")).Summary.Schools == 0);
    await Mode("NULL");
    await Clean();
    var page = new Sikkhaloy.Shared.Face.FaceSettingsDto();
    await svc.FillAutoAbsentAsync(con, tx, page, School, policy, ct);
    Check("settings page: desktop toggle off + taking push device: resolved ON (auto-tablet), not 'face-off'", page is { AutoAbsentActive: true, AutoAbsentReason: "auto-tablet" }, $"{page.AutoAbsentActive} {page.AutoAbsentReason}");}
await tx.RollbackAsync();
Console.WriteLine($"\nrolled back. passed={passed} failed={failed}");
return failed == 0 ? 0 : 1;