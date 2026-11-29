namespace Sikkhaloy.Shared.DevicePush;

/// <summary>State of a device's user list for "Compare with device".</summary>
public static class DevicePushCompareState
{
    /// <summary>Never read from this device.</summary>
    public const string None = "none";
    /// <summary>Asked; the device has not answered yet (it answers on its next contact).</summary>
    public const string Waiting = "waiting";
    /// <summary>Asked, but no list came (firmware without the query, device offline, or it answered with an error code).</summary>
    public const string NoAnswer = "noAnswer";
    public const string Ready = "ready";
}

public sealed class DevicePushCompareRequest
{
    public int DeviceId { get; set; }
}

/// <summary>Delete device users that are not (active) in Sikkhaloy. Device administrators are kept unless IncludeAdmins.</summary>
public sealed class DevicePushCompareRemoveRequest
{
    public int DeviceId { get; set; }
    public List<int> Pins { get; set; } = [];
    public bool IncludeAdmins { get; set; }
}

public sealed class DevicePushCompareItem
{
    public int Pin { get; set; }
    /// <summary>"S:&lt;StudentID&gt;" / "E:&lt;EmployeeID&gt;" when the PIN is one of ours (also an inactive person), else null.</summary>
    public string? Key { get; set; }
    /// <summary>S | E | null (unknown on Sikkhaloy)</summary>
    public string? Type { get; set; }
    public string? Code { get; set; }
    public string? ClassName { get; set; }
    /// <summary>The name in Sikkhaloy (the text the device should show).</summary>
    public string? Name { get; set; }
    public string? Card { get; set; }
    public string? DeviceName { get; set; }
    public string? DeviceCard { get; set; }
    public bool IsAdmin { get; set; }
    /// <summary>The RFID as stored in Sikkhaloy (also when it is not a usable card number), for the office to see.</summary>
    public string? OnlineRfid { get; set; }
    /// <summary>different: noOnline (only the device has a card) | noDevice (only Sikkhaloy) | diff (both, different) | null (cards equal).</summary>
    public string? CardCase { get; set; }
    /// <summary>only on device: inactive | dup | unknown. different: name | card | cardNoOnline | cardBadOnline | cardNoDevice | both.</summary>
    public string? Reason { get; set; }
}

public sealed class DevicePushCompareDto
{
    public bool Ready { get; set; } = true;
    public string? LoadError { get; set; }
    public int DeviceId { get; set; }
    public string DeviceName { get; set; } = "";
    public bool DeviceOnline { get; set; }
    public string State { get; set; } = DevicePushCompareState.None;
    /// <summary>noAnswer: unsupported (the device answered the query with an error code) | offline | timeout</summary>
    public string? NoAnswerReason { get; set; }
    public int? NoAnswerCode { get; set; }
    public DateTime? AskedAt { get; set; }
    /// <summary>When the device last sent its list (the comparison below is of that list).</summary>
    public DateTime? ListAt { get; set; }
    public bool HasList { get; set; }
    public int OnDevice { get; set; }
    /// <summary>Active people of the school that can be on a device (with a Device ID, not duplicated).</summary>
    public int Online { get; set; }
    public int Match { get; set; }
    public int OnlyDeviceCount { get; set; }
    public int OnlyOnlineCount { get; set; }
    public int DifferentCount { get; set; }
    public int AdminsOnlyDevice { get; set; }
    /// <summary>Active people without a Device ID (cannot be on a device).</summary>
    public int NoPin { get; set; }
    public bool AllMatch { get; set; }
    public List<DevicePushCompareItem> OnlyDevice { get; set; } = [];
    public List<DevicePushCompareItem> OnlyOnline { get; set; } = [];
    public List<DevicePushCompareItem> Different { get; set; } = [];
}

