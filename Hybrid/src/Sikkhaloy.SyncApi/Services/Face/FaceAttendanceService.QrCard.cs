using System.Data;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>
/// Cancelling ONE person's QR card (Qr_Card_Cancel_Migration.sql, dbo.Hybrid_Qr_Card). Each cancel raises that person's Revision;
/// the card text then carries "{school version}R{revision}", so only that person's printed card stops working. No row = revision 0
/// = the card text of before ("1"), so every card printed until now stays valid. Without the table everything behaves as before.
/// </summary>
public sealed partial class FaceAttendanceService
{
    private const int QrCardSearchCap = 20;
    private const int QrCancelledListCap = 30;

    private static async Task<bool> QrCardSchemaReadyAsync(SqlConnection con, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID(N'dbo.Hybrid_Qr_Card', N'U') IS NULL THEN 0 ELSE 1 END", con);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
    }

    /// <summary>The person's card revision (0 = never cancelled, or the table is not there yet).</summary>
    internal static async Task<int> QrRevisionAsync(SqlConnection con, int schoolId, string kind, int personId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
IF OBJECT_ID(N'dbo.Hybrid_Qr_Card', N'U') IS NULL
    SELECT 0;
ELSE
    SELECT ISNULL((SELECT Revision FROM dbo.Hybrid_Qr_Card WHERE SchoolID = @SchoolID AND UserType = @Kind AND PersonID = @Id), 0);
""", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Kind", SqlDbType.NVarChar, 1).Value = kind;
        cmd.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    /// <summary>Every revision of the school ("S:12" -> 2) for printing the current card of each person.</summary>
    internal static async Task<Dictionary<string, int>> LoadQrRevisionsAsync(SqlConnection con, int schoolId, CancellationToken ct)
    {
        var map = new Dictionary<string, int>();
        if (!await QrCardSchemaReadyAsync(con, ct))
            return map;
        await using var cmd = new SqlCommand("SELECT UserType, PersonID, Revision FROM dbo.Hybrid_Qr_Card WHERE SchoolID = @SchoolID AND Revision > 0", con);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            map[reader.GetString(0) + ":" + reader.GetInt32(1)] = reader.GetInt32(2);
        return map;
    }

    /// <summary>QR settings page: people by ID / name with their current card version, and the latest cancelled cards.</summary>
    public async Task<QrCardSearchDto> SearchQrCardsAsync(SessionSnapshot session, string? query, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var qr = await LoadQrAsync(con, session.SchoolID, ct);
            if (qr is null)
                return new QrCardSearchDto { Error = "face.noSchema" };
            var dto = new QrCardSearchDto { SchemaReady = await QrCardSchemaReadyAsync(con, ct) };
            var rows = new Dictionary<string, (int Rev, DateTime? At, string? By)>();
            if (dto.SchemaReady)
            {
                await using var cmd = new SqlCommand(
                    "SELECT UserType, PersonID, Revision, CancelledAt, CancelledBy FROM dbo.Hybrid_Qr_Card WHERE SchoolID = @SchoolID", con);
                cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    rows[reader.GetString(0) + ":" + reader.GetInt32(1)] = (reader.GetInt32(2), reader.IsDBNull(3) ? null : reader.GetDateTime(3), reader.IsDBNull(4) ? null : reader.GetString(4));
            }
            QrCardStateDto State(QrPersonDto p)
            {
                var r = rows.GetValueOrDefault(p.UserType + ":" + p.PersonID);
                return new QrCardStateDto
                {
                    UserType = p.UserType, PersonID = p.PersonID, Code = p.Code, Name = p.Name, Info = p.Info,
                    Revision = r.Rev, Version = QrVersionText(qr.CardVersion, r.Rev), CancelledAt = r.At, CancelledBy = r.By
                };
            }
            var year = session.EducationYearID > 0 ? session.EducationYearID : await CurrentYearAsync(con, null, session.SchoolID, ct);
            var q = (query ?? "").Trim();
            if (q.Length > 0)
            {
                var found = await LoadQrPeopleAsync(con, session.SchoolID, year, null, 0, q, false, QrCardSearchCap, ct);
                dto.People.AddRange(found.Take(QrCardSearchCap * 2).Select(State));
            }
            var cancelled = rows.Where(x => x.Value.Rev > 0).OrderByDescending(x => x.Value.At).Take(QrCancelledListCap).Select(x => x.Key).ToHashSet();
            if (cancelled.Count > 0)
            {
                var everyone = await LoadQrPeopleAsync(con, session.SchoolID, year, null, 0, null, false, 0, ct);
                dto.Cancelled.AddRange(everyone.Where(p => cancelled.Contains(p.UserType + ":" + p.PersonID)).Select(State)
                    .OrderByDescending(x => x.CancelledAt));
            }
            return dto;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "QR card search failed.");
            return new QrCardSearchDto { Error = "face.dbError" };
        }
    }

    /// <summary>Cancels one person's card: Revision + 1, so only the card printed before stops working. Id = the new revision.</summary>
    public async Task<FaceResult> CancelQrCardAsync(SessionSnapshot session, QrCardCancelRequest? request, CancellationToken ct)
    {
        if (request is null || request.PersonID <= 0 || !FaceKinds.IsValid(request.UserType))
            return Fail("face.badRequest");
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (await LoadQrAsync(con, session.SchoolID, ct) is null || !await QrCardSchemaReadyAsync(con, ct))
                return Fail("face.noSchema");
            await using var cmd = new SqlCommand("""
SET XACT_ABORT ON;
BEGIN TRAN;
UPDATE dbo.Hybrid_Qr_Card WITH (UPDLOCK, HOLDLOCK)
SET Revision = Revision + 1, CancelledAt = GETDATE(), CancelledBy = @By
WHERE SchoolID = @SchoolID AND UserType = @Kind AND PersonID = @Id;
IF @@ROWCOUNT = 0
    INSERT INTO dbo.Hybrid_Qr_Card (SchoolID, UserType, PersonID, Revision, CancelledAt, CancelledBy) VALUES (@SchoolID, @Kind, @Id, 1, GETDATE(), @By);
SELECT Revision FROM dbo.Hybrid_Qr_Card WHERE SchoolID = @SchoolID AND UserType = @Kind AND PersonID = @Id;
COMMIT;
""", con);
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            cmd.Parameters.Add("@Kind", SqlDbType.NVarChar, 1).Value = request.UserType;
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = request.PersonID;
            cmd.Parameters.Add("@By", SqlDbType.NVarChar, 128).Value = Trunc(session.UserName, 128);
            var revision = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
            return new FaceResult { Succeeded = true, Id = revision };
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "QR card cancel failed.");
            return Fail("face.dbError");
        }
    }
}