namespace Sikkhaloy.Shared.Accounts;

/// <summary>Stale-data guard for fee collection on the desktop when the server cannot be reached.</summary>
public static class OfflineFeeGuard
{
    /// <summary>Cached dues older than this: a warning is shown and the collector must confirm once more.</summary>
    public const double WarnHours = 6;
    /// <summary>Cached dues older than this: offline collection is blocked until the app is online again.</summary>
    public const double BlockHours = 72;
    /// <summary>While online the desktop re-downloads the school's unpaid list when it is older than this.</summary>
    public const double RefreshWhenOnlineMinutes = 60;
    /// <summary>An offline collected-at time older than this is not used as the paid date (server uses the sync time).</summary>
    public const int MaxCollectedAgeDays = 60;
}

public static class SyncConflictStatus
{
    public const string Open = "Open";
    public const string Advance = "Advance";
    public const string Refunded = "Refunded";
    public const string Discarded = "Discarded";
}

public sealed class SyncConflictItemDto
{
    public int PayOrderID { get; set; }
    public string? Role { get; set; }
    public string? PayFor { get; set; }
    public decimal Amount { get; set; }
}

public sealed class SyncConflictDto
{
    public int ConflictID { get; set; }
    public string Status { get; set; } = SyncConflictStatus.Open;
    public string? ReasonCode { get; set; }
    public string? ReasonDetail { get; set; }
    public int StudentID { get; set; }
    public string? StudentCode { get; set; }
    public string? StudentName { get; set; }
    public string? ClassName { get; set; }
    public string? RollNo { get; set; }
    public decimal Amount { get; set; }
    public int AccountID { get; set; }
    public string? AccountName { get; set; }
    public int CollectorRegID { get; set; }
    public string? CollectorName { get; set; }
    public string? CollectorUser { get; set; }
    public string? OfflineRef { get; set; }
    public Guid? ClientOpId { get; set; }
    public DateTime? CollectedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public int Attempts { get; set; }
    public string? ResolvedByName { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public string? ResolutionNote { get; set; }
    public string? ResolvedReceiptNo { get; set; }
    public List<SyncConflictItemDto> Items { get; set; } = [];
}

public sealed class SyncConflictListDto
{
    /// <summary>False until Database\Sync_Conflict_Migration.sql has been run on this database.</summary>
    public bool SchemaReady { get; set; }
    public bool CanResolve { get; set; }
    public int OpenCount { get; set; }
    public List<SyncConflictDto> Rows { get; set; } = [];
}

public sealed class SyncConflictCountDto
{
    public int Open { get; set; }
}

public sealed class ResolveSyncConflictRequest
{
    /// <summary>advance | refunded | discard</summary>
    public string Action { get; set; } = "";
    public string? Note { get; set; }
    /// <summary>Optional cash account for "advance" (default: the account used offline).</summary>
    public int AccountID { get; set; }
}

public sealed class SyncConflictStateRequest
{
    public List<Guid> Ops { get; set; } = [];
}

public sealed class SyncConflictStateDto
{
    public Guid ClientOpId { get; set; }
    public string Status { get; set; } = "";
    public string? ReceiptNo { get; set; }
}

/// <summary>A write queued on this desktop that the server refused (kept locally until resolved or dismissed).</summary>
public sealed class LocalSyncConflictDto
{
    public long OutboxId { get; set; }
    public string Url { get; set; } = "";
    public bool IsPayment { get; set; }
    public string? Code { get; set; }
    public string? Error { get; set; }
    public int ServerConflictId { get; set; }
    public string? OfflineRef { get; set; }
    public Guid? ClientOpId { get; set; }
    public int StudentID { get; set; }
    public string? StudentCode { get; set; }
    public string? StudentName { get; set; }
    public decimal Amount { get; set; }
    public DateTime? CollectedAt { get; set; }
    public DateTime CreatedUtc { get; set; }
    public int Attempts { get; set; }
}
