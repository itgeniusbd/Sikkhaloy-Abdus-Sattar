using System.Collections.Concurrent;
using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Authority;
using Sikkhaloy.Shared.Menu;

namespace Sikkhaloy.SyncApi.Services;

/// <summary>
/// Per-school hidden links (dbo.Hybrid_School_Link_Hidden, Hybrid/Database/School_Link_Access.sql). No row = visible, so a
/// school without rows (and every school before the script runs) is unaffected. The hidden set is cached per school for
/// 60 s on this server and dropped on save. Every change is written to dbo.Hybrid_School_Link_Audit.
/// </summary>
public sealed class SchoolLinkAccessService
{
    private static readonly TimeSpan CacheAge = TimeSpan.FromSeconds(60);
    private static readonly ConcurrentDictionary<int, (DateTime At, int[] Ids)> Cache = new();
    private static (DateTime At, bool Ready) _schema;

    private readonly EduConnectionFactory _connections;
    private readonly ILogger<SchoolLinkAccessService> _log;

    public SchoolLinkAccessService(EduConnectionFactory connections, ILogger<SchoolLinkAccessService> log)
    {
        _connections = connections;
        _log = log;
    }

    public static void Invalidate(int schoolId) => Cache.TryRemove(schoolId, out _);

    private async Task<bool> ReadyAsync(SqlConnection con, CancellationToken ct, bool fresh = false)
    {
        if (!fresh && _schema.Ready && DateTime.UtcNow - _schema.At < TimeSpan.FromMinutes(5))
            return true;
        if (!fresh && !_schema.Ready && DateTime.UtcNow - _schema.At < TimeSpan.FromMinutes(1))
            return false;
        await using var cmd = new SqlCommand(
            "SELECT CASE WHEN OBJECT_ID(N'dbo.Hybrid_School_Link_Hidden', N'U') IS NOT NULL AND OBJECT_ID(N'dbo.Hybrid_School_Link_Audit', N'U') IS NOT NULL THEN 1 ELSE 0 END", con);
        var ready = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        _schema = (DateTime.UtcNow, ready);
        return ready;
    }

