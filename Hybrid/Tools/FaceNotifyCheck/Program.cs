using System.Text.RegularExpressions;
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
var factory = new EduConnectionFactory(cfg);
var svc = new FaceAttendanceService(factory, null!, null!, NullLogger<FaceAttendanceService>.Instance);
var push = new FakePush();
var nf = new FaceAttendanceNotifier(factory, push, NullLogger.Instance);
var ct = CancellationToken.None;
var fixDir = Environment.GetEnvironmentVariable("TRIGGER_FIX_DIR") ?? @"F:\SIKKHALOY-V3\Database\Scripts";

await using var con = new SqlConnection(cfg.GetConnectionString("EduHybrid"));
await con.OpenAsync();
await using var tx = (SqlTransaction)await con.BeginTransactionAsync();

async Task<int> Exec(string sql, params (string, object)[] p)
{
    await using var c = new SqlCommand(sql, con, tx) { CommandTimeout = 120 };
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

// ---- fixtures
var year = (int)(await Scalar("SELECT TOP 1 EducationYearID FROM dbo.Education_Year WHERE SchoolID = @s AND (Status = N'True' OR IsActive = 1 OR StartDate <= CONVERT(date, GETDATE())) ORDER BY CASE WHEN StartDate <= CONVERT(date, GETDATE()) AND ISNULL(EndDate, '9999-12-31') >= CONVERT(date, GETDATE()) THEN 0 WHEN IsActive = 1 THEN 1 WHEN Status = N'True' THEN 2 ELSE 3 END, StartDate DESC, EducationYearID DESC", ("@s", School)))!;
await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_All_SMS_On = 1, Is_Student_All_SMS_Active = 1, Is_Student_Entry_SMS_ON = 1, Is_Student_Abs_SMS_ON = 1, Is_Student_Late_SMS_ON = 1, Is_Student_Exit_SMS_ON = 1, Is_Employee_SMS_Active = 1, Is_Employee_Abs_SMS_ON = 1, Is_Employee_Late_SMS_ON = 1, Is_Employee_SMS_OwnNumber = 0, Employee_SMS_Number = N'01700000000', Is_English_SMS = 1, SMS_TimeOut_Minute = 30, Is_Device_Attendance_Enable = 1, Is_Student_Attendance_Enable = 1, Is_Employee_Attendance_Enable = 1 WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.Attendance_Schedule_AssignStudent WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.Employee_Attendance_Schedule_Assign WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.Attendance_SMS WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.SMS_Template WHERE SchoolID = @s AND TemplateCategory = N'Attendance'", ("@s", School));
await Exec("DELETE FROM dbo.Employee_Leave WHERE SchoolID = @s AND @d BETWEEN LeaveStartDate AND LeaveEndDate", ("@s", School), ("@d", today));
await Exec("DELETE FROM dbo.Attendance_Leave WHERE SchoolID = @s AND @d BETWEEN StartDate AND EndDate", ("@s", School), ("@d", today));

// real rows of today (somebody used the local database today) must not use up the fixtures: removed inside the rolled-back test transaction only
await Exec("DELETE FROM dbo.Employee_Attendance_Record WHERE SchoolID = @s AND AttendanceDate = @d", ("@s", School), ("@d", today));
await Exec("DELETE FROM dbo.Attendance_Record WHERE SchoolID = @s AND AttendanceDate = @d", ("@s", School), ("@d", today));
var students = await Ids("""
SELECT TOP 40 s.StudentID FROM dbo.Student AS s
INNER JOIN dbo.StudentsClass AS sc ON sc.StudentID = s.StudentID AND sc.SchoolID = s.SchoolID AND sc.EducationYearID = @y
WHERE s.SchoolID = @s AND s.Status = N'Active' AND s.StudentsName IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM dbo.Attendance_Record r WHERE r.SchoolID = s.SchoolID AND r.AttendanceDate = @d AND (r.StudentID = s.StudentID OR r.StudentClassID = sc.StudentClassID))
ORDER BY s.StudentID
""", ("@y", year), ("@s", School), ("@d", today));
var employees = await Ids("""
SELECT TOP 12 e.EmployeeID FROM dbo.VW_Emp_Info AS e
WHERE e.SchoolID = @s AND e.Job_Status = N'Active' AND e.FirstName IS NOT NULL AND e.LastName IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM dbo.Employee_Attendance_Record r WHERE r.SchoolID = e.SchoolID AND r.AttendanceDate = @d AND r.EmployeeID = e.EmployeeID)
ORDER BY e.EmployeeID
""", ("@s", School), ("@d", today));
if (students.Count < 12 || employees.Count < 6) { Console.WriteLine($"not enough fixtures: {students.Count} students, {employees.Count} employees"); return 2; }
for (var i = 0; i < students.Count; i++)
    await Exec("UPDATE dbo.Student SET SMSPhoneNo = @p WHERE StudentID = @i", ("@p", $"0171000{i:0000}"), ("@i", students[i]));

async Task<int> NewSchedule(string name, string start, string late, string end)
{
    await Exec("INSERT INTO dbo.Attendance_Schedule (SchoolID, RegistrationID, ScheduleName, LateEntryTime, Date, StartTime, EndTime) VALUES (@s, 0, @n, @late, @d, @start, @end)", ("@s", School), ("@n", name), ("@late", late), ("@d", today), ("@start", start), ("@end", end));
    var id = (int)(await Scalar("SELECT MAX(ScheduleID) FROM dbo.Attendance_Schedule WHERE SchoolID = @s AND ScheduleName = @n", ("@s", School), ("@n", name)))!;
    await Exec("INSERT INTO dbo.Attendance_Schedule_Day (ScheduleID, SchoolID, RegistrationID, Day, LateEntryTime, StartTime, EndTime, Is_OnDay) VALUES (@sch, @s, 0, @day, @late, @start, @end, 1)", ("@sch", id), ("@s", School), ("@day", today.DayOfWeek.ToString()), ("@late", late), ("@start", start), ("@end", end));
    return id;
}
var schA = await NewSchedule("kb-notify-a", "08:00", "09:00", "14:00");     // the main schedule
var schC = await NewSchedule("kb-notify-c", "08:00", "09:00", "11:00");     // morning shift
var schD = await NewSchedule("kb-notify-d", "13:00", "14:00", "17:00");     // afternoon shift

async Task Assign(bool student, int id, int schedule, bool exitConfirm = true)
{
    if (student)
        await Exec("INSERT INTO dbo.Attendance_Schedule_AssignStudent (SchoolID, RegistrationID, ScheduleID, StudentID, Entry_Confirmation, Exit_Confirmation, Date, Is_Abs_SMS, Is_Late_SMS) VALUES (@s, 0, @sch, @i, 1, @x, @d, 1, 1)", ("@s", School), ("@sch", schedule), ("@i", id), ("@x", exitConfirm), ("@d", today));
    else
        await Exec("INSERT INTO dbo.Employee_Attendance_Schedule_Assign (SchoolID, RegistrationID, EmployeeID, ScheduleID, Is_Abs_SMS, Is_Late_SMS) VALUES (@s, 0, @i, @sch, 1, 1)", ("@s", School), ("@sch", schedule), ("@i", id));
}
async Task Unassign()
{
    await Exec("DELETE FROM dbo.Attendance_Schedule_AssignStudent WHERE SchoolID = @s", ("@s", School));
    await Exec("DELETE FROM dbo.Employee_Attendance_Schedule_Assign WHERE SchoolID = @s", ("@s", School));
}
Task Setting(string set) => Exec($"UPDATE dbo.Attendance_Device_Setting SET {set} WHERE SchoolID = @s", ("@s", School));
Task ResetSettings() => Setting("Is_All_SMS_On = 1, Is_Student_Exit_SMS_ON = 1, Is_Student_Entry_SMS_ON = 1, Is_Student_Late_SMS_ON = 1, Is_Student_Abs_SMS_ON = 1, Is_English_SMS = 1, SMS_TimeOut_Minute = 30");

async Task<List<SmsRow>> Sms(bool student, int id)
{
    await using var c = new SqlCommand($"SELECT AttendanceStatus, ScheduleTime, ISNULL(SMS_TimeOut, -1), SMS_Text, MobileNo FROM dbo.Attendance_SMS WHERE SchoolID = @s AND {(student ? "StudentID" : "EmployeeID")} = @i AND AttendanceDate = @d ORDER BY Attendance_SMSID", con, tx);
    c.Parameters.AddWithValue("@s", School); c.Parameters.AddWithValue("@i", id); c.Parameters.AddWithValue("@d", today);
    var l = new List<SmsRow>();
    await using var r = await c.ExecuteReaderAsync();
    while (await r.ReadAsync())
    {
        var t = r.IsDBNull(1) ? TimeSpan.Zero : (TimeSpan)r.GetValue(1);
        l.Add(new SmsRow(r.GetString(0).Trim(), new TimeSpan(t.Hours, t.Minutes, 0), r.GetInt32(2), r.IsDBNull(3) ? "" : r.GetString(3), r.IsDBNull(4) ? "" : r.GetString(4)));
    }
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
string JS(List<SmsRow> x) => string.Join(" | ", x.Select(s => $"{s.Status}@{s.Sched:hh\\:mm}/{s.Timeout}"));
int Count(List<SmsRow> x, string status) => x.Count(s => s.Status == status);

// the service calls, minus the commit: Apply writes the row (and removes what an old trigger queued), Tell is what runs after the commit
async Task<AttendanceOutcome> Apply(string kind, int id, string effective, string now) =>
    await svc.ApplyAttendanceAsync(con, tx, School, kind, id, At(effective), ct, At(now));
async Task<FaceNoticeResult?> Tell(FaceEvent? e, string now) => e is null ? null : await nf.NotifyAsync(e, ct, con, tx, At(now));
async Task<List<FaceEvent>> Worker(string now)
{
    var events = new List<FaceEvent>();
    await svc.RunAutoAbsentSchoolAsync(con, tx, new AutoAbsentSchool(School, true, true, false), At(now), TimeSpan.FromSeconds(60), ct, events);
    return events;
}

// ---- trigger variants
async Task<string> TriggerDefinition(string name) =>
    (string?)await Scalar("SELECT OBJECT_DEFINITION(OBJECT_ID(@n))", ("@n", "dbo." + name)) ?? "";
async Task ApplyFixScripts()
{
    foreach (var file in new[] { "Attendance_MultiSchedule_Trigger_Fix.sql", "Employee_MultiSchedule_Trigger_Fix.sql" })
    {
        var text = await File.ReadAllTextAsync(Path.Combine(fixDir, file));
        foreach (var batch in Regex.Split(text, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            // the scripts start with USE [Edu]: never follow it (the checks run on EduHybrid only)
            var sql = Regex.Replace(batch, @"^\s*USE\s+\[[^\]]+\]\s*;?\s*$", "", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            if (string.IsNullOrWhiteSpace(sql))
                continue;
            await Exec(sql);
            if ((string?)await Scalar("SELECT DB_NAME()") != "EduHybrid")
                throw new InvalidOperationException("database context changed");
        }
    }
}

var S = 0;       // next free student / employee
var E = 0;
// people are reused (rolled back at the end): a person's attendance and queued SMS of today are cleared when handed out again
async Task<int> NextS()
{
    var id = students[S++ % students.Count];
    await Exec("DELETE FROM dbo.Attendance_Record WHERE SchoolID = @s AND StudentID = @i AND AttendanceDate = @d", ("@s", School), ("@i", id), ("@d", today));
    await Exec("DELETE FROM dbo.Attendance_SMS WHERE SchoolID = @s AND StudentID = @i AND AttendanceDate = @d", ("@s", School), ("@i", id), ("@d", today));
    await Exec("UPDATE dbo.Student SET SMSPhoneNo = @p WHERE StudentID = @i", ("@p", $"0171000{students.IndexOf(id):0000}"), ("@i", id));
    return id;
}
async Task<int> NextE()
{
    var id = employees[E++ % employees.Count];
    await Exec("DELETE FROM dbo.Employee_Attendance_Record WHERE SchoolID = @s AND EmployeeID = @i AND AttendanceDate = @d", ("@s", School), ("@i", id), ("@d", today));
    await Exec("DELETE FROM dbo.Attendance_SMS WHERE SchoolID = @s AND EmployeeID = @i AND AttendanceDate = @d", ("@s", School), ("@i", id), ("@d", today));
    return id;
}

async Task Matrix(string v, bool oldTriggers)
{
    var P = $"[{v}] ";
    Console.WriteLine($"=== {v}");
    var stuDef = await TriggerDefinition("Tr_Attendance_Record_SMS");
    var empDef = await TriggerDefinition("Tr_Employee_Attendance_Record_SMS");
    Check(P + "trigger variant is as named (student + staff)", stuDef.Contains("INSERT INTO Attendance_SMS", StringComparison.OrdinalIgnoreCase) == oldTriggers
        && empDef.Contains("INSERT INTO Attendance_SMS", StringComparison.OrdinalIgnoreCase) == oldTriggers, $"stu={stuDef.Length} emp={empDef.Length}");

    // what a bare device row does in this variant (this is what the face flow must not depend on)
    {
        var id = await NextS();
        await Unassign(); await Assign(true, id, schA);
        var (scid, cls) = await StudentClass(id);
        await Exec("INSERT INTO dbo.Attendance_Record (SchoolID, RegistrationID, EducationYearID, StudentID, ClassID, StudentClassID, Attendance_ScheduleID, Attendance, AttendanceDate, EntryTime, Is_OUT, IsFromDevice) VALUES (@s, 0, @y, @i, @c, @sc, @sch, N'Late', @d, '08:30', 0, 1)", ("@s", School), ("@y", year), ("@i", id), ("@c", cls), ("@sc", scid), ("@sch", schA), ("@d", today));
        var raw = (await Sms(true, id)).Count;
        Check(P + "bare IsFromDevice row: trigger " + (oldTriggers ? "queues an SMS" : "queues NO SMS"), oldTriggers ? raw == 1 : raw == 0, $"rows={raw}");
        await Exec("DELETE FROM dbo.Attendance_Record WHERE SchoolID = @s AND StudentID = @i AND AttendanceDate = @d", ("@s", School), ("@i", id), ("@d", today));
        await Exec("DELETE FROM dbo.Attendance_SMS WHERE SchoolID = @s AND StudentID = @i", ("@s", School), ("@i", id));
    }

    // ---------------- entry / late / absent / late absent / exit x push subscriber x inside / outside the timeout
    foreach (var type in new[] { "Pre", "Late", "Abs", "Late Abs", "Exit" })
    foreach (var sub in new[] { true, false })
    foreach (var inside in new[] { true, false })
    {
        var id = await NextS();
        await Unassign(); await Assign(true, id, schA);
        push.Reset(); if (sub) push.Subscribers.Add(id);
        var title = $"{P}{type,-8} {(sub ? "push subscriber    " : "no subscription   ")} {(inside ? "inside timeout " : "outside timeout")}: ";
        FaceEvent? ev; string now;
        switch (type)
        {
            case "Pre":
                now = inside ? "07:55:20" : "08:40:00";
                ev = (await Apply("S", id, "07:55:10", now)).Notice;
                break;
            case "Late":
                now = inside ? "08:30:20" : "09:20:00";
                ev = (await Apply("S", id, "08:30:10", now)).Notice;
                break;
            case "Abs":
                now = inside ? "09:10:30" : "10:00:00";
                ev = (await Worker(now)).SingleOrDefault(x => x.PersonId == id);
                break;
            case "Late Abs":
            {
                var absNow = inside ? "09:10:30" : "10:00:00";
                await Tell((await Worker(absNow)).SingleOrDefault(x => x.PersonId == id), absNow);   // the earlier absent message
                push.Calls.Clear();
                now = inside ? "09:20:20" : "10:30:00";
                ev = (await Apply("S", id, "09:20:10", now)).Notice;
                break;
            }
            default:
            {
                await Tell((await Apply("S", id, "07:55:10", "07:55:20")).Notice, "07:55:20");
                push.Calls.Clear();
                now = inside ? "14:05:20" : "15:00:00";
                ev = (await Apply("S", id, "14:05:10", now)).Notice;
                break;
            }
        }
        var before = (await Sms(true, id)).Count(r => r.Status == type);
        var res = await Tell(ev, now);
        var rows = await Sms(true, id);
        var mine = rows.Where(r => r.Status == type).ToList();
        var wantSms = !sub && inside;
        var pushed = push.Calls.Count(c => c.Person == id && c.Type == type);
        Check(title + "event produced, nothing queued by the trigger / the row insert", ev is not null && before == 0, $"ev={(ev is null ? "null" : ev.Type)} before={before}");
        Check(title + "push tried once", pushed == 1 && res is { PushTried: true }, $"calls={pushed} {res}");
        Check(title + (sub ? "push delivered -> NO SMS" : inside ? "no push -> SMS queued" : "no push, outside window -> no SMS"),
            mine.Count == (wantSms ? 1 : 0) && res is { } r2 && r2.PushDelivered == sub, $"{res} / {JS(rows)}");
        if (wantSms)
            Check(title + "SMS row: ScheduleTime/timeout/number", mine[0].Timeout == 30 && mine[0].Mobile.StartsWith("0171000") && mine[0].Text.Length > 10
                && mine[0].Sched == ev!.ScheduleTime.Add(-TimeSpan.FromSeconds(ev.ScheduleTime.Seconds)), $"{JS(mine)} {mine[0].Mobile}");
        // the same event again (restart / retry / second notification): never a second SMS
        var again = await Tell(ev, now);
        Check(title + "same event again: still " + (wantSms ? "one" : "no") + " SMS", (await Sms(true, id)).Count(r => r.Status == type) == (wantSms ? 1 : 0), $"{again}");
    }

    // ---------------- duplicate punches
    {
        var id = await NextS();
        await Unassign(); await Assign(true, id, schA);
        push.Reset();
        var first = await Apply("S", id, "07:55:10", "07:55:20");
        await Tell(first.Notice, "07:55:20");
        var second = await Apply("S", id, "07:56:10", "07:56:20");
        await Tell(second.Notice, "07:56:20");
        Check(P + "second punch of the day: Duplicate, no event, no 2nd push, no 2nd SMS",
            second.Outcome == "Duplicate" && second.Notice is null && push.Calls.Count == 1 && (await Sms(true, id)).Count == 1, $"{second.Outcome} calls={push.Calls.Count} {JS(await Sms(true, id))}");
        var x1 = await Apply("S", id, "14:05:10", "14:05:20"); await Tell(x1.Notice, "14:05:20");
        var x2 = await Apply("S", id, "14:06:10", "14:06:20"); await Tell(x2.Notice, "14:06:20");
        Check(P + "duplicate entry / exit results still carry the schedule id", second.ScheduleId == schA && x2.ScheduleId == schA && first.ScheduleId == schA, $"{first.ScheduleId}/{second.ScheduleId}/{x2.ScheduleId} want {schA}");
        var rows = await Sms(true, id);
        Check(P + "second exit punch: Duplicate, exit message only once", x2.Outcome == "Duplicate" && x2.Notice is null && Count(rows, "Exit") == 1 && Count(rows, "Pre") == 1, $"{x2.Outcome} {JS(rows)}");
    }

    // ---------------- texts: school template, English default, Bangla default, exit default
    {
        var id = await NextS();
        await Unassign(); await Assign(true, id, schA); push.Reset();
        await Exec("INSERT INTO dbo.SMS_Template (SchoolID, TemplateName, TemplateCategory, TemplateType, MessageTemplate, IsActive, CreatedDate) VALUES (@s, N'kb', N'Attendance', N'Entry', N'KBTPL {StudentName} {ID} {EntryTime} {Date} {ScheduleName} {SchoolName}', 1, GETDATE())", ("@s", School));
        await Tell((await Apply("S", id, "07:55:10", "07:55:20")).Notice, "07:55:20");
        var t = (await Sms(true, id)).FirstOrDefault()?.Text ?? "";
        Check(P + "school SMS_Template (Entry) is used, placeholders filled (time 7:55 AM)", t.StartsWith("KBTPL ") && t.Contains("7:55 AM") && !t.Contains("{"), t);
        await Exec("DELETE FROM dbo.SMS_Template WHERE SchoolID = @s AND TemplateCategory = N'Attendance'", ("@s", School));

        var id2 = await NextS(); await Assign(true, id2, schA);
        await Tell((await Apply("S", id2, "07:55:10", "07:55:20")).Notice, "07:55:20");
        var t2 = (await Sms(true, id2)).FirstOrDefault()?.Text ?? "";
        Check(P + "no template: English default entry text", t2.Contains("has safely entered") && !t2.Contains("{"), t2);
        await Tell((await Apply("S", id2, "14:05:10", "14:05:20")).Notice, "14:05:20");
        var t3 = (await Sms(true, id2)).FirstOrDefault(s => s.Status == "Exit")?.Text ?? "";
        Check(P + "no template: English default exit text with the exit time (2:05 PM)", t3.Contains("has exited") && t3.Contains("2:05 PM"), t3);

        await Setting("Is_English_SMS = 0");
        var id3 = await NextS(); await Assign(true, id3, schA);
        await Tell((await Apply("S", id3, "08:30:10", "08:30:20")).Notice, "08:30:20");
        var t4 = (await Sms(true, id3)).FirstOrDefault()?.Text ?? "";
        Check(P + "Bangla default late text (non-ASCII), 30 min late, filled", t4.Any(c => c > 127) && t4.Contains("30") && !t4.Contains("{"), t4);
        await ResetSettings();
    }

    // ---------------- switches and numbers (push is independent of the SMS switches)
    {
        var id = await NextS(); await Unassign(); await Assign(true, id, schA); push.Reset(); push.Subscribers.Add(id);
        await Setting("Is_All_SMS_On = 0");
        var r = await Tell((await Apply("S", id, "07:55:10", "07:55:20")).Notice, "07:55:20");
        Check(P + "Is_All_SMS_On = 0: no SMS, push still delivered", (await Sms(true, id)).Count == 0 && r is { PushDelivered: true }, $"{r}");
        await ResetSettings();

        var id2 = await NextS(); await Assign(true, id2, schA); push.Subscribers.Clear();
        await Setting("Is_Student_Exit_SMS_ON = 0");
        await Tell((await Apply("S", id2, "07:55:10", "07:55:20")).Notice, "07:55:20");
        var rx = await Tell((await Apply("S", id2, "14:05:10", "14:05:20")).Notice, "14:05:20");
        Check(P + "exit switch off: entry SMS yes, exit SMS no (exit push still tried)", Count(await Sms(true, id2), "Pre") == 1 && Count(await Sms(true, id2), "Exit") == 0 && rx is { PushTried: true }, $"{rx} {JS(await Sms(true, id2))}");
        await ResetSettings();

        var id3 = await NextS(); await Assign(true, id3, schA, exitConfirm: false);
        await Tell((await Apply("S", id3, "07:55:10", "07:55:20")).Notice, "07:55:20");
        await Tell((await Apply("S", id3, "14:05:10", "14:05:20")).Notice, "14:05:20");
        Check(P + "student's own Exit_Confirmation = 0: no exit SMS", Count(await Sms(true, id3), "Pre") == 1 && Count(await Sms(true, id3), "Exit") == 0, JS(await Sms(true, id3)));

        var id4 = await NextS(); await Assign(true, id4, schA);
        await Exec("UPDATE dbo.Student SET SMSPhoneNo = N'' WHERE StudentID = @i", ("@i", id4));
        var rn = await Tell((await Apply("S", id4, "07:55:10", "07:55:20")).Notice, "07:55:20");
        Check(P + "no guardian number and no push: nothing to send", (await Sms(true, id4)).Count == 0 && rn is { Sms: "NoNumber" }, $"{rn}");
        await Exec("UPDATE dbo.Student SET SMSPhoneNo = N'01710009999' WHERE StudentID = @i", ("@i", id4));

        var id5 = await NextS(); await Assign(true, id5, schA); push.Subscribers.Clear();
        await Setting("SMS_TimeOut_Minute = 0");
        var rt = await Tell((await Apply("S", id5, "07:55:10", "07:55:20")).Notice, "07:55:20");
        Check(P + "timeout 0 and no push: no SMS (desktop rule)", (await Sms(true, id5)).Count == 0 && rt is { Sms: "TooLate" }, $"{rt}");
        var id5b = await NextS(); await Assign(true, id5b, schA); push.Subscribers.Add(id5b);
        var rt2 = await Tell((await Apply("S", id5b, "07:55:10", "07:55:20")).Notice, "07:55:20");
        Check(P + "timeout 0 and push subscriber: push delivered, no SMS", (await Sms(true, id5b)).Count == 0 && rt2 is { PushDelivered: true }, $"{rt2}");
        await ResetSettings();
    }

    // ---------------- push errors: fall back to SMS
    {
        var id = await NextS(); await Unassign(); await Assign(true, id, schA); push.Reset(); push.Subscribers.Add(id); push.Throw = true;
        var r = await Tell((await Apply("S", id, "07:55:10", "07:55:20")).Notice, "07:55:20");
        Check(P + "push service throws (expired / broken subscription): SMS fallback inside the window", Count(await Sms(true, id), "Pre") == 1 && r is { PushTried: true, PushDelivered: false }, $"{r}");
        push.Throw = false;
    }

    // ---------------- Abs -> Late (correction by a later punch): the unsent Abs SMS goes, the new one follows the rules
    {
        var id = await NextS(); await Unassign(); await Assign(true, id, schA); push.Reset();
        await Tell((await Worker("09:10:30")).SingleOrDefault(x => x.PersonId == id), "09:10:30");
        Check(P + "setup: Abs row and Abs SMS", J(await Rows(true, id)) == "Abs" && Count(await Sms(true, id), "Abs") == 1);
        var ap = await Apply("S", id, "09:20:10", "09:20:20");
        await Tell(ap.Notice, "09:20:20");
        var rows = await Sms(true, id);
        Check(P + "Abs -> Late Abs punch: one row, Abs SMS cancelled, Late Abs SMS queued", J(await Rows(true, id)) == "Late Abs" && Count(rows, "Abs") == 0 && Count(rows, "Late Abs") == 1, $"{J(await Rows(true, id))} / {JS(rows)}");
    }

    // ---------------- multi-schedule: morning shift C and afternoon shift D
    {
        var id = await NextS(); await Unassign(); await Assign(true, id, schC); await Assign(true, id, schD); push.Reset();
        var e1 = await Apply("S", id, "07:55:10", "07:55:20"); await Tell(e1.Notice, "07:55:20");
        var e2 = await Apply("S", id, "11:05:10", "11:05:20"); await Tell(e2.Notice, "11:05:20");
        var e3 = await Apply("S", id, "12:55:10", "12:55:20"); await Tell(e3.Notice, "12:55:20");
        var e4 = await Apply("S", id, "17:05:10", "17:05:20"); await Tell(e4.Notice, "17:05:20");
        var rows = await Sms(true, id);
        Check(P + "two schedules: entry + exit message for the morning AND for the afternoon shift (4 SMS)",
            e1.Reason == "OK" && e2.Reason == "Exit" && e3.Reason == "OK" && e4.Reason == "Exit" && Count(rows, "Pre") == 2 && Count(rows, "Exit") == 2 && rows.Count == 4,
            $"{e1.Reason}/{e2.Reason}/{e3.Reason}/{e4.Reason} {JS(rows)}");
        Check(P + "two schedules: every result carries its own schedule id (morning C: entry+exit, afternoon D: entry+exit)", e1.ScheduleId == schC && e2.ScheduleId == schC && e3.ScheduleId == schD && e4.ScheduleId == schD, $"{e1.ScheduleId}/{e2.ScheduleId}/{e3.ScheduleId}/{e4.ScheduleId} want {schC}/{schC}/{schD}/{schD}");
        Check(P + "two schedules: push asked once per event with its own schedule", push.Calls.Count == 4 && push.Calls.Select(c => c.Schedule).Distinct().Count() == 2, string.Join(" ", push.Calls.Select(c => c.Type + "/" + c.Schedule)));
        var idp = await NextS(); await Unassign(); await Assign(true, idp, schC); await Assign(true, idp, schD); push.Reset(); push.Subscribers.Add(idp);
        await Tell((await Apply("S", idp, "07:55:10", "07:55:20")).Notice, "07:55:20");
        await Tell((await Apply("S", idp, "12:55:10", "12:55:20")).Notice, "12:55:20");
        Check(P + "two schedules, push subscriber: both entries pushed, no SMS", push.Calls.Count == 2 && (await Sms(true, idp)).Count == 0, $"calls={push.Calls.Count} {JS(await Sms(true, idp))}");
    }

    // ---------------- staff (SMS only, late / late absent / absent; no entry, no exit; never a push)
    {
        await Unassign(); push.Reset();
        var e = await NextE(); await Assign(false, e, schA);
        var pre = await Apply("E", e, "07:55:10", "07:55:20"); var rp = await Tell(pre.Notice, "07:55:20");
        Check(P + "staff entry: no SMS and no push (desktop sends staff entry nothing)", (await Sms(false, e)).Count == 0 && push.Calls.Count == 0 && rp is { Sms: "NotForStaff" }, $"{rp}");
        var rx = await Tell((await Apply("E", e, "14:05:10", "14:05:20")).Notice, "14:05:20");
        Check(P + "staff exit: no SMS (like the desktop)", (await Sms(false, e)).Count == 0 && rx is { Sms: "NotForStaff" }, $"{rx}");

        var e2 = await NextE(); await Assign(false, e2, schA);
        var late = await Apply("E", e2, "08:30:10", "08:30:20"); var rl = await Tell(late.Notice, "08:30:20");
        var l = await Sms(false, e2);
        Check(P + "staff late inside the window: SMS to the staff SMS number, no push", l.Count == 1 && l[0].Status == "Late" && l[0].Mobile == "01700000000" && push.Calls.Count == 0, $"{rl} {JS(l)}");
        var e3 = await NextE(); await Assign(false, e3, schA);
        await Tell((await Apply("E", e3, "08:30:10", "09:20:00")).Notice, "09:20:00");
        Check(P + "staff late outside the window: no SMS", (await Sms(false, e3)).Count == 0);
        var e4 = await NextE(); await Assign(false, e4, schA);
        await Tell((await Worker("09:10:30")).SingleOrDefault(x => !x.Student && x.PersonId == e4), "09:10:30");
        Check(P + "staff absent (auto-absent) inside the window: SMS", Count(await Sms(false, e4), "Abs") == 1, JS(await Sms(false, e4)));
        var ap = await Apply("E", e4, "09:20:10", "09:20:20"); await Tell(ap.Notice, "09:20:20");
        Check(P + "staff Abs -> Late Abs: Abs SMS cancelled, Late Abs SMS", Count(await Sms(false, e4), "Abs") == 0 && Count(await Sms(false, e4), "Late Abs") == 1, JS(await Sms(false, e4)));
    }
}

await Matrix("old triggers (queue SMS)", true);
await ApplyFixScripts();
await Matrix("fixed triggers (no SMS)", false);

await tx.RollbackAsync();
// ---- deleting revoked gate devices (Face devices page): only revoked, only this school, attendance / punch rows untouched
{
    const string P = "face device delete: ";
    async Task<int> NewDevice(int school, string name, bool active)
    {
        await Exec("INSERT INTO dbo.Hybrid_Face_Device (SchoolID, Name, Kind, TokenHash, IsActive, RevokedAt) VALUES (@s, @n, N'Kiosk', HASHBYTES('SHA2_256', CONVERT(nvarchar(50), NEWID())), @a, CASE WHEN @a = 1 THEN NULL ELSE GETDATE() END)", ("@s", school), ("@n", name), ("@a", active));
        return (int)(await Scalar("SELECT MAX(DeviceID) FROM dbo.Hybrid_Face_Device WHERE SchoolID = @s AND Name = @n", ("@s", school), ("@n", name)))!;
    }
    async Task<int> Left(int id) => (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_Face_Device WHERE DeviceID = @i", ("@i", id)))!;
    var activeDev = await NewDevice(School, "kb-del-active", true);
    var revA = await NewDevice(School, "kb-del-revoked-1", false);
    var revB = await NewDevice(School, "kb-del-revoked-2", false);
    var revC = await NewDevice(School, "kb-del-revoked-3", false);
    var foreign = await NewDevice(1013, "kb-del-other-school", false);
    var stuId = (await Ids("SELECT TOP 1 StudentID FROM dbo.Student WHERE SchoolID = @s", ("@s", School))).First();
    await Exec("INSERT INTO dbo.Hybrid_Face_Punch (SchoolID, UserType, PersonID, DeviceID, Source, Outcome) VALUES (@s, 'S', @p, @d, N'Kiosk', N'Applied')", ("@s", School), ("@p", stuId), ("@d", revA));
    var punchesBefore = (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_Face_Punch WHERE SchoolID = @s AND DeviceID = @d", ("@s", School), ("@d", revA)))!;

    var rActive = await FaceAttendanceService.DeleteDeviceCoreAsync(con, tx, School, activeDev, ct);
    Check(P + "an ACTIVE device is refused (revoke it first) and stays", !rActive.Succeeded && rActive.Error == "face.deviceActive" && await Left(activeDev) == 1, rActive.Error ?? "");
    var rForeign = await FaceAttendanceService.DeleteDeviceCoreAsync(con, tx, School, foreign, ct);
    Check(P + "another school's device looks like 'not found' and stays", !rForeign.Succeeded && rForeign.Error == "face.deviceNotFound" && await Left(foreign) == 1, rForeign.Error ?? "");
    var rNone = await FaceAttendanceService.DeleteDeviceCoreAsync(con, tx, School, 2_000_000_000, ct);
    Check(P + "an unknown id is 'not found'", !rNone.Succeeded && rNone.Error == "face.deviceNotFound");
    var rOne = await FaceAttendanceService.DeleteDeviceCoreAsync(con, tx, School, revA, ct);
    var punchesAfter = (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_Face_Punch WHERE SchoolID = @s AND DeviceID = @d", ("@s", School), ("@d", revA)))!;
    Check(P + "a revoked device is deleted, the others stay", rOne.Succeeded && await Left(revA) == 0 && await Left(revB) == 1 && await Left(revC) == 1 && await Left(activeDev) == 1);
    Check(P + "its punch rows are untouched (no foreign key, the id is kept; the review list uses a LEFT JOIN)", punchesBefore == 1 && punchesAfter == 1);
    var rAgain = await FaceAttendanceService.DeleteDeviceCoreAsync(con, tx, School, revA, ct);
    Check(P + "deleting it again is 'not found' (nothing else removed)", !rAgain.Succeeded && rAgain.Error == "face.deviceNotFound" && await Left(revB) == 1);
    var rAll = await FaceAttendanceService.DeleteRevokedCoreAsync(con, tx, School, ct);
    var otherRevokedOfSchool = (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_Face_Device WHERE SchoolID = @s AND IsActive = 0 AND Name LIKE N'kb-del-%'", ("@s", School)))!;
    Check(P + "'delete all revoked': this school's revoked ones go (count reported), the active device and the other school's stay",
        rAll.Succeeded && otherRevokedOfSchool == 0 && await Left(revB) == 0 && await Left(revC) == 0 && await Left(activeDev) == 1 && await Left(foreign) == 1, $"removed {rAll.Id}");
    var rAll2 = await FaceAttendanceService.DeleteRevokedCoreAsync(con, tx, School, ct);
    Check(P + "'delete all revoked' again removes nothing", rAll2.Succeeded && rAll2.Id == 0 && await Left(activeDev) == 1);
}
Console.WriteLine($"\nrolled back. passed={passed} failed={failed}");
return failed == 0 ? 0 : 1;

async Task<(int ScId, int ClassId)> StudentClass(int id)
{
    await using var c = new SqlCommand("SELECT TOP 1 StudentClassID, ClassID FROM dbo.StudentsClass WHERE StudentID = @i AND SchoolID = @s AND EducationYearID = @y ORDER BY StudentClassID DESC", con, tx);
    c.Parameters.AddWithValue("@i", id); c.Parameters.AddWithValue("@s", School); c.Parameters.AddWithValue("@y", year);
    await using var r = await c.ExecuteReaderAsync();
    await r.ReadAsync();
    return (r.GetInt32(0), r.IsDBNull(1) ? 0 : r.GetInt32(1));
}

sealed class FakePush : IFacePushSender
{
    public HashSet<int> Subscribers { get; } = [];
    public List<(int Person, string Type, int Schedule)> Calls { get; } = [];
    public bool Throw { get; set; }
    public void Reset() { Subscribers.Clear(); Calls.Clear(); Throw = false; }
    public Task<bool> DeliverAsync(FaceEvent e, string schoolName, CancellationToken ct)
    {
        Calls.Add((e.PersonId, e.Type, e.ScheduleId));
        if (Throw) throw new InvalidOperationException("push service down");
        return Task.FromResult(Subscribers.Contains(e.PersonId));
    }
}
record SmsRow(string Status, TimeSpan Sched, int Timeout, string Text, string Mobile);
