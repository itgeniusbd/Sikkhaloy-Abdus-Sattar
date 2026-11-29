namespace Sikkhaloy.Shared.DevicePush;

/// <summary>How a pushing device proves who it is (Hybrid_DevicePush_Device.AuthMode).</summary>
public static class DevicePushAuth
{
    /// <summary>A per-device secret token must come with every request (path prefix, query or header).</summary>
    public const string Token = "Token";
    /// <summary>Only the registered serial number is checked (devices that cannot carry a token). Explicit opt-in per device.</summary>
    public const string SerialOnly = "SerialOnly";
}

/// <summary>Outcome of one pushed punch (Hybrid_DevicePush_Log.Result).</summary>
public static class DevicePushResults
{
    public const string Applied = "Applied";
    public const string Duplicate = "Duplicate";
    public const string Rejected = "Rejected";
    public const string Unmapped = "Unmapped";
    public const string Disabled = "Disabled";
    public const string TooOld = "TooOld";
    public const string Future = "Future";

    /// <summary>Punches that were kept but are not attendance (no RecordID): the ones the office may process again or delete in bulk. Applied and Duplicate are never in it.</summary>
    public static readonly string[] Stuck = [Unmapped, Future, Disabled, TooOld, Rejected];

    /// <summary>Stuck punches a reprocess can still turn into attendance (TooOld never can: the school day is outside the allowed days).</summary>
    public static bool IsProcessable(string? result) => result is Unmapped or Future or Disabled or Rejected;

    /// <summary>A punch that already is (or equals) attendance: its log line is only removed on an explicit confirmation, the attendance record is never touched.</summary>
    public static bool IsProtected(string? result) => result is Applied or Duplicate;
}

/// <summary>When a device counts as connected. The device polls every ~30 s (Delay=30 in the handshake); the server notes a contact at most every 30 s,
/// so 3 minutes means "missed about four polls".</summary>
public static class DevicePushOnline
{
    public const int WindowSeconds = 180;

    public static bool IsOnline(DateTime? lastSeen, DateTime serverNow) =>
        lastSeen is { } seen && serverNow - seen <= TimeSpan.FromSeconds(WindowSeconds) && seen - serverNow <= TimeSpan.FromMinutes(5);
}

/// <summary>The clock-difference value the office should enter. The page shows the measured rest (ClockSkewSeconds = newest punch minus server time
/// AFTER the current offset); the value to store is the current offset plus that rest. Device ahead by 2 hours = 120: the school time is device time minus the offset.</summary>
public static class DevicePushClock
{
    public static int SuggestedOffset(int currentOffsetMinutes, int skewSeconds)
    {
        var total = currentOffsetMinutes + (int)Math.Round(skewSeconds / 60.0);
        var nearest15 = (int)Math.Round(total / 15.0) * 15;
        if (Math.Abs(total - nearest15) <= 4)      // a time zone or a whole quarter hour is wrong, not a few minutes of drift
            total = nearest15;
        return Math.Clamp(total, -840, 840);
    }
}

/// <summary>Plain generic answer of the device-push admin calls.</summary>
public sealed class DevicePushResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    /// <summary>How many punches a reprocess applied / a delete removed.</summary>
    public int Count { get; set; }
    /// <summary>Delete: rows left alone (applied, or not of this school).</summary>
    public int Skipped { get; set; }
}

