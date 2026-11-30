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
    /// <summary>In-app voice announcement: the text is spoken on the phone (no audio file).</summary>
    public const string Voice = "voice";
}

/// <summary>How an attendance / payment push is delivered: text, or spoken voice (a stored "both" from older versions counts as voice).</summary>
public static class PushModes
{
    public const string Text = "text";
    public const string Voice = "voice";

    /// <summary>Unknown / empty = text. The old "both" value (removed) is voice.</summary>
    public static string Normalize(string? mode)
    {
        var value = (mode ?? "").Trim().ToLowerInvariant();
        return value is Voice or "both" ? Voice : Text;
    }

    public static bool WantsVoice(string? mode) => Normalize(mode) != Text;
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
    /// <summary>Committee donors who have a login.</summary>
    public const string Donors = "donors";
    /// <summary>Chosen active students of the current education year.</summary>
    public const string Student = "student";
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

/// <summary>POST api/push/fcm: the school Android app's Firebase token for the signed-in user.</summary>
public sealed class PushFcmRequest
{
    public string Token { get; set; } = "";
}

public sealed class PushResult
{
    public bool Succeeded { get; set; }
    /// <summary>Short code (push.notConfigured, push.noSchema, push.badEndpoint, push.needBody, ...).</summary>
    public string? Error { get; set; }
    public string? Message { get; set; }
    /// <summary>Saved audio path returned by the upload (api/push/audio/...).</summary>
    public string? AudioUrl { get; set; }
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
    /// <summary>Attendance push (entry, exit, late, absent): <see cref="PushModes.Text"/> or <see cref="PushModes.Voice"/>.</summary>
    public string AttendanceMode { get; set; } = PushModes.Text;
    /// <summary>Fee receipt / sale / due push: <see cref="PushModes.Text"/> or <see cref="PushModes.Voice"/>.</summary>
    public string PaymentMode { get; set; } = PushModes.Text;
    /// <summary>Exam result push (publish notice or merit send-push): <see cref="PushModes.Text"/> or <see cref="PushModes.Voice"/>.</summary>
    public string ResultMode { get; set; } = PushModes.Text;
    /// <summary>
    /// Automatic due push: after the 10th of the month has passed (from the 11th, 10:00 to 20:00 Bangladesh time),
    /// the guardian of every student who still owes gets the due push once per calendar month
    /// (text or voice by <see cref="PaymentMode"/>). Default off. Needs Push_Auto_Due_Migration.sql.
    /// </summary>
    public bool AutoDue { get; set; }
}

public sealed class PushDeviceCountsDto
{
    /// <summary>Students with at least one phone or browser that has push on.</summary>
    public int Students { get; set; }
    /// <summary>Student phones/browsers with push on (website subscription or the school app).</summary>
    public int StudentDevices { get; set; }
    /// <summary>Teacher phones/browsers with push on.</summary>
    public int Teachers { get; set; }
    /// <summary>Office phones/browsers with push on. One login on three browsers counts as three.</summary>
    public int Office { get; set; }
}

public sealed class PushClassOptionDto
{
    public int ClassID { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Students of this class with an active device.</summary>
    public int Subscribed { get; set; }
}

/// <summary>One row from GET api/push/admin/students.</summary>
public sealed class PushStudentHitDto
{
    public int StudentID { get; set; }
    public string StudentCode { get; set; } = "";
    public string Name { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string RollNo { get; set; } = "";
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
    /// <summary>The server can make a natural voice (a text-to-speech provider is set up).</summary>
    public bool VoiceReady { get; set; }
    /// <summary>The database has the voice-mode columns (Push_Voice_Mode_Migration.sql was run).</summary>
    public bool VoiceModeSchemaReady { get; set; }
    /// <summary>True when Push_Result_Mode_Migration.sql was run (ResultMode exists).</summary>
    public bool ResultModeSchemaReady { get; set; }
    /// <summary>The database has the AutoDueOn column (Push_Auto_Due_Migration.sql was run).</summary>
    public bool AutoDueSchemaReady { get; set; }
    public string? LoadError { get; set; }
}

/// <summary>One row of the guardian / teacher notification inbox (dbo.Hybrid_Push_Inbox).</summary>
public sealed class PushInboxItemDto
{
    public long Id { get; set; }
    public long LogId { get; set; }
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    /// <summary>Portal route of the related page (attendance, accounts, notice, ...).</summary>
    public string? Url { get; set; }
    /// <summary>Uploaded notice voice (api/push/audio/...). Empty = the phone reads <see cref="Body"/>.</summary>
    public string? AudioUrl { get; set; }
    /// <summary>Uploaded ringtone. Empty = the built-in ring.</summary>
    public string? RingtoneUrl { get; set; }
    public DateTime CreatedAt { get; set; }
    public bool Unread { get; set; }
}

/// <summary>GET api/push/inbox</summary>
public sealed class PushInboxPageDto
{
    public List<PushInboxItemDto> Items { get; set; } = [];
    public int Unread { get; set; }
    public string? Error { get; set; }
}

/// <summary>One ready-made voice button (holiday, fee, urgent, invite). The audio is saved once per school.</summary>
public sealed class PushPresetDto
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string? AudioUrl { get; set; }
    public string? RingtoneUrl { get; set; }
    public bool HasAudio { get; set; }
}

/// <summary>GET api/push/admin/presets</summary>
public sealed class PushPresetPageDto
{
    public List<PushPresetDto> Items { get; set; } = [];
    public string? Error { get; set; }
}

/// <summary>POST api/push/admin/presets — keeps the voice that a default button will send.</summary>
public sealed class PushPresetSaveRequest
{
    public string Key { get; set; } = "";
    public string? Title { get; set; }
    public string? Body { get; set; }
    public string? AudioUrl { get; set; }
    public string? RingtoneUrl { get; set; }
}

/// <summary>The four default voice buttons. Labels stay here so the page and the API match.</summary>
public static class PushPresets
{
    public static readonly PushPresetDto[] Defaults =
    [
        new() { Key = "holiday", Label = "সবাইকে ছুটির কল", Title = "ছুটির ঘোষণা", Body = "আজ প্রতিষ্ঠান ছুটি ঘোষণা করা হয়েছে।" },
        new() { Key = "fee", Label = "বকেয়া পরিশোধের কল", Title = "ফি পরিশোধ", Body = "অনুগ্রহ করে নির্ধারিত ফি পরিশোধ করুন।" },
        new() { Key = "urgent", Label = "জরুরি নোটিশ কল", Title = "জরুরি নোটিশ", Body = "একটি জরুরি নোটিশ দেওয়া হয়েছে। বিস্তারিত জানতে প্রতিষ্ঠানে যোগাযোগ করুন।" },
        new() { Key = "invite", Label = "প্রোগ্রামের দাওয়াত", Title = "প্রোগ্রামের দাওয়াত", Body = "আপনাকে প্রতিষ্ঠানের প্রোগ্রামে আমন্ত্রণ জানানো হচ্ছে।" }
    ];

