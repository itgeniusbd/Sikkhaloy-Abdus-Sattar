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

    private async Task<bool> TableExistsAsync(SqlConnection con, SqlTransaction? tx, string name, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID(@N, N'U') IS NOT NULL THEN 1 ELSE 0 END", con, tx);
        cmd.Parameters.Add("@N", SqlDbType.NVarChar, 128).Value = name;
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
    }

    private async Task<int[]> LoadIdsAsync(SqlConnection con, SqlTransaction? tx, string sql, int? schoolId, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(sql, con, tx);
        if (schoolId is int s)
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = s;
        var list = new List<int>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(r.GetInt32(0));
        return [.. list];
    }

    /// <summary>Rows actually stored in Hybrid_School_Link_Hidden (not including default-hidden).</summary>
    private async Task<int[]> LoadHiddenRowsAsync(SqlConnection con, SqlTransaction? tx, int schoolId, CancellationToken ct)
    {
        if (!await ReadyAsync(con, ct))
            return [];
        return await LoadIdsAsync(con, tx, "SELECT LinkID FROM dbo.Hybrid_School_Link_Hidden WHERE SchoolID = @SchoolID", schoolId, ct);
    }

    private async Task<int[]> LoadDefaultHiddenAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        if (!await TableExistsAsync(con, tx, "dbo.Hybrid_Link_DefaultHidden", ct))
            return [];
        return await LoadIdsAsync(con, tx, "SELECT LinkID FROM dbo.Hybrid_Link_DefaultHidden", null, ct);
    }

    private async Task<int[]> LoadShownAsync(SqlConnection con, SqlTransaction? tx, int schoolId, CancellationToken ct)
    {
        if (!await TableExistsAsync(con, tx, "dbo.Hybrid_School_Link_Shown", ct))
            return [];
        return await LoadIdsAsync(con, tx, "SELECT LinkID FROM dbo.Hybrid_School_Link_Shown WHERE SchoolID = @SchoolID", schoolId, ct);
    }

    /// <summary>Effective hidden = Hidden ∪ (DefaultHidden − Shown).</summary>
    private async Task<int[]> LoadHiddenAsync(SqlConnection con, SqlTransaction? tx, int schoolId, CancellationToken ct)
    {
        var hidden = (await LoadHiddenRowsAsync(con, tx, schoolId, ct)).ToHashSet();
        var defaults = await LoadDefaultHiddenAsync(con, tx, ct);
        if (defaults.Length == 0)
            return [.. hidden];
        var shown = (await LoadShownAsync(con, tx, schoolId, ct)).ToHashSet();
        foreach (var id in defaults)
            if (!shown.Contains(id))
                hidden.Add(id);
        return [.. hidden];
    }

    public async Task<bool> IsHifzAssignedAsync(int schoolId, CancellationToken ct)
    {
        if (schoolId <= 0)
            return false;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var ids = await LoadHifzLinkIdsAsync(con, null, ct);
            if (ids.Count == 0)
                return false;
            var hidden = (await LoadHiddenAsync(con, null, schoolId, ct)).ToHashSet();
            return ids.Any(id => !hidden.Contains(id));
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "School links: Hifz assignment of school {SchoolID} could not be read.", schoolId);
            return false;
        }
    }

    private static async Task<List<int>> LoadHifzLinkIdsAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
SELECT LinkID, LTRIM(RTRIM(ISNULL(PageURL, N''))) AS PageURL
FROM dbo.Link_Pages
""", con, tx);
        var ids = new List<int>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var url = r.GetString(1).Replace('\\', '/');
            if (url.Contains("/hifz/entry", StringComparison.OrdinalIgnoreCase)
                || url.Contains("/hifz/progress", StringComparison.OrdinalIgnoreCase)
                || url.Contains("/hifz/daily-report", StringComparison.OrdinalIgnoreCase)
                || url.Equals("hifz/entry", StringComparison.OrdinalIgnoreCase)
                || url.Equals("hifz/progress", StringComparison.OrdinalIgnoreCase)
                || url.Equals("hifz/daily-report", StringComparison.OrdinalIgnoreCase))
                ids.Add(r.GetInt32(0));
        }
        return ids;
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
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
                dto.Schools.Add(new SchoolLinkSchoolDto { SchoolID = r.GetInt32(0), Name = r.GetString(1), Hidden = Convert.ToInt32(r["Hidden"]) });
        }
        var hifzIds = await LoadHifzLinkIdsAsync(con, null, ct);
        if (hifzIds.Count > 0)
        {
            foreach (var s in dto.Schools)
            {
                var hidden = (await LoadHiddenAsync(con, null, s.SchoolID, ct)).ToHashSet();
                s.HifzAssigned = hifzIds.Any(id => !hidden.Contains(id));
            }
        }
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
        dto.HifzLinkIds = await LoadHifzLinkIdsAsync(con, null, ct);
        dto.HifzReady = dto.HifzLinkIds.Count > 0;
        dto.HifzAssigned = dto.HifzReady && dto.HifzLinkIds.Any(id => !hidden.Contains(id));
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
        var have = (await LoadHiddenRowsAsync(con, tx, request.SchoolID, ct)).ToHashSet();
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
        var shownChanged = 0;
        if (await TableExistsAsync(con, tx, "dbo.Hybrid_Link_DefaultHidden", ct)
            && await TableExistsAsync(con, tx, "dbo.Hybrid_School_Link_Shown", ct))
        {
            var defaults = (await LoadDefaultHiddenAsync(con, tx, ct)).ToHashSet();
            var shownHave = (await LoadShownAsync(con, tx, request.SchoolID, ct)).ToHashSet();
            foreach (var id in defaults)
            {
                if (!valid.Contains(id))
                    continue;
                var shouldShow = !want.Contains(id);
                if (shouldShow && !shownHave.Contains(id))
                {
                    await RunAsync(con, tx, """
INSERT INTO dbo.Hybrid_School_Link_Shown (SchoolID, LinkID, ShownBy, ShownAt) VALUES (@S, @L, @U, SYSDATETIME());
INSERT INTO dbo.Hybrid_School_Link_Audit (SchoolID, LinkID, Action, ChangedBy, ChangedAt) VALUES (@S, @L, N'Show', @U, SYSDATETIME());
""", request.SchoolID, id, user, ct);
                    shownChanged++;
                }
                else if (!shouldShow && shownHave.Contains(id))
                {
                    await RunAsync(con, tx, """
DELETE FROM dbo.Hybrid_School_Link_Shown WHERE SchoolID = @S AND LinkID = @L;
INSERT INTO dbo.Hybrid_School_Link_Audit (SchoolID, LinkID, Action, ChangedBy, ChangedAt) VALUES (@S, @L, N'Hide', @U, SYSDATETIME());
""", request.SchoolID, id, user, ct);
                    shownChanged++;
                }
            }
        }
        await tx.CommitAsync(ct);
        Invalidate(request.SchoolID);
        var total = added.Count + removed.Count + shownChanged;
        return new AuthorityResult
        {
            Succeeded = true,
            Id = want.Count,
            Message = total == 0 ? "কোনো পরিবর্তন নেই।" : $"সংরক্ষণ হয়েছে: {added.Count}টি লুকানো, {removed.Count + shownChanged}টি দেখানো হলো।"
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
