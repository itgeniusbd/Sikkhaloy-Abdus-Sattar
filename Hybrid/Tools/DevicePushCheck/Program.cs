using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Sikkhaloy.Shared.Attendance;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.DevicePush;
using Sikkhaloy.SyncApi.Controllers;
using Sikkhaloy.SyncApi.Services;
using Sikkhaloy.SyncApi.Services.DevicePush;
using Sikkhaloy.SyncApi.Services.Face;

const int School = 1012;
var today = DateTime.Today;
DateTime At(string t, int daysAgo = 0) => today.AddDays(-daysAgo) + TimeSpan.Parse(t);
var passed = 0; var failed = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) passed++; else failed++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(ok || detail == "" ? "" : "   -> " + detail)}");
}

const string ConnString = "Data Source=.; Initial Catalog=EduHybrid; Integrated Security=True; Encrypt=false; TrustServerCertificate=true; Connection Timeout=30;";
IConfiguration Cfg(params (string, string)[] extra)
{
    var d = new Dictionary<string, string?> { ["ConnectionStrings:EduHybrid"] = ConnString };
    foreach (var (k, v) in extra) d[k] = v;
    return new ConfigurationBuilder().AddInMemoryCollection(d).Build();
}
var factory = new EduConnectionFactory(Cfg());
var face = new FaceAttendanceService(factory, null!, null!, NullLogger<FaceAttendanceService>.Instance);
var fakePush = new FakePush();
var notifier = new FaceAttendanceNotifier(factory, fakePush, NullLogger.Instance);
var ct = CancellationToken.None;
var session = new SessionSnapshot { SchoolID = School, UserName = "check", Role = "Admin" };
var setup = new DevicePushSetupDto { Host = "sync.example.test", Port = 443, UseHttps = true, BaseUrl = "https://sync.example.test" };

await using var con = new SqlConnection(ConnString);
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

// ---- the two device push tables are created INSIDE the test transaction from the real migration script (@Apply = 1) and vanish with the rollback
static string? FindScript()
{
    var fromEnv = Environment.GetEnvironmentVariable("DEVICE_PUSH_SQL");
    if (!string.IsNullOrEmpty(fromEnv) && File.Exists(fromEnv)) return fromEnv;
    foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            var hit = Path.Combine(dir.FullName, "Database", "Device_Push_Migration.sql");
            if (File.Exists(hit)) return hit;
            hit = Path.Combine(dir.FullName, "Hybrid", "Database", "Device_Push_Migration.sql");
            if (File.Exists(hit)) return hit;
        }
    return null;
}
var script = await File.ReadAllTextAsync(FindScript() ?? throw new FileNotFoundException("Device_Push_Migration.sql (set DEVICE_PUSH_SQL or run from inside the repo)"));
script = script.Replace("DECLARE @Apply bit = 0;", "DECLARE @Apply bit = 1;");
await Exec(script);
Check("schema: both tables exist after the migration script", (int)(await Scalar("SELECT COUNT(*) FROM sys.tables WHERE name IN (N'Hybrid_DevicePush_Device', N'Hybrid_DevicePush_Log')"))! == 2);
await Exec(script);
await Exec("SET XACT_ABORT OFF; SET NOCOUNT OFF");      // the script turns XACT_ABORT and NOCOUNT on: a refused duplicate must not abort the test transaction, and the code counts affected rows
Check("schema: running the script again is harmless", (int)(await Scalar("SELECT COUNT(*) FROM sys.tables WHERE name IN (N'Hybrid_DevicePush_Device', N'Hybrid_DevicePush_Log')"))! == 2);
Check("schema: log table holds no names (privacy)", (int)(await Scalar("SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Hybrid_DevicePush_Log') AND (name LIKE N'%Name%' OR name LIKE N'%Photo%' OR name LIKE N'%Image%' OR name LIKE N'%Finger%')"))! == 0);

// ---- pure protocol
{
    var ok = DevicePushProtocol.ParseAttLog("1001\t2025-12-10 17:10:56\t0\t1\t0\t0\t0\r\n1002\t2025-12-10 17:11:04\t1\t15\r\n", 100);
    Check("parse: two ADMS lines", ok.Lines.Count == 2 && ok.Bad == 0 && ok.Lines[0].Pin == 1001 && ok.Lines[0].DeviceTime == new DateTime(2025, 12, 10, 17, 10, 56) && ok.Lines[1].Verify == 15 && ok.Lines[1].InOut == 1);
    var bad = DevicePushProtocol.ParseAttLog("abc\t2025-12-10 17:10:56\t0\t1\n1001\t13-12-24 11:10 AM\t0\t1\n0\t2025-12-10 17:10:56\n1001\t2025-12-10 17:10:56\t0\t1\n", 100);
    Check("parse: bad PIN, unreadable time (no 'now' guess), PIN 0 are counted bad, one good line stays", bad.Lines.Count == 1 && bad.Bad == 3);
    Check("parse: space separated firmware", DevicePushProtocol.ParseAttLog("1001 2025-12-10 17:10:56 0 1", 10).Lines.Count == 1);
    Check("parse: too many lines flagged", DevicePushProtocol.ParseAttLog(string.Join('\n', Enumerable.Range(1, 11).Select(i => $"{i}\t2025-12-10 17:10:56\t0\t1")), 10).TooManyLines);
    Check("parse: absurd year refused", !DevicePushProtocol.TryParseTime("1999-01-01 00:00:00", out _));
    Check("serial: rules", DevicePushProtocol.IsValidSerial("CKLT123456") && !DevicePushProtocol.IsValidSerial("ab") && !DevicePushProtocol.IsValidSerial("x'; DROP--") && !DevicePushProtocol.IsValidSerial(null));
    var hs = DevicePushProtocol.HandshakeText("SN1234", "555");
    Check("handshake text: option list for attendance logs only", hs.StartsWith("GET OPTION FROM:SN1234\n") && hs.Contains("ATTLOGStamp=555") && hs.Contains("TransFlag=TransData AttLog\n") && hs.Contains("OPERLOGStamp=9999") && !hs.Contains("EnrollUser"));
    Check("ip allow list", DevicePushProtocol.IpAllowed(null, IPAddress.Parse("1.2.3.4")) && DevicePushProtocol.IpAllowed("10.0.0.5, 10.0.0.6", IPAddress.Parse("10.0.0.6")) && !DevicePushProtocol.IpAllowed("10.0.0.5", IPAddress.Parse("10.0.0.9")) && DevicePushProtocol.IpAllowed("10.0.0.5", IPAddress.Parse("10.0.0.5").MapToIPv6()));
{
    // TimeZone in the handshake: the device adds it to the GMT Date header (iclock9000-G has no time zone menu; without it the clock goes +8)
    var tzLine = hs.Split('\n').ToList();
    Check("timezone: the default handshake carries TimeZone=6 (Bangladesh, whole hours) between TransFlag and Realtime",
        tzLine.Contains("TimeZone=6") && tzLine.IndexOf("TimeZone=6") == tzLine.IndexOf("TransFlag=TransData AttLog") + 1 && tzLine.IndexOf("Realtime=1") == tzLine.IndexOf("TimeZone=6") + 1);
    Check("timezone: every other handshake field is still there",
        new[] { "ATTLOGStamp=555", "OPERLOGStamp=9999", "ErrorDelay=60", "Delay=30", "TransInterval=1", "TransFlag=TransData AttLog", "Realtime=1", "Encrypt=None" }.All(tzLine.Contains));
    Check("timezone: whole-hour zones are hours for every firmware (old, unknown, 2.4.1), also with unit auto/hours",
        DevicePushProtocol.TimeZoneValue(360, null, null) == "6" && DevicePushProtocol.TimeZoneValue(360, "auto", "2.0.1") == "6" && DevicePushProtocol.TimeZoneValue(360, "auto", "2.4.1") == "6"
        && DevicePushProtocol.TimeZoneValue(360, "hours", "2.4.1") == "6" && DevicePushProtocol.TimeZoneValue(-300, null, "2.4.1") == "-5" && DevicePushProtocol.TimeZoneValue(0, "minutes", "2.4.1") == "0" && DevicePushProtocol.TimeZoneValue(60, "minutes", "2.4.1") == "1");
    Check("timezone: unit = minutes sends 360 (config fallback for a firmware that wants minutes)", DevicePushProtocol.TimeZoneValue(360, "minutes", null) == "360" && DevicePushProtocol.TimeZoneValue(360, "MINUTES", "2.4.1") == "360");
    Check("timezone: a half / quarter hour zone is minutes only for push protocol 2.4+, else the nearest hour",
        DevicePushProtocol.TimeZoneValue(345, "auto", "2.4.1") == "345" && DevicePushProtocol.TimeZoneValue(330, null, "2.4.0") == "330" && DevicePushProtocol.TimeZoneValue(330, null, "2.2.14") == "6"
        && DevicePushProtocol.TimeZoneValue(345, null, null) == "6" && DevicePushProtocol.TimeZoneValue(345, null, "2.4.1; DROP") == "6" && DevicePushProtocol.TimeZoneValue(-210, null, "2.4.1") == "-210");
    Check("timezone: out of range values are clamped", DevicePushProtocol.TimeZoneValue(99999, "minutes", null) == "840" && DevicePushProtocol.TimeZoneValue(-99999, "hours", null) == "-12");
}
    var clock = new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);
    var lim = new DevicePushLimiter(() => clock);
    var allowed = Enumerable.Range(0, 5).Select(_ => lim.Hit("k", 3)).ToArray();
    Check("limiter: 3 allowed then refused", allowed.SequenceEqual([true, true, true, false, false]));
    clock = clock.AddSeconds(61);
    Check("limiter: a new minute starts clean", lim.Hit("k", 3) && lim.Peek("k") == 1);
}

// ---- fixtures (school 1012): settings, a schedule 08:00 / late 09:00 / end 14:00 on every weekday, people with device ids
var year = await FaceAttendanceService.CurrentYearAsync(con, tx, School, ct);
await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_All_SMS_On = 1, Is_Student_All_SMS_Active = 1, Is_Student_Entry_SMS_ON = 1, Is_Student_Abs_SMS_ON = 1, Is_Student_Late_SMS_ON = 1, Is_Student_Exit_SMS_ON = 1, Is_Employee_SMS_Active = 1, Is_Employee_Abs_SMS_ON = 1, Is_Employee_Late_SMS_ON = 1, Is_Employee_SMS_OwnNumber = 0, Employee_SMS_Number = N'01700000000', Is_English_SMS = 1, SMS_TimeOut_Minute = 30, Is_Device_Attendance_Enable = 1, Is_Student_Attendance_Enable = 1, Is_Employee_Attendance_Enable = 1 WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.Attendance_Schedule_AssignStudent WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.Employee_Attendance_Schedule_Assign WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.Attendance_SMS WHERE SchoolID = @s", ("@s", School));
await Exec("DELETE FROM dbo.Employee_Leave WHERE SchoolID = @s AND @d BETWEEN LeaveStartDate AND LeaveEndDate", ("@s", School), ("@d", today));
await Exec("DELETE FROM dbo.Attendance_Leave WHERE SchoolID = @s AND @d BETWEEN StartDate AND EndDate", ("@s", School), ("@d", today));
await Exec("DELETE FROM dbo.Attendance_Record WHERE SchoolID = @s AND AttendanceDate >= @d", ("@s", School), ("@d", today.AddDays(-20)));
await Exec("DELETE FROM dbo.Employee_Attendance_Record WHERE SchoolID = @s AND AttendanceDate >= @d", ("@s", School), ("@d", today.AddDays(-20)));

var students = await Ids("""
SELECT TOP 14 s.StudentID FROM dbo.Student AS s
INNER JOIN dbo.StudentsClass AS sc ON sc.StudentID = s.StudentID AND sc.SchoolID = s.SchoolID AND sc.EducationYearID = @y
WHERE s.SchoolID = @s AND s.Status = N'Active' AND s.StudentsName IS NOT NULL
ORDER BY s.StudentID
""", ("@y", year), ("@s", School));
var employees = await Ids("""
SELECT TOP 4 e.EmployeeID FROM dbo.VW_Emp_Info AS e
WHERE e.SchoolID = @s AND e.Job_Status = N'Active' AND e.FirstName IS NOT NULL AND e.LastName IS NOT NULL
ORDER BY e.EmployeeID
""", ("@s", School));
if (students.Count < 14 || employees.Count < 4) { Console.WriteLine($"not enough fixtures: {students.Count} students, {employees.Count} employees"); return 2; }
var pins = new Dictionary<int, int>();       // person id -> device id (PIN) used by the tests (rolled back)
for (var i = 0; i < students.Count; i++)
{
    pins[students[i]] = 980001 + i;
    await Exec("UPDATE dbo.Student SET DeviceID = @p, SMSPhoneNo = @m WHERE StudentID = @i", ("@p", 980001 + i), ("@m", $"0171000{i:0000}"), ("@i", students[i]));
}
for (var i = 0; i < employees.Count; i++)
{
    pins[employees[i]] = 985001 + i;
    await Exec("UPDATE dbo.Employee_Info SET DeviceID = @p WHERE EmployeeID = @i AND SchoolID = @s", ("@p", 985001 + i), ("@i", employees[i]), ("@s", School));
}
int StuPin(int n) => 980001 + n;
int EmpPin(int n) => 985001 + n;

async Task<int> NewSchedule(string name, string start, string late, string end)
{
    await Exec("INSERT INTO dbo.Attendance_Schedule (SchoolID, RegistrationID, ScheduleName, LateEntryTime, Date, StartTime, EndTime) VALUES (@s, 0, @n, @late, @d, @start, @end)", ("@s", School), ("@n", name), ("@late", late), ("@d", today), ("@start", start), ("@end", end));
    var id = (int)(await Scalar("SELECT MAX(ScheduleID) FROM dbo.Attendance_Schedule WHERE SchoolID = @s AND ScheduleName = @n", ("@s", School), ("@n", name)))!;
    foreach (var day in Enum.GetNames<DayOfWeek>())
        await Exec("INSERT INTO dbo.Attendance_Schedule_Day (ScheduleID, SchoolID, RegistrationID, Day, LateEntryTime, StartTime, EndTime, Is_OnDay) VALUES (@sch, @s, 0, @day, @late, @start, @end, 1)", ("@sch", id), ("@s", School), ("@day", day), ("@late", late), ("@start", start), ("@end", end));
    return id;
}
async Task Assign(int schedule, bool student, int id)
{
    if (student)
        await Exec("INSERT INTO dbo.Attendance_Schedule_AssignStudent (SchoolID, RegistrationID, ScheduleID, StudentID, Entry_Confirmation, Exit_Confirmation, Date, Is_Abs_SMS, Is_Late_SMS) VALUES (@s, 0, @sch, @i, 1, 1, @d, 1, 1)", ("@s", School), ("@sch", schedule), ("@i", id), ("@d", today));
    else
        await Exec("INSERT INTO dbo.Employee_Attendance_Schedule_Assign (SchoolID, RegistrationID, EmployeeID, ScheduleID, Is_Abs_SMS, Is_Late_SMS) VALUES (@s, 0, @i, @sch, 1, 1)", ("@s", School), ("@sch", schedule), ("@i", id));
}
var morning = await NewSchedule("kb-dp-morning", "08:00", "09:00", "14:00");
var evening = await NewSchedule("kb-dp-evening", "15:00", "15:30", "18:00");
foreach (var s in students.Take(12)) await Assign(morning, true, s);
foreach (var e in employees.Take(3)) await Assign(morning, false, e);
await Assign(evening, true, students[10]);                 // student 10 has two schedules (multi schedule)
await Assign(evening, false, employees[0]);

async Task<(string? Status, TimeSpan? Entry, TimeSpan? Exit, int Sched)[]> StuRows(int id, DateTime date)
{
    await using var c = new SqlCommand("SELECT Attendance, EntryTime, ExitTime, Attendance_ScheduleID FROM dbo.Attendance_Record WHERE SchoolID = @s AND StudentID = @i AND AttendanceDate = @d ORDER BY Attendance_ScheduleID", con, tx);
    c.Parameters.AddWithValue("@s", School); c.Parameters.AddWithValue("@i", id); c.Parameters.AddWithValue("@d", date.Date);
    var list = new List<(string?, TimeSpan?, TimeSpan?, int)>();
    await using var r = await c.ExecuteReaderAsync();
    while (await r.ReadAsync()) list.Add((r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : r.GetTimeSpan(1), r.IsDBNull(2) ? null : r.GetTimeSpan(2), r.GetInt32(3)));
    return [.. list];
}
async Task<(string? Status, TimeSpan? Entry, TimeSpan? Exit, int Sched)[]> EmpRows(int id, DateTime date)
{
    await using var c = new SqlCommand("SELECT AttendanceStatus, EntryTime, ExitTime, Attendance_ScheduleID FROM dbo.Employee_Attendance_Record WHERE SchoolID = @s AND EmployeeID = @i AND AttendanceDate = @d ORDER BY Attendance_ScheduleID", con, tx);
    c.Parameters.AddWithValue("@s", School); c.Parameters.AddWithValue("@i", id); c.Parameters.AddWithValue("@d", date.Date);
    var list = new List<(string?, TimeSpan?, TimeSpan?, int)>();
    await using var r = await c.ExecuteReaderAsync();
    while (await r.ReadAsync()) list.Add((r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : r.GetTimeSpan(1), r.IsDBNull(2) ? null : r.GetTimeSpan(2), r.GetInt32(3)));
    return [.. list];
}
async Task<int> LogCount(int deviceId, string? result = null) =>
    (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE DeviceID = @d AND (@r IS NULL OR Result = @r)", ("@d", deviceId), ("@r", (object?)result ?? DBNull.Value)))!;

// ---- the simulated device: speaks the iclock protocol to the real controller
var logs = new CapLogger<IclockController>();
DevicePushService NewService(params string[] kv)
{
    var pairs = new List<(string, string)>();
    for (var i = 0; i + 1 < kv.Length; i += 2) pairs.Add(("DevicePush:" + kv[i], kv[i + 1]));
    var s = new DevicePushService(factory, face, new CapLogger<DevicePushService>(), Cfg(pairs.ToArray()));
    s.TestConnection = con;
    s.TestTransaction = tx;
    return s;
}
var events = new List<FaceEvent>();
var svc = NewService("AllowHttp", "false");
svc.NoticeSink = e => { if (e is not null) events.Add(e); };

IclockController Controller(DevicePushService s, string ip = "10.0.0.5", bool https = true, string? header = null, string body = "", string? forwardedProto = null, long? length = null, string? query = null)
{
    var ctx = new DefaultHttpContext();
    ctx.Request.Scheme = https ? "https" : "http";
    ctx.Connection.RemoteIpAddress = IPAddress.Parse(ip);
    var bytes = Encoding.UTF8.GetBytes(body);
    ctx.Request.Body = new MemoryStream(bytes);
    ctx.Request.ContentLength = length ?? bytes.Length;
    if (header is not null) ctx.Request.Headers[IclockController.TokenHeader] = header;
    if (forwardedProto is not null) ctx.Request.Headers["X-Forwarded-Proto"] = forwardedProto;
    if (query is not null) ctx.Request.QueryString = new QueryString(query);
    return new IclockController(s, logs) { ControllerContext = new ControllerContext { HttpContext = ctx } };
}
static (int Status, string Text) Reply(IActionResult r) => r is ContentResult c ? (c.StatusCode ?? 200, c.Content ?? "") : (-1, r.GetType().Name);

string Attlog(params (int Pin, DateTime Time)[] punches) =>
    string.Concat(punches.Select(p => $"{p.Pin}\t{p.Time:yyyy-MM-dd HH:mm:ss}\t0\t1\t0\t0\t0\n"));

// register the devices through the office service (what the management page calls)
var reg = await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "CKLT900001", Name = "Gate A", Location = "Main gate" }, setup, ct);
Check("register: succeeds and returns the secret once", reg.Succeeded && reg.DeviceID > 0 && (reg.Token?.Length ?? 0) >= 40 && reg.TokenUrl == $"https://sync.example.test/dp/{reg.Token}");
var token = reg.Token!;
var devA = reg.DeviceID;
{
    var hash = (byte[])(await Scalar("SELECT TokenHash FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @d", ("@d", devA)))!;
    Check("register: only the SHA-256 is stored (not the secret)", hash.Length == 32 && !Encoding.UTF8.GetString(hash).Contains(token) && hash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(token))));
}
var dup = await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "CKLT900001", Name = "again" }, setup, ct);
Check("register: the same serial number twice in the same school is refused (own-school message)", !dup.Succeeded && dup.Error == "dp.err.snOwn");
{
    var rival = new SessionSnapshot { SchoolID = 1013, UserName = "rival", Role = "Admin" };
    var steal = await svc.CreateAsync(rival, new DevicePushCreateRequest { SerialNumber = "CKLT900001", Name = "mine now" }, setup, ct);
    Check("register: a serial number of ANOTHER school is refused with the neutral message (no school named, no secret)", !steal.Succeeded && steal.Error == "dp.err.snTaken" && steal.Token is null && steal.DeviceID == 0);
}
Check("register: bad serial / name / ip list refused",
    (await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "x y", Name = "n" }, setup, ct)).Error == "dp.err.badSerial"
    && (await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "CKLT900002", Name = " " }, setup, ct)).Error == "dp.err.badName"
    && (await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "CKLT900002", Name = "n", AllowedIps = "not-an-ip" }, setup, ct)).Error == "dp.err.badIp");

// ---- authentication
Check("auth: unregistered serial is refused (403)", Reply(await Controller(svc).Handshake("NOSUCHSN01", token, ct)).Status == 403);
Check("auth: malformed serial is refused (403)", Reply(await Controller(svc).Handshake("x'; --", token, ct)).Status == 403);
Check("auth: registered serial without the secret is refused (token mode)", Reply(await Controller(svc).Handshake("CKLT900001", null, ct)).Status == 403);
Check("auth: wrong secret is refused", Reply(await Controller(svc).Handshake("CKLT900001", token + "x", ct)).Status == 403);
var okReply = Reply(await Controller(svc).Handshake("CKLT900001", token, ct));
Check("auth: secret as path prefix works and the handshake answers the option list", okReply.Status == 200 && okReply.Text.StartsWith("GET OPTION FROM:CKLT900001") && okReply.Text.Contains("ATTLOGStamp=None"));
Check("auth: secret as header works", Reply(await Controller(svc, header: token).Handshake("CKLT900001", null, ct)).Status == 200);
{
    var tzReply = Reply(await Controller(svc, query: "?SN=CKLT900001&options=all&pushver=2.4.1&language=83").Handshake("CKLT900001", token, ct));
    var tzMinSvc = NewService("TimeZoneUnit", "minutes");
    var tzReply2 = Reply(await Controller(tzMinSvc, query: "?pushver=2.4.1").Handshake("CKLT900001", token, ct));
    Check("timezone: the real handshake answer (pushver 2.4.1) says TimeZone=6 and still the option list", tzReply.Status == 200 && tzReply.Text.Contains("\nTimeZone=6\n") && tzReply.Text.Contains("\nRealtime=1\n") && tzReply.Text.Contains("ATTLOGStamp=None"));
    Check("timezone: unit = minutes in the config changes the live answer to TimeZone=360", tzReply2.Status == 200 && tzReply2.Text.Contains("\nTimeZone=360\n"));
    var tzDef = NewService();
    var tzMin = NewService("TimeZoneOffsetMinutes", "330", "TimeZoneUnit", "Minutes");
    var tzBad = NewService("TimeZoneOffsetMinutes", "abc", "TimeZoneUnit", "furlongs");
    Check("timezone: config DevicePush:TimeZoneOffsetMinutes (default 360) and TimeZoneUnit (default auto)",
        tzDef.Options.TimeZoneOffsetMinutes == 360 && tzDef.Options.TimeZoneUnit == "auto" && tzMin.Options.TimeZoneOffsetMinutes == 330 && tzMin.Options.TimeZoneUnit == "minutes"
        && tzBad.Options.TimeZoneOffsetMinutes == 360 && tzBad.Options.TimeZoneUnit == "auto");
}
Check("handshake marks the device as seen", await Scalar("SELECT LastSeenAt FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @d", ("@d", devA)) is DateTime);
Check("http is refused unless allowed (explicit config)", Reply(await Controller(svc, https: false).Handshake("CKLT900001", token, ct)).Status == 403);
{
    var httpOk = NewService("AllowHttp", "true");
    Check("http allowed with DevicePush:AllowHttp = true", Reply(await Controller(httpOk, https: false).Handshake("CKLT900001", token, ct)).Status == 200);
    var fwd = NewService("TrustForwardedProto", "true");
    Check("proxy header X-Forwarded-Proto: https counts only when trusted", Reply(await Controller(fwd, https: false, forwardedProto: "https").Handshake("CKLT900001", token, ct)).Status == 200
        && Reply(await Controller(svc, https: false, forwardedProto: "https").Handshake("CKLT900001", token, ct)).Status == 403);
}
Check("poll / command result / ping answer OK", Reply(await Controller(svc).GetRequest("CKLT900001", token, ct)) == (200, "OK") && Reply(await Controller(svc).DeviceCmd("CKLT900001", token, ct)) == (200, "OK") && Reply(Controller(svc).Ping()) == (200, "OK"));

