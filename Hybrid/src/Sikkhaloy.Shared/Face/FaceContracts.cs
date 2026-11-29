namespace Sikkhaloy.Shared.Face;

/// <summary>User kinds of face attendance. S = student (PersonID = StudentID), T = teacher / staff (PersonID = EmployeeID).</summary>
public static class FaceKinds
{
    public const string Student = "S";
    public const string Teacher = "T";

    public static bool IsValid(string? kind) => kind is Student or Teacher;
}

/// <summary>Where a punch came from.</summary>
public static class FaceSources
{
    public const string Kiosk = "Kiosk";
    public const string Phone = "Phone";
    /// <summary>QR card scanned on a gate tablet (device token).</summary>
    public const string QrKiosk = "QrKiosk";
    /// <summary>QR card scanned on the signed-in scan page (/attendance/qr-scan).</summary>
    public const string QrScan = "QrScan";
}

/// <summary>Punch outcomes written to Hybrid_Face_Punch.Outcome.</summary>
public static class FaceOutcomes
{
    public const string Applied = "Applied";
    public const string Duplicate = "Duplicate";
    public const string Rejected = "Rejected";
}

/// <summary>Review states of Hybrid_Face_Punch.ReviewState.</summary>
public static class FaceReviewStates
{
    public const string None = "None";
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    /// <summary>List filter only (never stored): clean applied punches, for audit.</summary>
    public const string Clean = "Clean";
}

public sealed class FaceResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    public long Id { get; set; }
}

