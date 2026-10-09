namespace Sikkhaloy.Shared.Push;

/// <summary>
/// Free Web Push (VAPID, no OneSignal / FCM account): the browser's own push service (Chrome/Android = FCM endpoint,
/// Firefox = Mozilla, Safari/iOS 16.4+ home-screen app = Apple, Edge = WNS) delivers the message, our SyncApi signs it
/// with its VAPID key pair (config WebPush:PublicKey / WebPush:PrivateKey / WebPush:Subject).
/// </summary>
public static class PushKinds
{
    public const string Notice = "notice";
    public const string Homework = "homework";
    public const string Attendance = "attendance";
    public const string Payment = "payment";
    public const string Result = "result";
    public const string Manual = "manual";
    public const string Test = "test";
}

/// <summary>Who a manual push (/sms/push) goes to.</summary>
public static class PushAudience
{
    /// <summary>Every active student's devices (guardians / students log in with the student account).</summary>
    public const string Guardians = "guardians";
    /// <summary>Students of the selected classes.</summary>
    public const string Classes = "classes";
    public const string Teachers = "teachers";
    /// <summary>Admin and Sub-Admins of the school.</summary>
    public const string Office = "office";
    /// <summary>Guardians + teachers + office.</summary>
    public const string Everyone = "all";
}

/// <summary>GET api/push/config: what the opt-in banner needs.</summary>
public sealed class PushConfigDto
{
    /// <summary>Server has a VAPID key pair (WebPush:PublicKey / PrivateKey).</summary>
    public bool Configured { get; set; }
    /// <summary>Configured, migrated and push not switched off for this school.</summary>
    public bool Enabled { get; set; }
    /// <summary>VAPID public key (base64url, uncompressed P-256 point) for PushManager.subscribe.</summary>
    public string PublicKey { get; set; } = "";
    public string? Error { get; set; }
}

/// <summary>POST api/push/subscribe: the browser's PushSubscription (toJSON) for the signed-in user.</summary>
public sealed class PushSubscribeRequest
{
    public string Endpoint { get; set; } = "";
    public string P256dh { get; set; } = "";
    public string Auth { get; set; } = "";
    public string? UserAgent { get; set; }
}

public sealed class PushUnsubscribeRequest
{
    public string Endpoint { get; set; } = "";
}

public sealed class PushResult
{
    public bool Succeeded { get; set; }
    /// <summary>Short code (push.notConfigured, push.noSchema, push.badEndpoint, push.needBody, ...).</summary>
    public string? Error { get; set; }
    public string? Message { get; set; }
    /// <summary>Send log row (manual / test send).</summary>
    public long LogId { get; set; }
    /// <summary>Devices the message is going to.</summary>
    public int Targets { get; set; }
}

/// <summary>Per-school push settings (dbo.Hybrid_Push_Setting; no row = defaults below).</summary>
public sealed class PushSettingsDto
{
    public bool Enabled { get; set; } = true;
    public bool Notice { get; set; } = true;
    public bool Homework { get; set; } = true;
    public bool Attendance { get; set; } = true;
    public bool Payment { get; set; } = true;
    public bool Result { get; set; } = true;
    /// <summary>
    /// "পুশ গেলে SMS পাঠাবে না": for automatic SMS (fee receipt, attendance) the push is tried first and the SMS is
    /// skipped when at least one of the student's devices accepted it. Default off.
    /// </summary>
    public bool SkipSmsWhenPushed { get; set; }
    /// <summary>The same for absent / late attendance SMS (kept separately: off = attendance SMS always goes).</summary>
    public bool SkipAttendanceSms { get; set; }
}

public sealed class PushDeviceCountsDto
{
    /// <summary>Students (guardians) with at least one active device.</summary>
    public int Students { get; set; }
    public int StudentDevices { get; set; }
    public int Teachers { get; set; }
    public int Office { get; set; }
}

public sealed class PushClassOptionDto
{
    public int ClassID { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Students of this class with an active device.</summary>
    public int Subscribed { get; set; }
}

public sealed class PushLogDto
{
    public long Id { get; set; }
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string? Audience { get; set; }
    public int Targets { get; set; }
    public int Sent { get; set; }
    public int Failed { get; set; }
    public int Expired { get; set; }
    /// <summary>queued / sending / done / skipped</summary>
    public string Status { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public string? CreatedBy { get; set; }
}

/// <summary>GET api/push/admin: the /sms/push page.</summary>
public sealed class PushAdminPageDto
{
    public bool Configured { get; set; }
    public bool SchemaReady { get; set; }
    public PushSettingsDto Settings { get; set; } = new();
    public PushDeviceCountsDto Devices { get; set; } = new();
    public List<PushClassOptionDto> Classes { get; set; } = [];
    public List<PushLogDto> Logs { get; set; } = [];
    /// <summary>Devices of the signed-in user (for the "send me a test" button).</summary>
    public int MyDevices { get; set; }
    public string? LoadError { get; set; }
}

/// <summary>POST api/push/admin/send</summary>
public sealed class PushSendRequest
{
    public string Audience { get; set; } = PushAudience.Guardians;
    public List<int> ClassIds { get; set; } = [];
    /// <summary>Empty = the school name.</summary>
    public string? Title { get; set; }
    public string Body { get; set; } = "";
    /// <summary>Hybrid route opened on tap (e.g. "/student/notice"); empty = the user's home page.</summary>
    public string? Url { get; set; }
}
