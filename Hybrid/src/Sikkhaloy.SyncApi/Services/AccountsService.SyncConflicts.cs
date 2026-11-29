using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Accounts;
using Sikkhaloy.Shared.Auth;

namespace Sikkhaloy.SyncApi.Services;

/// <summary>
/// Offline (desktop outbox) fee collections the server refused: recorded in dbo.Hybrid_Sync_Conflict so the money
/// taken offline is never silently lost, listed on the Sync Conflicts page and resolved there
/// (advance = apply to the student's next unpaid pay orders, refunded, or discard). Needs
/// Database\Sync_Conflict_Migration.sql; without it collection still works, conflicts are just not stored.
/// </summary>
public sealed partial class AccountsService
{
    private static readonly JsonSerializerOptions ConflictJson = new() { PropertyNameCaseInsensitive = true };

    internal sealed class SyncSchema
    {
        /// <summary>Income_MoneyReceipt.Offline_Ref / Offline_CollectedAt / Client_Op_Id exist.</summary>
        public bool ReceiptColumns { get; init; }
        /// <summary>dbo.Hybrid_Sync_Conflict exists.</summary>
        public bool ConflictTable { get; init; }
        public bool Ready => ReceiptColumns && ConflictTable;
    }

    private static SyncSchema? _syncSchema;
    private static DateTime _syncSchemaUtc;

    /// <summary>Cached check of the migration (re-checked every 2 minutes until it is complete).</summary>
    internal static async Task<SyncSchema> GetSyncSchemaAsync(SqlConnection con, CancellationToken ct, SqlTransaction? tx = null)
    {
        var cached = _syncSchema;
        if (cached is not null && (cached.Ready || DateTime.UtcNow - _syncSchemaUtc < TimeSpan.FromMinutes(2)))
            return cached;
        await using var cmd = new SqlCommand("""
SELECT CASE WHEN COL_LENGTH(N'dbo.Income_MoneyReceipt', N'Client_Op_Id') IS NOT NULL
             AND COL_LENGTH(N'dbo.Income_MoneyReceipt', N'Offline_Ref') IS NOT NULL
             AND COL_LENGTH(N'dbo.Income_MoneyReceipt', N'Offline_CollectedAt') IS NOT NULL THEN 1 ELSE 0 END,
       CASE WHEN OBJECT_ID(N'dbo.Hybrid_Sync_Conflict', N'U') IS NOT NULL THEN 1 ELSE 0 END
""", con, tx);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var schema = new SyncSchema();
        if (await r.ReadAsync(ct))
            schema = new SyncSchema { ReceiptColumns = ToInt(r[0]) == 1, ConflictTable = ToInt(r[1]) == 1 };
        _syncSchema = schema;
        _syncSchemaUtc = DateTime.UtcNow;
        return schema;
    }

