using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Authority;

namespace Sikkhaloy.SyncApi.Services;

/// <summary>
/// Page Access for authority pages: the main Authority account may open everything; a Sub-Authority only the
/// pages granted to it in /authority/page-access (dbo.Authority_Link_Users -> dbo.Authority_Link_Pages.PageURL).
/// A page that is not registered in Authority_Link_Pages yet cannot be granted, so it stays main-Authority only.
/// Read on every call (no cache) so a grant or revoke applies to the very next request.
/// </summary>
public sealed class AuthorityPageGuard
{
    private readonly EduConnectionFactory _connections;

    public AuthorityPageGuard(EduConnectionFactory connections) => _connections = connections;

    public async Task<AuthorityMyPagesDto> GetMyPagesAsync(SessionSnapshot session, CancellationToken ct)
    {
        var dto = new AuthorityMyPagesDto();
        if (!session.IsAuthority)
            return dto;
        if (AuthorityPageCatalog.IsMainAuthority(session.Role))
        {
            dto.IsMain = true;
            dto.Slugs.AddRange(AuthorityPageCatalog.PageUrls.Keys);
            return dto;
        }
        if (string.IsNullOrWhiteSpace(session.UserName))
            return dto;

        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("""
SELECT DISTINCT p.PageURL
FROM dbo.Authority_Link_Users AS u
INNER JOIN dbo.Authority_Link_Pages AS p ON p.LinkID = u.LinkID
WHERE u.UserName = @UserName AND p.PageURL IS NOT NULL
""", con);
        cmd.Parameters.Add("@UserName", System.Data.SqlDbType.NVarChar, 500).Value = session.UserName.Trim();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var slugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(ct))
        {
            if (AuthorityPageCatalog.SlugForUrl(reader.GetString(0)) is { } slug)
                slugs.Add(slug);
        }
        dto.Slugs.AddRange(slugs.Order(StringComparer.OrdinalIgnoreCase));
        return dto;
    }

    public async Task<bool> AllowsAsync(SessionSnapshot session, string slug, CancellationToken ct)
    {
        if (!session.IsAuthority)
            return false;
        if (AuthorityPageCatalog.IsMainAuthority(session.Role))
            return true;
        var pages = await GetMyPagesAsync(session, ct);
        return pages.Slugs.Contains(slug, StringComparer.OrdinalIgnoreCase);
    }
}
