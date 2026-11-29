namespace Sikkhaloy.Shared.DevicePush;

/// <summary>Who "Send users to device" is about.</summary>
public static class DevicePushUserScope
{
    /// <summary>All active students (a class in an active education year) and all active staff that have a Device ID.</summary>
    public const string All = "all";
    public const string Students = "students";
    public const string Staff = "staff";
    /// <summary>Students of one class (optionally one section) of the current education year.</summary>
    public const string Class = "class";
    /// <summary>The people picked in the list (keys "S:&lt;StudentID&gt;" / "E:&lt;EmployeeID&gt;").</summary>
    public const string People = "people";

    public static bool IsKnown(string? scope) => scope is All or Students or Staff or Class or People;
}

/// <summary>Status of a queued device command (Hybrid_DevicePush_Command.Status).</summary>
public static class DevicePushCommandStatus
{
    public const string Pending = "Pending";
    public const string Sent = "Sent";
    public const string Done = "Done";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
}

/// <summary>Send (or remove) people to / from devices. PreviewOnly = only count, queue nothing.</summary>
public sealed class DevicePushUserSendRequest
{
    public List<int> DeviceIds { get; set; } = [];
    public string Scope { get; set; } = DevicePushUserScope.All;
    public int ClassId { get; set; }
    public int SectionId { get; set; }
    public List<string> People { get; set; } = [];
    /// <summary>True = DATA DELETE USERINFO (remove from the device; the automatic sync will not add them back until they are sent again).</summary>
    public bool Remove { get; set; }
    public bool PreviewOnly { get; set; }
}

public sealed class DevicePushUserSendResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public int Students { get; set; }
    public int Staff { get; set; }
    /// <summary>People that get a card number (RFID is a plain decimal number).</summary>
    public int WithCard { get; set; }
    /// <summary>RFID present but not a plain decimal number: sent without a card.</summary>
    public int BadCard { get; set; }
    /// <summary>Active people of the scope without a Device ID: cannot be sent (give them a Device ID first).</summary>
    public int NoPin { get; set; }
    /// <summary>The first 100 of those people (name, ID, class / staff), so the office can give them a Device ID from the same window.</summary>
    public List<DevicePushUserPersonDto> NoPinPeople { get; set; } = [];
    /// <summary>Device IDs used by more than one person of the school: skipped (punches of those IDs are refused as ambiguous anyway).</summary>
    public int DuplicatePins { get; set; }
    /// <summary>Names without Latin letters (e.g. Bangla only): the device shows the student / staff ID instead.</summary>
    public int NameFallback { get; set; }
    public int Devices { get; set; }
    /// <summary>Commands queued (people x devices).</summary>
    public int Queued { get; set; }
}

public sealed class DevicePushOptionDto
{
    public int Id { get; set; }
    public int ParentId { get; set; }
    public string Name { get; set; } = "";
}

/// <summary>One device in the "Device users" window: the automatic sync switch and its queue.</summary>
public sealed class DevicePushUserDeviceDto
{
    public int DeviceID { get; set; }
    public string Name { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public bool IsActive { get; set; }
    public bool IsOnline { get; set; }
    public bool AutoSync { get; set; }
    public int Pending { get; set; }
    public int Sent { get; set; }
    public int Done { get; set; }
    public int Failed { get; set; }
    /// <summary>Users the server has sent to this device (and not removed).</summary>
    public int OnDevice { get; set; }
    /// <summary>Automatic sync: removals held back by the safety limit (too many at once); remove them by hand if they are right.</summary>
    public int HeldDeletes { get; set; }
    public DateTime? LastDoneAt { get; set; }
}

public sealed class DevicePushUserOptionsDto
{
    /// <summary>False until Device_Push_UserSync_Migration.sql was run.</summary>
    public bool Ready { get; set; } = true;
    public string? LoadError { get; set; }
    public List<DevicePushUserDeviceDto> Devices { get; set; } = [];
    public List<DevicePushOptionDto> Classes { get; set; } = [];
    /// <summary>ParentId = ClassID.</summary>
    public List<DevicePushOptionDto> Sections { get; set; } = [];
}

public sealed class DevicePushUserPersonDto
{
    /// <summary>"S:&lt;StudentID&gt;" or "E:&lt;EmployeeID&gt;".</summary>
    public string Key { get; set; } = "";
    /// <summary>S student | E staff</summary>
    public string Type { get; set; } = "";
    public int PersonId { get; set; }
    public int? Pin { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The name text the device will show.</summary>
    public string DeviceName { get; set; } = "";
    public string? Card { get; set; }
    public bool CardOk { get; set; }
    public string? ClassName { get; set; }
}

public sealed class DevicePushUserPeopleDto
{
    public string? LoadError { get; set; }
    public int Total { get; set; }
    public List<DevicePushUserPersonDto> Items { get; set; } = [];
}

public sealed class DevicePushCommandDto
{
    public long Id { get; set; }
    public int DeviceId { get; set; }
    public int? Pin { get; set; }
    /// <summary>UserUpdate | UserDelete</summary>
    public string Kind { get; set; } = "";
    public string? Name { get; set; }
    public string Status { get; set; } = "";
    public int? ReturnCode { get; set; }
    public string? Error { get; set; }
    public int Attempts { get; set; }
    public string Source { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public DateTime? DoneAt { get; set; }
    public string? CreatedBy { get; set; }
}

public sealed class DevicePushCommandPageDto
{
    public bool Ready { get; set; } = true;
    public string? LoadError { get; set; }
    public int Total { get; set; }
    public List<DevicePushCommandDto> Items { get; set; } = [];
}

/// <summary>Action on a device's command queue: retry (Failed -> Pending), cancel (Pending / Sent -> Cancelled), clear (delete Done / Failed / Cancelled rows).
/// CommandIds empty = every matching command of the device.</summary>
public sealed class DevicePushCommandActionRequest
{
    public int DeviceId { get; set; }
    public string Action { get; set; } = "";
    public List<long> CommandIds { get; set; } = [];
}

public sealed class DevicePushAutoSyncRequest
{
    public int DeviceId { get; set; }
    public bool On { get; set; }
}

/// <summary>Give one person without a Device ID (the user number on the device) a Device ID. Pin null = the next number of the school's own counter.</summary>
public sealed class DevicePushAssignPinRequest
{
    /// <summary>"S:&lt;StudentID&gt;" or "E:&lt;EmployeeID&gt;".</summary>
    public string Key { get; set; } = "";
    public int? Pin { get; set; }
}

public sealed class DevicePushAssignPinResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public string Key { get; set; } = "";
    public int Pin { get; set; }
}