/// <summary>"Save the device's card in Sikkhaloy" for these PINs of one device (from its last list). Overwrite: also when Sikkhaloy has another card.</summary>
public sealed class DevicePushCompareCardRequest
{
    public int DeviceId { get; set; }
    public List<int> Pins { get; set; } = [];
    public bool Overwrite { get; set; }
}

public sealed class DevicePushCompareCardResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public int Saved { get; set; }
    /// <summary>Sikkhaloy already has another card (Overwrite was not set).</summary>
    public int HadCard { get; set; }
    /// <summary>The card belongs to another active person of the school: not saved.</summary>
    public List<string> Taken { get; set; } = [];
    /// <summary>No active person with this Device ID, or the device has no card for it.</summary>
    public int Skipped { get; set; }
}

/// <summary>"Send Sikkhaloy's data to the device" for these PINs. AllowCardRemoval: the office confirmed that a card only the device has is taken off it.</summary>
public sealed class DevicePushComparePushRequest
{
    public int DeviceId { get; set; }
    public List<int> Pins { get; set; } = [];
    public bool AllowCardRemoval { get; set; }
}

// ------------------------------------------------------------------ fingerprint backup / restore (counts only: templates never leave the server)

/// <summary>"Back up fingerprints" for one device. PerPerson: one query per active person (for firmware that does not answer the full query).</summary>
public sealed class DevicePushBioAskRequest
{
    public int DeviceId { get; set; }
    public bool PerPerson { get; set; }
}

public sealed class DevicePushBioDeviceDto
{
    public int DeviceId { get; set; }
    public string? FpVersion { get; set; }
    public string? FaceVersion { get; set; }
    /// <summary>FINGERTMP | BIODATA: the record type the device sent fingerprints in (null = not yet).</summary>
    public string? Format { get; set; }
    public bool AutoBackup { get; set; }
    public DateTime? AskedAt { get; set; }
    /// <summary>When the device last sent fingerprints.</summary>
    public DateTime? LastAt { get; set; }
    public int ReceivedSinceAsk { get; set; }
    public int RestoreWaiting { get; set; }
    public int RestoreFailed { get; set; }
    public string State { get; set; } = DevicePushCompareState.None;
    public string? NoAnswerReason { get; set; }
    public int? NoAnswerCode { get; set; }
}

public sealed class DevicePushBioStatusDto
{
    public bool Ready { get; set; } = true;
    public string? LoadError { get; set; }
    public int ActivePeople { get; set; }
    /// <summary>Active people with at least one fingerprint on the server.</summary>
    public int PeopleFinger { get; set; }
    /// <summary>Fingerprints of active people on the server.</summary>
    public int Fingers { get; set; }
    /// <summary>All fingerprints of the school in the table (also of inactive people, also saved by the desktop software).</summary>
    public int StoredFingers { get; set; }
    public DateTime? LastAt { get; set; }
    public List<DevicePushBioDeviceDto> Devices { get; set; } = [];
}

/// <summary>"Send fingerprints from the server": Scope all | people (keys "S:id" / "E:id").</summary>
public sealed class DevicePushBioRestoreRequest
{
    public List<int> DeviceIds { get; set; } = [];
    public string Scope { get; set; } = DevicePushUserScope.All;
    public List<string> People { get; set; } = [];
    public bool PreviewOnly { get; set; }
}

public sealed class DevicePushBioRestoreResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public int Devices { get; set; }
    /// <summary>Chosen active people that have a backup.</summary>
    public int People { get; set; }
    /// <summary>Chosen active people without any fingerprint on the server.</summary>
    public int NoBackup { get; set; }
    /// <summary>Fingerprints to send (all devices together).</summary>
    public int Fingers { get; set; }
    /// <summary>Skipped: the template's algorithm does not match the device's (e.g. ZKFinger 10 to a ZKFinger 9 device).</summary>
    public int Incompatible { get; set; }
    /// <summary>Sent, but the algorithm could not be checked (the device's or the template's version is not known).</summary>
    public int Unchecked { get; set; }
    public int Queued { get; set; }
}