    /// <summary>
    /// Stores (or refreshes) a refused queued collection. Keyed by the desktop's ClientOpId (one row per offline
    /// receipt, retries only bump Attempts / Last_Seen_At); old requests without it are keyed by a hash of the body.
    /// Runs on its own connection after the collection transaction was rolled back. Returns the ConflictID (0 = not stored).
    /// </summary>
    public async Task<int> RecordSyncConflictAsync(
        SessionSnapshot session, string url, CollectPaymentRequest? request, AccountsResult result, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var schema = await GetSyncSchemaAsync(con, ct);
            if (!schema.ConflictTable)
                return 0;

            var json = request is null ? "{}" : JsonSerializer.Serialize(request, ConflictJson);
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{session.RegistrationID}|{url}|{json}"));
            var op = request?.ClientOpId is { } g && g != Guid.Empty ? g : (Guid?)null;
            var amount = request?.Items.Where(x => x.PaidAmount > 0).Sum(x => x.PaidAmount) ?? 0m;
            var offRef = string.IsNullOrWhiteSpace(request?.OfflineRef) ? null : request!.OfflineRef!.Trim();
            if (offRef is { Length: > 50 }) offRef = offRef[..50];
            var detail = result.Detail ?? result.Error;
            if (detail is { Length: > 400 }) detail = detail[..400];

            await using var cmd = new SqlCommand("""
SET XACT_ABORT ON;
BEGIN TRAN;
DECLARE @Id int;
IF @Op IS NOT NULL
    SELECT @Id = ConflictID FROM dbo.Hybrid_Sync_Conflict WITH (UPDLOCK, HOLDLOCK)
    WHERE SchoolID = @SchoolID AND Client_Op_Id = @Op;
ELSE
    SELECT TOP (1) @Id = ConflictID FROM dbo.Hybrid_Sync_Conflict WITH (UPDLOCK, HOLDLOCK)
    WHERE SchoolID = @SchoolID AND Client_Op_Id IS NULL AND Request_Hash = @Hash
    ORDER BY ConflictID DESC;
IF @Id IS NULL
BEGIN
    INSERT INTO dbo.Hybrid_Sync_Conflict
        (SchoolID, RegistrationID, EducationYearID, StudentID, StudentClassID, AccountID, Amount, Kind, Url,
         Request_Json, Request_Hash, Reason_Code, Reason_Detail, Offline_Ref, Client_Op_Id, Collected_At,
         Created_At, Last_Seen_At, Attempts, Status)
    VALUES
        (@SchoolID, @RegID, @YearID, @StudentID, @StudentClassID, @AccountID, @Amount, N'collect', @Url,
         @Json, @Hash, @Code, @Detail, @OffRef, @Op, @CollectedAt,
         GETDATE(), GETDATE(), 1, N'Open');
    SET @Id = CAST(SCOPE_IDENTITY() AS int);
END
ELSE
    UPDATE dbo.Hybrid_Sync_Conflict
    SET Last_Seen_At = GETDATE(), Attempts = Attempts + 1,
        Reason_Code = CASE WHEN Status = N'Open' THEN @Code ELSE Reason_Code END,
        Reason_Detail = CASE WHEN Status = N'Open' THEN @Detail ELSE Reason_Detail END
    WHERE ConflictID = @Id;
COMMIT;
SELECT @Id;
""", con) { CommandTimeout = 20 };
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@RegID", session.RegistrationID);
            cmd.Parameters.AddWithValue("@YearID", request?.EducationYearID > 0 ? request.EducationYearID : session.EducationYearID);
            cmd.Parameters.AddWithValue("@StudentID", request?.StudentID ?? 0);
            cmd.Parameters.AddWithValue("@StudentClassID", request?.StudentClassID ?? 0);
            cmd.Parameters.AddWithValue("@AccountID", request?.AccountID ?? 0);
            cmd.Parameters.Add("@Amount", SqlDbType.Decimal).Value = amount;
            cmd.Parameters["@Amount"].Precision = 18;
            cmd.Parameters["@Amount"].Scale = 2;
            cmd.Parameters.Add("@Url", SqlDbType.NVarChar, 200).Value = url;
            cmd.Parameters.Add("@Json", SqlDbType.NVarChar, -1).Value = json;
            cmd.Parameters.Add("@Hash", SqlDbType.VarBinary, 32).Value = hash;
            cmd.Parameters.Add("@Code", SqlDbType.NVarChar, 50).Value = (object?)result.Code ?? DBNull.Value;
            cmd.Parameters.Add("@Detail", SqlDbType.NVarChar, 400).Value = (object?)detail ?? DBNull.Value;
            cmd.Parameters.Add("@OffRef", SqlDbType.NVarChar, 50).Value = (object?)offRef ?? DBNull.Value;
            cmd.Parameters.Add("@Op", SqlDbType.UniqueIdentifier).Value = (object?)op ?? DBNull.Value;
            cmd.Parameters.Add("@CollectedAt", SqlDbType.DateTime).Value =
                SqlSafeDate(request?.OfflineCollectedAt) ?? (object)DBNull.Value;
            return ToInt(await cmd.ExecuteScalarAsync(ct) ?? 0);
        }
        catch
        {
            // never turn a refusal into a 500: the desktop keeps the item marked as conflict either way
            return 0;
        }
    }

    public async Task<int> CountOpenSyncConflictsAsync(SessionSnapshot session, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var schema = await GetSyncSchemaAsync(con, ct);
        if (!schema.ConflictTable)
            return 0;
        await using var cmd = new SqlCommand(
            "SELECT COUNT(*) FROM dbo.Hybrid_Sync_Conflict WHERE SchoolID = @SchoolID AND Status = N'Open'", con);
        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
        return ToInt(await cmd.ExecuteScalarAsync(ct) ?? 0);
    }

    public async Task<SyncConflictListDto> ListSyncConflictsAsync(SessionSnapshot session, bool all, CancellationToken ct)
    {
        var dto = new SyncConflictListDto();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var schema = await GetSyncSchemaAsync(con, ct);
        dto.SchemaReady = schema.Ready;
        if (!schema.ConflictTable)
            return dto;

        var jsonById = new Dictionary<int, string>();
        await using (var cmd = new SqlCommand("""
SELECT TOP (500)
       c.ConflictID, c.Status, c.Reason_Code, c.Reason_Detail, c.StudentID, c.StudentClassID, c.AccountID,
       c.Amount, c.RegistrationID, c.Offline_Ref, c.Client_Op_Id, c.Collected_At, c.Created_At, c.Last_Seen_At,
       c.Attempts, c.Resolved_At, c.Resolution_Note, c.Request_Json,
       s.ID AS StudentCode, s.StudentsName, cl.Class, sc.RollNo, a.AccountName,
       CAST(rc.MoneyReceipt_SN AS nvarchar(20)) AS ResolvedReceiptNo,
       cn.Name AS CollectorName, cr.UserName AS CollectorUser,
       rn.Name AS ResolverName
FROM dbo.Hybrid_Sync_Conflict AS c
LEFT JOIN dbo.Student AS s ON s.StudentID = c.StudentID
LEFT JOIN dbo.StudentsClass AS sc ON sc.StudentClassID = c.StudentClassID
LEFT JOIN dbo.CreateClass AS cl ON cl.ClassID = sc.ClassID
LEFT JOIN dbo.Account AS a ON a.AccountID = c.AccountID
LEFT JOIN dbo.Income_MoneyReceipt AS rc ON rc.MoneyReceiptID = c.Resolved_ReceiptID
LEFT JOIN dbo.Registration AS cr ON cr.RegistrationID = c.RegistrationID
OUTER APPLY (SELECT TOP (1) x.Name FROM (
    SELECT 1 AS o, LTRIM(RTRIM(CONCAT(ad.FirstName, N' ', ad.LastName))) AS Name FROM dbo.Admin AS ad WHERE ad.RegistrationID = c.RegistrationID
    UNION ALL SELECT 2, LTRIM(RTRIM(CONCAT(t.FirstName, N' ', t.LastName))) FROM dbo.Teacher AS t WHERE t.RegistrationID = c.RegistrationID
    UNION ALL SELECT 3, cr.UserName WHERE cr.UserName IS NOT NULL) AS x
    WHERE NULLIF(x.Name, N'') IS NOT NULL ORDER BY x.o) AS cn
OUTER APPLY (SELECT TOP (1) x.Name FROM (
    SELECT 1 AS o, LTRIM(RTRIM(CONCAT(ad.FirstName, N' ', ad.LastName))) AS Name FROM dbo.Admin AS ad WHERE ad.RegistrationID = c.Resolved_By
    UNION ALL SELECT 2, LTRIM(RTRIM(CONCAT(t.FirstName, N' ', t.LastName))) FROM dbo.Teacher AS t WHERE t.RegistrationID = c.Resolved_By
    UNION ALL SELECT 3, rr.UserName FROM dbo.Registration AS rr WHERE rr.RegistrationID = c.Resolved_By) AS x
    WHERE NULLIF(x.Name, N'') IS NOT NULL ORDER BY x.o) AS rn
WHERE c.SchoolID = @SchoolID AND (@All = 1 OR c.Status = N'Open')
ORDER BY CASE WHEN c.Status = N'Open' THEN 0 ELSE 1 END, c.Created_At DESC;
SELECT COUNT(*) FROM dbo.Hybrid_Sync_Conflict WHERE SchoolID = @SchoolID AND Status = N'Open';
""", con) { CommandTimeout = 30 })
        {
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            cmd.Parameters.AddWithValue("@All", all ? 1 : 0);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var row = new SyncConflictDto
                {
                    ConflictID = ToInt(r["ConflictID"]),
                    Status = r["Status"]?.ToString() ?? SyncConflictStatus.Open,
                    ReasonCode = NullString(r["Reason_Code"]),
                    ReasonDetail = NullString(r["Reason_Detail"]),
                    StudentID = ToInt(r["StudentID"]),
                    StudentCode = NullString(r["StudentCode"]),
                    StudentName = NullString(r["StudentsName"]),
                    ClassName = NullString(r["Class"]),
                    RollNo = NullString(r["RollNo"]),
                    Amount = ToDec(r["Amount"]),
                    AccountID = ToInt(r["AccountID"]),
                    AccountName = NullString(r["AccountName"]),
                    CollectorRegID = ToInt(r["RegistrationID"]),
                    CollectorName = NullString(r["CollectorName"]),
                    CollectorUser = NullString(r["CollectorUser"]),
                    OfflineRef = NullString(r["Offline_Ref"]),
                    ClientOpId = r["Client_Op_Id"] is Guid g ? g : null,
                    CollectedAt = r["Collected_At"] is DateTime at ? at : null,
                    CreatedAt = r["Created_At"] is DateTime cr ? cr : DateTime.MinValue,
                    LastSeenAt = r["Last_Seen_At"] is DateTime ls ? ls : null,
                    Attempts = ToInt(r["Attempts"]),
                    ResolvedAt = r["Resolved_At"] is DateTime ra ? ra : null,
                    ResolutionNote = NullString(r["Resolution_Note"]),
                    ResolvedReceiptNo = NullString(r["ResolvedReceiptNo"]),
                    ResolvedByName = NullString(r["ResolverName"])
                };
                jsonById[row.ConflictID] = r["Request_Json"]?.ToString() ?? "";
                dto.Rows.Add(row);
            }
            if (await r.NextResultAsync(ct) && await r.ReadAsync(ct))
                dto.OpenCount = ToInt(r[0]);
        }

        // pay order lines of each refused receipt (from the stored request)
        var lines = new Dictionary<int, List<CollectPaymentItem>>();
        foreach (var row in dto.Rows)
        {
            var req = ParseCollect(jsonById.GetValueOrDefault(row.ConflictID));
            if (req is not null)
                lines[row.ConflictID] = req.Items.Where(x => x.PayOrderID > 0 && x.PaidAmount > 0).ToList();
        }
        var ids = lines.Values.SelectMany(x => x).Select(x => x.PayOrderID).Distinct().Take(1000).ToList();
        var info = new Dictionary<int, (string Role, string PayFor)>();
        if (ids.Count > 0)
        {
            await using var cmd = new SqlCommand
            {
                Connection = con,
                CommandText = $"""
SELECT po.PayOrderID, ISNULL(r.Role, N'') AS Role, ISNULL(po.PayFor, N'') AS PayFor
FROM dbo.Income_PayOrder AS po
LEFT JOIN dbo.Income_Roles AS r ON r.RoleID = po.RoleID
WHERE po.SchoolID = @SchoolID AND po.PayOrderID IN ({string.Join(",", ids)})
"""
            };
            cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                info[ToInt(r[0])] = (r[1]?.ToString() ?? "", r[2]?.ToString() ?? "");
        }
        foreach (var row in dto.Rows)
        {
            if (!lines.TryGetValue(row.ConflictID, out var items))
                continue;
            row.Items = items.Select(x => new SyncConflictItemDto
            {
                PayOrderID = x.PayOrderID,
                Amount = x.PaidAmount,
                Role = info.TryGetValue(x.PayOrderID, out var i) ? i.Role : null,
                PayFor = info.TryGetValue(x.PayOrderID, out var j) ? j.PayFor : null
            }).ToList();
        }
        return dto;
    }

    private static CollectPaymentRequest? ParseCollect(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try { return JsonSerializer.Deserialize<CollectPaymentRequest>(json, ConflictJson); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Resolve one open conflict. advance: the refused amount is applied to the student's next unpaid pay orders
    /// (oldest end date first) as a normal receipt for the ORIGINAL collector (same Client_Op_Id / offline ref /
    /// collected-at), cash only through the payment rows, all in one transaction with the conflict update.
    /// refunded / discard: no money moves, only the decision + note + who/when is stored.
    /// </summary>
    public async Task<AccountsResult> ResolveSyncConflictAsync(
        SessionSnapshot session, int id, ResolveSyncConflictRequest? request, CancellationToken ct)
    {
        var action = (request?.Action ?? "").Trim().ToLowerInvariant();
        var status = action switch
        {
            "advance" => SyncConflictStatus.Advance,
            "refunded" or "refund" => SyncConflictStatus.Refunded,
            "discard" or "discarded" => SyncConflictStatus.Discarded,
            _ => null
        };
        if (status is null || id <= 0)
            return Fail("sc.badAction", CollectCodes.Invalid);
        var note = (request?.Note ?? "").Trim();
        if (note.Length > 500) note = note[..500];
        if (status != SyncConflictStatus.Advance && note.Length == 0)
            return Fail("sc.needNote", CollectCodes.Invalid);

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var schema = await GetSyncSchemaAsync(con, ct);
        if (!schema.Ready)
            return Fail("sc.noSchema", CollectCodes.Invalid);
        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);
        try
        {
            await SetCollectOptionsAsync(con, tx, ct);
            int regId, yearId, studentId, studentClassId, accountId;
            string? json, offRef, rowStatus;
            Guid? op;
            DateTime? collectedAt;
            await using (var load = new SqlCommand("""
SELECT RegistrationID, EducationYearID, StudentID, StudentClassID, AccountID, Request_Json, Offline_Ref,
       Client_Op_Id, Collected_At, Status
FROM dbo.Hybrid_Sync_Conflict WITH (UPDLOCK, HOLDLOCK)
WHERE ConflictID = @Id AND SchoolID = @SchoolID
""", con, tx))
            {
                load.Parameters.AddWithValue("@Id", id);
                load.Parameters.AddWithValue("@SchoolID", session.SchoolID);
                await using var r = await load.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                {
                    await r.CloseAsync();
                    await tx.RollbackAsync(ct);
                    return Fail("sc.notFound", CollectCodes.Invalid);
                }
                regId = ToInt(r["RegistrationID"]);
                yearId = ToInt(r["EducationYearID"]);
                studentId = ToInt(r["StudentID"]);
                studentClassId = ToInt(r["StudentClassID"]);
                accountId = ToInt(r["AccountID"]);
                json = r["Request_Json"]?.ToString();
                offRef = NullString(r["Offline_Ref"]);
                op = r["Client_Op_Id"] is Guid g ? g : null;
                collectedAt = r["Collected_At"] is DateTime at ? at : null;
                rowStatus = r["Status"]?.ToString();
            }
            if (!string.Equals(rowStatus, SyncConflictStatus.Open, StringComparison.OrdinalIgnoreCase))
            {
                await tx.RollbackAsync(ct);
                return Fail("sc.alreadyResolved", CollectCodes.AlreadyPaid);
            }

            int? receiptId = null;
            string? receiptNo = null;
            if (status == SyncConflictStatus.Advance)
            {
                var original = ParseCollect(json);
                var amount = original?.Items.Where(x => x.PaidAmount > 0).Sum(x => x.PaidAmount) ?? 0m;
                if (amount <= 0 || studentId <= 0)
                {
                    await tx.RollbackAsync(ct);
                    return Fail("sc.noAmount", CollectCodes.Invalid);
                }

                var unpaid = await LoadAdvanceTargetsAsync(con, tx, session.SchoolID, studentId, ct);
                var items = new List<CollectPaymentItem>();
                var left = amount;
                foreach (var (payOrderId, due) in unpaid)
                {
                    if (left <= 0) break;
                    var take = Math.Min(left, due);
                    items.Add(new CollectPaymentItem { PayOrderID = payOrderId, PaidAmount = take });
                    left -= take;
                }
                if (left > 0)
                {
                    await tx.RollbackAsync(ct);
                    var available = amount - left;
                    return Fail("sc.notEnoughDue", CollectCodes.OverDue,
                        $"{available:0.##}|{amount:0.##}");
                }

                var collect = new CollectPaymentRequest
                {
                    StudentID = studentId,
                    StudentClassID = studentClassId,
                    EducationYearID = yearId,
                    AccountID = request!.AccountID > 0 ? request.AccountID : accountId,
                    ClientOpId = op,
                    OfflineRef = offRef,
                    OfflineCollectedAt = collectedAt,
                    Items = items
                };
                var invalid = ValidateCollect(collect, out var paidDate, out var valid);
                if (invalid is not null)
                {
                    await tx.RollbackAsync(ct);
                    return invalid;
                }
                var outcome = await CollectCoreAsync(con, tx, schema, session.SchoolID,
                    regId > 0 ? regId : session.RegistrationID,
                    yearId > 0 ? yearId : session.EducationYearID,
                    collect, valid, paidDate, ct);
                if (!outcome.Result.Succeeded)
                {
                    await tx.RollbackAsync(ct);
                    return outcome.Result;
                }
                receiptId = outcome.Result.Id;
                receiptNo = outcome.Result.ReceiptNo;
                if (outcome.Result.Duplicate && note.Length == 0)
                    note = "already saved earlier";
            }

            await using (var upd = new SqlCommand("""
UPDATE dbo.Hybrid_Sync_Conflict
SET Status = @Status, Resolved_By = @By, Resolved_At = GETDATE(), Resolution_Note = @Note, Resolved_ReceiptID = @MID
WHERE ConflictID = @Id AND SchoolID = @SchoolID AND Status = N'Open'
""", con, tx))
            {
                upd.Parameters.AddWithValue("@Status", status);
                upd.Parameters.AddWithValue("@By", session.RegistrationID);
                upd.Parameters.Add("@Note", SqlDbType.NVarChar, 500).Value = note.Length == 0 ? DBNull.Value : (object)note;
                upd.Parameters.Add("@MID", SqlDbType.Int).Value = (object?)receiptId ?? DBNull.Value;
                upd.Parameters.AddWithValue("@Id", id);
                upd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
                if (await upd.ExecuteNonQueryAsync(ct) != 1)
                {
                    await tx.RollbackAsync(ct);
                    return Fail("sc.alreadyResolved", CollectCodes.AlreadyPaid);
                }
            }
            await tx.CommitAsync(ct);
            return new AccountsResult { Succeeded = true, Id = receiptId ?? 0, ReceiptNo = receiptNo, Saved = 1 };
        }
        catch (Exception ex)
        {
            try { await tx.RollbackAsync(ct); } catch { }
            return new AccountsResult { Error = string.IsNullOrWhiteSpace(ex.Message) ? "acc.failed" : ex.Message, Code = CollectCodes.Error };
        }
    }

    /// <summary>The student's unpaid fee pay orders (not inventory), oldest end date first, with their due now.</summary>
    private static async Task<List<(int PayOrderId, decimal Due)>> LoadAdvanceTargetsAsync(
        SqlConnection con, SqlTransaction tx, int schoolId, int studentId, CancellationToken ct)
    {
        var list = new List<(int, decimal)>();
        await using var cmd = new SqlCommand("""
SELECT po.PayOrderID, po.Amount, po.LateFee, po.Discount, po.LateFee_Discount, po.PaidAmount, po.EndDate,
       ISNULL(r.Role, N'') AS Role
FROM dbo.Income_PayOrder AS po WITH (UPDLOCK)
LEFT JOIN dbo.Income_Roles AS r ON r.RoleID = po.RoleID
WHERE po.SchoolID = @SchoolID AND po.StudentID = @StudentID AND po.Status = N'Due'
ORDER BY po.EndDate, po.PayOrderID
""", con, tx);
        cmd.Parameters.AddWithValue("@SchoolID", schoolId);
        cmd.Parameters.AddWithValue("@StudentID", studentId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            if (string.Equals(r["Role"]?.ToString(), InventoryService.SaleCategory, StringComparison.OrdinalIgnoreCase))
                continue;
            var due = DueOf(ToDec(r["Amount"]), ToDec(r["LateFee"]), ToDec(r["Discount"]),
                ToDec(r["LateFee_Discount"]), ToDec(r["PaidAmount"]), Convert.ToDateTime(r["EndDate"]).Date);
            if (due > 0)
                list.Add((ToInt(r["PayOrderID"]), due));
        }
        return list;
    }

    /// <summary>What happened on the server to the desktop's refused receipts (so it can clear its local copies).</summary>
    public async Task<List<SyncConflictStateDto>> SyncConflictStatesAsync(
        SessionSnapshot session, IReadOnlyList<Guid>? ops, CancellationToken ct)
    {
        var list = new List<SyncConflictStateDto>();
        var keys = (ops ?? []).Where(x => x != Guid.Empty).Distinct().Take(200).ToList();
        if (keys.Count == 0)
            return list;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var schema = await GetSyncSchemaAsync(con, ct);
        if (!schema.Ready)
            return list;
        var names = keys.Select((_, i) => "@o" + i).ToList();
        await using var cmd = new SqlCommand
        {
            Connection = con,
            CommandText = $"""
SELECT c.Client_Op_Id, c.Status, CAST(rc.MoneyReceipt_SN AS nvarchar(20))
FROM dbo.Hybrid_Sync_Conflict AS c
LEFT JOIN dbo.Income_MoneyReceipt AS rc ON rc.MoneyReceiptID = c.Resolved_ReceiptID
WHERE c.SchoolID = @SchoolID AND c.Client_Op_Id IN ({string.Join(",", names)});
SELECT mr.Client_Op_Id, N'Saved', CAST(mr.MoneyReceipt_SN AS nvarchar(20))
FROM dbo.Income_MoneyReceipt AS mr
WHERE mr.SchoolID = @SchoolID AND mr.Client_Op_Id IN ({string.Join(",", names)});
"""
        };
        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
        for (var i = 0; i < keys.Count; i++)
            cmd.Parameters.Add(names[i], SqlDbType.UniqueIdentifier).Value = keys[i];
        var byOp = new Dictionary<Guid, SyncConflictStateDto>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        do
        {
            while (await r.ReadAsync(ct))
            {
                if (r[0] is not Guid g)
                    continue;
                // a saved receipt wins over the conflict row
                byOp[g] = new SyncConflictStateDto { ClientOpId = g, Status = r[1]?.ToString() ?? "", ReceiptNo = NullString(r[2]) };
            }
        } while (await r.NextResultAsync(ct));
        list.AddRange(byOp.Values);
        return list;
    }
}
