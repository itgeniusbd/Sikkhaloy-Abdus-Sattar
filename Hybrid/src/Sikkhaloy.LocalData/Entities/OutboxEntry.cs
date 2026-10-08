using Sikkhaloy.Shared.Sync;

namespace Sikkhaloy.LocalData.Entities;

public sealed class OutboxEntry
{
    public long OutboxId { get; set; }
    public Guid LocalId { get; set; }
    public string EntityType { get; set; } = EntityTypes.Student;
    public SyncOperation Operation { get; set; }
    public string PayloadJson { get; set; } = "{}";
    public DateTime CreatedUtc { get; set; }
    public int AttemptCount { get; set; }
    public string? LastError { get; set; }
    /// <summary>0 = waiting to be sent, 2 = the server refused it for good (conflict): not retried automatically.</summary>
    public int Status { get; set; }
    /// <summary>Server reason code of a conflict (alreadyPaid, overDue, invalid, ...).</summary>
    public string? ConflictCode { get; set; }
    /// <summary>Hybrid_Sync_Conflict.ConflictID on the server (0 when the server could not store it).</summary>
    public int? ServerConflictId { get; set; }
}