// serial-only device, disabled device, allow list
var regSerial = await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "CKLT900002", Name = "Gate B", AuthMode = DevicePushAuth.SerialOnly }, setup, ct);
Check("auth: serial-only device needs no secret (explicit opt-in)", Reply(await Controller(svc).Handshake("CKLT900002", null, ct)).Status == 200);
var upd = await svc.UpdateAsync(session, new DevicePushUpdateRequest { DeviceID = regSerial.DeviceID, Name = "Gate B", IsActive = false, AuthMode = DevicePushAuth.SerialOnly }, ct);
var offReply = Reply(await Controller(svc).Handshake("CKLT900002", null, ct));
Check("auth: a switched-off device is refused", upd.Succeeded && offReply.Status == 403, $"{upd.Succeeded} {upd.Error} {offReply}");
await svc.UpdateAsync(session, new DevicePushUpdateRequest { DeviceID = regSerial.DeviceID, Name = "Gate B", IsActive = true, AuthMode = DevicePushAuth.SerialOnly, AllowedIps = "10.9.9.9" }, ct);
Check("auth: address not on the allow list is refused, listed address works", Reply(await Controller(svc, ip: "10.0.0.5").Handshake("CKLT900002", null, ct)).Status == 403 && Reply(await Controller(svc, ip: "10.9.9.9").Handshake("CKLT900002", null, ct)).Status == 200);
{
    var other = new SessionSnapshot { SchoolID = 1013, UserName = "x", Role = "Admin" };
    var edit = await svc.UpdateAsync(other, new DevicePushUpdateRequest { DeviceID = devA, Name = "hijack", IsActive = false }, ct);
    Check("office: another school cannot edit or list the device", !edit.Succeeded && (await svc.ListAsync(other, setup, ct)).Devices.Count == 0 && (await svc.ListAsync(session, setup, ct)).Devices.Count == 2);
}

// ---- connection badge: decided on the server clock, 3 minute window (a throw-away device, deleted again)
{
    var t0 = new DateTime(2026, 10, 26, 12, 0, 0);
    var made = await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "CKLT900099", Name = "Badge test" }, setup, ct);
    DevicePushDeviceDto Find(DevicePushPageDto page) => page.Devices.First(d => d.DeviceID == made.DeviceID);
    var never = Find(await svc.ListAsync(session, setup, ct, t0));
    await svc.TouchAsync(new PushDevice(made.DeviceID, session.SchoolID, "CKLT900099", "Badge test", true, true, null, null, 0, null), "10.0.0.1", t0.AddSeconds(-20), ct);
    var fresh = await svc.ListAsync(session, setup, ct, t0);
    var edge = Find(await svc.ListAsync(session, setup, ct, t0.AddSeconds(-20 + 179)));
    var stale = Find(await svc.ListAsync(session, setup, ct, t0.AddSeconds(-20 + 181)));
    Check("badge: a device that never made contact is disconnected", made.Succeeded && !never.IsOnline && never.LastSeenAt is null);
    Check("badge: contact 20 s ago = connected, and the page carries the server time", Find(fresh).IsOnline && fresh.ServerNow == t0);
    Check("badge: still connected at 179 s, disconnected after 181 s", edge.IsOnline && !stale.IsOnline);
    Check("badge: a last-seen far in the server's future never counts as connected", !DevicePushOnline.IsOnline(t0.AddHours(2), t0) && !DevicePushOnline.IsOnline(null, t0));
    Check("badge: the throw-away device is removed again", (await svc.DeleteAsync(session, made.DeviceID, ct)).Succeeded);
}
// ---- punches through the protocol (real clock; the decision itself is checked below with fixed clocks)
{
    var live = DateTime.Now.AddMinutes(-1);
    var r = Reply(await Controller(svc, body: Attlog((StuPin(11), live))).Push("CKLT900001", "ATTLOG", "777", token, ct));
    Check("push over the protocol: OK and the line is in the raw log once", r == (200, "OK") && await LogCount(devA) == 1);
    var replay = Reply(await Controller(svc, body: Attlog((StuPin(11), live))).Push("CKLT900001", "ATTLOG", "777", token, ct));
    Check("push: the same device / PIN / time again is a replay (no second log row)", replay == (200, "OK") && await LogCount(devA) == 1);
    var hs2 = Reply(await Controller(svc).Handshake("CKLT900001", token, ct));
    Check("push: the stamp is remembered and echoed in the next handshake", hs2.Text.Contains("ATTLOGStamp=777"));
    var row = (await ListAsync())[0];
    Check("push: device statistics (last count of new punches, total, today)", row.LastPushCount == 1 && row.TotalPushed == 1 && row.TodayPushed == 1 && row.LastPushAt is not null, $"{row.LastPushCount} {row.TotalPushed} {row.TodayPushed} {row.LastPushAt}");
    var op = Reply(await Controller(svc, body: "USER PIN=1001\tName=Secret Name\tPri=0").Push("CKLT900001", "OPERLOG", null, token, ct));
    Check("push: other tables (OPERLOG / USERINFO) are acknowledged and dropped, nothing stored", op == (200, "OK") && await LogCount(devA) == 1);
    Check("push: oversized body refused (413)", Reply(await Controller(svc, body: "x", length: 10_000_000).Push("CKLT900001", "ATTLOG", null, token, ct)).Status == 413);
    var small = NewService("MaxLinesPerPush", "10");
    var many = string.Concat(Enumerable.Range(1, 11).Select(i => $"{StuPin(0)}\t{DateTime.Now.AddHours(-3).AddSeconds(i):yyyy-MM-dd HH:mm:ss}\t0\t1\n"));
    var tooMany = Reply(await Controller(small, body: many).Push("CKLT900001", "ATTLOG", null, token, ct));
    Check("push: too many lines refused (413), nothing logged for them", tooMany.Status == 413 && await LogCount(devA) == 1);
    Check("push: refused for an unregistered serial / without the secret, nothing stored", Reply(await Controller(svc, body: Attlog((StuPin(0), live))).Push("NOSUCHSN01", "ATTLOG", null, token, ct)).Status == 403
        && Reply(await Controller(svc, body: Attlog((StuPin(0), live))).Push("CKLT900001", "ATTLOG", null, null, ct)).Status == 403 && await LogCount(devA) == 1);
    var logText = string.Join("\n", logs.Messages);
    Check("logs: no PIN, time, secret or serial in any log line", !logText.Contains(token) && !logText.Contains(StuPin(11).ToString()) && !logText.Contains("CKLT9000") && !logText.Contains(live.ToString("yyyy-MM-dd")), logText.Length > 300 ? logText[..300] : logText);
}
async Task<List<DevicePushDeviceDto>> ListAsync() => (await svc.ListAsync(session, setup, ct)).Devices.Where(d => d.DeviceID == devA).ToList();

// rate limits
{
    var tight = NewService("IpPerMinute", "10");
    var codes = new List<int>();
    for (var i = 0; i < 12; i++) codes.Add(Reply(await Controller(tight, ip: "10.7.7.7").GetRequest("CKLT900001", token, ct)).Status);
    Check("rate limit: per address, the 11th call in a minute is 429", codes.Count(c => c == 200) == 10 && codes.Count(c => c == 429) == 2, string.Join(",", codes));
    var fail = NewService("FailedPerMinutePerIp", "3");
    var f = new List<int>();
    for (var i = 0; i < 4; i++) f.Add(Reply(await Controller(fail, ip: "10.8.8.8").Handshake("GUESS" + i + "ABC", token, ct)).Status);
    f.Add(Reply(await Controller(fail, ip: "10.8.8.8").Handshake("CKLT900001", token, ct)).Status);
    Check("rate limit: guessing serial numbers is throttled (even a good one is slowed down afterwards)", f.SequenceEqual([403, 403, 403, 429, 429]), string.Join(",", f));
    var devLimit = NewService("DevicePerMinute", "10");
    var dl = new List<int>();
    for (var i = 0; i < 12; i++) dl.Add(Reply(await Controller(devLimit, ip: "10.6.6." + i).GetRequest("CKLT900001", token, ct)).Status);
    Check("rate limit: per device", dl.Count(c => c == 200) == 10 && dl.Count(c => c == 429) == 2, string.Join(",", dl));
}

// ---- short device code: typed on a keypad instead of the 43 character secret
{
    const string sn = "CKLT900031";
    var s1 = await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = sn, Name = "Short code gate", ShortCode = true }, setup, ct);
    var code = s1.ShortCode ?? "";
    var shortDev = s1.DeviceID;
    Check("short code: register with the option returns the long secret, a 10 symbol code and the address to type (host + /dp/CODE, no scheme)",
        s1.Succeeded && (s1.Token?.Length ?? 0) >= 40 && code.Length == 10 && code.All(c => DevicePushProtocol.ShortAlphabet.Contains(c)) && s1.ShortAddress == "sync.example.test/dp/" + code, $"{code} {s1.ShortAddress}");
    var stored = (byte[])(await Scalar("SELECT ShortCodeHash FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @d", ("@d", shortDev)))!;
    Check("short code: only a salted SHA-256 of it is stored (not the code, not the plain SHA-256)", stored.Length == 32 && stored.SequenceEqual(DevicePushProtocol.HashShortCode(sn, code))
        && !stored.SequenceEqual(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(code))) && !Encoding.UTF8.GetString(stored).Contains(code));
    Check("short code: works as /dp/{code}/iclock/cdata", Reply(await Controller(svc).Handshake(sn, code, ct)).Status == 200 && Reply(await Controller(svc).GetRequest(sn, code, ct)).Status == 200);
    Check("short code: case does not matter (typed in lower case)", Reply(await Controller(svc).Handshake(sn, code.ToLowerInvariant(), ct)).Status == 200);
    Check("short code: also accepted in the X-Device-Token header", Reply(await Controller(svc, header: code).Handshake(sn, null, ct)).Status == 200);
    Check("short code: the long secret still works unchanged", Reply(await Controller(svc).Handshake(sn, s1.Token, ct)).Status == 200);
    var wrong = code[..9] + (code[9] == '2' ? '3' : '2');
    Check("short code: a wrong code, a too short code, an ambiguous-symbol code and no code are refused (403)",
        Reply(await Controller(svc).Handshake(sn, wrong, ct)).Status == 403 && Reply(await Controller(svc).Handshake(sn, code[..9], ct)).Status == 403
        && Reply(await Controller(svc).Handshake(sn, "0O1IL0O1IL", ct)).Status == 403 && Reply(await Controller(svc).Handshake(sn, null, ct)).Status == 403);
    Check("short code: it belongs to its device only (salted with the serial number): refused for another device", Reply(await Controller(svc).Handshake("CKLT900001", code, ct)).Status == 403);
    var codes = Enumerable.Range(0, 500).Select(_ => DevicePushProtocol.NewShortCode()).ToList();
    Check("short code: 500 generated codes are 10 symbols, only from the easy alphabet (no 0 O 1 I L), all different",
        codes.All(c => c.Length == 10 && c.All(ch => DevicePushProtocol.ShortAlphabet.Contains(ch)) && c.IndexOfAny(['0', 'O', '1', 'I', 'L', 'l', 'i', 'o']) < 0) && codes.Distinct().Count() == 500 && DevicePushProtocol.ShortAlphabet.Length == 31);
    Check("short code: normalizing trims and upper-cases, refuses anything else", DevicePushProtocol.NormalizeShortCode(" ab7k9xq2mn ") == "AB7K9XQ2MN" && DevicePushProtocol.NormalizeShortCode("AB7K9XQ2M") is null && DevicePushProtocol.NormalizeShortCode("AB7K9XQ2M0") is null);

    // a device registered without the option has no short code
    var plain = await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "CKLT900032", Name = "No short code" }, setup, ct);
    Check("short code: not requested = none made, nothing stored", plain.Succeeded && plain.ShortCode is null && plain.ShortAddress is null && await Scalar("SELECT ShortCodeHash FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @d", ("@d", plain.DeviceID)) is null);
    var serialOnly = await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "CKLT900033", Name = "Serial only", AuthMode = DevicePushAuth.SerialOnly, ShortCode = true }, setup, ct);
    Check("short code: a serial-only device needs no code, none is made", serialOnly.Succeeded && serialOnly.ShortCode is null && Reply(await Controller(svc).Handshake("CKLT900033", null, ct)).Status == 200);

    // regenerate: the old long secret and the old short code stop working at once
    var r2 = await svc.NewTokenAsync(session, shortDev, setup, ct, withShortCode: true);
    var code2 = r2.ShortCode ?? "";
    Check("short code: new secret + short code: the new code and the new long secret work, the old code and the old long secret are refused",
        r2.Succeeded && code2.Length == 10 && code2 != code && Reply(await Controller(svc).Handshake(sn, code2, ct)).Status == 200 && Reply(await Controller(svc).Handshake(sn, r2.Token, ct)).Status == 200
        && Reply(await Controller(svc).Handshake(sn, code, ct)).Status == 403 && Reply(await Controller(svc).Handshake(sn, s1.Token, ct)).Status == 403);
    var r3 = await svc.NewTokenAsync(session, shortDev, setup, ct);
    Check("short code: new secret without the option drops the short code (the previous code is refused), the long one works",
        r3.Succeeded && r3.ShortCode is null && Reply(await Controller(svc).Handshake(sn, code2, ct)).Status == 403 && Reply(await Controller(svc).Handshake(sn, r3.Token, ct)).Status == 200
        && await Scalar("SELECT ShortCodeHash FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @d", ("@d", shortDev)) is null);
    var other = new SessionSnapshot { SchoolID = 1013, UserName = "other school", Role = "Admin" };
    var foreign = await svc.NewTokenAsync(other, shortDev, setup, ct, withShortCode: true);
    Check("short code: another school cannot regenerate this school's device (nothing changes)", !foreign.Succeeded && foreign.Error == "dp.err.notFound" && Reply(await Controller(svc).Handshake(sn, r3.Token, ct)).Status == 200);

    // wrong guesses of the short code count against the caller's address like any wrong secret
    var r4 = await svc.NewTokenAsync(session, shortDev, setup, ct, withShortCode: true);
    var good = r4.ShortCode!;
    var guess = NewService("FailedPerMinutePerIp", "3");
    var g = new List<int>();
    for (var i = 0; i < 4; i++) g.Add(Reply(await Controller(guess, ip: "10.5.5.5").Handshake(sn, "ABCDEFGH2" + (char)('2' + i), ct)).Status);
    g.Add(Reply(await Controller(guess, ip: "10.5.5.5").Handshake(sn, good, ct)).Status);
    g.Add(Reply(await Controller(guess, ip: "10.5.5.6").Handshake(sn, good, ct)).Status);
    Check("short code: guessing is throttled per address (3 wrong, then 429 even for the right code; another address is fine)", g.SequenceEqual([403, 403, 403, 429, 429, 200]), string.Join(",", g));
    var allLogs = string.Join("\n", logs.Messages);
    Check("short code: no code or long secret in any log line", !allLogs.Contains(good) && !allLogs.Contains(code) && !allLogs.Contains(code2) && !allLogs.Contains(r4.Token!) && !allLogs.Contains(s1.Token!));

    // before Device_Push_Migration.sql item 8 (rolled back with the rest): everything else works, the short code is just not offered
    await Exec("ALTER TABLE dbo.Hybrid_DevicePush_Device DROP COLUMN ShortCodeHash");
    var noCol = await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "CKLT900034", Name = "no column", ShortCode = true }, setup, ct);
    Check("short code: without the SQL column the long secret still works, the short code is refused, asking for one says what to run",
        Reply(await Controller(svc).Handshake(sn, r4.Token, ct)).Status == 200 && Reply(await Controller(svc).Handshake(sn, good, ct)).Status == 403
        && noCol.Error == "dp.err.shortNeedsSql" && (await svc.NewTokenAsync(session, shortDev, setup, ct, withShortCode: true)).Error == "dp.err.shortNeedsSql"
        && (await svc.NewTokenAsync(session, shortDev, setup, ct)).Succeeded && (await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "CKLT900034", Name = "no column" }, setup, ct)).Succeeded);
}
// ---- the decision: fixed clocks through IngestAsync (the same call the controller makes)
async Task<DevicePushDeviceDto> Dev(string sn, string name)
{
    var r = await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = sn, Name = name }, setup, ct);
    return new DevicePushDeviceDto { DeviceID = r.DeviceID, SerialNumber = sn };
}
async Task<PushDevice> Auth(string sn) => (await svc.AuthenticateAsync(sn, null, IPAddress.Loopback, ct, con, tx)).Device!;
var sn1 = await Dev("CKLT910001", "Test device 1");
await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET AuthMode = 1 WHERE DeviceID = @d", ("@d", sn1.DeviceID));
var dev = await Auth("CKLT910001");
async Task<PushBatchResult> Push(string sn, string now, params (int Pin, DateTime Time)[] punches)
{
    events.Clear();
    return await svc.IngestAsync(await Auth(sn), Attlog(punches), null, "10.0.0.5", At(now), ct);
}