/// <summary>Institution geofence + enable flags + match rules (one row per school, dbo.Hybrid_Face_Setting).</summary>
public sealed class FaceSettingsDto
{
    /// <summary>False when Face_Attendance_Migration.sql has not been run on this database.</summary>
    public bool SchemaReady { get; set; } = true;
    public string? LoadError { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public int RadiusMeters { get; set; } = 50;
    public bool KioskEnabled { get; set; }
    public bool TeacherPhoneEnabled { get; set; }
    public bool StudentLiveness { get; set; }
    public bool TeacherLiveness { get; set; } = true;
    /// <summary>Blink | Turn</summary>
    public string LivenessMode { get; set; } = "Blink";
    /// <summary>Face distance accepted (lower is stricter). face-api.js default is 0.6; we default to 0.5.</summary>
    public double MaxDistance { get; set; } = 0.50;
    /// <summary>A match inside MaxDistance but closer than this margin to the limit is accepted and flagged for review.</summary>
    public double LowScoreMargin { get; set; } = 0.08;
    public bool RejectMock { get; set; } = true;
    public bool GeofenceSet => Latitude is not null && Longitude is not null;

    /// <summary>
    /// Server-side auto-absent for this school: "auto" (stored NULL: on for a tablet-only school, off when desktop / device attendance activity is seen),
    /// "on" (1, always) or "off" (0, never). On save: null = leave the stored value as it is (an older client that does not know the field).
    /// </summary>
    public string? AutoAbsentMode { get; set; }
    /// <summary>Read only: false when Hybrid_Face_Setting.AutoAbsent does not exist yet (it is added the first time "on" / "off" is saved).</summary>
    public bool AutoAbsentColumn { get; set; } = true;
    /// <summary>Read only: the RESOLVED state right now (what the auto-absent job does for this school).</summary>
    public bool AutoAbsentActive { get; set; }
    /// <summary>Read only, why: forced-on | forced-off | auto-tablet | auto-desktop | auto-config-off | face-off.</summary>
    public string AutoAbsentReason { get; set; } = "";
    /// <summary>Read only: desktop / device attendance activity seen TODAY (school-local date). This is what switches Auto off.</summary>
    public bool DesktopActivity { get; set; }
    /// <summary>Read only: desktop / device attendance activity seen today or in the last <see cref="AutoAbsentLookbackDays"/> days (only used for the "Always on" warning: such a school gets the longer grace).</summary>
    public bool DesktopRecent { get; set; }
    public int AutoAbsentLookbackDays { get; set; } = 7;
    /// <summary>Read only: minutes the job waits after the late time for a school that is switched on and also has desktop activity.</summary>
    public int AutoAbsentMixedMinutes { get; set; } = 10;
    /// <summary>Read only: days a punch proof picture is kept (config FaceProof:RetentionDays; a punch waiting for review keeps it 3 times longer).</summary>
    public int ProofRetentionDays { get; set; } = 14;
    /// <summary>Read only: share (percent) of clean confident punches that keep a picture for audit (config FaceProof:SamplePercent).</summary>
    public double ProofSamplePercent { get; set; } = 1;
    /// <summary>Read only: a face score at or under this is a confident match (no picture kept unless sampled).</summary>
    public double ProofConfidentScore { get; set; }

    // ---- kiosk voice (Face_Voice_Migration.sql): who speaks the gate announcements
    /// <summary>Read only: false when Face_Voice_Migration.sql has not been run (only the browser voice can be used then).</summary>
    public bool VoiceColumns { get; set; } = true;
    /// <summary>"browser" (the tablet's own voice, default) | "azure" | "elevenlabs" | "voicestudio" (<see cref="FaceVoiceProviders"/>). On save: null = leave it as it is (an older client).</summary>
    public string? VoiceProvider { get; set; }
    /// <summary>azure: a voice name (empty = the server default Nabanita); elevenlabs: the voice id of this school (a cloned voice); voicestudio: the voice profile id (empty = "default").</summary>
    public string? VoiceId { get; set; }
    /// <summary>The admin confirms that the speaker of a cloned voice gave permission. Required to save a custom voice id.</summary>
    public bool VoiceConsent { get; set; }
    /// <summary>Read only: who gave the consent and when (shown next to the tick).</summary>
    public string? VoiceConsentBy { get; set; }
    /// <summary>Read only: when (yyyy-MM-dd HH:mm, server time).</summary>
    public string? VoiceConsentAt { get; set; }
    /// <summary>Generate the "thank you, name" line of every enrolled person once, in the background, so it plays instantly (costs characters once).</summary>
    public bool VoiceWarm { get; set; }
    /// <summary>Read only: the providers whose server-side key is set (a provider not listed cannot speak yet).</summary>
    public List<string> VoiceReadyProviders { get; set; } = [];
}

/// <summary>The kiosk voice providers (Hybrid_Face_Setting.VoiceProvider).</summary>
public static class FaceVoiceProviders
{
    public const string Browser = "browser";
    public const string Azure = "azure";
    public const string ElevenLabs = "elevenlabs";
    public const string VoiceStudio = "voicestudio";
    public static readonly string[] All = [Browser, Azure, ElevenLabs, VoiceStudio];
}

/// <summary>Settings page "Test voice": speaks one sample with the provider / voice that is on the form (not saved yet).</summary>
public sealed class FaceVoiceTestRequest
{
    public string? Provider { get; set; }
    public string? VoiceId { get; set; }
    public string? Text { get; set; }
    /// <summary>bn | en</summary>
    public string? Lang { get; set; }
    /// <summary>The consent tick of the form (a custom voice is not spoken without it).</summary>
    public bool Consent { get; set; }
}

/// <summary>Gate tablet -> server: one sentence to speak. Warm = only make sure it is cached (no audio comes back).</summary>
public sealed class FaceVoiceSpeakRequest
{
    public string? Text { get; set; }
    /// <summary>bn | en</summary>
    public string? Lang { get; set; }
    public bool Warm { get; set; }
}

public sealed class FaceVoiceTestResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    /// <summary>MP3 of the sample, base64.</summary>
    public string? AudioBase64 { get; set; }
    /// <summary>The provider's short answer when it refused ("HTTP 404 voice_not_found"); no key, no body.</summary>
    public string? Detail { get; set; }
    /// <summary>True when the sample came from the cache (no characters were charged).</summary>
    public bool Cached { get; set; }
    /// <summary>True when the school's ElevenLabs credits are finished and the sample was made with the normal voice instead.</summary>
    public bool Fallback { get; set; }
}

