using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.SyncApi.Services.Agent.Llm;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>Row of dbo.AI_Agent_Action (confirm card + audit trail).</summary>
public sealed class AgentActionRow
{
    public long ActionID { get; set; }
    public Guid? ConversationID { get; set; }
    public int SchoolID { get; set; }
    public int EducationYearID { get; set; }
    public int RegistrationID { get; set; }
    public string UserName { get; set; } = "";
    public string Role { get; set; } = "";
    public string ToolName { get; set; } = "";
    public string Kind { get; set; } = "Write";
    public string Status { get; set; } = "";
    public string? PayloadJson { get; set; }
    public string? PayloadHash { get; set; }
    public string? ConfirmTokenHash { get; set; }
    public int? RecipientCount { get; set; }
    public int? SmsCount { get; set; }
    public string? ResultJson { get; set; }
    public string? Error { get; set; }
    public int? ModelID { get; set; }
    public int? TaskWeight { get; set; }
    public int? Multiplier { get; set; }
    public int? CreditsQuoted { get; set; }
    public int? CreditsCharged { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
}

public static class AgentActionStatus
{
    public const string Proposed = "Proposed";
    public const string Executing = "Executing";
    public const string Executed = "Executed";
    public const string Cancelled = "Cancelled";
    public const string Failed = "Failed";
    public const string Expired = "Expired";
}

/// <summary>Persistence for conversations, messages, actions and per-user rate counters (raw SQL, dbo.AI_Agent_*).</summary>
public sealed class AgentStore
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const int HistoryRows = 40;

    private readonly EduConnectionFactory _connections;

    public AgentStore(EduConnectionFactory connections)
    {
        _connections = connections;
    }

    // ------------------------------------------------------------------ crypto helpers

