using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Push;
using Sikkhaloy.SyncApi.Services.Face;

namespace Sikkhaloy.SyncApi.Services.Push;

/// <summary>A student of the current session who still owes (active due pay orders with a remaining amount).</summary>
public sealed record AutoDueCandidate(int StudentId, string Code, string Name);

/// <summary>Reads behind the automatic monthly due push (<see cref="AutoDuePushWorker"/>).</summary>
public sealed partial class PushStore
{
    private bool _autoDueColumn;
    private DateTime _autoDueCheckedAt;

    /// <summary>True when Push_Auto_Due_Migration.sql was run (Hybrid_Push_Setting.AutoDueOn exists). A "no" is re-checked every minute.</summary>
    public async Task<bool> AutoDueColumnAsync(CancellationToken ct)
    {
        if (_autoDueColumn)
            return true;
        if (DateTime.UtcNow - _autoDueCheckedAt < TimeSpan.FromSeconds(60))
            return false;
        if (!await SchemaReadyAsync(ct))
            return false;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand(
                "SELECT CASE WHEN COL_LENGTH(N'dbo.Hybrid_Push_Setting', N'AutoDueOn') IS NOT NULL THEN 1 ELSE 0 END", con);
            _autoDueColumn = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Push: could not check the AutoDueOn column.");
        }
        _autoDueCheckedAt = DateTime.UtcNow;
        return _autoDueColumn;
    }

    /// <summary>Schools whose push, payment push and automatic due push are all switched on.</summary>
    public async Task<List<int>> ListAutoDueSchoolsAsync(CancellationToken ct)
    {
        var list = new List<int>();
        if (!await AutoDueColumnAsync(ct))
            return list;
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand(
            "SELECT SchoolID FROM dbo.Hybrid_Push_Setting WHERE Enabled = 1 AND PaymentOn = 1 AND AutoDueOn = 1", con);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(r.GetInt32(0));
        return list;
    }

    /// <summary>
    /// Students of the school's current session who still owe: active pay orders with status Due and a remaining amount.
    /// The push is sent once per student per calendar month (RefKey dueauto:{StudentID}:{yyyyMM}). EndDate is not required
    /// to have passed, so a fee that ends on the 31st is still included from the 11th.
    /// </summary>
    public async Task<(int YearId, List<AutoDueCandidate> Items)> AutoDueCandidatesAsync(int schoolId, int max, CancellationToken ct)
    {
        var items = new List<AutoDueCandidate>();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        var year = await FaceAttendanceService.CurrentYearAsync(con, null, schoolId, ct);
        if (year <= 0)
            return (0, items);
        await using var cmd = new SqlCommand($"""
SELECT TOP ({Math.Clamp(max, 1, 5000)}) po.StudentID, s.ID, s.StudentsName
FROM dbo.Income_PayOrder AS po
INNER JOIN dbo.Student AS s ON s.StudentID = po.StudentID
WHERE po.SchoolID = @S AND po.EducationYearID = @Y AND po.Status = N'Due' AND po.Is_Active = 1 AND s.Status = N'Active'
  AND ISNULL(po.Amount, 0) + ISNULL(po.LateFee, 0) - ISNULL(po.Discount, 0) - ISNULL(po.PaidAmount, 0) - ISNULL(po.LateFee_Discount, 0) > 0
GROUP BY po.StudentID, s.ID, s.StudentsName
ORDER BY po.StudentID
""", con) { CommandTimeout = 120 };
        cmd.Parameters.AddWithValue("@S", schoolId);
        cmd.Parameters.AddWithValue("@Y", year);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            items.Add(new AutoDueCandidate(r.GetInt32(0), r.IsDBNull(1) ? "" : r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2)));
        }
        return (year, items);
    }

    /// <summary>Keys ("dueauto:{StudentID}:{yyyyMM}" and older "dueauto:{StudentID}:{yyyyMMdd}") of the automatic due pushes already logged for the school.</summary>
    public async Task<HashSet<string>> AutoDueSentKeysAsync(int schoolId, CancellationToken ct)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand(
            "SELECT RefKey FROM dbo.Hybrid_Push_Log WHERE SchoolID = @S AND Kind = @K AND RefKey LIKE N'dueauto:%'", con) { CommandTimeout = 60 };
        cmd.Parameters.AddWithValue("@S", schoolId);
        cmd.Parameters.AddWithValue("@K", PushKinds.Payment);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            if (!r.IsDBNull(0))
                keys.Add(r.GetString(0));
        }
        return keys;
    }
}