/// <summary>
/// What the school's AI credits mean for ElevenLabs voice (Face settings page and Push page). Credits are the same prepaid AI credits as the AI assistant
/// (dbo.AI_School_Wallet.PaidBalance); only bought credits are used for voice, the free monthly AI quota is not.
/// </summary>
/// <summary>One voice of the server's ElevenLabs account (no key, nothing private).</summary>
public sealed class FaceVoiceItemDto
{
    public string VoiceId { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Language label of the voice when ElevenLabs gives one (labels.language / first verified language), else empty.</summary>
    public string Language { get; set; } = "";
    public string Gender { get; set; } = "";
    /// <summary>premade | cloned | generated | professional ... as ElevenLabs says.</summary>
    public string Category { get; set; } = "";
    /// <summary>https sample of the voice (ElevenLabs hosted), or empty.</summary>
    public string PreviewUrl { get; set; } = "";
}

/// <summary>Face settings page: the voices of the server's ElevenLabs account for the Voice ID drop-down.</summary>
public sealed class FaceVoiceListDto
{
    public string? LoadError { get; set; }
    /// <summary>The server has an ElevenLabs key (and FaceVoice is on).</summary>
    public bool Configured { get; set; }
    /// <summary>The list could not be fetched now (the page falls back to typing the Voice ID).</summary>
    public bool Failed { get; set; }
    /// <summary>Why, in a few safe words: "HTTP 401 missing_permissions", "unreachable", "badReply". No key.</summary>
    public string? Reason { get; set; }
    public List<FaceVoiceItemDto> Voices { get; set; } = [];
}

public sealed class FaceVoiceCreditsDto
{
    public string? LoadError { get; set; }
    /// <summary>The credit tables and the voice columns exist (AI_Agent_Tables.sql + AI_Voice_Credits_Migration.sql were run). False = ElevenLabs cannot be paid for yet and the normal voice is used.</summary>
    public bool Ready { get; set; }
    /// <summary>The server has an ElevenLabs key.</summary>
    public bool ElevenReady { get; set; }
    /// <summary>The school's stored voice service is ElevenLabs.</summary>
    public bool Applies { get; set; }
    /// <summary>Bought AI credits left.</summary>
    public int Balance { get; set; }
    /// <summary>Credits per 1000 characters of new ElevenLabs text. 0 = free for the school (no credits needed).</summary>
    public decimal PerThousand { get; set; }
    public bool Low { get; set; }
    public bool Zero { get; set; }
    /// <summary>About how many more characters the balance pays for.</summary>
    public int ApproxChars { get; set; }
}

public sealed class FacePersonDto
{
    public string UserType { get; set; } = FaceKinds.Student;
    public int PersonID { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Class / roll for a student, designation for a teacher.</summary>
    public string Info { get; set; } = "";
    public int Enrolled { get; set; }
    public bool HasProfilePhoto { get; set; }
}

public sealed class FaceClassOptionDto
{
    public int ClassID { get; set; }
    public string Name { get; set; } = "";
}

public sealed class FacePeopleDto
{
    public bool SchemaReady { get; set; } = true;
    public string? LoadError { get; set; }
    public List<FacePersonDto> People { get; set; } = [];
    public List<FaceClassOptionDto> Classes { get; set; } = [];
    /// <summary>People matching the filter (the list is capped, see <see cref="Capped"/>).</summary>
    public int Total { get; set; }
    /// <summary>People matching the filter that already have at least one enrolled photo.</summary>
    public int EnrolledPeople { get; set; }
    public bool Capped { get; set; }
}

public sealed class FaceEnrollPhoto
{
    /// <summary>Obsolete: ignored by the server (the full photo was never read, so it is no longer stored). Older clients still send it.</summary>
    public string Jpeg { get; set; } = "";
    /// <summary>Base64 JPEG ~128 px, at most 8 KB (the server accepts 24 KB): the face shown on the gate screen. Kept as one file per person, not in the database.</summary>
    public string Thumb { get; set; } = "";
    /// <summary>Base64 of 128 float32 (512 bytes), computed in the browser.</summary>
    public string Descriptor { get; set; } = "";
}

public sealed class FaceEnrollRequest
{
    public string UserType { get; set; } = FaceKinds.Student;
    public int PersonID { get; set; }
    /// <summary>The person (or guardian) agreed that the face is kept only as attendance proof. Required.</summary>
    public bool Consent { get; set; }
    public List<FaceEnrollPhoto> Photos { get; set; } = [];
    /// <summary>True (default): the person's earlier photos are replaced by these; false: these are added (max 6 in total).</summary>
    public bool Replace { get; set; } = true;
}

public sealed class FaceProfilePhotoDto
{
    public string? Jpeg { get; set; }
    public string? Error { get; set; }
}

public sealed class FaceDeviceDto
{
    public int DeviceID { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Kiosk (gate tablet) | Phone</summary>
    public string Kind { get; set; } = FaceSources.Kiosk;
    public DateTime CreatedAt { get; set; }
    public DateTime? LastSeen { get; set; }
    public bool? LastInside { get; set; }
    public bool IsActive { get; set; }
    public DateTime? RevokedAt { get; set; }
}

public sealed class FaceDevicesPageDto
{
    public bool SchemaReady { get; set; } = true;
    public string? LoadError { get; set; }
    public bool GeofenceSet { get; set; }
    public bool KioskEnabled { get; set; }
    public List<FaceDeviceDto> Devices { get; set; } = [];
}

public sealed class FaceDeviceCreateRequest
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = FaceSources.Kiosk;
}

public sealed class FaceDeviceCreateResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public int DeviceID { get; set; }
    /// <summary>The device token. Shown once; only its SHA-256 is stored.</summary>
    public string? Token { get; set; }
}

/// <summary>One punch sent by a gate tablet or a teacher's phone.</summary>
public sealed class FacePunchRequest
{
    /// <summary>Idempotency key made by the device; a retry of the same punch returns the first result.</summary>
    public Guid ClientPunchId { get; set; }
    public string UserType { get; set; } = FaceKinds.Student;
    /// <summary>Claimed person (kiosk). The phone punch ignores it and uses the signed-in teacher.</summary>
    public int PersonID { get; set; }
    /// <summary>Base64 of the live face descriptor (128 float32). The server recomputes the distance to the enrolled faces.</summary>
    public string Descriptor { get; set; } = "";
    /// <summary>Base64 JPEG proof of the face at punch time: 160 px, about 3-5 KB (the browser skips it for a clearly confident punch). The server decides whether to keep it (FaceProofPolicy) and accepts up to 48 KB from older clients; a bigger one is dropped, the punch still counts.</summary>
    public string? Image { get; set; }
    /// <summary>256-bit gradient hash (hex, 64 chars) of the face crop, for the repeated-image check.</summary>
    public string? FaceHash { get; set; }
    /// <summary>Device clock when the face was captured (informational; never used as the attendance time).</summary>
    public DateTime? CapturedAt { get; set; }
    /// <summary>Device clock when this request was sent. SentAt - CapturedAt = how long the punch waited offline.</summary>
    public DateTime? SentAt { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public double? AccuracyM { get; set; }
    public bool? LivenessPassed { get; set; }
    /// <summary>The device / app says the location is mocked (Android IsFromMockProvider or the web heuristic).</summary>
    public bool? MockLocation { get; set; }
    /// <summary>Web heuristic: identical coordinates on every sample with an unrealistic accuracy.</summary>
    public bool? ConstantFix { get; set; }
    /// <summary>Signed QR card text (SKQ1....). Set = a QR punch: the person comes from the verified token, no face check.</summary>
    public string? QrToken { get; set; }
}

public sealed class FacePunchResult
{
    public bool Succeeded { get; set; }
    /// <summary>Applied | Duplicate | Rejected | Error</summary>
    public string Outcome { get; set; } = "Error";
    /// <summary>Machine reason: OK, NoMatch, Outside, NoGps, PoorGps, Mock, Liveness, NotEnrolled, NoSchedule, OffDay, SessionOver, OnLeave, Disabled, ...</summary>
    public string? Reason { get; set; }
    /// <summary>Bangla text for the screen.</summary>
    public string Message { get; set; } = "";
    public string? Name { get; set; }
    public string? Code { get; set; }
    /// <summary>Pre | Late | Late Abs (or the earlier status on a duplicate)</summary>
    public string? Attendance { get; set; }
    /// <summary>Time of the attendance row (HH:mm, server clock).</summary>
    public string? Time { get; set; }
    public double? Score { get; set; }
    public double? DistanceM { get; set; }
    public bool Flagged { get; set; }
    public bool LateArrived { get; set; }
    /// <summary>The schedule the punch belongs to (0 / empty when none is known, e.g. a retried offline punch). Older clients ignore it.</summary>
    public int ScheduleId { get; set; }
    public string? ScheduleName { get; set; }
}

/// <summary>What the gate tablet needs to start (X-Face-Device token).</summary>
public sealed class FaceKioskConfigDto
{
    /// <summary>QR card attendance switched on for this school (the tablet may open /attendance/gate-kiosk-qr).</summary>
    public bool QrEnabled { get; set; }
    public int QrCooldownMinutes { get; set; } = 2;
    public string? Error { get; set; }
    public string DeviceName { get; set; } = "";
    public string SchoolName { get; set; } = "";
    public bool Enabled { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public int RadiusMeters { get; set; } = 50;
    public bool StudentLiveness { get; set; }
    public bool TeacherLiveness { get; set; } = true;
    public string LivenessMode { get; set; } = "Blink";
    public double MaxDistance { get; set; } = 0.5;
    /// <summary>Server clock (ISO 8601, local server time) for the screen clock and the clock-skew note.</summary>
    public string ServerTime { get; set; } = "";
    /// <summary>Roster version: the tablet reloads the roster when this changes.</summary>
    public string RosterVersion { get; set; } = "";
    /// <summary>Empty when the institution has no logo; otherwise changes whenever the logo changes (the tablet then fetches kiosk/logo once and keeps it).</summary>
    public string LogoVersion { get; set; } = "";
    /// <summary>The tablet may skip uploading the proof picture when its own face score is at or under this and the punch is not in the audit sample (0 = always upload; an old tablet ignores it).</summary>
    public double ProofSkipScore { get; set; }
    /// <summary>Share (percent) of punches that keep a picture for audit; the tablet derives the same sample from the punch id (0 = none).</summary>
    public double ProofSamplePercent { get; set; }
    /// <summary>"azure" | "elevenlabs" | "voicestudio" when this school wants a natural voice AND the server has the key for it; empty = the tablet speaks with its own browser voice. An old tablet ignores it.</summary>
    public string VoiceProvider { get; set; } = "";
    /// <summary>Short tag of provider + voice: the tablet keeps its saved audio under it, so changing the voice makes it fetch the new one.</summary>
    public string VoiceTag { get; set; } = "";
    /// <summary>The tablet may pre-generate the "thank you, name" line of everybody in the background.</summary>
    public bool VoiceWarm { get; set; }
}

public sealed class FaceRosterPerson
{
    /// <summary>S | T</summary>
    public string T { get; set; } = "S";
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public string Info { get; set; } = "";
    /// <summary>Base64 JPEG thumbnail.</summary>
    public string Thumb { get; set; } = "";
    /// <summary>Base64 descriptors (128 float32 each).</summary>
    public List<string> D { get; set; } = [];
}

public sealed class FaceRosterDto
{
    public string? Error { get; set; }
    public string Version { get; set; } = "";
    public List<FaceRosterPerson> People { get; set; } = [];
}

/// <summary>Teacher's own phone punch screen.</summary>
public sealed class FaceMyStatusDto
{
    public string? Error { get; set; }
    public bool Enabled { get; set; }
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public int RadiusMeters { get; set; } = 50;
    public bool Liveness { get; set; } = true;
    public string LivenessMode { get; set; } = "Blink";
    public double MaxDistance { get; set; } = 0.5;
    /// <summary>The teacher's own enrolled descriptors (base64) - the phone compares the live face with these.</summary>
    public List<string> Descriptors { get; set; } = [];
    /// <summary>Today's attendance state: "" (none), or e.g. "Pre 09:12".</summary>
    public string Today { get; set; } = "";
    /// <summary>Same as FaceKioskConfigDto.ProofSkipScore, for the phone.</summary>
    public double ProofSkipScore { get; set; }
    /// <summary>Same as FaceKioskConfigDto.ProofSamplePercent, for the phone.</summary>
    public double ProofSamplePercent { get; set; }
    /// <summary>Every attendance row of today with an entry time, one per schedule (Today above stays the first of them, for older clients).</summary>
    public List<FaceMyScheduleDto> TodaySchedules { get; set; } = [];
}

/// <summary>One schedule of today on the teacher's punch screen: name, status and the HH:mm entry / exit.</summary>
public sealed class FaceMyScheduleDto
{
    public int ScheduleId { get; set; }
    public string Name { get; set; } = "";
    public string Status { get; set; } = "";
    public string In { get; set; } = "";
    public string? Out { get; set; }
}

public sealed class FaceReviewRowDto
{
    public long PunchID { get; set; }
    public string UserType { get; set; } = "";
    public int PersonID { get; set; }
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public string Source { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string Outcome { get; set; } = "";
    public string? Reason { get; set; }
    public string? Flags { get; set; }
    public string ReviewState { get; set; } = "";
    public double? Score { get; set; }
    public double? Threshold { get; set; }
    public double? DistanceM { get; set; }
    public double? AccuracyM { get; set; }
    public DateTime ServerTime { get; set; }
    public DateTime? DeviceTime { get; set; }
    public int? QueueAgeSec { get; set; }
    public string? Attendance { get; set; }
    public bool HasImage { get; set; }
    public bool IsMock { get; set; }
}

public sealed class FaceReviewPageDto
{
    public bool SchemaReady { get; set; } = true;
    public string? LoadError { get; set; }
    public int PendingCount { get; set; }
    /// <summary>Days a proof picture is kept, so the page can tell "no picture kept" from "picture deleted".</summary>
    public int ProofRetentionDays { get; set; } = 14;
    public List<FaceReviewRowDto> Rows { get; set; } = [];
}

public sealed class FaceReviewDecision
{
    public long PunchID { get; set; }
    public bool Approve { get; set; }
}

public sealed class FaceProofDto
{
    public string? Jpeg { get; set; }
    public string? Error { get; set; }
}

/// <summary>Monthly staff attendance sheet (CSV text, UTF-8).</summary>
public sealed class FaceSheetDto
{
    public string? Error { get; set; }
    public string FileName { get; set; } = "";
    public string Csv { get; set; } = "";
    public int Rows { get; set; }
}

/// <summary>QR card attendance settings of one school (Hybrid_Qr_Setting, Qr_Attendance_Migration.sql).</summary>
public sealed class QrSettingsDto
{
    public bool SchemaReady { get; set; } = true;
    public string? LoadError { get; set; }
    public bool Enabled { get; set; }
    /// <summary>The same card is not taken again within this many minutes (device and server).</summary>
    public int CooldownMinutes { get; set; } = 2;
    /// <summary>Raised by "rotate": every card printed before stops working.</summary>
    public int CardVersion { get; set; } = 1;
    public bool GeofenceSet { get; set; }
    public DateTime? RotatedAt { get; set; }
}

public sealed class QrSettingsSaveRequest
{
    public bool Enabled { get; set; }
    public int CooldownMinutes { get; set; } = 2;
    /// <summary>True = new secret + CardVersion + 1 (old printed cards are refused).</summary>
    public bool Rotate { get; set; }
    /// <summary>Rotate is applied only when this is exactly "CONFIRM" (typed by the user).</summary>
    public string? ConfirmText { get; set; }
}

/// <summary>One person's card state on the QR settings page (Hybrid_Qr_Card, Qr_Card_Cancel_Migration.sql).</summary>
public sealed class QrCardStateDto
{
    public string UserType { get; set; } = FaceKinds.Student;
    public int PersonID { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Info { get; set; } = "";
    /// <summary>How many times this person's card was cancelled (0 = the first card).</summary>
    public int Revision { get; set; }
    /// <summary>Version printed on the current card, e.g. "1" or "1R2".</summary>
    public string Version { get; set; } = "1";
    public DateTime? CancelledAt { get; set; }
    public string? CancelledBy { get; set; }
}

public sealed class QrCardSearchDto
{
    public string? Error { get; set; }
    /// <summary>False until Qr_Card_Cancel_Migration.sql has been run (single cancel is then off).</summary>
    public bool SchemaReady { get; set; } = true;
    public List<QrCardStateDto> People { get; set; } = [];
    /// <summary>Latest cancelled cards of the school.</summary>
    public List<QrCardStateDto> Cancelled { get; set; } = [];
}

public sealed class QrCardCancelRequest
{
    public string UserType { get; set; } = FaceKinds.Student;
    public int PersonID { get; set; }
}

/// <summary>One person for the QR card page / scan roster.</summary>
public sealed class QrPersonDto
{
    public string UserType { get; set; } = FaceKinds.Student;
    public int PersonID { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Class / roll (student), designation (teacher / staff).</summary>
    public string Info { get; set; } = "";
    /// <summary>The signed card text (cards page only; empty in the scan roster).</summary>
    public string Token { get; set; } = "";
    public string? PhotoDataUrl { get; set; }
    /// <summary>Cards page only (empty in the scan roster): father, mobile, birth date dd/MM/yyyy, address, roll.</summary>
    public string Father { get; set; } = "";
    public string Mobile { get; set; } = "";
    public string BirthDate { get; set; } = "";
    public string Address { get; set; } = "";
    public string Roll { get; set; } = "";
}

public sealed class QrCardsDto
{
    public string? Error { get; set; }
    public bool Enabled { get; set; }
    public string SchoolName { get; set; } = "";
    public string? LogoDataUrl { get; set; }
    public string Address { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Website { get; set; } = "";
    public string? PrincipalSignDataUrl { get; set; }
    /// <summary>Institution slogan (SchoolInfo.Institution_Dialog), shown under the name on QR cards.</summary>
    public string Slogan { get; set; } = "";
    public int CardVersion { get; set; }
    public List<QrPersonDto> People { get; set; } = [];
    public List<FaceClassOptionDto> Classes { get; set; } = [];
    public bool Capped { get; set; }
}

/// <summary>What the scan page / QR tablet needs: switches, the school area and the names (so a scan can be named offline).</summary>
public sealed class QrRosterDto
{
    public string? Error { get; set; }
    public bool Enabled { get; set; }
    public int CooldownMinutes { get; set; } = 2;
    public string SchoolName { get; set; } = "";
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public int RadiusMeters { get; set; } = 50;
    /// <summary>The school's natural voice (same choice as the face kiosk); empty = the browser voice.</summary>
    public string VoiceProvider { get; set; } = "";
    public string VoiceTag { get; set; } = "";
    public List<QrPersonDto> People { get; set; } = [];
}