    /// <summary>LinkIDs hidden for the school (cached 60 s). Empty when none, the script has not run, or the database fails (never blocks the menu).</summary>
    public async Task<IReadOnlyCollection<int>> HiddenAsync(int schoolId, CancellationToken ct)
    {
        if (schoolId <= 0)
            return [];
        if (Cache.TryGetValue(schoolId, out var hit) && DateTime.UtcNow - hit.At < CacheAge)
            return hit.Ids;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var ids = await LoadHiddenAsync(con, null, schoolId, ct);
            Cache[schoolId] = (DateTime.UtcNow, ids);
            return ids;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "School links: hidden links of school {SchoolID} could not be read (everything stays visible).", schoolId);
            return [];
        }
    }

    private async Task<int[]> LoadHiddenAsync(SqlConnection con, SqlTransaction? tx, int schoolId, CancellationToken ct)
    {
        if (!await ReadyAsync(con, ct))
            return [];
        await using var cmd = new SqlCommand("SELECT LinkID FROM dbo.Hybrid_School_Link_Hidden WHERE SchoolID = @SchoolID", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        var list = new List<int>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(r.GetInt32(0));
        return [.. list];
    }

    public async Task<SchoolLinkSearchDto> SearchAsync(string? q, CancellationToken ct)
    {
        var dto = new SchoolLinkSearchDto();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        dto.Ready = await ReadyAsync(con, ct, fresh: true);
        var text = (q ?? "").Trim();
        var sql = $"""
SELECT TOP (40) s.SchoolID, LTRIM(RTRIM(ISNULL(s.SchoolName, N''))) AS SchoolName,
       {(dto.Ready ? "(SELECT COUNT(*) FROM dbo.Hybrid_School_Link_Hidden AS h WHERE h.SchoolID = s.SchoolID)" : "0")} AS Hidden
FROM dbo.SchoolInfo AS s
WHERE (@Q = N'' OR s.SchoolName LIKE N'%' + @Q + N'%' OR CAST(s.SchoolID AS NVARCHAR(20)) = @Q)
ORDER BY {(dto.Ready ? "CASE WHEN EXISTS (SELECT 1 FROM dbo.Hybrid_School_Link_Hidden AS h WHERE h.SchoolID = s.SchoolID) THEN 0 ELSE 1 END," : "")} s.SchoolName
""";
        await using var cmd = new SqlCommand(sql, con);
        cmd.Parameters.Add("@Q", SqlDbType.NVarChar, 200).Value = text.Length > 200 ? text[..200] : text;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            dto.Schools.Add(new SchoolLinkSchoolDto { SchoolID = r.GetInt32(0), Name = r.GetString(1), Hidden = Convert.ToInt32(r["Hidden"]) });
        return dto;
    }

    /// <summary>Every link of the Admin sidebar (sidebar order) with its hidden flag for the school, plus the last changes.</summary>
    public async Task<SchoolLinkPageDto> PageAsync(MenuTreeDto fullAdminTree, int schoolId, CancellationToken ct)
    {
        var dto = new SchoolLinkPageDto { SchoolID = schoolId };
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        dto.Ready = await ReadyAsync(con, ct, fresh: true);
        await using (var n = new SqlCommand("SELECT LTRIM(RTRIM(ISNULL(SchoolName, N''))) FROM dbo.SchoolInfo WHERE SchoolID = @S", con))
        {
            n.Parameters.Add("@S", SqlDbType.Int).Value = schoolId;
            dto.SchoolName = (await n.ExecuteScalarAsync(ct)) as string ?? "";
        }
        var hidden = new HashSet<int>(await LoadHiddenAsync(con, null, schoolId, ct));
        foreach (var c in fullAdminTree.Categories)
        {
            if (c.Links.Count > 0)
                dto.Groups.Add(Group(c.Name, "", c.Links, hidden));
            foreach (var s in c.Subs.OrderBy(x => x.Sort))
                if (s.Links.Count > 0)
                    dto.Groups.Add(Group(c.Name, s.Name, s.Links, hidden));
        }
        if (dto.Ready)
        {
            await using var a = new SqlCommand("""
SELECT TOP (30) a.Action, a.ChangedBy, a.ChangedAt, ISNULL(LTRIM(RTRIM(p.PageTitle)), CONCAT(N'#', a.LinkID)) AS Title
FROM dbo.Hybrid_School_Link_Audit AS a
LEFT JOIN dbo.Link_Pages AS p ON p.LinkID = a.LinkID
WHERE a.SchoolID = @S
ORDER BY a.AuditID DESC
""", con);
            a.Parameters.Add("@S", SqlDbType.Int).Value = schoolId;
            await using var r = await a.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                dto.Audit.Add(new SchoolLinkAuditDto
                {
                    Action = r.GetString(0),
                    ChangedBy = r.GetString(1),
                    ChangedAt = r.GetDateTime(2).ToString("dd MMM yyyy, hh:mm tt", CultureInfo.InvariantCulture),
                    Title = r.GetString(3)
                });
        }
        return dto;
    }

    private static SchoolLinkGroupDto Group(string section, string sub, IEnumerable<MenuLinkDto> links, HashSet<int> hidden) => new()
    {
        Section = section,
        Sub = sub,
        Links = links.Where(l => l.LinkID > 0).OrderBy(l => l.Sort).ThenBy(l => l.LinkID)
            .Select(l => new SchoolLinkItemDto { LinkID = l.LinkID, Title = l.Title, Route = l.Route, Hidden = hidden.Contains(l.LinkID) }).ToList()
    };

    /// <summary>Makes the school's hidden set exactly <see cref="SchoolLinkSaveRequest.HiddenLinkIds"/> (only real Link_Pages ids), audited per change.</summary>
    public async Task<AuthorityResult> SaveAsync(SessionSnapshot session, SchoolLinkSaveRequest? request, CancellationToken ct)
    {
        if (request is null || request.SchoolID <= 0)
            return new AuthorityResult { Error = "ab.badRequest", Message = "প্রতিষ্ঠান বাছাই করুন।" };
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        if (!await ReadyAsync(con, ct, fresh: true))
            return new AuthorityResult { Error = "sl.notReady", Message = "আগে Hybrid/Database/School_Link_Access.sql চালান।" };
        await using var tx = (SqlTransaction)await con.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var valid = new HashSet<int>();
        await using (var v = new SqlCommand("SELECT LinkID FROM dbo.Link_Pages", con, tx))
        await using (var r = await v.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                valid.Add(r.GetInt32(0));
        var want = request.HiddenLinkIds.Where(valid.Contains).ToHashSet();
        var have = (await LoadHiddenAsync(con, tx, request.SchoolID, ct)).ToHashSet();
        var user = string.IsNullOrWhiteSpace(session.UserName) ? "authority" : session.UserName.Trim();
        if (user.Length > 256) user = user[..256];
        var added = want.Except(have).ToList();
        var removed = have.Except(want).ToList();
        foreach (var id in added)
            await RunAsync(con, tx, """
INSERT INTO dbo.Hybrid_School_Link_Hidden (SchoolID, LinkID, HiddenBy, HiddenAt) VALUES (@S, @L, @U, SYSDATETIME());
INSERT INTO dbo.Hybrid_School_Link_Audit (SchoolID, LinkID, Action, ChangedBy, ChangedAt) VALUES (@S, @L, N'Hide', @U, SYSDATETIME());
""", request.SchoolID, id, user, ct);
        foreach (var id in removed)
            await RunAsync(con, tx, """
DELETE FROM dbo.Hybrid_School_Link_Hidden WHERE SchoolID = @S AND LinkID = @L;
INSERT INTO dbo.Hybrid_School_Link_Audit (SchoolID, LinkID, Action, ChangedBy, ChangedAt) VALUES (@S, @L, N'Show', @U, SYSDATETIME());
""", request.SchoolID, id, user, ct);
        await tx.CommitAsync(ct);
        Invalidate(request.SchoolID);
        return new AuthorityResult
        {
            Succeeded = true,
            Id = want.Count,
            Message = added.Count + removed.Count == 0 ? "কোনো পরিবর্তন নেই।" : $"সংরক্ষণ হয়েছে: {added.Count}টি লুকানো, {removed.Count}টি দেখানো হলো।"
        };
    }

    private static async Task RunAsync(SqlConnection con, SqlTransaction tx, string sql, int schoolId, int linkId, string user, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(sql, con, tx);
        cmd.Parameters.Add("@S", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@L", SqlDbType.Int).Value = linkId;
        cmd.Parameters.Add("@U", SqlDbType.NVarChar, 256).Value = user;
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