public sealed class DevicePushDeviceDto
{
    public int DeviceID { get; set; }
    public string SerialNumber { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Location { get; set; }
    public bool IsActive { get; set; }
    /// <summary><see cref="DevicePushAuth"/></summary>
    public string AuthMode { get; set; } = DevicePushAuth.Token;
    public string? AllowedIps { get; set; }
    /// <summary>Device clock minus school clock in minutes (a device set to UTC is -360 in Bangladesh).</summary>
    public int ClockOffsetMinutes { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastSeenAt { get; set; }
    /// <summary>Connected: the last contact is within <see cref="DevicePushOnline.WindowSeconds"/> of the server clock (decided on the server, never by the browser clock).</summary>
    public bool IsOnline { get; set; }
    public DateTime? LastPushAt { get; set; }
    public int LastPushCount { get; set; }
    public long TotalPushed { get; set; }
    public int TodayPushed { get; set; }
    /// <summary>Punches of PINs nobody has (Student / Employee device id missing), not yet applied.</summary>
    public int UnmappedCount { get; set; }
    /// <summary>Newest punch of the last push minus the server clock, seconds; far from 0 = the device clock is wrong.</summary>
    public int? ClockSkewSeconds { get; set; }
    /// <summary>Pushed punches of this device become attendance (default). Off = they are only kept in the log with the status Disabled / DeviceOff.
    /// Independent of the desktop switch 'Is_Device_Attendance_Enable' of the attendance settings.</summary>
    public bool TakeAttendance { get; set; } = true;
    /// <summary>Punches of this device that were kept as Disabled (attendance switched off); the office can reprocess them after switching it on.</summary>
    public int DisabledCount { get; set; }
}

/// <summary>What to type into the device's cloud-server / ADMS settings.</summary>
public sealed class DevicePushSetupDto
{
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public bool UseHttps { get; set; }
    /// <summary>The URL up to (not including) /iclock/cdata, e.g. https://sync.example.com</summary>
    public string BaseUrl { get; set; } = "";
    /// <summary>True when the server accepts plain HTTP from devices (DevicePush:AllowHttp).</summary>
    public bool HttpAllowed { get; set; }
}

public sealed class DevicePushPageDto
{
    public bool SchemaReady { get; set; } = true;
    /// <summary>False until Device_Push_Migration.sql item 7 (column TakeAttendance) was run: every device takes attendance, the per-device switch is hidden.</summary>
    public bool PushToggleReady { get; set; } = true;
    public string? LoadError { get; set; }
    public int BackfillDays { get; set; }
    /// <summary>The server clock when the list was made.</summary>
    public DateTime ServerNow { get; set; }
    public DevicePushSetupDto Setup { get; set; } = new();
    public List<DevicePushDeviceDto> Devices { get; set; } = [];
}

public sealed class DevicePushCreateRequest
{
    public string SerialNumber { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Location { get; set; }
    public int ClockOffsetMinutes { get; set; }
    public string AuthMode { get; set; } = DevicePushAuth.Token;
    public string? AllowedIps { get; set; }
    /// <summary>Also make a short device code (token mode only) that can be typed on the device keypad: /dp/{code}/iclock/*. Needs Device_Push_Migration.sql item 8.</summary>
    public bool ShortCode { get; set; }
}

/// <summary>New secret for a device; ShortCode = make a short device code as well (without it a former short code stops working).</summary>
public sealed class DevicePushNewTokenRequest
{
    public bool ShortCode { get; set; }
}

public sealed class DevicePushCreateResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public int DeviceID { get; set; }
    /// <summary>The device secret. Shown once (create / new secret); only its SHA-256 is stored.</summary>
    public string? Token { get; set; }
    /// <summary>The server address with the secret as path prefix, for devices whose server field accepts a path. Shown once.</summary>
    public string? TokenUrl { get; set; }
    /// <summary>The short device code (10 symbols, no 0 / O / 1 / I / L), case does not matter. Shown once; only a salted SHA-256 is stored.</summary>
    public string? ShortCode { get; set; }
    /// <summary>What to type as the server address on the device for the short code, e.g. hybridapi.sikkhaloy.com/dp/AB7K9XQ2K4. Shown once.</summary>
    public string? ShortAddress { get; set; }
}

public sealed class DevicePushUpdateRequest
{
    public int DeviceID { get; set; }
    public string Name { get; set; } = "";
    public string? Location { get; set; }
    public bool IsActive { get; set; } = true;
    public int ClockOffsetMinutes { get; set; }
    public string AuthMode { get; set; } = DevicePushAuth.Token;
    public string? AllowedIps { get; set; }
    /// <summary>Pushed punches of this device become attendance. Default on (an older page that does not send it keeps the device on).</summary>
    public bool TakeAttendance { get; set; } = true;
}

/// <summary>A device user number nobody has yet: give the student / teacher this number as "Device ID" (or register the number on the device).</summary>
public sealed class DevicePushUnmappedDto
{
    public int Pin { get; set; }
    public int Count { get; set; }
    public DateTime FirstAt { get; set; }
    public DateTime LastAt { get; set; }
    public string DeviceName { get; set; } = "";
}

public sealed class DevicePushUnmappedPageDto
{
    public string? LoadError { get; set; }
    public List<DevicePushUnmappedDto> Items { get; set; } = [];
}

/// <summary>One line of the recent punches list: the device user number, and (read at request time, never stored in the log) the name and photo path of the matched person.</summary>
public sealed class DevicePushRecentDto
{
    public DateTime SchoolTime { get; set; }
    public int Pin { get; set; }
    public string Result { get; set; } = "";
    public string? Reason { get; set; }
    public string DeviceName { get; set; } = "";
    /// <summary>Why no message went to the family, when that can be told from the punch and the school settings: ClockWrong | TimeoutZero | TooLate | NoNumber | SmsOff. Null = nothing to report.</summary>
    public string? NoMessage { get; set; }
    public long LogId { get; set; }
    /// <summary>The device row was deleted (the punch belongs to the school, not to a device any more).</summary>
    public bool DeviceDeleted { get; set; }
    /// <summary>Process can still apply this punch (false: applied already, too old, or its device's attendance switch is off).</summary>
    public bool CanProcess { get; set; }
    /// <summary>Applied / Duplicate or it points at an attendance record: deleting only removes this log line, after an explicit confirmation.</summary>
    public bool IsProtected { get; set; }
    /// <summary>"S" (student) / "E" (employee) when the PIN was matched to a person of this school; null for an unknown ID.</summary>
    public string? PersonType { get; set; }
    public int PersonId { get; set; }
    /// <summary>Read at request time from Student / Employee (never stored in the punch log). Null for an unknown ID or a person that was deleted.</summary>
    public string? PersonName { get; set; }
    /// <summary>Server-relative public photo path of that person (the page adds the API base address); null when there is no person.</summary>
    public string? PhotoPath { get; set; }
    /// <summary>For an applied punch: the status of the attendance record it points to, read at request time: "Pre", "Late", "Late Abs" or "Abs" (same words as the Face kiosk and the attendance display). Null = no record (not applied, or deleted since).</summary>
    public string? Status { get; set; }
    /// <summary>The punch was the exit of that record (the push stored the reason "Exit").</summary>
    public bool IsExit { get; set; }
    /// <summary>Schedule of that attendance record (0 / null when unknown).</summary>
    public int ScheduleId { get; set; }
    public string? ScheduleName { get; set; }
    /// <summary>In time of that attendance record (school clock), null when unknown or the server is older.</summary>
    public TimeSpan? InTime { get; set; }
    /// <summary>Out time of that record: only when the record is really exited (ExitTime set and Is_OUT = 1, the Face rule); null = not out yet.</summary>
    public TimeSpan? OutTime { get; set; }
    /// <summary>"Today" list only: this card is an attendance record of today that has no device punch (auto absent, manual, Face). It has no log id of its own (LogId is negative), no device and no punch actions.</summary>
    public bool NoPunch { get; set; }
    /// <summary>For a NoPunch card: where the record came from - "auto" (the auto-absent run), "manual" (entered by hand) or "face" (Face attendance).</summary>
    public string? Source { get; set; }
}

/// <summary>Per-row delete / process of stored punches (ids of the session's school only; others are ignored).</summary>
public sealed class DevicePushLogIdsRequest
{
    public List<long> LogIds { get; set; } = [];
    /// <summary>Delete only: also remove the log line of an applied punch (attendance records stay). Off = applied punches are skipped.</summary>
    public bool IncludeApplied { get; set; }
}

/// <summary>Bulk delete of stuck punches (never applied ones). Every filter is optional; none = all stuck punches of the school.</summary>
public sealed class DevicePushPurgeRequest
{
    public string? Result { get; set; }
    public string? Reason { get; set; }
    /// <summary>Only the punches that have no reason text (a group whose Reason is empty), instead of "any reason".</summary>
    public bool EmptyReason { get; set; }
    public int? DeviceId { get; set; }
    public bool OnlyDeletedDevices { get; set; }
}

/// <summary>Stuck punches of the school grouped by result, reason and device (for the bulk dialog counts).</summary>
public sealed class DevicePushStuckGroupDto
{
    public string Result { get; set; } = "";
    public string? Reason { get; set; }
    public int DeviceId { get; set; }
    public string DeviceName { get; set; } = "";
    public bool DeviceDeleted { get; set; }
    public int Count { get; set; }
    public bool CanProcess { get; set; }
}

public sealed class DevicePushStuckDto
{
    public string? LoadError { get; set; }
    public List<DevicePushStuckGroupDto> Groups { get; set; } = [];
    public int Total => Groups.Sum(g => g.Count);
    public int ProcessableTotal => Groups.Where(g => g.CanProcess).Sum(g => g.Count);
    public int DeletedDeviceTotal => Groups.Where(g => g.DeviceDeleted).Sum(g => g.Count);
}

public sealed class DevicePushRecentPageDto
{
    /// <summary>True when this server fills PersonName / PhotoPath (an older server leaves the property out, so the page tells the office to update the server).</summary>
    public bool PeopleReady { get; set; }
    /// <summary>True when this server fills Status / ScheduleName of applied punches (an older server leaves the property out).</summary>
    public bool StatusReady { get; set; }
    public string? LoadError { get; set; }
    public List<DevicePushRecentDto> Items { get; set; } = [];
}