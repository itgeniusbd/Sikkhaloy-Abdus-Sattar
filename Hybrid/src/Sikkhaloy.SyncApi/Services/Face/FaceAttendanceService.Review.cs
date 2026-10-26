using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face;

public sealed partial class FaceAttendanceService
{
    private const int ReviewCap = 300;

    // ------------------------------------------------------------------ admin: suspicious punches

    /// <summary>Punches the office should look at: state = Pending | Approved | Rejected | All (not None), newest first. state = Clean lists the clean applied punches (audit: most keep no picture).</summary>
    public async Task<FaceReviewPageDto> ListReviewAsync(SessionSnapshot session, string? state, int days, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return new FaceReviewPageDto { SchemaReady = false };

            var wanted = state is FaceReviewStates.Pending or FaceReviewStates.Approved or FaceReviewStates.Rejected or FaceReviewStates.Clean ? state : "All";
            days = Math.Clamp(days, 1, 365);
            var dto = new FaceReviewPageDto { ProofRetentionDays = ProofPolicy.RetentionDays };

            await using (var count = new SqlCommand(
                "SELECT COUNT(*) FROM dbo.Hybrid_Face_Punch WHERE SchoolID = @SchoolID AND ReviewState = N'Pending'", con))
            {
                count.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                dto.PendingCount = Convert.ToInt32(await count.ExecuteScalarAsync(ct));
            }

            await using var cmd = new SqlCommand($"""
SELECT TOP ({ReviewCap}) p.PunchID, p.UserType, p.PersonID,
       CASE WHEN p.UserType = 'S' THEN ISNULL(s.StudentsName, N'') ELSE ISNULL(e.Name, N'') END AS PersonName,
       CASE WHEN p.UserType = 'S' THEN ISNULL(s.ID, N'') ELSE ISNULL(e.Code, N'') END AS PersonCode,
       p.Source, ISNULL(d.Name, N'') AS DeviceName, p.Outcome, p.Reason, p.Flags, p.ReviewState, p.Score, p.Threshold,
       p.DistanceM, p.AccuracyM, p.ServerTime, p.DeviceTime, p.QueueAgeSec, p.Attendance,
       CAST(CASE WHEN p.ImagePath IS NULL THEN 0 ELSE 1 END AS bit), p.IsMock
FROM dbo.Hybrid_Face_Punch AS p
LEFT JOIN dbo.Hybrid_Face_Device AS d ON d.DeviceID = p.DeviceID AND d.SchoolID = p.SchoolID
LEFT JOIN dbo.Student AS s ON p.UserType = 'S' AND s.StudentID = p.PersonID AND s.SchoolID = p.SchoolID
OUTER APPLY (SELECT TOP (1) LTRIM(RTRIM(ISNULL(v.FirstName, N'') + N' ' + ISNULL(v.LastName, N''))) AS Name, ISNULL(v.ID, N'') AS Code
             FROM dbo.VW_Emp_Info AS v WHERE p.UserType = 'T' AND v.EmployeeID = p.PersonID AND v.SchoolID = p.SchoolID) AS e
WHERE p.SchoolID = @SchoolID
  AND ((@State = N'Clean' AND p.ReviewState = N'None' AND p.Outcome = N'Applied')
    OR (@State <> N'Clean' AND p.ReviewState <> N'None' AND (@State = N'All' OR p.ReviewState = @State)))
  AND p.ServerTime >= DATEADD(DAY, -@Days, GETDATE())
ORDER BY CASE WHEN p.ReviewState = N'Pending' THEN 0 ELSE 1 END, p.ServerTime DESC
""", con);
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@State", SqlDbType.NVarChar, 10).Value = wanted;
            cmd.Parameters.Add("@Days", SqlDbType.Int).Value = days;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                dto.Rows.Add(new FaceReviewRowDto
                {
                    PunchID = reader.GetInt64(0),
                    UserType = reader.GetString(1).Trim(),
                    PersonID = reader.GetInt32(2),
                    Name = reader.GetString(3).Trim(),
                    Code = reader.GetString(4).Trim(),
                    Source = reader.GetString(5),
                    DeviceName = reader.GetString(6),
                    Outcome = reader.GetString(7),
                    Reason = reader.IsDBNull(8) ? null : reader.GetString(8),
                    Flags = reader.IsDBNull(9) ? null : reader.GetString(9),
                    ReviewState = reader.GetString(10),
                    Score = reader.IsDBNull(11) ? null : reader.GetDouble(11),
                    Threshold = reader.IsDBNull(12) ? null : reader.GetDouble(12),
                    DistanceM = reader.IsDBNull(13) ? null : reader.GetDouble(13),
                    AccuracyM = reader.IsDBNull(14) ? null : reader.GetDouble(14),
                    ServerTime = reader.GetDateTime(15),
                    DeviceTime = reader.IsDBNull(16) ? null : reader.GetDateTime(16),
                    QueueAgeSec = reader.IsDBNull(17) ? null : reader.GetInt32(17),
                    Attendance = reader.IsDBNull(18) ? null : reader.GetString(18),
                    HasImage = reader.GetBoolean(19),
                    IsMock = reader.GetBoolean(20)
                });
            }
            return dto;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face review list failed.");
            return new FaceReviewPageDto { LoadError = "face.dbError" };
        }
    }

    /// <summary>
    /// Approve: an Applied punch just gets the "Approved" mark; a Rejected one (low score, outside area, ...) is now written into the attendance
    /// at the time it happened (same rules as a live punch, so SMS/late/absent logic still runs; a schedule problem leaves it Pending).
    /// Reject: an Applied punch is taken back out of the attendance row (back to absent / exit removed); the punch stays in the log as Rejected.
    /// </summary>
    public async Task<FaceResult> DecideReviewAsync(SessionSnapshot session, FaceReviewDecision? request, CancellationToken ct)
    {
        if (request is null || request.PunchID <= 0)
            return Fail("face.badRequest");
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return Fail("face.noSchema");

            await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);

            string kind, outcome, reviewState;
            string? reason;
            int personId, recordId;
            DateTime effective;
            await using (var read = new SqlCommand("""
SELECT UserType, PersonID, Outcome, Reason, ReviewState, ISNULL(RecordID, 0), ISNULL(EffectiveTime, ServerTime)
FROM dbo.Hybrid_Face_Punch WITH (UPDLOCK, HOLDLOCK)
WHERE PunchID = @Id AND SchoolID = @SchoolID
""", con, tx))
            {
                read.Parameters.Add("@Id", SqlDbType.BigInt).Value = request.PunchID;
                read.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                await using var reader = await read.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                    return Fail("face.reviewNotFound");
                kind = reader.GetString(0).Trim();
                personId = reader.GetInt32(1);
                outcome = reader.GetString(2);
                reason = reader.IsDBNull(3) ? null : reader.GetString(3);
                reviewState = reader.GetString(4);
                recordId = reader.GetInt32(5);
                effective = reader.GetDateTime(6);
            }
            if (reviewState != FaceReviewStates.Pending)
                return Fail("face.reviewDone");

            string? message = null;
            if (request.Approve && outcome == OutcomeRejected)
            {
                var applied = await ApplyAttendanceAsync(con, tx, session.SchoolID, kind, personId, effective, ct);
                if (applied.Outcome == OutcomeRejected)
                    return Fail("face.reviewCannotApply", applied.Reason ?? "BadRequest");
                if (applied.Outcome == OutcomeApplied)
                {
                    await using var upd = new SqlCommand("""
UPDATE dbo.Hybrid_Face_Punch
SET Outcome = N'Applied', Reason = @Reason, Attendance = @Att, RecordID = @Rec, ReviewState = N'Approved', ReviewedBy = @By, ReviewedAt = GETDATE()
WHERE PunchID = @Id AND SchoolID = @SchoolID AND ReviewState = N'Pending'
""", con, tx);
                    upd.Parameters.Add("@Reason", SqlDbType.NVarChar, 60).Value = applied.Reason ?? "OK";
                    upd.Parameters.Add("@Att", SqlDbType.NVarChar, 20).Value = (object?)applied.Status ?? DBNull.Value;
                    upd.Parameters.Add("@Rec", SqlDbType.Int).Value = applied.RecordId;
                    upd.Parameters.Add("@By", SqlDbType.NVarChar, 100).Value = Clip(session.UserName);
                    upd.Parameters.Add("@Id", SqlDbType.BigInt).Value = request.PunchID;
                    upd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                    await upd.ExecuteNonQueryAsync(ct);
                    await tx.CommitAsync(ct);
                    Notifier.Enqueue(applied.Notice);   // an approved punch is told to the family like a live one (the SMS window still applies)
                    return new FaceResult { Succeeded = true, Message = "face.rv.applied", Id = request.PunchID };
                }
                // Duplicate: the person already has attendance for that day - just mark the punch as approved
                message = "face.rv.dupApproved";
            }
            else if (!request.Approve && outcome == OutcomeApplied)
            {
                await RevertAttendanceAsync(con, tx, kind, recordId, exitPunch: reason == "Exit", ct);
                message = "face.rv.reverted";
            }

            await using (var mark = new SqlCommand("""
UPDATE dbo.Hybrid_Face_Punch
SET ReviewState = @State, ReviewedBy = @By, ReviewedAt = GETDATE()
WHERE PunchID = @Id AND SchoolID = @SchoolID AND ReviewState = N'Pending'
""", con, tx))
            {
                mark.Parameters.Add("@State", SqlDbType.NVarChar, 10).Value = request.Approve ? FaceReviewStates.Approved : FaceReviewStates.Rejected;
                mark.Parameters.Add("@By", SqlDbType.NVarChar, 100).Value = Clip(session.UserName);
                mark.Parameters.Add("@Id", SqlDbType.BigInt).Value = request.PunchID;
                mark.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                if (await mark.ExecuteNonQueryAsync(ct) == 0)
                    return Fail("face.reviewDone");
            }
            await tx.CommitAsync(ct);
            return new FaceResult { Succeeded = true, Message = message ?? (request.Approve ? "face.rv.approved" : "face.rv.rejected"), Id = request.PunchID };
        }
        catch (SqlException ex)
        {
            _log.LogError(ex, "Face review decision failed for school {School}.", session.SchoolID);
            return Fail("face.dbError");
        }
    }

    private static string Clip(string? value) => (value ?? "").Trim() is { Length: > 100 } text ? text[..100] : (value ?? "").Trim();

    /// <summary>The stored face crop of one punch (never a public URL: only through the admin API).</summary>
    public async Task<FaceProofDto> GetProofAsync(SessionSnapshot session, long punchId, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("SELECT ImagePath FROM dbo.Hybrid_Face_Punch WHERE PunchID = @Id AND SchoolID = @SchoolID", con);
            cmd.Parameters.Add("@Id", SqlDbType.BigInt).Value = punchId;
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            if (await cmd.ExecuteScalarAsync(ct) is not string relative || relative.Length == 0)
                return new FaceProofDto { Error = "face.noPhoto" };

            var full = FaceStorage.ResolveProof(ProofRoot, relative);
            if (full is null)
                return new FaceProofDto { Error = "face.noPhoto" };
            try
            {
                if (!File.Exists(full))
                    return new FaceProofDto { Error = "face.proofGone" };      // deleted by the retention clean-up (or by hand)
                return new FaceProofDto { Jpeg = Convert.ToBase64String(await File.ReadAllBytesAsync(full, ct)) };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Face proof file could not be read.");
                return new FaceProofDto { Error = "face.proofGone" };
            }
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face proof read failed.");
            return new FaceProofDto { Error = "face.dbError" };
        }
    }
}
