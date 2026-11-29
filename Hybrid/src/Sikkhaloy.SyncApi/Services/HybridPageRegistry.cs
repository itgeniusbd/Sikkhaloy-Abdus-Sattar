using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Menu;

namespace Sikkhaloy.SyncApi.Services;

/// <summary>
/// Which Hybrid-only pages (HybridMenuRoutes.HybridOnlyPages) have their own dbo.Link_Pages row
/// (Hybrid\Database\Hybrid_Pages_Register.sql). A registered page follows page access (Link_Users) like any other
/// page; an unregistered one is still added implicitly to the menu (old rule) and cannot be granted in Manage Page Access.
/// </summary>
internal static class HybridPageRegistry
{
    /// <summary>Registered Hybrid-only routes. Same join as the menu (a page needs a valid Link_Category to show).</summary>
    public static async Task<List<string>> LoadRegisteredRoutesAsync(
        SqlConnection con, CancellationToken cancellationToken, SqlTransaction? tx = null)
    {
        var routes = new List<string>();
        await using var cmd = new SqlCommand("""
SELECT p.PageURL
FROM dbo.Link_Pages AS p
INNER JOIN dbo.Link_Category AS c ON c.LinkCategoryID = p.LinkCategoryID
WHERE p.PageURL IS NOT NULL
""", con, tx) { CommandTimeout = 15 };
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var route = HybridMenuRoutes.HybridOnlyRouteOf(reader["PageURL"]?.ToString());
            if (route is not null && !routes.Contains(route, StringComparer.OrdinalIgnoreCase))
                routes.Add(route);
        }

        return routes;
    }

    /// <summary>Hybrid-only pages that are not registered yet (shown as a note to the Admin on Manage Page Access).</summary>
    public static List<HybridMenuRoutes.HybridOnlyPage> Unregistered(IReadOnlyCollection<string> registered) =>
        HybridMenuRoutes.HybridOnlyPages
            .Where(page => !registered.Contains(page.Route, StringComparer.OrdinalIgnoreCase))
            .ToList();
}