    public static string NewToken() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public static string Sha256Hex(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? ""))).ToLowerInvariant();

    public static bool TokenMatches(string? token, string? storedHash)
    {
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(storedHash) || storedHash.Length != 64)
            return false;
        var a = Encoding.ASCII.GetBytes(Sha256Hex(token.Trim()));
        var b = Encoding.ASCII.GetBytes(storedHash.Trim().ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    // ------------------------------------------------------------------ conversations + messages

    /// <summary>Returns the caller's conversation (same school, user and session) or starts a new one.</summary>
    public async Task<Guid> EnsureConversationAsync(SessionSnapshot s, Guid? requested, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        if (requested is { } id && id != Guid.Empty)
        {
            await using var check = new SqlCommand("""
SELECT COUNT(1) FROM dbo.AI_Agent_Conversation
WHERE ConversationID = @ID AND SchoolID = @SchoolID AND RegistrationID = @RegID AND EducationYearID = @YearID
""", con);
            check.Parameters.AddWithValue("@ID", id);
            check.Parameters.AddWithValue("@SchoolID", s.SchoolID);
            check.Parameters.AddWithValue("@RegID", s.RegistrationID);
            check.Parameters.AddWithValue("@YearID", s.EducationYearID);
            if (Convert.ToInt32(await check.ExecuteScalarAsync(ct)) > 0)
                return id;
        }

        var newId = Guid.NewGuid();
        await using var ins = new SqlCommand("""
INSERT INTO dbo.AI_Agent_Conversation (ConversationID, SchoolID, EducationYearID, RegistrationID)
VALUES (@ID, @SchoolID, @YearID, @RegID)
""", con);
        ins.Parameters.AddWithValue("@ID", newId);
        ins.Parameters.AddWithValue("@SchoolID", s.SchoolID);
        ins.Parameters.AddWithValue("@YearID", s.EducationYearID);
        ins.Parameters.AddWithValue("@RegID", s.RegistrationID);
        await ins.ExecuteNonQueryAsync(ct);
        return newId;
    }

    public async Task<int> GetFreeTurnStreakAsync(Guid conversationId, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("SELECT FreeTurnStreak FROM dbo.AI_Agent_Conversation WHERE ConversationID = @ID", con);
        cmd.Parameters.AddWithValue("@ID", conversationId);
        var v = await cmd.ExecuteScalarAsync(ct);
        return v is null or DBNull ? 0 : Convert.ToInt32(v);
    }

    /// <summary>Last messages of the conversation, starting at a user turn so call/response pairs stay intact.</summary>
    public async Task<List<LlmMessage>> LoadHistoryAsync(Guid conversationId, int schoolId, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand($"""
SELECT Role, ContentJson FROM (
    SELECT TOP ({HistoryRows}) MessageID, Role, ContentJson
    FROM dbo.AI_Agent_Message
    WHERE ConversationID = @ID AND SchoolID = @SchoolID
    ORDER BY MessageID DESC) AS t
ORDER BY MessageID
""", con);
        cmd.Parameters.AddWithValue("@ID", conversationId);
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        var list = new List<LlmMessage>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var role = r.GetString(0);
            LlmMessage? m;
            try
            {
                m = JsonSerializer.Deserialize<LlmMessage>(r.GetString(1), Json);
            }
            catch (JsonException)
            {
                m = null;
            }
            if (m is null)
                continue;
            if (role == "note")
                m = new LlmMessage { Role = "user", Text = m.Text };
            list.Add(m);
        }
        var start = list.FindIndex(m => m.Role == "user" && m.ToolResults.Count == 0);
        return start < 0 ? [] : list.Skip(start).ToList();
    }

    /// <summary>Persists the turn's messages and updates the conversation counters in one transaction.</summary>
    public async Task SaveTurnAsync(
        Guid conversationId, int schoolId, IReadOnlyList<(string Role, LlmMessage Message)> messages, int freeTurnStreak, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            foreach (var (role, message) in messages)
            {
                await using var ins = new SqlCommand("""
INSERT INTO dbo.AI_Agent_Message (ConversationID, SchoolID, Role, ContentJson) VALUES (@ID, @SchoolID, @Role, @Json)
""", con, tx);
                ins.Parameters.AddWithValue("@ID", conversationId);
                ins.Parameters.AddWithValue("@SchoolID", schoolId);
                ins.Parameters.AddWithValue("@Role", role);
                ins.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(message, Json));
                await ins.ExecuteNonQueryAsync(ct);
            }
            await using (var upd = new SqlCommand("""
UPDATE dbo.AI_Agent_Conversation
SET TurnCount = TurnCount + 1, FreeTurnStreak = @Streak, LastAt = SYSDATETIME()
WHERE ConversationID = @ID AND SchoolID = @SchoolID
""", con, tx))
            {
                upd.Parameters.AddWithValue("@ID", conversationId);
                upd.Parameters.AddWithValue("@SchoolID", schoolId);
                upd.Parameters.AddWithValue("@Streak", Math.Max(0, freeTurnStreak));
                await upd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    /// <summary>Adds a short note (e.g. "action executed") so the next LLM turn knows what happened.</summary>
    public async Task AddNoteAsync(Guid? conversationId, int schoolId, string text, CancellationToken ct)
    {
        if (conversationId is not { } id || id == Guid.Empty)
            return;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var ins = new SqlCommand("""
INSERT INTO dbo.AI_Agent_Message (ConversationID, SchoolID, Role, ContentJson)
SELECT @ID, @SchoolID, N'note', @Json WHERE EXISTS (SELECT 1 FROM dbo.AI_Agent_Conversation WHERE ConversationID = @ID AND SchoolID = @SchoolID)
""", con);
            ins.Parameters.AddWithValue("@ID", id);
            ins.Parameters.AddWithValue("@SchoolID", schoolId);
            ins.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(new LlmMessage { Role = "user", Text = text }, Json));
            await ins.ExecuteNonQueryAsync(ct);
        }
        catch (SqlException)
        {
            // a missing note only weakens context; never fail the user's action for it
        }
    }

    // ------------------------------------------------------------------ actions

    /// <summary>Inserts an action. Expiry is computed by SQL Server (SYSDATETIME) so app and DB clocks cannot disagree.</summary>
    public async Task<long> InsertActionAsync(AgentActionRow a, int? expiresInMinutes, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
INSERT INTO dbo.AI_Agent_Action
    (ConversationID, SchoolID, EducationYearID, RegistrationID, UserName, Role, ToolName, Kind, Status,
     PayloadJson, PayloadHash, ConfirmTokenHash, RecipientCount, SmsCount, ResultJson, Error,
     ModelID, TaskWeight, Multiplier, CreditsQuoted, CreditsCharged, ExpiresAt, ExecutedAt)
VALUES
    (@ConversationID, @SchoolID, @YearID, @RegID, @UserName, @Role, @ToolName, @Kind, @Status,
     @Payload, @PayloadHash, @TokenHash, @Recipients, @SmsCount, @Result, @Error,
     @ModelID, @Weight, @Multiplier, @Quoted, @Charged,
     CASE WHEN @Minutes IS NULL THEN NULL ELSE DATEADD(MINUTE, @Minutes, SYSDATETIME()) END,
     CASE WHEN @Status = N'Executed' THEN SYSDATETIME() ELSE NULL END);
SELECT CAST(SCOPE_IDENTITY() AS BIGINT);
""", con);
        cmd.Parameters.AddWithValue("@ConversationID", AiDb.Db(a.ConversationID));
        cmd.Parameters.AddWithValue("@SchoolID", a.SchoolID);
        cmd.Parameters.AddWithValue("@YearID", a.EducationYearID);
        cmd.Parameters.AddWithValue("@RegID", a.RegistrationID);
        cmd.Parameters.AddWithValue("@UserName", AiBillingService.Trim(a.UserName, 128));
        cmd.Parameters.AddWithValue("@Role", AiBillingService.Trim(a.Role, 50));
        cmd.Parameters.AddWithValue("@ToolName", AiBillingService.Trim(a.ToolName, 64));
        cmd.Parameters.AddWithValue("@Kind", a.Kind);
        cmd.Parameters.AddWithValue("@Status", a.Status);
        cmd.Parameters.AddWithValue("@Payload", AiDb.Db(a.PayloadJson));
        cmd.Parameters.AddWithValue("@PayloadHash", AiDb.Db(a.PayloadHash));
        cmd.Parameters.AddWithValue("@TokenHash", AiDb.Db(a.ConfirmTokenHash));
        cmd.Parameters.AddWithValue("@Recipients", AiDb.Db(a.RecipientCount));
        cmd.Parameters.AddWithValue("@SmsCount", AiDb.Db(a.SmsCount));
        cmd.Parameters.AddWithValue("@Result", AiDb.Db(a.ResultJson));
        cmd.Parameters.AddWithValue("@Error", AiDb.Db(a.Error is null ? null : AiBillingService.Trim(a.Error, 500)));
        cmd.Parameters.AddWithValue("@ModelID", AiDb.Db(a.ModelID));
        cmd.Parameters.AddWithValue("@Weight", AiDb.Db(a.TaskWeight));
        cmd.Parameters.AddWithValue("@Multiplier", AiDb.Db(a.Multiplier));
        cmd.Parameters.AddWithValue("@Quoted", AiDb.Db(a.CreditsQuoted));
        cmd.Parameters.AddWithValue("@Charged", AiDb.Db(a.CreditsCharged));
        cmd.Parameters.Add("@Minutes", System.Data.SqlDbType.Int).Value = expiresInMinutes.HasValue ? expiresInMinutes.Value : DBNull.Value;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
    }

    public async Task<AgentActionRow?> GetActionAsync(long actionId, SessionSnapshot s, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
SELECT * FROM dbo.AI_Agent_Action WHERE ActionID = @ID AND SchoolID = @SchoolID AND RegistrationID = @RegID
""", con);
        cmd.Parameters.AddWithValue("@ID", actionId);
        cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
        cmd.Parameters.AddWithValue("@RegID", s.RegistrationID);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            return null;
        return new AgentActionRow
        {
            ActionID = AiDb.Long(r, "ActionID"),
            ConversationID = AiDb.Raw(r, "ConversationID") is Guid g ? g : null,
            SchoolID = AiDb.Int(r, "SchoolID"),
            EducationYearID = AiDb.Int(r, "EducationYearID"),
            RegistrationID = AiDb.Int(r, "RegistrationID"),
            UserName = AiDb.Str(r, "UserName"),
            Role = AiDb.Str(r, "Role"),
            ToolName = AiDb.Str(r, "ToolName"),
            Kind = AiDb.Str(r, "Kind"),
            Status = AiDb.Str(r, "Status"),
            PayloadJson = AiDb.NStr(r, "PayloadJson"),
            PayloadHash = AiDb.NStr(r, "PayloadHash"),
            ConfirmTokenHash = AiDb.NStr(r, "ConfirmTokenHash"),
            RecipientCount = AiDb.NInt(r, "RecipientCount"),
            SmsCount = AiDb.NInt(r, "SmsCount"),
            ResultJson = AiDb.NStr(r, "ResultJson"),
            Error = AiDb.NStr(r, "Error"),
            ModelID = AiDb.NInt(r, "ModelID"),
            TaskWeight = AiDb.NInt(r, "TaskWeight"),
            Multiplier = AiDb.NInt(r, "Multiplier"),
            CreditsQuoted = AiDb.NInt(r, "CreditsQuoted"),
            CreditsCharged = AiDb.NInt(r, "CreditsCharged"),
            CreatedAt = AiDb.Date(r, "CreatedAt"),
            ExpiresAt = AiDb.NDate(r, "ExpiresAt")
        };
    }

    /// <summary>
    /// Edits an open (Proposed) photo-routine card in place: same ActionID and locked credit quote, new payload, new
    /// confirm token (the old one stops working) and the normalized arguments kept in ResultJson for chat edits.
    /// When <paramref name="oldTokenHash"/> is given it must still match (panel edit); chat edits pass null.
    /// </summary>
    public async Task<bool> UpdateProposedAsync(SessionSnapshot s, long actionId, string? oldTokenHash, string payloadJson,
        string newTokenHash, string argsJson, int minutes, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
UPDATE dbo.AI_Agent_Action
SET PayloadJson = @Payload, PayloadHash = @PayloadHash, ConfirmTokenHash = @NewHash, ResultJson = @Args,
    ExpiresAt = DATEADD(MINUTE, @Minutes, SYSDATETIME())
WHERE ActionID = @ID AND SchoolID = @SchoolID AND RegistrationID = @RegID AND Status = N'Proposed'
  AND ExpiresAt >= SYSDATETIME() AND (@OldHash IS NULL OR ConfirmTokenHash = @OldHash)
""", con);
        cmd.Parameters.AddWithValue("@ID", actionId);
        cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
        cmd.Parameters.AddWithValue("@RegID", s.RegistrationID);
        cmd.Parameters.Add("@Payload", System.Data.SqlDbType.NVarChar, -1).Value = payloadJson;
        cmd.Parameters.AddWithValue("@PayloadHash", Sha256Hex(payloadJson));
        cmd.Parameters.AddWithValue("@NewHash", newTokenHash);
        cmd.Parameters.Add("@Args", System.Data.SqlDbType.NVarChar, -1).Value = argsJson;
        cmd.Parameters.AddWithValue("@Minutes", Math.Clamp(minutes, 1, 60));
        cmd.Parameters.Add("@OldHash", System.Data.SqlDbType.NVarChar, 64).Value = (object?)oldTokenHash ?? DBNull.Value;
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>Newest open card of these tools in the conversation (chat edits of a photo routine card).</summary>
    public async Task<AgentActionRow?> LatestProposedAsync(SessionSnapshot s, Guid conversationId, IReadOnlyList<string> toolNames, CancellationToken ct)
    {
        long id;
        await using (var con = _connections.Create())
        {
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand($"""
SELECT TOP 1 ActionID FROM dbo.AI_Agent_Action
WHERE SchoolID = @SchoolID AND RegistrationID = @RegID AND ConversationID = @Conv AND Status = N'Proposed'
  AND ExpiresAt >= SYSDATETIME() AND ToolName IN ({string.Join(",", toolNames.Select((_, i) => "@T" + i))})
ORDER BY ActionID DESC
""", con);
            cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
            cmd.Parameters.AddWithValue("@RegID", s.RegistrationID);
            cmd.Parameters.AddWithValue("@Conv", conversationId);
            for (var i = 0; i < toolNames.Count; i++)
                cmd.Parameters.AddWithValue("@T" + i, toolNames[i]);
            var o = await cmd.ExecuteScalarAsync(ct);
            if (o is null or DBNull)
                return null;
            id = Convert.ToInt64(o);
        }
        return await GetActionAsync(id, s, ct);
    }

    /// <summary>Marks stale cards Expired (Proposed past ExpiresAt) for this user.</summary>
    public async Task ExpireStaleAsync(SessionSnapshot s, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
UPDATE dbo.AI_Agent_Action SET Status = N'Expired'
WHERE SchoolID = @SchoolID AND RegistrationID = @RegID AND Status = N'Proposed' AND ExpiresAt < SYSDATETIME()
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
        cmd.Parameters.AddWithValue("@RegID", s.RegistrationID);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>A newer card for the same tool in the same conversation replaces the older open one.</summary>
    public async Task SupersedeAsync(SessionSnapshot s, Guid? conversationId, string toolName, long exceptActionId, CancellationToken ct)
    {
        if (conversationId is null)
            return;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
UPDATE dbo.AI_Agent_Action SET Status = N'Cancelled', Error = N'superseded'
WHERE SchoolID = @SchoolID AND RegistrationID = @RegID AND ConversationID = @Conv
  AND ToolName = @Tool AND Status = N'Proposed' AND ActionID <> @Except
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
        cmd.Parameters.AddWithValue("@RegID", s.RegistrationID);
        cmd.Parameters.AddWithValue("@Conv", conversationId.Value);
        cmd.Parameters.AddWithValue("@Tool", toolName);
        cmd.Parameters.AddWithValue("@Except", exceptActionId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> CancelAsync(SessionSnapshot s, long actionId, string reason, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
UPDATE dbo.AI_Agent_Action SET Status = N'Cancelled', Error = @Reason
WHERE ActionID = @ID AND SchoolID = @SchoolID AND RegistrationID = @RegID AND Status = N'Proposed'
""", con);
        cmd.Parameters.AddWithValue("@ID", actionId);
        cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
        cmd.Parameters.AddWithValue("@RegID", s.RegistrationID);
        cmd.Parameters.AddWithValue("@Reason", AiBillingService.Trim(reason, 500));
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    /// <summary>Final state after execution (Executed / Failed).</summary>
    public async Task FinishActionAsync(long actionId, int schoolId, string status, string? resultJson, string? error, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
UPDATE dbo.AI_Agent_Action
SET Status = @Status, ResultJson = @Result, Error = @Error, ExecutedAt = SYSDATETIME()
WHERE ActionID = @ID AND SchoolID = @SchoolID
""", con);
        cmd.Parameters.AddWithValue("@ID", actionId);
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        cmd.Parameters.AddWithValue("@Status", status);
        cmd.Parameters.AddWithValue("@Result", AiDb.Db(resultJson));
        cmd.Parameters.AddWithValue("@Error", AiDb.Db(error is null ? null : AiBillingService.Trim(error, 500)));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ------------------------------------------------------------------ rate limits (per user, Asia/Dhaka day)

    public sealed record UserCounts(int ChatLastMinute, int ChatToday, int DraftsToday, int WritesToday, int RecipientsToday);

    public async Task<UserCounts> GetCountsAsync(SessionSnapshot s, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
SELECT
    (SELECT COUNT(1) FROM dbo.AI_Agent_Message AS m
     INNER JOIN dbo.AI_Agent_Conversation AS c ON c.ConversationID = m.ConversationID
     WHERE c.SchoolID = @SchoolID AND c.RegistrationID = @RegID AND m.Role = N'user'
       AND m.CreatedAt >= DATEADD(MINUTE, -1, SYSDATETIME())) AS ChatMinute,
    (SELECT COUNT(1) FROM dbo.AI_Agent_Message AS m
     INNER JOIN dbo.AI_Agent_Conversation AS c ON c.ConversationID = m.ConversationID
     WHERE c.SchoolID = @SchoolID AND c.RegistrationID = @RegID AND m.Role = N'user'
       AND m.CreatedAt >= @DayStart) AS ChatDay,
    (SELECT COUNT(1) FROM dbo.AI_Agent_Action
     WHERE SchoolID = @SchoolID AND RegistrationID = @RegID AND Kind = N'Write' AND CreatedAt >= @DayStart) AS Drafts,
    (SELECT COUNT(1) FROM dbo.AI_Agent_Action
     WHERE SchoolID = @SchoolID AND RegistrationID = @RegID AND Kind = N'Write'
       AND Status IN (N'Executing', N'Executed') AND CreatedAt >= @DayStart) AS Writes,
    (SELECT ISNULL(SUM(ISNULL(RecipientCount, 0)), 0) FROM dbo.AI_Agent_Action
     WHERE SchoolID = @SchoolID AND RegistrationID = @RegID AND Kind = N'Write'
       AND Status IN (N'Executing', N'Executed') AND CreatedAt >= @DayStart) AS Recipients
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
        cmd.Parameters.AddWithValue("@RegID", s.RegistrationID);
        cmd.Parameters.Add("@DayStart", System.Data.SqlDbType.DateTime2).Value = AiTime.TodayStartServerLocal;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            return new UserCounts(0, 0, 0, 0, 0);
        return new UserCounts(
            AiDb.Int(r, "ChatMinute"), AiDb.Int(r, "ChatDay"), AiDb.Int(r, "Drafts"),
            AiDb.Int(r, "Writes"), AiDb.Int(r, "Recipients"));
    }

    /// <summary>Today's (Dhaka day) action rows of one tool for this user, e.g. OCR extractions.</summary>
    public async Task<int> CountToolTodayAsync(SessionSnapshot s, string toolName, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
SELECT COUNT(1) FROM dbo.AI_Agent_Action
WHERE SchoolID = @SchoolID AND RegistrationID = @RegID AND ToolName = @Tool AND CreatedAt >= @DayStart
""", con);
        cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
        cmd.Parameters.AddWithValue("@RegID", s.RegistrationID);
        cmd.Parameters.AddWithValue("@Tool", toolName);
        cmd.Parameters.Add("@DayStart", System.Data.SqlDbType.DateTime2).Value = AiTime.TodayStartServerLocal;
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct) ?? 0);
    }

    // ------------------------------------------------------------------ audit

    public async Task AuditAsync(string entityType, int? entityId, int? schoolId, string? oldJson, string? newJson, string? reason, int registrationId, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
INSERT INTO dbo.AI_Billing_AuditLog (EntityType, EntityID, SchoolID, OldJson, NewJson, Reason, RegistrationID)
VALUES (@Type, @EntityID, @SchoolID, @Old, @New, @Reason, @RegID)
""", con);
            cmd.Parameters.AddWithValue("@Type", AiBillingService.Trim(entityType, 30));
            cmd.Parameters.AddWithValue("@EntityID", AiDb.Db(entityId));
            cmd.Parameters.AddWithValue("@SchoolID", AiDb.Db(schoolId));
            cmd.Parameters.AddWithValue("@Old", AiDb.Db(oldJson));
            cmd.Parameters.AddWithValue("@New", AiDb.Db(newJson));
            cmd.Parameters.AddWithValue("@Reason", AiDb.Db(reason is null ? null : AiBillingService.Trim(reason, 300)));
            cmd.Parameters.AddWithValue("@RegID", registrationId);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (SqlException)
        {
        }
    }

    /// <summary>Provider says the model id no longer exists: stop routing to it (Authority sees ProviderError).</summary>
    public async Task MarkModelProviderErrorAsync(int modelId, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand(
                "UPDATE dbo.AI_Model SET Status = N'ProviderError', UpdatedAt = SYSDATETIME() WHERE ModelID = @ID AND Status <> N'ProviderError'", con);
            cmd.Parameters.AddWithValue("@ID", modelId);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (SqlException)
        {
        }
    }
}