{
    var r = await Push("CKLT910001", "08:05", (StuPin(0), At("07:55")));
    var rows = await StuRows(students[0], today);
    Check("entry before the start time: Pre, schedule row written", r.Applied == 1 && rows.Length == 1 && rows[0].Status == "Pre" && rows[0].Entry == TimeSpan.Parse("07:55:00") && rows[0].Sched == morning);
    Check("entry: the notice for the family is handed to the notifier (type Pre)", events.Count == 1 && events[0].Type == "Pre" && events[0].PersonId == students[0] && events[0].Student);
    Check("entry: raw log row has person, record, result Applied", await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE DeviceID = @d AND Pin = @p AND Result = N'Applied' AND PersonID = @i AND UserType = 'S' AND RecordID IS NOT NULL", ("@d", dev.DeviceID), ("@p", StuPin(0)), ("@i", students[0])) is 1);

    r = await Push("CKLT910001", "08:40", (StuPin(1), At("08:30")));
    var late = await StuRows(students[1], today);
    Check("late entry (after the start, before the late time): Late", late.Length == 1 && late[0].Status == "Late" && events.Single().Type == "Late");

    r = await Push("CKLT910001", "09:40", (StuPin(2), At("09:30")));
    var lateAbs = await StuRows(students[2], today);
    Check("very late entry (after the late-entry time): Late Abs", lateAbs.Length == 1 && lateAbs[0].Status == "Late Abs" && events.Single().Type == "Late Abs");

    r = await Push("CKLT910001", "08:05", (StuPin(0), At("07:55")));
    Check("duplicate push of the same punch: replay, still one row, no notice", r.Replays == 1 && r.New == 0 && (await StuRows(students[0], today)).Length == 1 && events.Count == 0 && await LogCount(dev.DeviceID, "Applied") == 3);

    r = await Push("CKLT910001", "08:20", (StuPin(0), At("08:15")));
    Check("second tap of the same person later in the window: Duplicate (logged, row unchanged, no notice)", r.New == 1 && r.Applied == 0 && (await StuRows(students[0], today))[0].Entry == TimeSpan.Parse("07:55:00") && events.Count == 0 && await LogCount(dev.DeviceID, "Duplicate") == 1);

    r = await Push("CKLT910001", "14:35", (StuPin(0), At("14:30")));
    var exit = await StuRows(students[0], today);
    Check("exit after the schedule end: exit time written, Exit notice", r.Applied == 1 && exit[0].Exit == TimeSpan.Parse("14:30:00") && exit[0].Status == "Pre" && events.Single().Type == "Exit", $"applied {r.Applied} new {r.New} exit {exit[0].Exit} status {exit[0].Status} events {events.Count}");

    // staff
    r = await Push("CKLT910001", "09:35", (EmpPin(1), At("09:30")));
    var emp = await EmpRows(employees[1], today);
    Check("staff PIN: Late Abs entry row in Employee_Attendance_Record", r.Applied == 1 && emp.Length == 1 && emp[0].Status == "Late Abs" && events.Single().Student == false);
}

// multi schedule
{
    var r = await Push("CKLT910001", "08:10", (StuPin(10), At("07:50")));
    r = await Push("CKLT910001", "15:35", (StuPin(10), At("15:20")));
    var rows = await StuRows(students[10], today);
    Check("two schedules on one day: morning row Pre + evening row Late, exit logic per schedule", rows.Length == 2 && rows[0].Sched == morning && rows[0].Status == "Pre" && rows[1].Sched == evening && rows[1].Status == "Late", string.Join(" | ", rows.Select(x => $"{x.Sched}:{x.Status}")));
    var e0 = await Push("CKLT910001", "15:11", (EmpPin(0), At("15:05")));
    Check("staff with a second (evening) schedule: the evening punch lands on the evening schedule", (await EmpRows(employees[0], today)).Any(x => x.Sched == evening));
}

// recent punches carry the attendance outcome (status + schedule + exit) of the real record they created
{
    var page = await svc.RecentAsync(session, 500, ct);
    DevicePushRecentDto[] Of(int pin) => [.. page.Items.Where(i => i.Pin == pin).OrderBy(i => i.SchoolTime)];
    var entry0 = Of(StuPin(0));
    Check("status: the server says it fills the attendance status (StatusReady), so the page shows no update hint", page.StatusReady);
    Check("status: entry before the start = Pre on the morning schedule (id + name), not an exit",
        entry0.Length == 3 && entry0[0].Result == "Applied" && entry0[0].Status == "Pre" && entry0[0].ScheduleId == morning && entry0[0].ScheduleName == "kb-dp-morning" && !entry0[0].IsExit);
    Check("status: the later tap (Duplicate) keeps its own result and points at the same record status / schedule", entry0[1].Result == "Duplicate" && entry0[1].Status == "Pre" && entry0[1].ScheduleId == morning && !entry0[1].IsExit);
    Check("status: the exit punch is an applied punch flagged IsExit with the record status (Pre) and the same schedule", entry0[2].Result == "Applied" && entry0[2].IsExit && entry0[2].Status == "Pre" && entry0[2].ScheduleId == morning);
    Check("times: a person who has not left yet gets In = the record entry time (08:30) and no Out", Of(StuPin(1)).Single(i => i.Result == "Applied") is { InTime: { } li, OutTime: null } && li == TimeSpan.Parse("08:30:00"));
    Check("times: after the exit the same record shows In 07:55 and Out 14:30 on every punch of it (entry, duplicate tap, exit)", entry0.All(x => x.InTime == TimeSpan.Parse("07:55:00") && x.OutTime == TimeSpan.Parse("14:30:00")));
    // the today tab: ONE card per attendance record, whatever number of punches it has
    var dayPage = await svc.RecentAsync(session, 500, ct, "today");
    var s0 = dayPage.Items.Where(i => i.PersonType == "S" && i.PersonId == students[0]).ToList();
    Check("today tab: entry + duplicate tap + exit of one student are ONE card - the exit punch, flagged Exit, with In 07:55 and Out 14:30 and status Pre",
        s0.Count == 1 && s0[0].LogId == entry0[2].LogId && s0[0].IsExit && s0[0].Status == "Pre" && s0[0].InTime == TimeSpan.Parse("07:55:00") && s0[0].OutTime == TimeSpan.Parse("14:30:00") && s0[0].SchoolTime == entry0[2].SchoolTime, $"{s0.Count} cards");
    var s10 = dayPage.Items.Where(i => i.PersonType == "S" && i.PersonId == students[10]).OrderBy(i => i.ScheduleId).ToList();
    Check("today tab: a student with two schedules the same day has two cards (one per record)", s10.Count == 2 && s10.Select(i => i.ScheduleId).Distinct().Count() == 2 && s10.All(i => i.Status != null), $"{s10.Count} cards");
    var s1 = dayPage.Items.Where(i => i.PersonType == "S" && i.PersonId == students[1]).ToList();
    Check("today tab: another student who has not left is still his own single card and is not merged with the first", s1.Count == 1 && !s1[0].IsExit && s1[0].OutTime is null && s1[0].LogId != s0[0].LogId);
    var statusCards = dayPage.Items.Where(i => i.Status != null && !i.NoPunch).ToList();
    Check("today tab: the count of status cards is the count of records - nobody twice (person + schedule is unique)", statusCards.GroupBy(i => (i.PersonType, i.PersonId, i.ScheduleId)).All(g => g.Count() == 1));
    Check("today tab: the default list still has every punch of that student (3)", entry0.Length == 3);    var exitRec = (int)(await Scalar("SELECT RecordID FROM dbo.Hybrid_DevicePush_Log WHERE LogID = @l", ("@l", entry0[2].LogId)))!;
    await Exec("UPDATE dbo.Attendance_Record SET Is_OUT = 0 WHERE AttendanceRecordID = @r AND SchoolID = @s", ("@r", exitRec), ("@s", School));
    Check("times: an ExitTime without Is_OUT = 1 is not an Out (Face rule) - shows no Out", (await svc.RecentAsync(session, 500, ct)).Items.Single(i => i.LogId == entry0[2].LogId) is { OutTime: null, InTime: not null });
    await Exec("UPDATE dbo.Attendance_Record SET Is_OUT = 1 WHERE AttendanceRecordID = @r AND SchoolID = @s", ("@r", exitRec), ("@s", School));
    Check("times: staff punch reads Employee_Attendance_Record times (In 09:30, no Out); two schedules keep their own In (07:50 / 15:20)",
        Of(EmpPin(1)).Single(i => i.Result == "Applied") is { InTime: { } ei, OutTime: null } && ei == TimeSpan.Parse("09:30:00")
        && Of(StuPin(10)).Where(i => i.Result == "Applied").Select(i => i.InTime).SequenceEqual([TimeSpan.Parse("07:50:00"), TimeSpan.Parse("15:20:00")]));
    Check("times: punches that did not become attendance carry no In / Out", page.Items.Where(i => i.Result is not ("Applied" or "Duplicate")).All(i => i.InTime is null && i.OutTime is null));
    Check("status: Late and Late Abs come from the record", Of(StuPin(1)).Single(i => i.Result == "Applied").Status == "Late" && Of(StuPin(2)).Single(i => i.Result == "Applied").Status == "Late Abs");
    var empRow = Of(EmpPin(1)).Single(i => i.Result == "Applied");
    Check("status: a staff punch reads Employee_Attendance_Record (Late Abs + schedule)", empRow.PersonType == "E" && empRow.Status == "Late Abs" && empRow.ScheduleId == morning && empRow.ScheduleName == "kb-dp-morning");
    var two = Of(StuPin(10)).Where(i => i.Result == "Applied").ToArray();
    Check("status: two schedules on one day - each punch shows the schedule of ITS record (morning Pre, evening Late), by record not by guess",
        two.Length == 2 && two[0].ScheduleId == morning && two[0].Status == "Pre" && two[1].ScheduleId == evening && two[1].ScheduleName == "kb-dp-evening" && two[1].Status == "Late");
    var recId = (int)(await Scalar("SELECT RecordID FROM dbo.Hybrid_DevicePush_Log WHERE LogID = @l", ("@l", Of(StuPin(1)).Single(i => i.Result == "Applied").LogId)))!;
    await Exec("UPDATE dbo.Attendance_Record SET Attendance = N'Abs' WHERE AttendanceRecordID = @r AND SchoolID = @s", ("@r", recId), ("@s", School));
    Check("status: read at request time - an edited record shows Abs", (await svc.RecentAsync(session, 500, ct)).Items.Single(i => i.LogId == Of(StuPin(1)).Single(x => x.Result == "Applied").LogId).Status == "Abs");
    await Exec("UPDATE dbo.Attendance_Record SET Attendance = N'Late' WHERE AttendanceRecordID = @r AND SchoolID = @s", ("@r", recId), ("@s", School));
    Check("status: punches that did not become attendance have no status, schedule or exit flag", page.Items.Where(i => i.Result is not ("Applied" or "Duplicate")).All(i => i.Status == null && i.ScheduleId == 0 && i.ScheduleName == null && !i.IsExit) && page.Items.Any(i => i.Result is not ("Applied" or "Duplicate")));
    var otherPage = await svc.RecentAsync(new SessionSnapshot { SchoolID = 1013, UserName = "x", Role = "Admin" }, 500, ct);
    Check("status: another school sees none of these punches, so no status or schedule of this school", otherPage.Items.All(i => i.Pin != StuPin(0)) && otherPage.Items.All(i => i.ScheduleName is null or not "kb-dp-morning"));
    var statusWire = System.Text.Json.JsonSerializer.Serialize(page, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
    var statusBack = System.Text.Json.JsonSerializer.Deserialize<DevicePushRecentPageDto>(statusWire, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    var statusBackRow = statusBack?.Items.FirstOrDefault(i => i.LogId == entry0[2].LogId);
    Check("status: the fields survive the JSON the API sends and the client reads", statusBack is { StatusReady: true } && statusBackRow is { Status: "Pre", IsExit: true } && statusBackRow.InTime == TimeSpan.Parse("07:55:00") && statusBackRow.OutTime == TimeSpan.Parse("14:30:00") && statusBackRow.ScheduleId == morning && statusBackRow.ScheduleName == "kb-dp-morning");
    var oldWire = "{\"peopleReady\":true,\"loadError\":null,\"items\":[{\"logId\":5,\"pin\":7,\"result\":\"Applied\",\"reason\":\"OK\",\"deviceName\":\"Gate\",\"schoolTime\":\"2026-10-27T08:00:00\"}]}";
    var oldBack = System.Text.Json.JsonSerializer.Deserialize<DevicePushRecentPageDto>(oldWire, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    Check("status: an older server (no status fields) reads as StatusReady = false, no status, no schedule - the page falls back to the punch result",
        oldBack is { StatusReady: false, PeopleReady: true } && oldBack.Items.Count == 1 && oldBack.Items[0].Status == null && oldBack.Items[0].ScheduleId == 0 && oldBack.Items[0].ScheduleName == null && !oldBack.Items[0].IsExit && oldBack.Items[0].InTime is null && oldBack.Items[0].OutTime is null);
}
// unknown PIN, then mapped, then reprocess
{
    var unknownPin = 989999;
    var r = await Push("CKLT910001", "08:30", (unknownPin, At("08:20")));
    var list = await svc.UnmappedAsync(session, ct);
    Check("unknown PIN: logged as Unmapped, not applied, listed for the office", r.Unmapped == 1 && r.Applied == 0 && list.Items.Any(i => i.Pin == unknownPin && i.Count == 1 && i.DeviceName == "Test device 1"));
    await Exec("UPDATE dbo.Student SET DeviceID = @p WHERE StudentID = @i", ("@p", unknownPin), ("@i", students[3]));
    events.Clear();
    var re = await svc.ReprocessAsync(session, At("08:35"), ct, con, tx);
    var rows = await StuRows(students[3], today);
    Check("after the office maps the PIN: reprocess applies the waiting punch (Late at 08:20 -> Late, schedule rules)", re.Succeeded && re.Count == 1 && rows.Length == 1 && rows[0].Status == "Late" && rows[0].Entry == TimeSpan.Parse("08:20:00") && events.Count == 1);
    Check("reprocess: the Unmapped list is empty again", (await svc.UnmappedAsync(session, ct)).Items.All(i => i.Pin != unknownPin));
    // a PIN that belongs to a student AND a staff member is never guessed
    await Exec("UPDATE dbo.Employee_Info SET DeviceID = @p WHERE EmployeeID = @i AND SchoolID = @s", ("@p", StuPin(12)), ("@i", employees[3]), ("@s", School));
    var amb = await Push("CKLT910001", "08:30", (StuPin(12), At("08:25")));
    Check("PIN shared by a student and a staff member: Rejected / Ambiguous, nothing written", amb.Applied == 0 && await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE Pin = @p AND Result = N'Rejected' AND Reason = N'Ambiguous'", ("@p", StuPin(12))) is 1 && (await StuRows(students[12], today)).Length == 0);
}

// attendance switched off, then on
{
    await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_Student_Attendance_Enable = 0 WHERE SchoolID = @s", ("@s", School));
    var r = await Push("CKLT910001", "08:30", (StuPin(4), At("08:20")));
    var off = (await StuRows(students[4], today)).Length == 0 && await LogCount(dev.DeviceID, "Disabled") == 1;
    await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_Student_Attendance_Enable = 1 WHERE SchoolID = @s", ("@s", School));
    var re = await svc.ReprocessAsync(session, At("08:40"), ct, con, tx);
    Check("student attendance switched off: Disabled, logged; switched on + reprocess: applied", off && re.Count >= 1 && (await StuRows(students[4], today)).Length == 1);
}

// off day (schedule not on that weekday)
{
    var weekday = today.AddDays(-3).DayOfWeek.ToString();
    await Exec("UPDATE dbo.Attendance_Schedule_Day SET Is_OnDay = 0 WHERE ScheduleID = @m AND Day = @d", ("@m", morning), ("@d", weekday));
    var r = await Push("CKLT910001", "10:00", (StuPin(5), At("08:20", 3)));
    Check("holiday / off day of the schedule: Rejected / OffDay, no row", r.Applied == 0 && (await StuRows(students[5], today.AddDays(-3))).Length == 0 && await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE Pin = @p AND Result = N'Rejected' AND Reason = N'OffDay'", ("@p", StuPin(5))) is 1);
    await Exec("UPDATE dbo.Attendance_Schedule_Day SET Is_OnDay = 1 WHERE ScheduleID = @m AND Day = @d", ("@m", morning), ("@d", weekday));
}

// clock: far future, offset, too old
{
    var r = await Push("CKLT910001", "08:00", (StuPin(6), At("10:30")));
    Check("far-future device time (clock ahead 2.5 h): refused as Future, nothing applied", r.Applied == 0 && await LogCount(dev.DeviceID, "Future") == 1 && (await StuRows(students[6], today)).Length == 0);
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET ClockOffsetMin = 150 WHERE DeviceID = @d", ("@d", dev.DeviceID));
    var re = await svc.ReprocessAsync(session, At("08:05"), ct, con, tx);
    var rows = await StuRows(students[6], today);
    Check("device clock offset fixed (+150 min): reprocess applies it at the school time 08:00 (Pre)", re.Count >= 1 && rows.Length == 1 && rows[0].Entry == TimeSpan.Parse("08:00:00") && rows[0].Status == "Pre");
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET ClockOffsetMin = -360 WHERE DeviceID = @d", ("@d", dev.DeviceID));
    r = await Push("CKLT910001", "08:40", (StuPin(7), At("02:20")));
    var utc = await StuRows(students[7], today);
    Check("device on UTC (offset -360): 02:20 on the device = 08:20 at school -> Late", r.Applied == 1 && utc.Length == 1 && utc[0].Entry == TimeSpan.Parse("08:20:00") && utc[0].Status == "Late");
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET ClockOffsetMin = 0 WHERE DeviceID = @d", ("@d", dev.DeviceID));
    r = await Push("CKLT910001", "10:00", (StuPin(8), At("08:10", 40)));
    Check("older than the backfill limit: kept in the log as TooOld, not applied", r.Applied == 0 && await LogCount(dev.DeviceID, "TooOld") == 1);
}

// old punches: attendance yes, SMS / push no
{
    var yesterday = At("08:10", 1);
    var r = await Push("CKLT910001", "10:00", (StuPin(9), yesterday));
    var rows = await StuRows(students[9], today.AddDays(-1));
    var noticeGiven = events.Count;
    Check("yesterday's punch from a device that was offline: attendance row written (Late)", r.Applied == 1 && rows.Length == 1 && rows[0].Status == "Late");
    Check("yesterday's punch: no family notice at all (outside the SMS window)", noticeGiven == 0);

    // today's punch that waited 90 minutes in the device (window 30 min): saved, but no push and no SMS
    fakePush.Reset();
    r = await Push("CKLT910001", "09:40", (StuPin(9), At("08:10")));
    var waited = events.Count;
    Check("today's punch that waited longer than the SMS timeout: saved, no notice (no push, no SMS)", r.Applied == 1 && waited == 0 && (await StuRows(students[9], today)).Length == 1);
}

// push vs SMS through the real notifier for a punch that arrives live
{
    await Exec("DELETE FROM dbo.Attendance_SMS WHERE SchoolID = @s", ("@s", School));
    fakePush.Reset();
    var live = new[] { students[0], students[1] };
    // live punch, guardian has the app: push only
    var r = await Push("CKLT910001", "08:12", (StuPin(8), At("08:10")));
    fakePush.Subscribers.Add(students[8]);
    var e1 = events.Single();
    var n1 = await notifier.NotifyAsync(e1, ct, con, tx, At("08:12"));
    Check("live punch, guardian's app answers: push delivered, no SMS", n1.PushDelivered && n1.Sms == "SuppressedByPush" && fakePush.Calls.Count == 1 && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Attendance_SMS WHERE SchoolID = @s AND StudentID = @i", ("@s", School), ("@i", students[8])))! == 0);

    fakePush.Reset();
    r = await Push("CKLT910001", "08:12", (StuPin(5), At("08:11")));
    var e2 = events.Single();
    var n2 = await notifier.NotifyAsync(e2, ct, con, tx, At("08:12"));
    Check("live punch, no app: push tried, SMS queued inside the window", n2.PushTried && !n2.PushDelivered && n2.SmsQueued && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Attendance_SMS WHERE SchoolID = @s AND StudentID = @i", ("@s", School), ("@i", students[5])))! == 1);

    fakePush.Reset();
    r = await Push("CKLT910001", "09:30", (StuPin(12 - 0), At("09:29")));   // PIN 12 is ambiguous now: nothing to notify
    Check("nothing is notified for a punch that was not applied", events.Count == 0);
}
async Task<int> StuRowsFresh(int n) => (await StuRows(students[n], today)).Length;

// auto absent interaction: a device that TAKES attendance is not a desktop signal; a device whose switch is off but still pushes is
{
    var from = today.AddDays(-3);
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET IsActive = 1, TakeAttendance = 1 WHERE SchoolID = @s", ("@s", School));
    Check("auto absent: a device that takes attendance and pushed today is NOT a desktop-activity signal (the server applies its punches)", !await FaceAttendanceService.HasDevicePushActivityAsync(con, tx, School, from, ct));
    Check("auto absent: ... so HasDesktopActivityAsync stays false for push-applied punches (rows the push path wrote are not desktop punches)", !await face.HasDesktopActivityAsync(con, tx, School, today, 3, ct, useCache: false));
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET TakeAttendance = 0, LastPushAt = @t WHERE DeviceID = @d", ("@t", DateTime.Now), ("@d", dev.DeviceID));
    Check("auto absent: a device with its attendance switch OFF that pushed today counts as device activity (the desktop reads it)", await FaceAttendanceService.HasDevicePushActivityAsync(con, tx, School, from, ct));
    Check("auto absent: HasDesktopActivityAsync is true then", await face.HasDesktopActivityAsync(con, tx, School, today, 3, ct, useCache: false));
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET LastPushAt = NULL, TotalPushed = 0 WHERE SchoolID = @s", ("@s", School));
    Check("auto absent: no push in the window -> no activity from this signal", !await FaceAttendanceService.HasDevicePushActivityAsync(con, tx, School, from, ct));
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET LastPushAt = @t WHERE DeviceID = @d", ("@t", DateTime.Now), ("@d", dev.DeviceID));
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET IsActive = 0 WHERE SchoolID = @s", ("@s", School));
    Check("auto absent: a switched-off device is not an activity signal", !await FaceAttendanceService.HasDevicePushActivityAsync(con, tx, School, from, ct));
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET TakeAttendance = 1 WHERE SchoolID = @s", ("@s", School));
}
// clock offset saved on the page: refused (Future) punches are applied at once; why a message did not go
{
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET IsActive = 1, ClockOffsetMin = 0 WHERE DeviceID = @d", ("@d", dev.DeviceID));      // the auto absent cases above switched the devices off
    // student 11 may already have a row from the live-clock punch sent over the protocol above (real time of day: applied inside the school hours,
    // refused outside them). This case is about the fixed clock below, so it starts from a clean day for that student.
    await Exec("DELETE FROM dbo.Attendance_Record WHERE SchoolID = @s AND StudentID = @i AND AttendanceDate = @d", ("@s", School), ("@i", students[11]), ("@d", today));
    var r = await Push("CKLT910001", "08:30", (StuPin(11), At("10:28")));
    var before = await svc.RecentAsync(session, 5, ct);
    Check("device 2 h ahead, offset not set yet: the punch is Future, nothing applied, the page row says the clock is wrong",
        r.Applied == 0 && (await StuRows(students[11], today)).Length == 0 && before.Items[0].Result == "Future" && before.Items[0].NoMessage == "ClockWrong");
    events.Clear();
    var saved = await svc.UpdateAsync(session, new DevicePushUpdateRequest { DeviceID = dev.DeviceID, Name = "Test device 1", IsActive = true, AuthMode = DevicePushAuth.SerialOnly, ClockOffsetMinutes = 120 }, ct, At("08:31"));
    var rows = await StuRows(students[11], today);
    Check("saving clock offset 120: the waiting punch is evaluated on the corrected time (10:28 - 120 = 08:28, Late) and the family notice is handed over like a live punch",
        saved.Succeeded && saved.Count >= 1 && rows.Length == 1 && rows[0].Entry == TimeSpan.Parse("08:28:00") && rows[0].Status == "Late" && events.Count == 1 && events[0].Type == "Late" && events[0].PersonId == students[11], $"ok {saved.Succeeded} count {saved.Count} rows {rows.Length} {(rows.Length > 0 ? rows[0].Entry + "/" + rows[0].Status : "")} events {events.Count} {string.Join(",", events.Select(e => e.Type))}");
    var after = await svc.UpdateAsync(session, new DevicePushUpdateRequest { DeviceID = dev.DeviceID, Name = "Test device 1", IsActive = true, AuthMode = DevicePushAuth.SerialOnly, ClockOffsetMinutes = 120 }, ct, At("08:32"));
    Check("saving the same offset again reprocesses nothing", after.Succeeded && after.Count == 0);
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET ClockOffsetMin = 0 WHERE DeviceID = @d", ("@d", dev.DeviceID));

    Check("page hint: device 2 h ahead measured as +119 min, offset 0 -> enter 120", DevicePushClock.SuggestedOffset(0, 119 * 60) == 120 && DevicePushClock.SuggestedOffset(0, 121 * 60) == 120);
    Check("page hint: offset 120 stored, device fixed (now -119 min) -> enter 0; UTC device -> -360; small drift stays as measured",
        DevicePushClock.SuggestedOffset(120, -119 * 60) == 0 && DevicePushClock.SuggestedOffset(0, -359 * 60) == -360 && DevicePushClock.SuggestedOffset(0, 7 * 60) == 7 && DevicePushClock.SuggestedOffset(0, 99999999) == 840);
    var t8 = At("08:00");
    Check("no-message reasons: Future = clock wrong; staff and other results nothing",
        DevicePushService.NoMessageReason("Future", "S", t8, t8, true, 30, true) == "ClockWrong" && DevicePushService.NoMessageReason("Applied", "E", t8, t8, true, 30, null) == null
        && DevicePushService.NoMessageReason("Duplicate", "S", t8, t8, true, 30, true) == null && DevicePushService.NoMessageReason("Unmapped", null, t8, t8, true, 30, null) == null);
    Check("no-message reasons: student punch with SMS off / no number / timeout 0 / window over / all fine",
        DevicePushService.NoMessageReason("Applied", "S", t8, t8, false, 30, true) == "SmsOff" && DevicePushService.NoMessageReason("Applied", "S", t8, t8, true, 30, false) == "NoNumber"
        && DevicePushService.NoMessageReason("Applied", "S", t8, t8, true, 0, true) == "TimeoutZero" && DevicePushService.NoMessageReason("Applied", "S", t8, t8.AddMinutes(45), true, 30, true) == "TooLate"
        && DevicePushService.NoMessageReason("Applied", "S", t8, t8.AddSeconds(20), true, 30, true) == null);
}

// ---- desktop 'Device attendance' switch (attendance settings) versus the push switch of the device (Device push page)
{
    async Task ClearToday(int studentIdx) =>
        await Exec("DELETE FROM dbo.Attendance_Record WHERE SchoolID = @s AND StudentID = @i AND AttendanceDate = @d", ("@s", School), ("@i", students[studentIdx]), ("@d", today));
    async Task<int> Count(string sql, params (string, object)[] p) => Convert.ToInt32(await Scalar(sql, p));
    async Task<DevicePushResult> SavePush(bool take, DateTime? now = null) =>
        await svc.UpdateAsync(session, new DevicePushUpdateRequest { DeviceID = dev.DeviceID, Name = "Test device 1", IsActive = true, AuthMode = DevicePushAuth.SerialOnly, ClockOffsetMinutes = 0, TakeAttendance = take }, ct, now);
    async Task<string?> LogReason(int pin, DateTime deviceTime) =>
        await Scalar("SELECT Reason FROM dbo.Hybrid_DevicePush_Log WHERE DeviceID = @d AND Pin = @p AND DeviceTime = @t", ("@d", dev.DeviceID), ("@p", pin), ("@t", deviceTime)) as string;
    async Task<string?> LogResult(int pin, DateTime deviceTime) =>
        await Scalar("SELECT Result FROM dbo.Hybrid_DevicePush_Log WHERE DeviceID = @d AND Pin = @p AND DeviceTime = @t", ("@d", dev.DeviceID), ("@p", pin), ("@t", deviceTime)) as string;
    var deviceOffBefore = await Count("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE DeviceID = @d AND Reason = N'DeviceOff'", ("@d", dev.DeviceID));
    Check("push switch: a device starts with attendance ON (column default) and the page says the column is there",
        deviceOffBefore == 0 && (await svc.ListAsync(session, setup, ct)).PushToggleReady && (await svc.ListAsync(session, setup, ct)).Devices.First(d => d.DeviceID == dev.DeviceID).TakeAttendance);

    // 1. desktop switch OFF, push switch ON -> pushed punches are attendance (this was the reported problem: they were all DeviceOff)
    await ClearToday(7);
    await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_Device_Attendance_Enable = 0 WHERE SchoolID = @s", ("@s", School));
    var r = await Push("CKLT910001", "08:30", (StuPin(7), At("08:20")));
    var rows7 = await StuRows(students[7], today);
    Check("desktop 'Device attendance' OFF + device push ON: the pushed punch becomes attendance (Late, schedule rules)", r.Applied == 1 && rows7.Length == 1 && rows7[0].Status == "Late" && rows7[0].Entry == TimeSpan.Parse("08:20:00"));
    Check("desktop 'Device attendance' OFF: family notice is handed over exactly like a live punch (Late, student)", events.Count == 1 && events[0].Type == "Late" && events[0].PersonId == students[7] && events[0].Student);
    Check("desktop 'Device attendance' OFF: no DeviceOff anywhere, the log row is Applied", await LogResult(StuPin(7), At("08:20")) == "Applied" && await Count("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE DeviceID = @d AND Reason = N'DeviceOff'", ("@d", dev.DeviceID)) == deviceOffBefore);

    // student / employee switches still apply, whatever the desktop switch says
    await ClearToday(4);
    await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_Student_Attendance_Enable = 0 WHERE SchoolID = @s", ("@s", School));
    r = await Push("CKLT910001", "08:30", (StuPin(4), At("08:09")));
    Check("student attendance OFF: still Disabled / StudentOff (not DeviceOff), no row, no notice", r.Applied == 0 && await LogResult(StuPin(4), At("08:09")) == "Disabled" && await LogReason(StuPin(4), At("08:09")) == "StudentOff" && (await StuRows(students[4], today)).Length == 0 && events.Count == 0);
    await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_Employee_Attendance_Enable = 0 WHERE SchoolID = @s", ("@s", School));
    r = await Push("CKLT910001", "08:30", (EmpPin(2), At("08:11")));
    Check("employee attendance OFF: Disabled / EmployeeOff", r.Applied == 0 && await LogResult(EmpPin(2), At("08:11")) == "Disabled" && await LogReason(EmpPin(2), At("08:11")) == "EmployeeOff");
    await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_Student_Attendance_Enable = 1, Is_Employee_Attendance_Enable = 1 WHERE SchoolID = @s", ("@s", School));

    // 2. push switch OFF -> DeviceOff, whatever the desktop switch says
    var off = await SavePush(false, At("08:31"));
    var listed = (await svc.ListAsync(session, setup, ct)).Devices.First(d => d.DeviceID == dev.DeviceID);
    Check("push switch OFF saved; the page list shows it off", off.Succeeded && !listed.TakeAttendance);
    await ClearToday(6); await ClearToday(8); await ClearToday(5);
    events.Clear();
    var p1 = await Push("CKLT910001", "08:40", (StuPin(8), At("08:35")));
    var p2 = await Push("CKLT910001", "08:40", (StuPin(6), At("08:05")));
    Check("device push OFF (desktop switch still OFF): Disabled / DeviceOff, nothing written, no notice",
        p1.Applied == 0 && p2.Applied == 0 && await LogResult(StuPin(8), At("08:35")) == "Disabled" && await LogReason(StuPin(8), At("08:35")) == "DeviceOff"
        && (await StuRows(students[8], today)).Length == 0 && (await StuRows(students[6], today)).Length == 0 && events.Count == 0);
    await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_Device_Attendance_Enable = 1 WHERE SchoolID = @s", ("@s", School));
    var p3 = await Push("CKLT910001", "08:41", (StuPin(5), At("08:07")));
    Check("device push OFF: the desktop switch being ON changes nothing (DeviceOff comes only from the push switch)", p3.Applied == 0 && await LogReason(StuPin(5), At("08:07")) == "DeviceOff" && (await StuRows(students[5], today)).Length == 0);
    var pageOff = (await svc.ListAsync(session, setup, ct)).Devices.First(d => d.DeviceID == dev.DeviceID);
    var recentOff = await svc.RecentAsync(session, 5, ct);
    Check("page: DisabledCount of the device counts the kept punches; recent list says Disabled / DeviceOff", pageOff.DisabledCount >= 3 && recentOff.Items[0].Result == "Disabled" && recentOff.Items[0].Reason == "DeviceOff");
    var still = await svc.ReprocessAsync(session, At("08:45"), ct, con, tx);
    Check("reprocess while the device push switch is still OFF: nothing is applied, the rows stay DeviceOff", still.Succeeded && still.Count == 0 && await LogReason(StuPin(8), At("08:35")) == "DeviceOff" && (await StuRows(students[8], today)).Length == 0);

    // 3. switched back on -> the kept punches are evaluated at once (SMS timeout guard: only the punch still inside the window is announced)
    events.Clear();
    fakePush.Reset();
    var on = await SavePush(true, At("08:50"));
    var rows8 = await StuRows(students[8], today);
    var rows6 = await StuRows(students[6], today);
    Check("push switched back ON: the kept DeviceOff punches become attendance (08:35 Late, 08:05 Late: Pre is only before the 08:00 start) and the log rows are Applied",
        on.Succeeded && on.Count >= 3 && rows8.Length == 1 && rows8[0].Status == "Late" && rows8[0].Entry == TimeSpan.Parse("08:35:00") && rows6.Length == 1 && rows6[0].Status == "Late" && rows6[0].Entry == TimeSpan.Parse("08:05:00")
        && await LogResult(StuPin(8), At("08:35")) == "Applied" && await LogResult(StuPin(6), At("08:05")) == "Applied",
        $"on {on.Succeeded}/{on.Count} rows8 {rows8.Length} rows6 {rows6.Length}");
    Check("reprocess honours the SMS timeout guard (30 min window, reprocessed at 08:50): the 08:35 punch is announced, the 08:05 and 08:07 ones are not",
        events.Any(e => e.PersonId == students[8]) && !events.Any(e => e.PersonId == students[6]) && !events.Any(e => e.PersonId == students[5]), string.Join(",", events.Select(e => e.PersonId + ":" + e.Type)));
    Check("no DeviceOff rows are left after the reprocess", await Count("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE DeviceID = @d AND Reason = N'DeviceOff'", ("@d", dev.DeviceID)) == 0);

    // stored DeviceOff rows from before this fix (written when the desktop switch was off): the manual 'reprocess' button picks them up
    await ClearToday(1);      // (student 3 got another device id in the unmapped-PIN case above, so student 1 is used)
    await Exec("INSERT INTO dbo.Hybrid_DevicePush_Log (SchoolID, DeviceID, Pin, DeviceTime, SchoolTime, VerifyType, InOut, ReceivedAt, Result, Reason) VALUES (@s, @d, @p, @t, @t, 15, 0, @t, N'Disabled', N'DeviceOff')",
        ("@s", School), ("@d", dev.DeviceID), ("@p", StuPin(1)), ("@t", At("08:12")));
    events.Clear();
    var manual = await svc.ReprocessAsync(session, At("08:20"), ct, con, tx);
    var rows3 = await StuRows(students[1], today);
    Check("manual reprocess of an old stored DeviceOff row: applied at its own time (08:12 Late), announced (inside the window at 08:20)", manual.Succeeded && manual.Count == 1 && rows3.Length == 1 && rows3[0].Entry == TimeSpan.Parse("08:12:00") && rows3[0].Status == "Late" && events.Count == 1 && events[0].PersonId == students[1], $"ok {manual.Succeeded} count {manual.Count} rows {rows3.Length} {(rows3.Length > 0 ? rows3[0].Entry + "/" + rows3[0].Status : "")} events {events.Count}");
    await ClearToday(2);
    await Exec("INSERT INTO dbo.Hybrid_DevicePush_Log (SchoolID, DeviceID, Pin, DeviceTime, SchoolTime, VerifyType, InOut, ReceivedAt, Result, Reason) VALUES (@s, @d, @p, @t, @t, 15, 0, @t, N'Disabled', N'DeviceOff')",
        ("@s", School), ("@d", dev.DeviceID), ("@p", StuPin(2)), ("@t", At("08:03")));
    events.Clear();
    manual = await svc.ReprocessAsync(session, At("11:00"), ct, con, tx);
    Check("manual reprocess hours later: attendance row yes, SMS / push no (outside the SMS time window)", manual.Count == 1 && (await StuRows(students[2], today)).Length == 1 && events.Count == 0);
    Check("the earlier Disabled / StudentOff punch (student switch was off) is applied by the same reprocess once the student switch is on again", await LogResult(StuPin(4), At("08:09")) == "Applied");

    // the column is optional: a database that did not get Device_Push_Migration.sql item 7 yet keeps working (every device takes attendance)
    await Exec("ALTER TABLE dbo.Hybrid_DevicePush_Device DROP CONSTRAINT DF_Hybrid_DevicePush_Device_Take; ALTER TABLE dbo.Hybrid_DevicePush_Device DROP COLUMN TakeAttendance");
    await ClearToday(1);
    var legacy = await Push("CKLT910001", "08:30", (StuPin(1), At("08:25")));
    var legacyList = await svc.ListAsync(session, setup, ct);
    var legacyOff = await svc.UpdateAsync(session, new DevicePushUpdateRequest { DeviceID = dev.DeviceID, Name = "Test device 1", IsActive = true, AuthMode = DevicePushAuth.SerialOnly, TakeAttendance = false }, ct);
    var legacyOn = await svc.UpdateAsync(session, new DevicePushUpdateRequest { DeviceID = dev.DeviceID, Name = "Test device 1", IsActive = true, AuthMode = DevicePushAuth.SerialOnly, TakeAttendance = true }, ct);
    Check("column not there yet: pushes still become attendance, the list works (PushToggleReady false), switching a device OFF asks for the SQL script, other edits still save",
        legacy.Applied == 1 && !legacyList.PushToggleReady && legacyList.Devices.Any(d => d.DeviceID == dev.DeviceID && d.TakeAttendance) && !legacyOff.Succeeded && legacyOff.Error == "dp.err.noSchema" && legacyOn.Succeeded);
    await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_Device_Attendance_Enable = 0 WHERE SchoolID = @s", ("@s", School));
    await ClearToday(0);
    var legacyDesk = await Push("CKLT910001", "08:31", (StuPin(0), At("08:26")));
    Check("column not there yet + desktop switch OFF: pushed punches are still attendance", legacyDesk.Applied == 1 && (await StuRows(students[0], today)).Length == 1);
    await Exec("UPDATE dbo.Attendance_Device_Setting SET Is_Device_Attendance_Enable = 1 WHERE SchoolID = @s", ("@s", School));
    await Exec(script);      // the real migration script adds the column again to the existing table (item 7), then it is idempotent
    await Exec("SET XACT_ABORT OFF; SET NOCOUNT OFF");
    Check("migration script item 7 adds the column to an existing table (default 1 = on) and a second run changes nothing",
        await Count("SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Hybrid_DevicePush_Device') AND name = N'TakeAttendance'") == 1
        && await Count("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Device WHERE TakeAttendance = 0") == 0 && (await svc.ListAsync(session, setup, ct)).PushToggleReady);
}

// ---- delete a device (the owning school) and register the same serial number in another school
{
    var other = new SessionSnapshot { SchoolID = 1013, UserName = "other school", Role = "Admin" };
    var made = await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "CKLT990002", Name = "Moves to another school", AuthMode = DevicePushAuth.SerialOnly }, setup, ct);
    var oldId = made.DeviceID;
    var sent = await svc.IngestAsync(await Auth("CKLT990002"), Attlog((989002, At("08:22"))), null, "10.0.0.5", At("08:30"), ct);
    var logsBefore = await LogCount(oldId);
    Check("delete: the device has history (a pushed punch, TotalPushed > 0), which used to block the delete", made.Succeeded && sent.New == 1 && logsBefore == 1
        && (await ListAsync()).Count == 1 && (await Scalar("SELECT TotalPushed FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @d", ("@d", oldId))) is long t && t > 0);

    var tooSoon = await svc.CreateAsync(other, new DevicePushCreateRequest { SerialNumber = "CKLT990002", Name = "wants it" }, setup, ct);
    Check("another school cannot register it while it belongs to this school (neutral message)", !tooSoon.Succeeded && tooSoon.Error == "dp.err.snTaken");
    var foreignDelete = await svc.DeleteAsync(other, oldId, ct);
    Check("another school cannot delete this school's device", !foreignDelete.Succeeded && foreignDelete.Error == "dp.err.notFound" && await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @d", ("@d", oldId)) is 1);

    var gone = await svc.DeleteAsync(session, oldId, ct);
    Check("the owning school can delete a device WITH history", gone.Succeeded && await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @d", ("@d", oldId)) is 0);
    Check("delete: the punch history stays (log row kept with its school), the list no longer shows the device", await LogCount(oldId) == logsBefore
        && await Scalar("SELECT SchoolID FROM dbo.Hybrid_DevicePush_Log WHERE DeviceID = @d", ("@d", oldId)) is School && (await svc.ListAsync(session, setup, ct)).Devices.All(d => d.DeviceID != oldId));
    var recentAfter = await svc.RecentAsync(session, 200, ct);
    Check("delete: the recent list still shows the old punch of the deleted device (empty device name)", recentAfter.Items.Any(i => i.Pin == 989002 && i.DeviceName == ""));
    Check("delete: the deleted device is refused by the server at once (unknown serial)", (await svc.AuthenticateAsync("CKLT990002", null, IPAddress.Loopback, ct, con, tx)).Error == DevicePushService.AuthError.Unknown
        && Reply(await Controller(svc).Handshake("CKLT990002", null, ct)).Status == 403);
    Check("delete: deleting it again says not found", (await svc.DeleteAsync(session, oldId, ct)).Error == "dp.err.notFound");

    var moved = await svc.CreateAsync(other, new DevicePushCreateRequest { SerialNumber = "CKLT990002", Name = "New home" }, setup, ct);
    var newOwner = (int?)await Scalar("SELECT SchoolID FROM dbo.Hybrid_DevicePush_Device WHERE SerialNumber = N'CKLT990002'");
    Check("after the delete: the same serial number is registered by another school", moved.Succeeded && moved.DeviceID > 0 && moved.DeviceID != oldId && newOwner == 1013);
    Check("after the delete: this school's old history is untouched by the new registration (still school 1012, old device id)", await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE DeviceID = @d AND SchoolID = @s", ("@d", oldId), ("@s", School)) is 1
        && await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE DeviceID = @d", ("@d", moved.DeviceID)) is 0);
    var back = await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "CKLT990002", Name = "wants it back" }, setup, ct);
    Check("and now this school is the one that gets the neutral message", !back.Succeeded && back.Error == "dp.err.snTaken");
    Check("the old school can delete its own devices only: the other school's device is not touched by it", !(await svc.DeleteAsync(session, moved.DeviceID, ct)).Succeeded && (await svc.DeleteAsync(other, moved.DeviceID, ct)).Succeeded);
    var reborn = await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "CKLT990002", Name = "home again" }, setup, ct);
    Check("a serial number can go back and forth (delete frees it every time)", reborn.Succeeded);
    await svc.DeleteAsync(session, reborn.DeviceID, ct);
}
// ---- stored punches: delete one, delete the stuck ones in bulk, process the punches of a deleted device, school scoping, applied punches protected
{
    var other = new SessionSnapshot { SchoolID = 1013, UserName = "other school", Role = "Admin" };
    var gDev = await Dev("CKLT990010", "Soon deleted");
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET AuthMode = 1 WHERE DeviceID = @d", ("@d", gDev.DeviceID));
    const int pinA = 979101, pinB = 979102, pinC = 979103;
    await Assign(morning, true, students[13]);       // only the first 12 students have a schedule
    var pr = await Push("CKLT990010", "08:30", (pinA, At("08:20")), (pinB, At("08:21")), (pinC, At("08:10", 40)));
    Check("stored punches: a device pushes two unknown IDs and one punch that is too old", pr.Unmapped == 2 && await LogCount(gDev.DeviceID, "TooOld") == 1, $"{pr.Unmapped} {pr.Applied}");
    async Task<long> LogId(int deviceId, int pin) => (long)(await Scalar("SELECT LogID FROM dbo.Hybrid_DevicePush_Log WHERE DeviceID = @d AND Pin = @p", ("@d", deviceId), ("@p", pin)))!;
    var logA = await LogId(gDev.DeviceID, pinA);
    var logB = await LogId(gDev.DeviceID, pinB);
    var logC = await LogId(gDev.DeviceID, pinC);
    Check("stored punches: the device is deleted, its punches stay", (await svc.DeleteAsync(session, gDev.DeviceID, ct)).Succeeded && await LogCount(gDev.DeviceID) == 3);

    var rec = await svc.RecentAsync(session, 500, ct);
    var recA = rec.Items.Single(i => i.LogId == logA);
    var recC = rec.Items.Single(i => i.LogId == logC);
    Check("stored punches: recent list says deleted device + can process (Unmapped) / cannot process (too old), nothing protected", recA.DeviceDeleted && recA.CanProcess && !recA.IsProtected && recC.DeviceDeleted && !recC.CanProcess && !recC.IsProtected);
    var applied = rec.Items.FirstOrDefault(i => i.Result == "Applied");
    Check("stored punches: an applied punch is marked protected and cannot be processed again", applied is not null && applied.IsProtected && !applied.CanProcess && !applied.DeviceDeleted);
    var stuck0 = await svc.StuckAsync(session, ct);
    Check("stored punches: stuck counts include the deleted device's punches (Unmapped x2, TooOld x1), never applied ones",
        stuck0.DeletedDeviceTotal >= 3 && stuck0.Groups.All(g => DevicePushResults.Stuck.Contains(g.Result)) && stuck0.Groups.Where(g => g.DeviceDeleted && g.Result == "TooOld").All(g => !g.CanProcess)
        && stuck0.Groups.Where(g => g.DeviceDeleted && g.Result == "Unmapped").All(g => g.CanProcess), $"{stuck0.Total} {stuck0.DeletedDeviceTotal}");

    // process one punch of the deleted device: the PIN is looked up in the school, the usual rules decide
    var recordsBefore = (int)(await Scalar("SELECT COUNT(*) FROM dbo.Attendance_Record WHERE SchoolID = @s", ("@s", School)))!;
    await Exec("UPDATE dbo.Student SET DeviceID = @p WHERE StudentID = @i", ("@p", pinA), ("@i", students[13]));
    var foreignProcess = await svc.ProcessAsync(other, [logA], At("08:35"), ct, con, tx);
    Check("stored punches: another school cannot process this school's punch", foreignProcess.Succeeded && foreignProcess.Count == 0 && (await StuRows(students[13], today)).Length == 0);
    events.Clear();
    var one = await svc.ProcessAsync(session, [logA, logC], At("08:35"), ct, con, tx);
    var rowsA = await StuRows(students[13], today);
    Check("stored punches: process on the punch of a deleted device writes the attendance with the stored time (Late 08:20); the too old one is not applied",
        one.Succeeded && one.Count == 1 && rowsA.Length == 1 && rowsA[0].Entry == TimeSpan.Parse("08:20:00") && rowsA[0].Status == "Late" && await LogCount(gDev.DeviceID, "TooOld") == 1
        && await Scalar("SELECT Result FROM dbo.Hybrid_DevicePush_Log WHERE LogID = @l", ("@l", logA)) is "Applied", $"{one.Count} {rowsA.Length}");
    Check("stored punches: the punch of a deleted device outside the SMS window is saved quietly (waited 15 min <= 30: notice allowed, never a crash)", events.Count <= 1);
    Check("stored punches: processing an applied punch again does nothing", (await svc.ProcessAsync(session, [logA], At("08:36"), ct, con, tx)).Count == 0 && (await StuRows(students[13], today)).Length == 1);

    // bulk reprocess handles the deleted device as well
    await Exec("UPDATE dbo.Student SET DeviceID = @p WHERE StudentID = @i", ("@p", pinB), ("@i", students[13]));
    var re = await svc.ReprocessAsync(session, At("08:40"), ct, con, tx);
    var resultB = (string?)await Scalar("SELECT Result FROM dbo.Hybrid_DevicePush_Log WHERE LogID = @l", ("@l", logB));
    Check("stored punches: bulk reprocess evaluates the punches of a deleted device too (second tap of the same person = Duplicate, not Unmapped)", re.Succeeded && resultB is "Duplicate" or "Applied", resultB);

    // an other school's stored punch (inserted directly): neither side can touch the other's rows
    await Exec("INSERT INTO dbo.Hybrid_DevicePush_Log (SchoolID, DeviceID, Pin, DeviceTime, SchoolTime, Result, Reason) VALUES (1013, 0, 979199, @t, @t, N'Unmapped', N'PinUnknown')", ("@t", At("08:00")));
    var foreignId = (long)(await Scalar("SELECT LogID FROM dbo.Hybrid_DevicePush_Log WHERE SchoolID = 1013 AND Pin = 979199"))!;
    var foreignDel = await svc.DeleteLogsAsync(session, new DevicePushLogIdsRequest { LogIds = [foreignId], IncludeApplied = true }, ct);
    Check("stored punches: this school cannot delete another school's punch, not even with IncludeApplied", foreignDel.Succeeded && foreignDel.Count == 0 && foreignDel.Skipped == 1 && await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE LogID = @l", ("@l", foreignId)) is 1);
    var foreignOnly = await svc.DeleteLogsAsync(other, new DevicePushLogIdsRequest { LogIds = [logC] }, ct);
    Check("stored punches: the other school cannot delete this school's punch either", foreignOnly.Count == 0 && await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE LogID = @l", ("@l", logC)) is 1);
    Check("stored punches: the other school's stuck counts show its own punch only", (await svc.StuckAsync(other, ct)).Total == 1 && (await svc.StuckAsync(session, ct)).Groups.All(g => g.Count > 0));

    // delete one
    var delOne = await svc.DeleteLogsAsync(session, new DevicePushLogIdsRequest { LogIds = [logC] }, ct);
    Check("stored punches: delete one (too old, deleted device) removes exactly that row", delOne.Succeeded && delOne.Count == 1 && await LogCount(gDev.DeviceID) == 2 && await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE LogID = @l", ("@l", logC)) is 0);

    // applied punches are protected
    var appliedId = applied!.LogId;
    var protectedDel = await svc.DeleteLogsAsync(session, new DevicePushLogIdsRequest { LogIds = [appliedId, logA] }, ct);
    Check("stored punches: delete without IncludeApplied skips applied punches", protectedDel.Count == 0 && protectedDel.Skipped == 2 && await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE LogID IN (@a, @b)", ("@a", appliedId), ("@b", logA)) is 2);
    var protectedBefore = (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE SchoolID = @s AND (RecordID IS NOT NULL OR Result IN (N'Applied', N'Duplicate'))", ("@s", School)))!;

    // bulk delete
    var badFilter = await svc.PurgeStuckAsync(session, new DevicePushPurgeRequest { Result = "Applied" }, ct);
    Check("stored punches: bulk delete refuses a filter that names an applied result", !badFilter.Succeeded && badFilter.Error == "dp.err.badFilter" && protectedBefore == (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE SchoolID = @s AND (RecordID IS NOT NULL OR Result IN (N'Applied', N'Duplicate'))", ("@s", School)))!);
    var stuck1 = await svc.StuckAsync(session, ct);
    var devStuck = stuck1.Groups.Where(g => !g.DeviceDeleted).Sum(g => g.Count);
    var purgeDeleted = await svc.PurgeStuckAsync(session, new DevicePushPurgeRequest { OnlyDeletedDevices = true }, ct);
    var stuck2 = await svc.StuckAsync(session, ct);
    Check("stored punches: bulk delete 'deleted devices only' removes exactly those, the live devices' stuck punches stay", purgeDeleted.Succeeded && purgeDeleted.Count == stuck1.DeletedDeviceTotal && stuck2.DeletedDeviceTotal == 0 && stuck2.Total == devStuck, $"{purgeDeleted.Count} {stuck1.DeletedDeviceTotal} {stuck2.Total} {devStuck}");
    var oneGroup = stuck2.Groups.FirstOrDefault();
    if (oneGroup is not null)
    {
        var purgeGroup = await svc.PurgeStuckAsync(session, new DevicePushPurgeRequest { Result = oneGroup.Result, Reason = oneGroup.Reason, EmptyReason = string.IsNullOrEmpty(oneGroup.Reason), DeviceId = oneGroup.DeviceId }, ct);
        Check("stored punches: bulk delete of one group removes exactly its count", purgeGroup.Count == oneGroup.Count, $"{purgeGroup.Count} {oneGroup.Count}");
    }
    var purgeAll = await svc.PurgeStuckAsync(session, new DevicePushPurgeRequest(), ct);
    var stuck3 = await svc.StuckAsync(session, ct);
    var protectedAfter = (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE SchoolID = @s AND (RecordID IS NOT NULL OR Result IN (N'Applied', N'Duplicate'))", ("@s", School)))!;
    Check("stored punches: delete all stuck leaves nothing stuck, applied / duplicate / record-linked punches untouched",
        purgeAll.Succeeded && stuck3.Total == 0 && protectedAfter == protectedBefore && await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE LogID = @l", ("@l", foreignId)) is 1);
    Check("stored punches: attendance records are never deleted (count unchanged apart from the one the process wrote)",
        (int)(await Scalar("SELECT COUNT(*) FROM dbo.Attendance_Record WHERE SchoolID = @s", ("@s", School)))! == recordsBefore + 1);

    // explicit confirmation removes only the log line of an applied punch
    var recordsMid = (int)(await Scalar("SELECT COUNT(*) FROM dbo.Attendance_Record WHERE SchoolID = @s", ("@s", School)))!;
    var confirmed = await svc.DeleteLogsAsync(session, new DevicePushLogIdsRequest { LogIds = [logA], IncludeApplied = true }, ct);
    Check("stored punches: with the explicit confirmation the log line of an applied punch goes, the attendance record stays", confirmed.Count == 1 && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Attendance_Record WHERE SchoolID = @s", ("@s", School)))! == recordsMid && (await StuRows(students[13], today)).Length == 1);

    var otherPurge = await svc.PurgeStuckAsync(other, new DevicePushPurgeRequest(), ct);
    Check("stored punches: the other school's own bulk delete removes only its own row", otherPurge.Count == 1 && await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE LogID = @l", ("@l", foreignId)) is 0);
}
// ---- a PIN that matches a person who cannot take attendance: the exact reason (not just "person not found")
{
    var d = await Dev("CKLT990030", "Diagnose device");
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET AuthMode = 1 WHERE DeviceID = @d", ("@d", d.DeviceID));
    var stuId = students[13];
    var stuPin = (int)(await Scalar("SELECT DeviceID FROM dbo.Student WHERE StudentID = @i", ("@i", stuId)))!;
    async Task<(string? Result, string? Reason, long LogId)> LastLog(int pin) =>
        ((string?)await Scalar("SELECT TOP 1 Result FROM dbo.Hybrid_DevicePush_Log WHERE DeviceID = @d AND Pin = @p ORDER BY LogID DESC", ("@d", d.DeviceID), ("@p", pin)),
         (string?)await Scalar("SELECT TOP 1 Reason FROM dbo.Hybrid_DevicePush_Log WHERE DeviceID = @d AND Pin = @p ORDER BY LogID DESC", ("@d", d.DeviceID), ("@p", pin)),
         (long)(await Scalar("SELECT TOP 1 LogID FROM dbo.Hybrid_DevicePush_Log WHERE DeviceID = @d AND Pin = @p ORDER BY LogID DESC", ("@d", d.DeviceID), ("@p", pin)))!);

    // 1. student not Active
    await Exec("UPDATE dbo.Student SET Status = N'Inactive' WHERE StudentID = @i", ("@i", stuId));
    await Push("CKLT990030", "09:20", (stuPin, At("09:10")));
    var l1 = await LastLog(stuPin);
    Check("diagnose: a student that is not Active is Rejected with StuInactive", l1.Result == "Rejected" && l1.Reason == "StuInactive", $"{l1.Result} {l1.Reason}");
    await Exec("UPDATE dbo.Student SET Status = N'Active' WHERE StudentID = @i", ("@i", stuId));

    // 2. Active, but the class record is in another session only
    await Exec("INSERT INTO dbo.Education_Year (SchoolID, RegistrationID, EducationYear, Status, IsActive) VALUES (@s, 0, N'1999', N'False', 0)", ("@s", School));
    var otherYear = (int)(await Scalar("SELECT MAX(EducationYearID) FROM dbo.Education_Year WHERE SchoolID = @s AND EducationYear = N'1999'", ("@s", School)))!;
    var curYear = await FaceAttendanceService.CurrentYearAsync(con, tx, School, ct);
    await Exec("UPDATE dbo.StudentsClass SET EducationYearID = @o WHERE StudentID = @i AND EducationYearID = @y", ("@o", otherYear), ("@i", stuId), ("@y", curYear));
    await Push("CKLT990030", "09:25", (stuPin, At("09:11")));
    var l2 = await LastLog(stuPin);
    Check("diagnose: Active student with a class in another session only: StuOtherYear", l2.Result == "Rejected" && l2.Reason == "StuOtherYear", $"{l2.Result} {l2.Reason}");

    // 3. rows stored before the exact reasons existed say PersonNotFound: the recent list works the cause out
    await Exec("UPDATE dbo.Hybrid_DevicePush_Log SET Reason = N'PersonNotFound' WHERE LogID = @l", ("@l", l2.LogId));
    var recentLegacy = await svc.RecentAsync(session, 500, ct);
    var legacy = recentLegacy.Items.Single(i => i.LogId == l2.LogId);
    Check("diagnose: an old PersonNotFound row is shown with the exact cause (StuOtherYear), still processable", legacy.Reason == "StuOtherYear" && legacy.CanProcess);

    // 4. the office fixes the class: Process applies it and the reason is gone
    await Exec("UPDATE dbo.StudentsClass SET EducationYearID = @y WHERE StudentID = @i AND EducationYearID = @o", ("@o", otherYear), ("@i", stuId), ("@y", curYear));
    var fixedRun = await svc.ProcessAsync(session, [l2.LogId], At("09:30"), ct, con, tx);
    var l3 = await LastLog(stuPin);
    Check("diagnose: after the class is fixed, Process turns the row into attendance (no Rejected left)", fixedRun.Succeeded && l3.Result is "Applied" or "Duplicate", $"{l3.Result} {l3.Reason}");

    // 5. staff not Active
    var empId = employees[2];
    var empPin = (int)(await Scalar("SELECT DeviceID FROM dbo.Employee_Info WHERE EmployeeID = @i", ("@i", empId)))!;
    await Exec("UPDATE dbo.Employee_Info SET Job_Status = N'Inactive' WHERE EmployeeID = @i", ("@i", empId));
    await Push("CKLT990030", "09:35", (empPin, At("09:12")));
    var l4 = await LastLog(empPin);
    Check("diagnose: a staff member that is not Active is Rejected with EmpInactive", l4.Result == "Rejected" && l4.Reason == "EmpInactive", $"{l4.Result} {l4.Reason}");
    await Exec("UPDATE dbo.Employee_Info SET Job_Status = N'Active' WHERE EmployeeID = @i", ("@i", empId));

    // 6. unknown ID stays Unmapped / PinUnknown (the hint text tells to enter the Device ID)
    await Push("CKLT990030", "09:40", (979888, At("09:13")));
    var l5 = await LastLog(979888);
    Check("diagnose: an ID nobody has stays Unmapped / PinUnknown", l5.Result == "Unmapped" && l5.Reason == "PinUnknown");
}
// ---- the school's current year, and the records page showing what the attendance display shows (school 1263: the display had 15 present, the records page "no record")
{
    // the legacy Status = 'True' flag may point at an old session; today's date range wins, and only then the flags
    var byDate = (int?)await Scalar("SELECT TOP 1 EducationYearID FROM dbo.Education_Year WHERE SchoolID = @s AND StartDate <= CONVERT(date, GETDATE()) AND EndDate >= CONVERT(date, GETDATE()) ORDER BY StartDate DESC, EducationYearID DESC", ("@s", School));
    var staleTrue = (int?)await Scalar("SELECT TOP 1 EducationYearID FROM dbo.Education_Year WHERE SchoolID = @s AND Status = N'True' ORDER BY EducationYearID DESC", ("@s", School));
    Check("year: the year whose date range holds today wins (not the stale Status = 'True' flag)", byDate is not null && year == byDate, $"year {year}, by date {byDate}, Status True {staleTrue}");
    Check("year: this fixture has a stale Status = 'True' year that must not win", staleTrue is not null && staleTrue != year);
    Check("year: no year at all for a school without years is 0", await FaceAttendanceService.CurrentYearAsync(con, tx, 987654321, ct) == 0);

    var d = await Dev("CKLT990040", "Records device");
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET AuthMode = 1 WHERE DeviceID = @d", ("@d", d.DeviceID));
    var stuId = students[12];
    var stuPin = 970123;
    await Exec("UPDATE dbo.Student SET DeviceID = @p WHERE StudentID = @i", ("@p", stuPin), ("@i", stuId));
    await Exec("UPDATE dbo.Student SET DeviceID = NULL WHERE SchoolID = @s AND DeviceID = @p AND StudentID <> @i", ("@s", School), ("@p", stuPin), ("@i", stuId));
    await Exec("UPDATE dbo.Employee_Info SET DeviceID = NULL WHERE SchoolID = @s AND DeviceID = @p", ("@s", School), ("@p", stuPin));
    await Exec("DELETE FROM dbo.Attendance_Record WHERE StudentID = @i AND AttendanceDate = @t", ("@i", stuId), ("@t", today));
    await Assign(morning, true, stuId);
    var stuClass = (int)(await Scalar("SELECT TOP 1 ClassID FROM dbo.StudentsClass WHERE StudentID = @i AND EducationYearID = @y", ("@i", stuId), ("@y", year)))!;
    var shownId = (await Scalar("SELECT ID FROM dbo.Student WHERE StudentID = @i", ("@i", stuId)))?.ToString() ?? "";
    await Push("CKLT990040", "09:20", (stuPin, At("09:10")));
    var stamped = (int?)await Scalar("SELECT TOP 1 EducationYearID FROM dbo.Attendance_Record WHERE StudentID = @i AND AttendanceDate = @t ORDER BY AttendanceRecordID DESC", ("@i", stuId), ("@t", today));
    var pushLog = (string?)await Scalar("SELECT TOP 1 Result + N' / ' + ISNULL(Reason, N'') FROM dbo.Hybrid_DevicePush_Log WHERE DeviceID = @d AND Pin = @p ORDER BY LogID DESC", ("@d", d.DeviceID), ("@p", stuPin));
    Check("records: a device punch is stamped with the current year", stamped == year, $"stamped {stamped}, year {year}, log {pushLog}");

    var att = new AttendanceService(factory, null!, Cfg(), null!);
    var ses = new SessionSnapshot { SchoolID = School, EducationYearID = year, UserName = "check", Role = "Admin" };
    async Task<IReadOnlyList<StudentAttendanceRecordDto>> Recs(int classId = 0, string? st = "%", int? sessionYear = null) =>
        await AttendanceService.ListStudentRecordsAsync(con, tx, new SessionSnapshot { SchoolID = School, EducationYearID = sessionYear ?? year, UserName = "check", Role = "Admin" },
            st, classId, 0, 0, 0, 0, today, today, ct);
    var all = await Recs();
    Check("records: today, every class (class 0 = none selected), every status: the punched student is listed", all.Any(r => r.ID == shownId), $"{all.Count} rows");
    var ownStatus = all.FirstOrDefault(r => r.ID == shownId)?.Attendance ?? "?";
    Check("records: the same list with the student's own status / the student's own class, and not with another status", (await Recs(0, ownStatus)).Any(r => r.ID == shownId) && (await Recs(stuClass)).Any(r => r.ID == shownId) && !(await Recs(0, ownStatus == "Abs" ? "Pre" : "Abs")).Any(r => r.ID == shownId), ownStatus);
    Check("records: another class does not list the student", !(await Recs(stuClass + 987654)).Any(r => r.ID == shownId));

    // a punch stamped with another year by the old rule (the school's flags pointed at last year) still shows in the session the student belongs to
    var oldYear = staleTrue ?? year;
    await Exec("UPDATE dbo.Attendance_Record SET EducationYearID = @o WHERE StudentID = @i AND AttendanceDate = @t", ("@o", oldYear), ("@i", stuId), ("@t", today));
    var legacyRows = await Recs();
    Check("records: a punch stamped with another year still shows for a student of this session (what the display shows)", legacyRows.Any(r => r.ID == shownId && !string.IsNullOrEmpty(r.ClassName)), $"{legacyRows.Count} rows");
    Check("records: ...and only once (no duplicate from the year join)", legacyRows.Count(r => r.ID == shownId) == 1);
    await Exec("UPDATE dbo.Attendance_Record SET EducationYearID = @y WHERE StudentID = @i AND AttendanceDate = @t", ("@y", year), ("@i", stuId), ("@t", today));

    // staff records: no session in the query; a punch is listed for every type
    await Push("CKLT990040", "09:25", (EmpPin(0), At("09:11")));
    await using var empCmd = new SqlCommand("SELECT COUNT(*) FROM dbo.Employee_Attendance_Record WHERE EmployeeID = @e AND AttendanceDate = @t", con, tx);
    empCmd.Parameters.AddWithValue("@e", employees[0]); empCmd.Parameters.AddWithValue("@t", today);
    Check("records: a staff device punch is stored", (int)(await empCmd.ExecuteScalarAsync())! >= 1);

    // recent list: a punch that stored no person (nobody had the ID then) is matched by its ID against the school's Device IDs now - only when exactly one person has it
    const int lateId = 987654;
    await Push("CKLT990040", "09:40", (lateId, At("09:40")));
    var lonely = (await svc.RecentAsync(session, 10, ct)).Items.First(i => i.Pin == lateId);
    Check("recent: an ID nobody has (stored without a person) has no name, no photo path", lonely.PersonName == null && lonely.PhotoPath == null && lonely.PersonType == null);
    await Exec("UPDATE dbo.Student SET DeviceID = @p WHERE StudentID = @i", ("@p", lateId), ("@i", students[2]));
    var matchedPage = await svc.RecentAsync(session, 10, ct);
    var matched = matchedPage.Items.First(i => i.Pin == lateId);
    var lateName = (string?)await Scalar("SELECT StudentsName FROM dbo.Student WHERE StudentID = @i AND SchoolID = @s", ("@i", students[2]), ("@s", School));
    Check("recent: ...once exactly one student has that Device ID, the card shows that student (name + school-scoped photo path)", matched.PersonType == "S" && matched.PersonId == students[2] && matched.PersonName == (lateName ?? "") && matched.PhotoPath == $"/api/public/website/{School}/students/{students[2]}/photo", $"{matched.PersonType} {matched.PersonId} {matched.PersonName} {matched.PhotoPath}");
    Check("recent: the server says it fills names (PeopleReady), so the page does not show the update hint", matchedPage.PeopleReady);
    var wire = System.Text.Json.JsonSerializer.Serialize(matchedPage, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
    var back = System.Text.Json.JsonSerializer.Deserialize<DevicePushRecentPageDto>(wire, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    var backRow = back?.Items.FirstOrDefault(i => i.Pin == lateId);
    Check("recent: names and photo paths survive the JSON the API sends and the client reads (camelCase wire, case-insensitive client)", back is { PeopleReady: true } && backRow?.PersonName == matched.PersonName && backRow?.PhotoPath == matched.PhotoPath && backRow?.PersonId == students[2]);
    await Exec("UPDATE dbo.Employee_Info SET DeviceID = @p WHERE EmployeeID = @i AND SchoolID = @s", ("@p", lateId), ("@i", employees[2]), ("@s", School));
    var shared = (await svc.RecentAsync(session, 10, ct)).Items.First(i => i.Pin == lateId);
    Check("recent: ...two people with the same Device ID: no guess (no name)", shared.PersonName == null && shared.PhotoPath == null);
    var otherSchool = (await svc.RecentAsync(new SessionSnapshot { SchoolID = 1013, UserName = "x", Role = "Admin" }, 10, ct)).Items;
    Check("recent: another school sees none of these punches (nor names)", otherSchool.All(i => i.Pin != lateId));
}
// clean-up of devices
{
    var fresh = await svc.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "CKLT990001", Name = "typo" }, setup, ct);
    Check("office: a device that never sent anything can be deleted (a wrong serial number)", (await svc.DeleteAsync(session, fresh.DeviceID, ct)).Succeeded);
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET IsActive = 1 WHERE DeviceID = @d", ("@d", devA));      // the auto absent case above switched all devices off
    var again = await svc.NewTokenAsync(session, devA, setup, ct);
    Check("office: a new secret replaces the old one at once", again.Succeeded && again.Token != token && Reply(await Controller(svc).Handshake("CKLT900001", token, ct)).Status == 403 && Reply(await Controller(svc, ip: "10.0.1.1").Handshake("CKLT900001", again.Token, ct)).Status == 200);
    var recent = await svc.RecentAsync(session, 10, ct);
    Check("office: recent list shows PIN / result for every row", recent.Items.Count > 0 && recent.Items.All(i => i.Pin > 0 && i.Result.Length > 0));
    var todayPage = await svc.RecentAsync(session, 500, ct, "today");
    Check("scope today: only punches that became attendance (Applied) on today's school date (status and times filled for the ones whose record exists)", todayPage.Items.Count > 0 && todayPage.Items.All(i => i.Result == "Applied" && i.SchoolTime.Date == today.Date) && todayPage.Items.Any(i => i.Status != null && i.InTime != null) && todayPage.StatusReady);
    Check("scope today: the day comes from the server clock - asked as if it were tomorrow, nothing is today", (await svc.RecentAsync(session, 500, ct, "today", today.AddDays(1))).Items.Count == 0);
    var stuckPage = await svc.RecentAsync(session, 500, ct, "stuck");
    Check("scope stuck: only waiting punches (the Stuck results), each with its row actions flags, none protected", stuckPage.Items.Count > 0 && stuckPage.Items.All(i => DevicePushResults.Stuck.Contains(i.Result) && !i.IsProtected && i.Status == null), $"{stuckPage.Items.Count} rows");
    Check("scope: an unknown scope is the original list; another school gets nothing of either scope",
        (await svc.RecentAsync(session, 500, ct, "nonsense")).Items.Any(i => i.Result is "Applied" or "Duplicate")
        && (await svc.RecentAsync(new SessionSnapshot { SchoolID = 1013, UserName = "x", Role = "Admin" }, 500, ct, "today")).Items.All(i => i.SchoolTime.Date == today.Date)
        && (await svc.RecentAsync(new SessionSnapshot { SchoolID = 1013, UserName = "x", Role = "Admin" }, 500, ct, "stuck")).Items.All(i => i.Pin is < 980001 or > 986000));
    // slider cards: the name and the photo path are worked out for the page at request time (the log itself keeps no names)
    var many = await svc.RecentAsync(session, 500, ct);
    var stuRow = many.Items.FirstOrDefault(i => i.PersonId == students[0] && i.PersonType == "S");
    var empRow = many.Items.FirstOrDefault(i => i.PersonType == "E" && employees.Contains(i.PersonId));
    var stuName = (string?)await Scalar("SELECT StudentsName FROM dbo.Student WHERE StudentID = @i AND SchoolID = @s", ("@i", students[0]), ("@s", School));
    Check("recent: a student punch carries the student's name and a school-scoped photo path", stuRow != null && stuRow.PersonName == (stuName ?? "") && stuRow.PhotoPath == $"/api/public/website/{School}/students/{students[0]}/photo", $"{stuRow?.PersonName} {stuRow?.PhotoPath}");
    Check("recent: a staff punch carries a name and a teachers photo path", empRow != null && !string.IsNullOrWhiteSpace(empRow.PersonName) && empRow.PhotoPath == $"/api/public/website/{School}/teachers/{empRow.PersonId}/photo", $"{empRow?.PersonName} {empRow?.PhotoPath}");
    var strangers = many.Items.Where(i => i.PersonId == 0).ToList();
    Check("recent: a punch of nobody known has no name and no photo path (the card shows the PIN)", strangers.Count > 0 && strangers.All(i => string.IsNullOrEmpty(i.PersonName) && string.IsNullOrEmpty(i.PhotoPath)), $"{strangers.Count} rows");
    var capped = await svc.RecentAsync(session, 3, ct);
    Check("recent: the cap still holds with names resolved", capped.Items.Count <= 3 && capped.Items.All(i => i.PersonId == 0 || !string.IsNullOrEmpty(i.PersonName) || i.PhotoPath == null));

    // one card per attendance record: an entry and the exit punch of the same record are ONE card (its latest punch), so 21 present stay 21 after the exit punches
    {
        var groups = new List<(string? Type, int Record, int Count, long MaxLog, string? MaxReason)>();
        await using (var gc = new SqlCommand("""
SELECT l.UserType, l.RecordID, COUNT(*), MAX(l.LogID),
       (SELECT TOP 1 x.Reason FROM dbo.Hybrid_DevicePush_Log AS x WHERE x.SchoolID = l.SchoolID AND x.RecordID = l.RecordID AND ISNULL(x.UserType, N'') = ISNULL(l.UserType, N'') AND x.Result = N'Applied' AND x.SchoolTime >= @d AND x.SchoolTime < DATEADD(day, 1, @d) ORDER BY x.LogID DESC)
FROM dbo.Hybrid_DevicePush_Log AS l
WHERE l.SchoolID = @s AND l.Result = N'Applied' AND l.RecordID IS NOT NULL AND l.SchoolTime >= @d AND l.SchoolTime < DATEADD(day, 1, @d)
GROUP BY l.SchoolID, l.UserType, l.RecordID
""", con, tx))
        {
            gc.Parameters.AddWithValue("@s", School); gc.Parameters.AddWithValue("@d", today);
            await using var gr = await gc.ExecuteReaderAsync(ct);
            while (await gr.ReadAsync(ct))
                groups.Add((gr.IsDBNull(0) ? null : gr.GetString(0), gr.GetInt32(1), gr.GetInt32(2), gr.GetInt64(3), gr.IsDBNull(4) ? null : gr.GetString(4)));
        }
        var noRecord = (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE SchoolID = @s AND Result = N'Applied' AND RecordID IS NULL AND SchoolTime >= @d AND SchoolTime < DATEADD(day, 1, @d)", ("@s", School), ("@d", today)))!;
        var allPunches = (await svc.RecentAsync(session, 200, ct)).Items;
        var uniq = (await svc.RecentAsync(session, 200, ct, "today")).Items.Where(i => !i.NoPunch).ToList();
        var multi = groups.Where(g => g.Count >= 2).ToList();
        Check("one card per record: the fixture has records with more than one punch today (entry + exit)", multi.Count >= 1, $"{multi.Count} records, {groups.Count} groups");
        Check("one card per record: the today list has exactly one card per record (plus the punches without a record), not one per punch",
            uniq.Count == groups.Count + noRecord && uniq.Select(i => i.LogId).Distinct().Count() == uniq.Count, $"{uniq.Count} cards, {groups.Count} records, {noRecord} without record");
        Check("one card per record: each card is the LATEST punch of its record (entry, then the exit), and only that one carries the Exit tag",
            multi.All(g => uniq.Count(i => i.LogId == g.MaxLog) == 1 && (uniq.Single(i => i.LogId == g.MaxLog).Status is null || uniq.Single(i => i.LogId == g.MaxLog).IsExit == (g.MaxReason == "Exit"))) && groups.All(g => uniq.Any(i => i.LogId == g.MaxLog)), string.Join("; ", multi.Where(g => uniq.Count(i => i.LogId == g.MaxLog) != 1 || uniq.Single(i => i.LogId == g.MaxLog).IsExit != (g.MaxReason == "Exit")).Take(5).Select(g => $"{g.Type}{g.Record} n={g.Count} max={g.MaxLog} reason={g.MaxReason} card={(uniq.FirstOrDefault(i => i.LogId == g.MaxLog)?.IsExit.ToString() ?? "none")}")) + " | missing=" + groups.Count(g => !uniq.Any(i => i.LogId == g.MaxLog)));
        Check("one card per record: a person with two schedules the same day has two cards, one person + schedule never twice",
            uniq.Where(i => i.PersonId > 0 && i.ScheduleId > 0).GroupBy(i => (i.PersonType, i.PersonId, i.ScheduleId)).All(g => g.Count() == 1)
            && uniq.Count(i => i.PersonType == "S" && i.PersonId == students[10]) == groups.Count(g => g.Type == "S" && g.Record > 0 && uniq.Any(i => i.LogId == g.MaxLog && i.PersonId == students[10])),
            $"{uniq.Count(i => i.PersonId == students[10])} cards of student 10");
        Check("one card per record: the status counts follow - the cards with a status are the records, not the punches (more punches than records in the day)",
            multi.Count == 0 || uniq.Count(i => i.Status != null) <= groups.Count && groups.Sum(g => g.Count) > groups.Count);
        Check("one card per record: the original list (no scope) still shows every punch",
            multi.All(g => allPunches.Count(i => i.Result == "Applied" && g.MaxLog >= i.LogId && i.LogId > 0) >= 2));
    }
    // today's records that have no punch (auto absent / manual / Face): the cause of "an absent student is not on the page" is that the log holds nothing for them
    var npSched = await NewSchedule("kb-dp-nopunch", "08:00", "09:00", "14:00");
    async Task<int> NoPunchStudent(int id, string status, string? entry, bool fromDevice)
    {
        var sc = await Scalar("SELECT TOP 1 StudentClassID FROM dbo.StudentsClass WHERE StudentID = @i AND SchoolID = @s AND EducationYearID = @y", ("@i", id), ("@s", School), ("@y", year));
        var cl = await Scalar("SELECT TOP 1 ClassID FROM dbo.StudentsClass WHERE StudentID = @i AND SchoolID = @s AND EducationYearID = @y", ("@i", id), ("@s", School), ("@y", year));
        await Exec("INSERT INTO dbo.Attendance_Record (SchoolID, RegistrationID, EducationYearID, StudentID, ClassID, StudentClassID, Attendance_ScheduleID, Attendance, AttendanceDate, EntryTime, Is_OUT, IsFromDevice) VALUES (@s, 0, @y, @i, @c, @sc, @sch, @st, @d, @e, 0, @fd)",
            ("@s", School), ("@y", year), ("@i", id), ("@c", cl!), ("@sc", sc!), ("@sch", npSched), ("@st", status), ("@d", today), ("@e", entry is null ? DBNull.Value : TimeSpan.Parse(entry)), ("@fd", fromDevice));
        return (int)(await Scalar("SELECT MAX(AttendanceRecordID) FROM dbo.Attendance_Record WHERE SchoolID = @s AND StudentID = @i AND Attendance_ScheduleID = @sch", ("@s", School), ("@i", id), ("@sch", npSched)))!;
    }
    async Task<int> NoPunchStaff(int id, string status, string? entry, bool fromDevice)
    {
        await Exec("INSERT INTO dbo.Employee_Attendance_Record (SchoolID, RegistrationID, EmployeeID, Attendance_ScheduleID, AttendanceStatus, AttendanceDate, EntryTime, Is_OUT, IsFromDevice) VALUES (@s, 0, @i, @sch, @st, @d, @e, 0, @fd)",
            ("@s", School), ("@i", id), ("@sch", npSched), ("@st", status), ("@d", today), ("@e", entry is null ? DBNull.Value : TimeSpan.Parse(entry)), ("@fd", fromDevice));
        return (int)(await Scalar("SELECT MAX(Employee_Attendance_RecordID) FROM dbo.Employee_Attendance_Record WHERE SchoolID = @s AND EmployeeID = @i AND Attendance_ScheduleID = @sch", ("@s", School), ("@i", id), ("@sch", npSched)))!;
    }
    var punchedBefore = (await svc.RecentAsync(session, 500, ct, "today")).Items.Where(i => !i.NoPunch).Select(i => i.LogId).ToHashSet();
    var punchedStudentRows = (await svc.RecentAsync(session, 500, ct, "today")).Items.Count(i => i.PersonType == "S" && i.PersonId == students[0] && !i.NoPunch);
    var absRec = await NoPunchStudent(students[12], "Abs", null, true);          // the auto absent run: device row, no entry
    var lateAbsRec = await NoPunchStudent(students[13], "Late Abs", null, false);   // entered by hand
    var preRec = await NoPunchStudent(students[11], "Pre", "07:45", true);          // a Face record with an entry time, no push punch
    var leaveRec = await NoPunchStudent(students[10], "Leave", null, true);          // Leave is not one of the four outcomes
    var staffAbsRec = await NoPunchStaff(employees[3], "Abs", null, true);
    var staffLateRec = await NoPunchStaff(employees[2], "Late", "09:20", false);
    var stuLogged = (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Log WHERE SchoolID = @s AND UserType = N'S' AND RecordID IN (@a, @b)", ("@s", School), ("@a", absRec), ("@b", lateAbsRec)))!;
    var oldList = await svc.RecentAsync(session, 500, ct);
    Check("no punch: the cause - the log holds nothing for an auto absent / manual record, so the punch list never had it", stuLogged == 0 && !oldList.Items.Any(i => i.ScheduleId == npSched) && !oldList.Items.Any(i => i.NoPunch));
    var npToday = await svc.RecentAsync(session, 500, ct, "today");
    var npAbs = npToday.Items.SingleOrDefault(i => i.NoPunch && i.PersonType == "S" && i.PersonId == students[12]);
    var npLateAbs = npToday.Items.SingleOrDefault(i => i.NoPunch && i.PersonType == "S" && i.PersonId == students[13]);
    var npPre = npToday.Items.SingleOrDefault(i => i.NoPunch && i.PersonType == "S" && i.PersonId == students[11]);
    var npName = (string?)await Scalar("SELECT StudentsName FROM dbo.Student WHERE StudentID = @i AND SchoolID = @s", ("@i", students[12]), ("@s", School));
    Check("no punch: an absent student without a punch is on the today list with status Abs, name, photo, schedule, no In / Out and the source auto",
        npAbs is not null && npAbs.Status == "Abs" && npAbs.PersonName == (npName ?? "") && npAbs.PhotoPath == $"/api/public/website/{School}/students/{students[12]}/photo"
        && npAbs.ScheduleId == npSched && npAbs.ScheduleName == "kb-dp-nopunch" && npAbs.InTime is null && npAbs.OutTime is null && npAbs.Source == "auto" && npAbs.Result == "Applied" && npAbs.DeviceName == "" && npAbs.LogId < 0 && npAbs.SchoolTime.Date == today.Date,
        $"{npAbs?.Status} {npAbs?.PersonName} {npAbs?.ScheduleName} {npAbs?.Source} {npAbs?.LogId}");
    Check("no punch: a record entered by hand is Late Abs with the source manual; a Face record with an entry time is listed by that time with the source face and its In time",
        npLateAbs is not null && npLateAbs.Status == "Late Abs" && npLateAbs.Source == "manual" && npPre is not null && npPre.Status == "Pre" && npPre.Source == "face" && npPre.InTime == TimeSpan.Parse("07:45:00") && npPre.SchoolTime == today + TimeSpan.Parse("07:45"));
    Check("no punch: a Leave record is not listed", !npToday.Items.Any(i => i.PersonId == students[10] && i.NoPunch));
    var npStaffAbs = npToday.Items.SingleOrDefault(i => i.NoPunch && i.PersonType == "E" && i.PersonId == employees[3]);
    var npStaffLate = npToday.Items.SingleOrDefault(i => i.NoPunch && i.PersonType == "E" && i.PersonId == employees[2]);
    Check("no punch: staff records are listed too (Abs auto, Late manual), with a name and a teachers photo path",
        npStaffAbs is not null && npStaffAbs.Status == "Abs" && npStaffAbs.Source == "auto" && !string.IsNullOrWhiteSpace(npStaffAbs.PersonName) && npStaffAbs.PhotoPath == $"/api/public/website/{School}/teachers/{employees[3]}/photo"
        && npStaffLate is not null && npStaffLate.Status == "Late" && npStaffLate.Source == "manual" && npStaffLate.InTime == TimeSpan.Parse("09:20:00"));
    Check("no punch: the punch cards are unchanged and not duplicated (same punches, a punched student has no extra no-punch twin)",
        npToday.Items.Where(i => !i.NoPunch).Select(i => i.LogId).ToHashSet().SetEquals(punchedBefore)
        && npToday.Items.Count(i => i.PersonType == "S" && i.PersonId == students[0] && !i.NoPunch) == punchedStudentRows
        && !npToday.Items.Any(i => i.NoPunch && i.PersonType == "S" && i.PersonId == students[0] && i.ScheduleId != npSched)
        && npToday.Items.Select(i => i.LogId).Distinct().Count() == npToday.Items.Count);
    var firstAbsent = npToday.Items.FindIndex(i => i.NoPunch && i.InTime is null);
    Check("no punch: sorted by time with the punches, the ones without an entry time (absent) at the end", firstAbsent >= 0 && npToday.Items.Skip(firstAbsent).All(i => i.NoPunch && i.InTime is null)
        && npToday.Items.Take(firstAbsent).Zip(npToday.Items.Skip(1).Take(firstAbsent), (a, b2) => a.SchoolTime >= b2.SchoolTime).All(x => x));
    var rivalToday = await svc.RecentAsync(new SessionSnapshot { SchoolID = 1013, UserName = "x", Role = "Admin" }, 500, ct, "today");
    Check("no punch: another school sees none of them, and the default / stuck lists never carry them", !rivalToday.Items.Any(i => i.NoPunch) && !(await svc.RecentAsync(session, 500, ct, "stuck")).Items.Any(i => i.NoPunch));
    Check("no punch: the cards are only there for the day asked (tomorrow's list has none)", !(await svc.RecentAsync(session, 500, ct, "today", today.AddDays(1))).Items.Any(i => i.NoPunch));
    // a record a log row points at is a punch card, never also a no-punch card
    var punched = npToday.Items.First(i => !i.NoPunch && i.PersonType == "S");
    Check("no punch: a record that a punch points at is not listed again", !npToday.Items.Any(i => i.NoPunch && i.PersonType == "S" && i.PersonId == punched.PersonId && i.ScheduleId == punched.ScheduleId));
    // the cap: more records than the cap - the absent ones are the ones kept
    await Exec("INSERT INTO dbo.Attendance_Record (SchoolID, RegistrationID, EducationYearID, StudentID, ClassID, StudentClassID, Attendance_ScheduleID, Attendance, AttendanceDate, EntryTime, Is_OUT, IsFromDevice) "
        + "SELECT TOP 170 @s, 0, @y, c.StudentID, c.ClassID, c.StudentClassID, @sch, N'Pre', @d, '07:30', 0, 1 FROM dbo.StudentsClass AS c WHERE c.SchoolID = @s AND c.EducationYearID = @y AND c.StudentID NOT IN (SELECT StudentID FROM dbo.Attendance_Record WHERE SchoolID = @s AND AttendanceDate = @d) ORDER BY c.StudentID",
        ("@s", School), ("@y", year), ("@sch", npSched), ("@d", today));
    var cappedNp = (await svc.RecentAsync(session, 500, ct, "today")).Items.Where(i => i.NoPunch && i.PersonType == "S").ToList();
    Check("no punch: never more than the cap (150) per table, absent ones first", cappedNp.Count <= 150 && cappedNp.Any(i => i.Status == "Abs") && cappedNp.Any(i => i.Status == "Late Abs"), $"{cappedNp.Count}");}

// ---- server -> device user sync (Device_Push_UserSync_Migration.sql): queue -> getrequest "C:<id>:..." -> devicecmd result
{
    // fresh device ids for the people of this block (earlier checks moved some): students 0..6 -> 970001.., staff 0..1 -> 975001..
    int UPin(int n) => 970001 + n;
    int EPin(int n) => 975001 + n;
    await Exec("UPDATE dbo.Student SET DeviceID = NULL WHERE SchoolID = @s AND DeviceID BETWEEN 970001 AND 975999", ("@s", School));
    await Exec("UPDATE dbo.Employee_Info SET DeviceID = NULL WHERE SchoolID = @s AND DeviceID BETWEEN 970001 AND 975999", ("@s", School));
    for (var i = 0; i < 7; i++) await Exec("UPDATE dbo.Student SET DeviceID = @p WHERE StudentID = @i", ("@p", UPin(i)), ("@i", students[i]));
    for (var i = 0; i < 2; i++) await Exec("UPDATE dbo.Employee_Info SET DeviceID = @p WHERE EmployeeID = @i AND SchoolID = @s", ("@p", EPin(i)), ("@i", employees[i]), ("@s", School));
    // pure protocol text
    Check("users: device name keeps an English name, drops accents / tabs / line breaks, max 24",
        DevicePushCommandText.DeviceName("Abdur  Rahman", "1") == "Abdur Rahman" && DevicePushCommandText.DeviceName("José\tMaría\nX", "1") == "Jose Maria X"
        && DevicePushCommandText.DeviceName("Mohammad Abdullah Al Mamun Chowdhury", "1").Length == 24);
    Check("users: a Bangla-only name becomes the ID (no empty / garbled name on the device)", DevicePushCommandText.DeviceName("মো. করিম", "2024017") == "2024017" && DevicePushCommandText.DeviceName("রহিম Khan", "9") == "Khan");
    Check("users: card = the RFID as stored when it is a plain number, else none",
        DevicePushCommandText.DeviceCard(" 0012345678 ") == "0012345678" && DevicePushCommandText.DeviceCard("ABC123") is null && DevicePushCommandText.DeviceCard("") is null && DevicePushCommandText.DeviceCard("000") is null);
    Check("users: command text DATA UPDATE USERINFO (tab separated, no Pri / password: a device admin keeps its rights)",
        DevicePushCommandText.UserUpdate(1001, "Abdur Rahman", "12345") == "DATA UPDATE USERINFO PIN=1001\tName=Abdur Rahman\tCard=12345"
        && DevicePushCommandText.UserUpdate(7, "X", null) == "DATA UPDATE USERINFO PIN=7\tName=X" && DevicePushCommandText.UserUpdate(7, "X", null, true) == "DATA UPDATE USERINFO PIN=7\tName=X\tCard="
        && DevicePushCommandText.UserDelete(1001) == "DATA DELETE USERINFO PIN=1001");
    Check("users: poll text = one C:<id>:<cmd> line per command, OK when none",
        DevicePushCommandText.PollText([(5L, "DATA DELETE USERINFO PIN=1"), (6L, "DATA UPDATE USERINFO PIN=2\tName=A")]) == "C:5:DATA DELETE USERINFO PIN=1\nC:6:DATA UPDATE USERINFO PIN=2\tName=A\n"
        && DevicePushCommandText.PollText([]) == "OK");
    var parsed = DevicePushCommandText.ParseResults("ID=12&Return=0&CMD=DATA\r\nid=13&return=-1&cmd=DATA\nID=x&Return=0\nReturn=0&ID=14\n\nID=15&CMD=DATA\n");
    Check("users: devicecmd results parsed (any order / case, bad lines skipped)",
        parsed.Count == 3 && parsed[0] == new CommandResult(12, 0, "DATA") && parsed[1].Id == 13 && parsed[1].Return == -1 && parsed[2].Id == 14 && parsed[2].Return == 0);
    var du = (int pin, string name, string? card) => new DeviceUser("S", pin, pin, name, card, name, card, pin.ToString());
    var plan = DevicePushCommandText.Plan(
        [du(1, "A", "11"), du(2, "B", null), du(3, "C", "33"), du(4, "D", null)],
        [new SentState(1, "A", "11", false), new SentState(2, "B", "22", false), new SentState(3, "C", "33", true), new SentState(8, "Z", null, false), new SentState(9, "Y", null, true)], 50);
    Check("users: plan sends only new / changed (card removed -> Card=), keeps an office-removed PIN off, deletes only PINs it sent",
        plan.Updates.Select(u => u.Pin).SequenceEqual([2, 4]) && plan.ClearCard.SetEquals([2]) && plan.Deletes.SequenceEqual([8]) && plan.DropState.SequenceEqual([9]) && plan.HeldDeletes == 0);
    var heldPlan = DevicePushCommandText.Plan([du(1, "A", null)], [new SentState(1, "A", null, false), new SentState(2, "B", null, false), new SentState(3, "C", null, false)], 1);
    var emptyPlan = DevicePushCommandText.Plan([], [new SentState(2, "B", null, false)], 50);
    Check("users: more removals than the limit, or nobody active at all, are held back (never wipe a device)", heldPlan.Deletes.Count == 0 && heldPlan.HeldDeletes == 2 && emptyPlan.Deletes.Count == 0 && emptyPlan.HeldDeletes == 1);

    // schema from the real script, inside the test transaction
    var userScriptPath = Path.Combine(Path.GetDirectoryName(FindScript()!)!, "Device_Push_UserSync_Migration.sql");
    var userScript = (await File.ReadAllTextAsync(userScriptPath)).Replace("DECLARE @Apply bit = 0;", "DECLARE @Apply bit = 1;");
    await Exec(userScript);
    await Exec(userScript);
    await Exec("SET XACT_ABORT OFF; SET NOCOUNT OFF");
    Check("users: schema script creates the queue, the state table and AutoSyncUsers, and runs twice harmlessly",
        (int)(await Scalar("SELECT COUNT(*) FROM sys.tables WHERE name IN (N'Hybrid_DevicePush_Command', N'Hybrid_DevicePush_UserState')"))! == 2
        && await Scalar("SELECT COL_LENGTH(N'dbo.Hybrid_DevicePush_Device', N'AutoSyncUsers')") is not null);

    var us = NewService("UserSyncSeconds", "0");
    var usrReg = await us.CreateAsync(session, new DevicePushCreateRequest { SerialNumber = "CKLT9USR01", Name = "Users gate", AuthMode = DevicePushAuth.SerialOnly }, setup, ct);
    var usrDev = usrReg.DeviceID;
    Check("users: no commands yet -> the poll still answers OK", Reply(await Controller(us).GetRequest("CKLT9USR01", null, ct)) == (200, "OK"));

    await Exec("UPDATE dbo.Student SET StudentsName = N'Abdur Rahman', RFID = N'0012345678' WHERE StudentID = @i", ("@i", students[0]));
    await Exec("UPDATE dbo.Student SET StudentsName = N'মো. করিম', RFID = N'AB12' WHERE StudentID = @i", ("@i", students[1]));
    await Exec("UPDATE dbo.Employee_Info SET RFID = N'777' WHERE EmployeeID = @i", ("@i", employees[0]));
    var code1 = (string)(await Scalar("SELECT ID FROM dbo.Student WHERE StudentID = @i", ("@i", students[1])))!;
    var three = new List<string> { "S:" + students[0], "S:" + students[1], "E:" + employees[0] };
    var preview = await us.SendUsersAsync(session, new DevicePushUserSendRequest { DeviceIds = [usrDev], Scope = DevicePushUserScope.People, People = three, PreviewOnly = true }, ct);
    Check("users: preview counts (2 students, 1 staff, 2 cards, 1 card not a number, 1 Bangla name) and queues nothing",
        preview.Succeeded && preview.Students == 2 && preview.Staff == 1 && preview.WithCard == 2 && preview.BadCard == 1 && preview.NameFallback == 1 && preview.Queued == 0
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d", ("@d", usrDev)))! == 0, $"{preview.Students}/{preview.Staff}/{preview.WithCard}/{preview.BadCard}/{preview.NameFallback}/{preview.Error}");
    var sent3 = await us.SendUsersAsync(session, new DevicePushUserSendRequest { DeviceIds = [usrDev], Scope = DevicePushUserScope.People, People = three }, ct);
    Check("users: send queues one command per person (Pending)", sent3.Succeeded && sent3.Queued == 3
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Status = 'Pending' AND Kind = 'UserUpdate' AND Source = 'Manual' AND SchoolID = @s", ("@d", usrDev), ("@s", School)))! == 3);

    var poll = Reply(await Controller(us).GetRequest("CKLT9USR01", null, ct));
    var lines = poll.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    var ids = lines.Select(l => long.Parse(l.Split(':')[1])).ToList();
    Check("users: getrequest hands out the commands in ADMS format with the SAME PIN the punches use (Device ID)",
        poll.Status == 200 && lines.Length == 3 && lines.All(l => l.StartsWith("C:"))
        && poll.Text.Contains($"C:{ids[0]}:DATA UPDATE USERINFO PIN={UPin(0)}\tName=Abdur Rahman\tCard=0012345678\n")
        && poll.Text.Contains($":DATA UPDATE USERINFO PIN={UPin(1)}\tName={DevicePushCommandText.DeviceName(code1, code1)}\n")
        && poll.Text.Contains($":DATA UPDATE USERINFO PIN={EPin(0)}\tName=") && poll.Text.Contains("\tCard=777\n"), poll.Text);
    Check("users: handed out = Sent with one attempt; a second poll gets nothing new",
        (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Status = 'Sent' AND Attempts = 1 AND SentAt IS NOT NULL", ("@d", usrDev)))! == 3
        && Reply(await Controller(us).GetRequest("CKLT9USR01", null, ct)) == (200, "OK"));

    var cmdReply = Reply(await Controller(us, body: $"ID={ids[0]}&Return=0&CMD=DATA\nID={ids[1]}&Return=-1&CMD=DATA\n").DeviceCmd("CKLT9USR01", null, ct));
    Check("users: devicecmd marks Return=0 Done and Return<>0 Failed with the code, answers OK",
        cmdReply == (200, "OK")
        && (string)(await Scalar("SELECT Status FROM dbo.Hybrid_DevicePush_Command WHERE CommandID = @c", ("@c", ids[0])))! == "Done"
        && (string)(await Scalar("SELECT Status + ':' + CAST(ReturnCode AS varchar(10)) + ':' + Error FROM dbo.Hybrid_DevicePush_Command WHERE CommandID = @c", ("@c", ids[1])))! == "Failed:-1:Device"
        && (string)(await Scalar("SELECT Status FROM dbo.Hybrid_DevicePush_Command WHERE CommandID = @c", ("@c", ids[2])))! == "Sent");
    var rivalSession = new SessionSnapshot { SchoolID = 1013, UserName = "rival", Role = "Admin" };
    await us.CreateAsync(rivalSession, new DevicePushCreateRequest { SerialNumber = "CKLT9USR02", Name = "Rival", AuthMode = DevicePushAuth.SerialOnly }, setup, ct);
    Reply(await Controller(us, body: $"ID={ids[2]}&Return=0&CMD=DATA\n").DeviceCmd("CKLT9USR02", null, ct));
    Check("users: another device (another school) cannot answer for this device's command", (string)(await Scalar("SELECT Status FROM dbo.Hybrid_DevicePush_Command WHERE CommandID = @c", ("@c", ids[2])))! == "Sent");
    Check("users: another school cannot queue to / read this device",
        (await us.SendUsersAsync(rivalSession, new DevicePushUserSendRequest { DeviceIds = [usrDev], Scope = DevicePushUserScope.All }, ct)).Error == "dp.users.err.device"
        && (await us.CommandsAsync(rivalSession, usrDev, null, 50, ct)).Items.Count == 0
        && !(await us.SetAutoSyncAsync(rivalSession, new DevicePushAutoSyncRequest { DeviceId = usrDev, On = true }, ct)).Succeeded
        && (await us.CommandActionAsync(rivalSession, new DevicePushCommandActionRequest { DeviceId = usrDev, Action = "retry" }, ct)).Count == 0);

    // no answer: handed out again after the timeout, Failed (Timeout) after the last attempt
    var ts = NewService("UserSyncSeconds", "0", "CommandTimeoutSeconds", "30", "CommandMaxAttempts", "2");
    await Exec("UPDATE dbo.Hybrid_DevicePush_Command SET SentAt = DATEADD(MINUTE, -10, GETDATE()) WHERE CommandID = @c", ("@c", ids[2]));
    var again = Reply(await Controller(ts).GetRequest("CKLT9USR01", null, ct));
    Check("users: a Sent command without an answer is handed out again after the timeout", again.Text == $"C:{ids[2]}:{(string)(await Scalar("SELECT CommandText FROM dbo.Hybrid_DevicePush_Command WHERE CommandID = @c", ("@c", ids[2])))!}\n"
        && (byte)(await Scalar("SELECT Attempts FROM dbo.Hybrid_DevicePush_Command WHERE CommandID = @c", ("@c", ids[2])))! == 2, again.Text);
    await Exec("UPDATE dbo.Hybrid_DevicePush_Command SET SentAt = DATEADD(MINUTE, -10, GETDATE()) WHERE CommandID = @c", ("@c", ids[2]));
    var gaveUp = Reply(await Controller(ts).GetRequest("CKLT9USR01", null, ct));
    Check("users: after the last attempt it is Failed (Timeout), not sent forever", gaveUp.Text == "OK"
        && (string)(await Scalar("SELECT Status + ':' + Error FROM dbo.Hybrid_DevicePush_Command WHERE CommandID = @c", ("@c", ids[2])))! == "Failed:Timeout");
    var late = Reply(await Controller(us, body: $"ID={ids[2]}&Return=0\n").DeviceCmd("CKLT9USR01", null, ct));
    Check("users: a late Done answer for a timed-out command still counts", late == (200, "OK") && (string)(await Scalar("SELECT Status FROM dbo.Hybrid_DevicePush_Command WHERE CommandID = @c", ("@c", ids[2])))! == "Done");

    var retry = await us.CommandActionAsync(session, new DevicePushCommandActionRequest { DeviceId = usrDev, Action = "retry" }, ct);
    Check("users: retry puts Failed back to Pending (attempts reset)", retry.Succeeded && retry.Count == 1
        && (string)(await Scalar("SELECT Status + ':' + CAST(Attempts AS varchar(3)) FROM dbo.Hybrid_DevicePush_Command WHERE CommandID = @c", ("@c", ids[1])))! == "Pending:0");
    var list = await us.CommandsAsync(session, usrDev, null, 50, ct);
    Check("users: command list shows the device's commands newest first with the name", list.Ready && list.Total == 3 && list.Items[0].Id > list.Items[^1].Id && list.Items.Any(i => i.Name == "Abdur Rahman" && i.Status == "Done"));

    // a newer command for the same person replaces the one still waiting
    await us.SendUsersAsync(session, new DevicePushUserSendRequest { DeviceIds = [usrDev], Scope = DevicePushUserScope.People, People = ["S:" + students[1]] }, ct);
    Check("users: only the newest waiting command of a person stays Pending (older one Cancelled)",
        (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Pin = @p AND Status = 'Pending'", ("@d", usrDev), ("@p", UPin(1))))! == 1
        && (string)(await Scalar("SELECT Status FROM dbo.Hybrid_DevicePush_Command WHERE CommandID = @c", ("@c", ids[1])))! == "Cancelled");

    // remove
    Check("users: remove only for selected people", (await us.SendUsersAsync(session, new DevicePushUserSendRequest { DeviceIds = [usrDev], Scope = DevicePushUserScope.All, Remove = true }, ct)).Error == "dp.users.err.removeScope");
    var rem = await us.SendUsersAsync(session, new DevicePushUserSendRequest { DeviceIds = [usrDev], Scope = DevicePushUserScope.People, People = ["S:" + students[2]], Remove = true }, ct);
    Check("users: remove queues DATA DELETE USERINFO and marks the PIN as removed by the office", rem.Succeeded && rem.Queued == 1
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Kind = 'UserDelete' AND CommandText = @t", ("@d", usrDev), ("@t", $"DATA DELETE USERINFO PIN={UPin(2)}")))! == 1
        && (bool)(await Scalar("SELECT Excluded FROM dbo.Hybrid_DevicePush_UserState WHERE DeviceID = @d AND Pin = @p", ("@d", usrDev), ("@p", UPin(2))))!,
        $"{rem.Succeeded} {rem.Queued} {rem.Error} {rem.Students} np={rem.NoPin} dup={rem.DuplicatePins} | " + await Scalar("SELECT STRING_AGG(Kind + ':' + CommandText + ':' + Status, ' | ') FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Pin = @p", ("@d", usrDev), ("@p", UPin(2))));

    // duplicate device id: not sent (the punch would be refused as ambiguous anyway)
    await Exec("UPDATE dbo.Student SET DeviceID = @p WHERE StudentID = @i", ("@p", EPin(1)), ("@i", students[6]));
    var dupPrev = await us.SendUsersAsync(session, new DevicePushUserSendRequest { DeviceIds = [usrDev], Scope = DevicePushUserScope.People, People = ["S:" + students[6]], PreviewOnly = true }, ct);
    Check("users: a Device ID used twice in the school is skipped", dupPrev.DuplicatePins == 1 && dupPrev.Students == 0);
    await Exec("UPDATE dbo.Student SET DeviceID = @p WHERE StudentID = @i", ("@p", UPin(6)), ("@i", students[6]));

    // automatic sync on the poll
    await us.CommandActionAsync(session, new DevicePushCommandActionRequest { DeviceId = usrDev, Action = "cancel" }, ct);
    await us.CommandActionAsync(session, new DevicePushCommandActionRequest { DeviceId = usrDev, Action = "clear" }, ct);
    Check("users: cancel + clear empty the queue", (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d", ("@d", usrDev)))! == 0);
    Check("users: auto sync off -> the poll queues nothing", Reply(await Controller(us).GetRequest("CKLT9USR01", null, ct)) == (200, "OK"));
    Check("users: switch auto sync on", (await us.SetAutoSyncAsync(session, new DevicePushAutoSyncRequest { DeviceId = usrDev, On = true }, ct)).Succeeded);
    var firstAuto = Reply(await Controller(us).GetRequest("CKLT9USR01", null, ct));
    var autoQueued = (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Source = 'Auto'", ("@d", usrDev)))!;
    Check("users: first auto poll queues every active person the device was not sent, hands out the first batch (max 20)",
        firstAuto.Text.StartsWith("C:") && firstAuto.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == Math.Min(20, autoQueued)
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Source = 'Auto' AND Pin = @p", ("@d", usrDev), ("@p", UPin(3))))! == 1
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Source = 'Auto' AND Pin IN (@a, @b)", ("@d", usrDev), ("@a", UPin(0)), ("@b", UPin(2))))! == 0,
        $"queued {autoQueued} lines {firstAuto.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length} p3 " + await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Source = 'Auto' AND Pin = @p", ("@d", usrDev), ("@p", UPin(3)))
        + " p0p2 " + await Scalar("SELECT STRING_AGG(CommandText, ' | ') FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Source = 'Auto' AND Pin IN (@a, @b)", ("@d", usrDev), ("@a", UPin(0)), ("@b", UPin(2))));
    Check("users: an unchanged school queues nothing more on the next poll",
        (await us.ReconcileAsync(con, tx, School, usrDev, "CKLT9USR01", DateTime.Now, ct)).Queued == 0);
    await Exec("UPDATE dbo.Student SET StudentsName = N'New Name Three', RFID = N'55501' WHERE StudentID = @i", ("@i", students[3]));
    await Exec("UPDATE dbo.Student SET Status = N'Rejected' WHERE StudentID = @i", ("@i", students[4]));
    Reply(await Controller(us).GetRequest("CKLT9USR01", null, ct));
    Check("users: auto sync sends a changed name / card (any save path: the server compares the data)",
        (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Source = 'Auto' AND CommandText = @t", ("@d", usrDev), ("@t", $"DATA UPDATE USERINFO PIN={UPin(3)}\tName=New Name Three\tCard=55501")))! == 1,
        "" + await Scalar("SELECT STRING_AGG(REPLACE(CommandText, CHAR(9), '<T>') + ':' + Status, ' | ') FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Pin = @p", ("@d", usrDev), ("@p", UPin(3))) + " / " + await Scalar("SELECT StudentsName + '|' + ISNULL(RFID,'-') + '|' + ISNULL(Status,'-') + '|' + CAST(ISNULL(DeviceID,0) AS varchar(12)) FROM dbo.Student WHERE StudentID = @i", ("@i", students[3])));
    Check("users: auto sync removes a deactivated person, keeps an office-removed one off the device",
        (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Source = 'Auto' AND CommandText = @t", ("@d", usrDev), ("@t", $"DATA DELETE USERINFO PIN={UPin(4)}")))! == 1
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Source = 'Auto' AND Pin = @p", ("@d", usrDev), ("@p", UPin(2))))! == 0
        && await Scalar("SELECT 1 FROM dbo.Hybrid_DevicePush_UserState WHERE DeviceID = @d AND Pin = @p", ("@d", usrDev), ("@p", UPin(4))) is null);
    var held = NewService("UserSyncSeconds", "0", "AutoDeleteMax", "0");
    await Exec("UPDATE dbo.Student SET Status = N'Rejected' WHERE StudentID = @i", ("@i", students[5]));
    Reply(await Controller(held).GetRequest("CKLT9USR01", null, ct));
    var heldOpts = await held.UserOptionsAsync(session, ct);
    Check("users: removals over the limit are held back and shown, not sent",
        (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Pin = @p AND Kind = 'UserDelete'", ("@d", usrDev), ("@p", UPin(5))))! == 0
        && heldOpts.Ready && heldOpts.Devices.Single(d => d.DeviceID == usrDev).HeldDeletes == 1 && heldOpts.Devices.Single(d => d.DeviceID == usrDev).AutoSync
        && heldOpts.Classes.Count > 0 && heldOpts.Devices.All(d => d.DeviceID != 0));
    var ppl = await us.UserPeopleAsync(session, "S", 0, 0, "New Name Three", ct);
    Check("users: people picker finds by name with Device ID, card and device name", ppl.Items.Count == 1 && ppl.Items[0].Pin == UPin(3) && ppl.Items[0].Card == "55501" && ppl.Items[0].CardOk && ppl.Items[0].DeviceName == "New Name Three" && ppl.Items[0].Key == "S:" + students[3],
        $"{ppl.LoadError} n={ppl.Items.Count} " + string.Join(";", ppl.Items.Select(i => $"{i.Key} {i.Pin} {i.Card} {i.DeviceName}")));
    var rivalPpl = await us.UserPeopleAsync(rivalSession, "S", 0, 0, "New Name Three", ct);
    Check("users: another school's picker does not see them", rivalPpl.Items.Count == 0);
    // ---- people without a Device ID: listed in the preview, and "Give Device ID" (the school's counter SchoolInfo.Device_SN, like the insert triggers)
    var pinPick = (await us.UserPeopleAsync(session, "S", 0, 0, "", ct)).Items.First(i => i.Pin is int pp && pp >= UPin(0) && pp <= UPin(6));
    var pinId = pinPick.PersonId;
    await Exec("UPDATE dbo.Student SET DeviceID = NULL WHERE StudentID = @i", ("@i", pinId));
    var noPinPrev = await us.SendUsersAsync(session, new DevicePushUserSendRequest { DeviceIds = [usrDev], Scope = DevicePushUserScope.People, People = [pinPick.Key], PreviewOnly = true }, ct);
    Check("users: preview lists who has no Device ID (name, ID) so the office can fix it", noPinPrev.NoPin == 1 && noPinPrev.NoPinPeople.Count == 1
        && noPinPrev.NoPinPeople[0].Key == pinPick.Key && noPinPrev.NoPinPeople[0].Name == pinPick.Name && noPinPrev.NoPinPeople[0].Pin is null, $"np={noPinPrev.NoPin} {noPinPrev.Error}");
    Check("users: another school cannot give this person a Device ID",
        (await us.AssignPinAsync(rivalSession, new DevicePushAssignPinRequest { Key = pinPick.Key }, ct)).Error == "dp.users.err.pinPerson"
        && await Scalar("SELECT DeviceID FROM dbo.Student WHERE StudentID = @i", ("@i", pinId)) is null);
    Check("users: bad key / out of range number refused",
        (await us.AssignPinAsync(session, new DevicePushAssignPinRequest { Key = "X:1" }, ct)).Error == "dp.users.err.pinPerson"
        && (await us.AssignPinAsync(session, new DevicePushAssignPinRequest { Key = pinPick.Key, Pin = 0 }, ct)).Error == "dp.users.err.pinRange"
        && (await us.AssignPinAsync(session, new DevicePushAssignPinRequest { Key = pinPick.Key, Pin = 1_000_000_000 }, ct)).Error == "dp.users.err.pinRange");
    var expectPin = 1 + (int)(await Scalar("""
SELECT MAX(v) FROM (VALUES ((SELECT ISNULL(Device_SN, 0) FROM dbo.SchoolInfo WHERE SchoolID = @s)),
    ((SELECT MAX(DeviceID) FROM dbo.Student WHERE SchoolID = @s AND DeviceID <= 999999999)), ((SELECT MAX(DeviceID) FROM dbo.Employee_Info WHERE SchoolID = @s AND DeviceID <= 999999999))) AS x(v)
""", ("@s", School)))!;
    var autoPin = await us.AssignPinAsync(session, new DevicePushAssignPinRequest { Key = pinPick.Key }, ct);
    Check("users: Give Device ID = the school's next number (counter and highest ID), and the counter moves on (no later admission gets it)",
        autoPin.Succeeded && autoPin.Pin == expectPin && (int)(await Scalar("SELECT DeviceID FROM dbo.Student WHERE StudentID = @i", ("@i", pinId)))! == expectPin
        && (int)(await Scalar("SELECT Device_SN FROM dbo.SchoolInfo WHERE SchoolID = @s", ("@s", School)))! == expectPin, $"{autoPin.Error} {autoPin.Pin} want {expectPin}");
    var hasPin = await us.AssignPinAsync(session, new DevicePushAssignPinRequest { Key = pinPick.Key, Pin = expectPin + 7 }, ct);
    Check("users: a person who already has a Device ID is not changed", hasPin.Error == "dp.users.err.pinHas" && hasPin.Pin == expectPin
        && (int)(await Scalar("SELECT DeviceID FROM dbo.Student WHERE StudentID = @i", ("@i", pinId)))! == expectPin);
    await Exec("UPDATE dbo.Student SET DeviceID = NULL WHERE StudentID = @i", ("@i", pinId));
    var takenPin = await us.AssignPinAsync(session, new DevicePushAssignPinRequest { Key = pinPick.Key, Pin = EPin(0) }, ct);
    Check("users: a typed Device ID used by anyone in the school (staff too) is refused", takenPin.Error == "dp.users.err.pinTaken" && takenPin.Pin == EPin(0)
        && await Scalar("SELECT DeviceID FROM dbo.Student WHERE StudentID = @i", ("@i", pinId)) is null);
    var lowPin = 960123;
    while ((int)(await Scalar("SELECT COUNT(*) FROM (SELECT DeviceID FROM dbo.Student WHERE SchoolID = @s UNION ALL SELECT DeviceID FROM dbo.Employee_Info WHERE SchoolID = @s) AS u WHERE u.DeviceID = @p", ("@s", School), ("@p", lowPin)))! > 0) lowPin++;
    var typedLow = await us.AssignPinAsync(session, new DevicePushAssignPinRequest { Key = pinPick.Key, Pin = lowPin }, ct);
    Check("users: a typed free Device ID is saved; a lower number leaves the counter alone", typedLow.Succeeded && typedLow.Pin == lowPin
        && (int)(await Scalar("SELECT DeviceID FROM dbo.Student WHERE StudentID = @i", ("@i", pinId)))! == lowPin
        && (int)(await Scalar("SELECT Device_SN FROM dbo.SchoolInfo WHERE SchoolID = @s", ("@s", School)))! == expectPin, $"{typedLow.Error}");
    await Exec("UPDATE dbo.Student SET DeviceID = NULL WHERE StudentID = @i", ("@i", pinId));
    var typedHigh = await us.AssignPinAsync(session, new DevicePushAssignPinRequest { Key = pinPick.Key, Pin = expectPin + 50 }, ct);
    Check("users: a typed number above the counter raises the counter", typedHigh.Succeeded
        && (int)(await Scalar("SELECT Device_SN FROM dbo.SchoolInfo WHERE SchoolID = @s", ("@s", School)))! == expectPin + 50, $"{typedHigh.Error}");
    var fixedPrev = await us.SendUsersAsync(session, new DevicePushUserSendRequest { DeviceIds = [usrDev], Scope = DevicePushUserScope.People, People = [pinPick.Key], PreviewOnly = true }, ct);
    Check("users: after giving the Device ID the person can be sent", fixedPrev.NoPin == 0 && fixedPrev.NoPinPeople.Count == 0 && fixedPrev.Students == 1, $"np={fixedPrev.NoPin} s={fixedPrev.Students} dup={fixedPrev.DuplicatePins}");

    // ---- compare with device + fingerprint backup (Device_Push_DeviceData_Migration.sql), inside the same rolled-back transaction
    for (var i = 0; i < 7; i++) await Exec("UPDATE dbo.Student SET DeviceID = @p WHERE StudentID = @i", ("@p", UPin(i)), ("@i", students[i]));   // the Device ID checks above moved one
    var dataScript = (await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(FindScript()!)!, "Device_Push_DeviceData_Migration.sql"))).Replace("DECLARE @Apply bit = 0;", "DECLARE @Apply bit = 1;");
    var fpRowsBefore = (int)(await Scalar("SELECT COUNT(*) FROM dbo.Device_Finger_Print_Record"))!;
    await Exec(dataScript);
    await Exec(dataScript);
    await Exec("SET XACT_ABORT OFF; SET NOCOUNT OFF");
    Check("data: script creates the device-user list, widens CommandText, adds the device columns + index, twice harmlessly, touches no fingerprint row",
        await Scalar("SELECT OBJECT_ID(N'dbo.Hybrid_DevicePush_DeviceUser', N'U')") is not null
        && (short)(await Scalar("SELECT COL_LENGTH(N'dbo.Hybrid_DevicePush_Command', N'CommandText')"))! == -1
        && (int)(await Scalar("SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Hybrid_DevicePush_Device') AND name IN (N'UserListAskedAt', N'UserListAt', N'FpVersion', N'FaceVersion', N'AutoBackupBio', N'BioAskedAt', N'BioAt', N'BioReceived', N'BioFormat')"))! == 9
        && (int)(await Scalar("SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Device_Finger_Print_Record') AND name = N'IX_Device_Finger_Print_Record_Pin'"))! == 1
        && (int)(await Scalar("SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.Device_Finger_Print_Record')"))! == 6
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Device_Finger_Print_Record"))! == fpRowsBefore
        && await Scalar("SELECT OBJECT_ID(N'dbo.Hybrid_DevicePush_Template', N'U')") is null);

    // compare: pure parsing
    var devList = DevicePushCompareText.ParseUsers("USER PIN=5\tName=Ab Cd\tPri=0\tCard=00123\nFP PIN=5\tFID=1\tTMP=xx\nUSER PIN=x\tName=Bad\nuser uid=1\tcardno=77\tpin=6\tname=Ef\tprivilege=14\n");
    Check("compare: device user lines parsed (2.x USER and 3.x user, fingerprints / bad PINs skipped)",
        devList.Count == 2 && devList[0].Pin == 5 && devList[0].Name == "Ab Cd" && devList[1].Pin == 6 && devList[1].Pri == 14 && devList[1].Card == "77",
        string.Join(" | ", devList));

    var cs = NewService("UserSyncSeconds", "0");
    await cs.SetAutoSyncAsync(session, new DevicePushAutoSyncRequest { DeviceId = usrDev, On = false }, ct);
    await cs.CommandActionAsync(session, new DevicePushCommandActionRequest { DeviceId = usrDev, Action = "cancel" }, ct);
    await cs.CommandActionAsync(session, new DevicePushCommandActionRequest { DeviceId = usrDev, Action = "clear" }, ct);
    var never = await cs.CompareDeviceAsync(session, usrDev, ct);
    var ask = await cs.AskDeviceUsersAsync(session, new DevicePushCompareRequest { DeviceId = usrDev }, ct);
    Check("compare: never read -> none; asking queues the user-list queries (no PIN)", never.Ready && never.State == DevicePushCompareState.None && ask.Succeeded && ask.Count == 2
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Kind = 'UserQuery' AND Pin IS NULL AND Status = 'Pending'", ("@d", usrDev)))! == 2,
        $"{never.State} {ask.Error} {ask.Count}");
    var waitCmp = await cs.CompareDeviceAsync(session, usrDev, ct);
    var qPoll = Reply(await Controller(cs).GetRequest("CKLT9USR01", null, ct));
    Check("compare: waiting until the device answers; the poll hands out DATA QUERY USERINFO", waitCmp.State == DevicePushCompareState.Waiting && qPoll.Text.Contains(":DATA QUERY USERINFO\n"), qPoll.Text);
    var name0 = (string)(await Scalar("SELECT StudentsName FROM dbo.Student WHERE StudentID = @i", ("@i", students[0])))!;
    var users = $"USER PIN={UPin(0)}\tName={DevicePushCommandText.DeviceName(name0, "x")}\tPri=0\tCard=0012345678\nUSER PIN={UPin(3)}\tName=Old Wrong Name\tPri=0\nUSER PIN=999001\tName=Stranger\tPri=0\nUSER PIN=999002\tName=Boss\tPri=14\n";
    Check("compare: the device's list on cdata OPERLOG is acknowledged OK", Reply(await Controller(cs, body: users).Push("CKLT9USR01", "OPERLOG", "1", null, ct)) == (200, "OK"));
    var cmpRes = await cs.CompareDeviceAsync(session, usrDev, ct);
    Check("compare: ready with device count, match, only-on-device (unknown + admin), name differs, only online",
        cmpRes.State == DevicePushCompareState.Ready && cmpRes.HasList && cmpRes.OnDevice == 4
        && cmpRes.OnlyDevice.Any(i => i.Pin == 999001 && !i.IsAdmin) && cmpRes.OnlyDevice.Any(i => i.Pin == 999002 && i.IsAdmin) && cmpRes.AdminsOnlyDevice == 1
        && cmpRes.Different.Any(i => i.Pin == UPin(3) && i.Reason is "name" or "both") && cmpRes.OnlyOnlineCount > 0 && !cmpRes.AllMatch && cmpRes.Match >= 1,
        $"{cmpRes.State} dev={cmpRes.OnDevice} m={cmpRes.Match} od={cmpRes.OnlyDeviceCount} oo={cmpRes.OnlyOnlineCount} dif={cmpRes.DifferentCount} {cmpRes.LoadError}");
    Check("compare: another school cannot ask for / read this device",
        !(await cs.AskDeviceUsersAsync(rivalSession, new DevicePushCompareRequest { DeviceId = usrDev }, ct)).Succeeded
        && (await cs.CompareDeviceAsync(rivalSession, usrDev, ct)).OnDevice == 0
        && !(await cs.RemoveDeviceExtrasAsync(rivalSession, new DevicePushCompareRemoveRequest { DeviceId = usrDev, Pins = [999001] }, ct)).Succeeded);
    var extras = await cs.RemoveDeviceExtrasAsync(session, new DevicePushCompareRemoveRequest { DeviceId = usrDev, Pins = [999001, 999002, UPin(0)] }, ct);
    Check("compare: delete extras removes only users not active in Sikkhaloy, keeps the device admin",
        extras.Succeeded && extras.Count == 1
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Kind = 'UserDelete' AND Status = 'Pending' AND Pin = 999001", ("@d", usrDev)))! == 1
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Kind = 'UserDelete' AND Pin IN (999002, @p)", ("@d", usrDev), ("@p", UPin(0))))! == 0,
        $"{extras.Count} {extras.Error}");

    // compare: card direction (only the device has a card -> sending would wipe it; save it online instead), normalized cards
    Check("compare: cards compared without spaces / leading zeros; card cases", DevicePushCompareText.SameCard(" 000777 001 ", "777001") && DevicePushCompareText.SameCard(null, "0")
        && DevicePushCompareText.CardCase(null, "123") == "noOnline" && DevicePushCompareText.CardCase("12", null) == "noDevice" && DevicePushCompareText.CardCase("12", "13") == "diff" && DevicePushCompareText.CardCase("012", "12") is null);
    // students 4 and 5 were made inactive above: use 0, 1, 2, 3, 6 (all active). 1: only the device has a card; 2: same card with leading zeros;
    // 0: both have different cards; 3: Sikkhaloy's RFID is not a number; 6: the device card is student 0's card in Sikkhaloy
    await Exec("UPDATE dbo.Student SET RFID = NULL WHERE StudentID IN (@a, @b)", ("@a", students[1]), ("@b", students[6]));
    await Exec("UPDATE dbo.Student SET RFID = N'000777001' WHERE StudentID = @a", ("@a", students[2]));
    await Exec("UPDATE dbo.Student SET RFID = N'555' WHERE StudentID = @a", ("@a", students[0]));
    await Exec("UPDATE dbo.Student SET RFID = N'ABC' WHERE StudentID = @a", ("@a", students[3]));
    await Exec("DELETE FROM dbo.Hybrid_DevicePush_DeviceUser WHERE DeviceID = @d", ("@d", usrDev));
    var nameOf = (await cs.CompareDeviceAsync(session, usrDev, ct)).OnlyOnline.GroupBy(x => x.Pin).ToDictionary(g => g.Key, g => g.First().Name ?? "");   // the name we would send
    foreach (var (i, card) in new[] { (1, "99887766"), (2, "777001"), (0, "444"), (3, "6060"), (6, "555") })
        await Exec("INSERT dbo.Hybrid_DevicePush_DeviceUser (DeviceID, Pin, SchoolID, Name, Card, Pri) VALUES (@d, @p, @s, @n, @c, 0)",
            ("@d", usrDev), ("@p", UPin(i)), ("@s", School), ("@n", nameOf.GetValueOrDefault(UPin(i), "?")), ("@c", card));
    var cardCmp = await cs.CompareDeviceAsync(session, usrDev, ct);
    DevicePushCompareItem? Dif(DevicePushCompareDto d, int i) => d.Different.FirstOrDefault(x => x.Pin == UPin(i));
    Check("compare: online has no card -> 'no card online' (noOnline); leading zeros match; both different -> card; a non-number RFID is shown",
        Dif(cardCmp, 1) is { Reason: "cardNoOnline", CardCase: "noOnline" } && Dif(cardCmp, 2) is null && Dif(cardCmp, 0) is { Reason: "card", CardCase: "diff" }
        && Dif(cardCmp, 3) is { Reason: "cardBadOnline", CardCase: "noOnline", OnlineRfid: "ABC" } && Dif(cardCmp, 6) is { CardCase: "noOnline" },
        string.Join(" | ", cardCmp.Different.Select(x => $"{x.Pin}:{x.Reason}/{x.CardCase}/{x.Card}/{x.OnlineRfid}/{x.DeviceCard}/{x.Name}/{x.DeviceName}"))
        + " || dev: " + string.Join(" | ", cardCmp.OnlyDevice.Select(x => $"{x.Pin}:{x.Reason}/{x.DeviceName}")) + " || match=" + cardCmp.Match
        + " || onl: " + string.Join(",", cardCmp.OnlyOnline.Select(x => x.Pin)));
    await cs.CommandActionAsync(session, new DevicePushCommandActionRequest { DeviceId = usrDev, Action = "cancel" }, ct);
    var noWipe = await cs.PushCompareAsync(session, new DevicePushComparePushRequest { DeviceId = usrDev, Pins = [UPin(1)] }, ct);
    Check("compare: sending online data that would wipe the device card is refused without the office's yes (clear reason, nothing queued)",
        !noWipe.Succeeded && noWipe.Error == "dp.users.err.cardRemoval" && noWipe.Skipped == 1
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Pin = @p AND Status = 'Pending'", ("@d", usrDev), ("@p", UPin(1))))! == 0,
        $"{noWipe.Error} {noWipe.Skipped}");
    var mixed = await cs.PushCompareAsync(session, new DevicePushComparePushRequest { DeviceId = usrDev, Pins = [UPin(1), UPin(0)] }, ct);
    var wipe = await cs.PushCompareAsync(session, new DevicePushComparePushRequest { DeviceId = usrDev, Pins = [UPin(1)], AllowCardRemoval = true }, ct);
    Check("compare: without the yes only the safe ones go (Sikkhaloy's card); with it the card is cleared (Card=)",
        mixed.Succeeded && mixed.Count == 1 && mixed.Skipped == 1 && wipe.Succeeded && wipe.Count == 1
        && (string?)(await Scalar("SELECT TOP 1 CommandText FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Pin = @p AND Status = 'Pending' ORDER BY CommandID DESC", ("@d", usrDev), ("@p", UPin(0)))) is string t4 && t4.EndsWith("\tCard=555", StringComparison.Ordinal)
        && (string?)(await Scalar("SELECT TOP 1 CommandText FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Pin = @p AND Status = 'Pending' ORDER BY CommandID DESC", ("@d", usrDev), ("@p", UPin(1)))) is string t1 && t1.EndsWith("\tCard=", StringComparison.Ordinal),
        $"{mixed.Count}/{mixed.Skipped} {wipe.Count} {wipe.Error}");
    await cs.CommandActionAsync(session, new DevicePushCommandActionRequest { DeviceId = usrDev, Action = "cancel" }, ct);
    Check("compare: another school cannot save cards from / push to this device",
        (await cs.SaveDeviceCardsAsync(rivalSession, new DevicePushCompareCardRequest { DeviceId = usrDev, Pins = [UPin(1)] }, ct)).Error == "dp.err.notFound"
        && (await cs.PushCompareAsync(rivalSession, new DevicePushComparePushRequest { DeviceId = usrDev, Pins = [UPin(1)], AllowCardRemoval = true }, ct)).Error == "dp.err.notFound"
        && await Scalar("SELECT RFID FROM dbo.Student WHERE StudentID = @i", ("@i", students[1])) is null);
    var saved = await cs.SaveDeviceCardsAsync(session, new DevicePushCompareCardRequest { DeviceId = usrDev, Pins = [UPin(1), UPin(0), UPin(6)] }, ct);
    var afterSave = await cs.CompareDeviceAsync(session, usrDev, ct);
    Check("compare: device card saved online (school-scoped); another card is kept; a card someone else has is refused; the saved one then matches",
        saved.Succeeded && saved.Saved == 1 && saved.HadCard == 1 && saved.Taken.Count == 1 && saved.Taken[0].StartsWith($"{UPin(6)}:", StringComparison.Ordinal)
        && (string?)(await Scalar("SELECT RFID FROM dbo.Student WHERE StudentID = @i", ("@i", students[1]))) == "99887766"
        && (string?)(await Scalar("SELECT RFID FROM dbo.Student WHERE StudentID = @i", ("@i", students[0]))) == "555"
        && await Scalar("SELECT RFID FROM dbo.Student WHERE StudentID = @i", ("@i", students[6])) is null
        && Dif(afterSave, 1) is null && Dif(afterSave, 0) is not null,
        $"saved={saved.Saved} had={saved.HadCard} taken={string.Join(",", saved.Taken)} skip={saved.Skipped} {saved.Error}");
    var over = await cs.SaveDeviceCardsAsync(session, new DevicePushCompareCardRequest { DeviceId = usrDev, Pins = [UPin(0), UPin(6)], Overwrite = true }, ct);
    var afterOver = await cs.CompareDeviceAsync(session, usrDev, ct);
    Check("compare: 'keep the device's card' overwrites; the freed card can then be saved for its device owner; all of them match",
        over.Succeeded && over.Saved == 2 && over.Taken.Count == 0
        && (string?)(await Scalar("SELECT RFID FROM dbo.Student WHERE StudentID = @i", ("@i", students[0]))) == "444"
        && (string?)(await Scalar("SELECT RFID FROM dbo.Student WHERE StudentID = @i", ("@i", students[6]))) == "555"
        && Dif(afterOver, 0) is null && Dif(afterOver, 6) is null,
        $"saved={over.Saved} taken={string.Join(",", over.Taken)} {over.Error}");

    // fingerprints: pure text
    string V10(byte seed) => Convert.ToBase64String([.. "LqSS21"u8, 0, 0, 5, .. Enumerable.Range(0, 600).Select(i => (byte)((i * 7 + seed) % 251))]);
    var tA = V10(1); var tB = V10(2); var tC = V10(3);
    var tOld = Convert.ToBase64String(Enumerable.Range(0, 400).Select(i => (byte)(i % 200 + 3)).ToArray());   // no ZKFinger 10 header
    Check("bio: template version from its header (ZKFinger 10 = SS21, like the desktop software's Temp_Data), unknown otherwise",
        DevicePushBioText.TemplateVersion(tA) == "10" && DevicePushBioText.TemplateVersion("THFTUzIxAAAFAAAA") == "10" && DevicePushBioText.TemplateVersion(tOld) is null && DevicePushBioText.TemplateVersion("") is null);
    var parsedBio = DevicePushBioText.Parse($"FP PIN=5\tFID=6\tSize={tA.Length}\tValid=1\tTMP={tA}\nFACE PIN=5\tFID=0\tSIZE=9\tVALID=1\tTMP={tB}\nBIODATA Pin=6\tNo=3\tIndex=0\tValid=1\tDuress=1\tType=1\tMajorVer=10\tMinorVer=0\tFormat=0\tTmp={tC}\nUSER PIN=5\tName=X\nOPLOG 4\t0\t2026-01-01\n");
    Check("bio: FP / FACE / BIODATA lines parsed, other lines ignored",
        parsedBio.Count == 3 && parsedBio[0] is { Pin: 5, Source: "FINGERTMP", BioType: 1, No: 6 } && parsedBio[1] is { Source: "FACE", BioType: 2 } && parsedBio[2] is { Pin: 6, Source: "BIODATA", No: 3, Duress: 1 }
        && DevicePushBioText.FlagOf(parsedBio[0]) == 1 && DevicePushBioText.FlagOf(parsedBio[2]) == 3, string.Join(" | ", parsedBio.Select(p => $"{p.Pin}:{p.Source}:{p.BioType}:{p.No}")));
    Check("bio: device versions from INFO and from options",
        DevicePushBioText.Versions("Ver 8.0.4.2-20191118,12,30,4512,192.168.1.201,10,7,12,1,111", null) == ("10", "7")
        && DevicePushBioText.Versions(null, "~ZKFPVersion=10\tFaceVersion=7\tLanguage=69") == ("10", "7") && DevicePushBioText.Versions("a,b", null) == (null, null));
    Check("bio: restore commands in the device's record type",
        DevicePushBioText.FingerCommand(5, 6, 1, tA, "FINGERTMP", "10") == $"DATA UPDATE FINGERTMP PIN=5\tFID=6\tSize={tA.Length}\tValid=1\tTMP={tA}"
        && DevicePushBioText.FingerCommand(5, 6, 3, tA, "BIODATA", "10") == $"DATA UPDATE BIODATA Pin=5\tNo=6\tIndex=0\tValid=1\tDuress=1\tType=1\tMajorVer=10\tMinorVer=0\tFormat=0\tTmp={tA}");

    var bioLog = new CapLogger<DevicePushService>();
    var bs = new DevicePushService(factory, face, bioLog, Cfg(("DevicePush:UserSyncSeconds", "0")));
    bs.TestConnection = con;
    bs.TestTransaction = tx;
    await Exec("DELETE FROM dbo.Device_Finger_Print_Record WHERE SchoolID = @s AND DeviceID BETWEEN 970001 AND 975999", ("@s", School));
    Reply(await Controller(bs, query: "?SN=CKLT9USR01&INFO=Ver%208.0.4,12,30,4512,10.0.0.5,10,7,12,1").GetRequest("CKLT9USR01", null, ct));
    Check("bio: getrequest INFO stores the device's fingerprint / face versions",
        (string?)await Scalar("SELECT FpVersion + '/' + FaceVersion FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @d", ("@d", usrDev)) == "10/7");
    var askBio = await bs.AskBioBackupAsync(session, new DevicePushBioAskRequest { DeviceId = usrDev }, ct);
    Check("bio: backup queues the fingerprint queries; another school cannot",
        askBio.Succeeded && askBio.Count == 3
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Kind = 'BioQuery' AND Pin IS NULL AND Status = 'Pending'", ("@d", usrDev)))! == 3
        && !(await bs.AskBioBackupAsync(rivalSession, new DevicePushBioAskRequest { DeviceId = usrDev }, ct)).Succeeded, $"{askBio.Error} {askBio.Count}");
    var bioUpload = $"FP PIN={UPin(0)}\tFID=6\tSize={tA.Length}\tValid=1\tTMP={tA}\nFACE PIN={UPin(0)}\tFID=0\tSIZE={tB.Length}\tVALID=1\tTMP={tB}\nFP PIN=999001\tFID=1\tSize={tA.Length}\tValid=1\tTMP={tA}\nFP PIN={UPin(0)}\tFID=12\tSize={tA.Length}\tValid=1\tTMP={tA}\n";
    Check("bio: fingerprints on cdata OPERLOG are acknowledged OK", Reply(await Controller(bs, body: bioUpload).Push("CKLT9USR01", "OPERLOG", "1", null, ct)) == (200, "OK"));
    Check("bio: stored in Device_Finger_Print_Record exactly like the desktop software (PIN, finger, Temp_Data as sent, Flag 1); face, stranger and finger 12 skipped",
        (int)(await Scalar("SELECT COUNT(*) FROM dbo.Device_Finger_Print_Record WHERE SchoolID = @s AND DeviceID IN (@p, 999001)", ("@s", School), ("@p", UPin(0))))! == 1
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Device_Finger_Print_Record WHERE SchoolID = @s AND DeviceID = @p AND Finger_Index = 6 AND Flag = 1 AND Temp_Data = @t", ("@s", School), ("@p", UPin(0)), ("@t", tA)))! == 1);
    await Exec("INSERT INTO dbo.Device_Finger_Print_Record (SchoolID, DeviceID, Finger_Index, Temp_Data, Flag) VALUES (@s, @p, 6, N'old', 1)", ("@s", School), ("@p", UPin(0)));   // an old duplicate row
    Reply(await Controller(bs, body: $"FP PIN={UPin(0)}\tFID=6\tSize={tC.Length}\tValid=3\tTMP={tC}\n").Push("CKLT9USR01", "OPERLOG", "2", null, ct));
    Check("bio: a newer upload replaces the finger (also old duplicate rows), no new row",
        (int)(await Scalar("SELECT COUNT(*) FROM dbo.Device_Finger_Print_Record WHERE SchoolID = @s AND DeviceID = @p AND Finger_Index = 6", ("@s", School), ("@p", UPin(0))))! == 2
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Device_Finger_Print_Record WHERE SchoolID = @s AND DeviceID = @p AND Finger_Index = 6 AND Temp_Data = @t AND Flag = 3", ("@s", School), ("@p", UPin(0)), ("@t", tC)))! == 2);
    var qd = Reply(await Controller(bs, body: $"biodata pin={UPin(3)}\tno=2\tindex=0\tvalid=1\tduress=0\ttype=1\tmajorver=10\tminorver=0\tformat=0\ttmp={tB}\nbiodata pin={UPin(3)}\tno=0\tindex=0\tvalid=1\tduress=0\ttype=9\tmajorver=5\tminorver=0\tformat=0\ttmp={tA}\n").QueryData("CKLT9USR01", "biodata", null, ct));
    Check("bio: push 3.x biodata pack stored (fingerprint only, visible-light face skipped), replied biodata=<lines>, device format noted",
        qd == (200, "biodata=2")
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Device_Finger_Print_Record WHERE SchoolID = @s AND DeviceID = @p", ("@s", School), ("@p", UPin(3))))! == 1
        && (string?)await Scalar("SELECT BioFormat FROM dbo.Hybrid_DevicePush_Device WHERE DeviceID = @d", ("@d", usrDev)) == "BIODATA", qd.Text);
    Check("bio: template data is never written to the log", bioLog.Messages.Count > 0 && bioLog.Messages.All(m => !m.Contains(tA) && !m.Contains(tB) && !m.Contains(tC) && !m.Contains("TMP=")));
    // a fingerprint the desktop software saved (old format: GetUserTmpExStr string, Flag 3 = duress), restorable over ADMS
    await Exec("INSERT INTO dbo.Device_Finger_Print_Record (SchoolID, DeviceID, Finger_Index, Temp_Data, Flag) VALUES (@s, @p, 2, @t, 3)", ("@s", School), ("@p", UPin(1)), ("@t", tA));
    var st = await bs.BioStatusAsync(session, ct);
    var stDev = st.Devices.FirstOrDefault(d => d.DeviceId == usrDev);
    Check("bio: status counts people / fingers with a backup (incl. the desktop software's) and the device state",
        st.Ready && st.PeopleFinger >= 3 && st.Fingers >= 3 && stDev is { FpVersion: "10", ReceivedSinceAsk: 3 } && st.LastAt is not null,
        $"{st.LoadError} p={st.PeopleFinger} f={st.Fingers} dev={stDev?.FpVersion} rec={stDev?.ReceivedSinceAsk} state={stDev?.State}");
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET BioFormat = NULL WHERE DeviceID = @d", ("@d", usrDev));
    var pick = new List<string> { "S:" + students[0], "S:" + students[1], "S:" + students[2] };
    var rPrev = await bs.RestoreBioAsync(session, new DevicePushBioRestoreRequest { DeviceIds = [usrDev], Scope = DevicePushUserScope.People, People = pick, PreviewOnly = true }, ct);
    Check("bio: restore preview counts fingers / people / without backup and queues nothing",
        rPrev.Succeeded && rPrev.People == 2 && rPrev.Fingers == 2 && rPrev.NoBackup == 1 && rPrev.Queued == 0 && rPrev.Incompatible == 0
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Kind = 'BioRestore'", ("@d", usrDev)))! == 0,
        $"{rPrev.Error} p={rPrev.People} f={rPrev.Fingers} nb={rPrev.NoBackup}");
    var rDo = await bs.RestoreBioAsync(session, new DevicePushBioRestoreRequest { DeviceIds = [usrDev], Scope = DevicePushUserScope.People, People = pick }, ct);
    var firstBio = (long?)await Scalar("SELECT MIN(CommandID) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Kind = 'BioRestore' AND Status = 'Pending'", ("@d", usrDev));
    var lastUser = (long?)await Scalar("SELECT MAX(CommandID) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Kind = 'UserUpdate' AND Status = 'Pending'", ("@d", usrDev));
    Check("bio: restore queues the users first, then DATA UPDATE FINGERTMP with the desktop Flag as Valid",
        rDo.Succeeded && rDo.Queued == 4 && firstBio > lastUser
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Kind = 'BioRestore' AND CommandText = @t", ("@d", usrDev), ("@t", $"DATA UPDATE FINGERTMP PIN={UPin(1)}\tFID=2\tSize={tA.Length}\tValid=3\tTMP={tA}")))! == 1,
        $"{rDo.Error} q={rDo.Queued} {firstBio} {lastUser}");
    var cmdList = await bs.CommandsAsync(session, usrDev, null, 100, ct);
    Check("bio: the command list never carries template data", cmdList.Items.Where(i => i.Kind == "BioRestore").All(i => i.Name is null) && cmdList.Items.Any(i => i.Kind == "BioRestore"));
    await bs.SendUsersAsync(session, new DevicePushUserSendRequest { DeviceIds = [usrDev], Scope = DevicePushUserScope.People, People = ["S:" + students[1]] }, ct);
    Check("bio: sending the user again keeps the waiting fingerprint", (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Kind = 'BioRestore' AND Pin = @p AND Status = 'Pending'", ("@d", usrDev), ("@p", UPin(1))))! == 1);
    var bioPoll = Reply(await Controller(bs).GetRequest("CKLT9USR01", null, ct));
    Check("bio: the poll hands out the fingerprint commands to the device", bioPoll.Text.Contains($"DATA UPDATE FINGERTMP PIN={UPin(0)}\tFID=6\t") || bioPoll.Text.Contains($"DATA UPDATE FINGERTMP PIN={UPin(1)}\tFID=2\t"), bioPoll.Text.Length.ToString());
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET FpVersion = '9' WHERE DeviceID = @d", ("@d", usrDev));
    await Exec("INSERT INTO dbo.Device_Finger_Print_Record (SchoolID, DeviceID, Finger_Index, Temp_Data, Flag) VALUES (@s, @p, 4, @t, 1)", ("@s", School), ("@p", UPin(2)), ("@t", tOld));
    var rIncomp = await bs.RestoreBioAsync(session, new DevicePushBioRestoreRequest { DeviceIds = [usrDev], Scope = DevicePushUserScope.People, People = pick, PreviewOnly = true }, ct);
    Check("bio: a ZKFinger 10 template is not sent to a version 9 device; a template of unknown version is sent and reported",
        rIncomp.Succeeded && rIncomp.Incompatible == 2 && rIncomp.Fingers == 1 && rIncomp.Unchecked == 1, $"i={rIncomp.Incompatible} f={rIncomp.Fingers} u={rIncomp.Unchecked}");
    await Exec("UPDATE dbo.Hybrid_DevicePush_Device SET FpVersion = '10', BioFormat = 'BIODATA' WHERE DeviceID = @d", ("@d", usrDev));
    await bs.RestoreBioAsync(session, new DevicePushBioRestoreRequest { DeviceIds = [usrDev], Scope = DevicePushUserScope.People, People = ["S:" + students[1]] }, ct);
    Check("bio: a device that sends BIODATA gets BIODATA back; the new restore replaces the waiting one",
        (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Kind = 'BioRestore' AND Status = 'Pending' AND Pin = @p AND CommandText LIKE 'DATA UPDATE BIODATA Pin=%'", ("@d", usrDev), ("@p", UPin(1))))! == 1
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Kind = 'BioRestore' AND Status = 'Pending' AND Pin = @p", ("@d", usrDev), ("@p", UPin(1))))! == 1);
    Check("bio: another school cannot restore to this device", (await bs.RestoreBioAsync(rivalSession, new DevicePushBioRestoreRequest { DeviceIds = [usrDev] }, ct)).Error == "dp.users.err.device");
    await bs.SendUsersAsync(session, new DevicePushUserSendRequest { DeviceIds = [usrDev], Scope = DevicePushUserScope.People, People = ["S:" + students[1]], Remove = true }, ct);
    Check("bio: removing the person cancels the waiting fingerprint", (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Kind = 'BioRestore' AND Pin = @p AND Status = 'Pending'", ("@d", usrDev), ("@p", UPin(1))))! == 0);
    var hsOff = Reply(await Controller(bs).Handshake("CKLT9USR01", null, ct)).Text;
    var autoOn = await bs.SetAutoBackupAsync(session, new DevicePushAutoSyncRequest { DeviceId = usrDev, On = true }, ct);
    var hsOn = Reply(await Controller(bs).Handshake("CKLT9USR01", null, ct)).Text;
    Check("bio: automatic backup switch changes the handshake TransFlag (new enrolments uploaded); another school cannot switch it",
        hsOff.Contains("TransFlag=TransData AttLog\n") && autoOn.Succeeded && hsOn.Contains("TransFlag=TransData AttLog\tOpLog\tEnrollUser\tChgUser\tEnrollFP\tChgFP\n")
        && !(await bs.SetAutoBackupAsync(rivalSession, new DevicePushAutoSyncRequest { DeviceId = usrDev, On = false }, ct)).Succeeded, hsOn);
    var perPerson = await bs.AskBioBackupAsync(session, new DevicePushBioAskRequest { DeviceId = usrDev, PerPerson = true }, ct);
    Check("bio: one-by-one backup asks per active person and cancels the older queries",
        perPerson.Succeeded && perPerson.Count >= 4 && perPerson.Count % 2 == 0
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Kind = 'BioQuery' AND Status = 'Pending' AND CommandText = @t", ("@d", usrDev), ("@t", $"DATA QUERY FINGERTMP PIN={UPin(0)}")))! == 1
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_DevicePush_Command WHERE DeviceID = @d AND Kind = 'BioQuery' AND Status = 'Pending' AND Pin IS NULL", ("@d", usrDev)))! == 0, $"{perPerson.Count} {perPerson.Error}");
}

Console.WriteLine();
Console.WriteLine($"{passed} passed, {failed} failed (the transaction is rolled back; nothing was written)");
await tx.RollbackAsync();
return failed == 0 ? 0 : 1;

sealed class FakePush : IFacePushSender
{
    public HashSet<int> Subscribers { get; } = [];
    public List<(int Person, string Type, int Schedule)> Calls { get; } = [];
    public void Reset() { Subscribers.Clear(); Calls.Clear(); }
    public Task<bool> DeliverAsync(FaceEvent e, string schoolName, CancellationToken ct)
    {
        Calls.Add((e.PersonId, e.Type, e.ScheduleId));
        return Task.FromResult(Subscribers.Contains(e.PersonId));
    }
}

sealed class CapLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Messages.Add(formatter(state, exception) + (exception is null ? "" : " | " + exception.Message));
}