    public const string RingKey = "ring";

    public static PushPresetDto? Find(string? key)
    {
        if (string.Equals(key, RingKey, StringComparison.OrdinalIgnoreCase))
            return new PushPresetDto { Key = RingKey, Label = "রিংটোন", Title = "রিংটোন", Body = "রিংটোন" };
        return Defaults.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>POST api/push/admin/send</summary>
public sealed class PushSendRequest
{
    public string Audience { get; set; } = PushAudience.Guardians;
    public List<int> ClassIds { get; set; } = [];
    /// <summary>Chosen students when <see cref="Audience"/> is <see cref="PushAudience.Student"/>.</summary>
    public List<int> StudentIds { get; set; } = [];
    /// <summary>Older single-student send. Used when <see cref="StudentIds"/> is empty.</summary>
    public int StudentId { get; set; }
    /// <summary>Empty = the school name.</summary>
    public string? Title { get; set; }
    public string Body { get; set; } = "";
    /// <summary>Hybrid route opened on tap (e.g. "/student/notice"); empty = the user's home page.</summary>
    public string? Url { get; set; }
    /// <summary>Speak <see cref="Body"/> aloud on the guardian / teacher phone instead of a plain notification.</summary>
    public bool Voice { get; set; }
    /// <summary>Uploaded notice audio from api/push/admin/audio.</summary>
    public string? AudioUrl { get; set; }
    /// <summary>Uploaded ringtone from api/push/admin/audio.</summary>
    public string? RingtoneUrl { get; set; }
    /// <summary>
    /// Typed message as a natural voice made by the server: <see cref="PushModes.Voice"/>. Empty / text = a plain text notification.
    /// The full text is always kept in the notification list. When the voice cannot be made the text is sent alone.
    /// </summary>
    public string? Tts { get; set; }
}
