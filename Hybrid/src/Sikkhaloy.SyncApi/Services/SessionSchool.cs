using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;

namespace Sikkhaloy.SyncApi.Services;

internal static class SessionSchool
{
    /// <summary>
    /// Current dbo.SchoolInfo.SchoolName. The login session's name is only a fallback, because it stays old after the
    /// institution is renamed until the user logs in again.
    /// </summary>
    public static async Task<string> ResolveNameAsync(SessionSnapshot session, SqlConnection con, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(
            "SELECT LTRIM(RTRIM(ISNULL(SchoolName, N''))) FROM dbo.SchoolInfo WHERE SchoolID = @SchoolID", con);
        cmd.Parameters.AddWithValue("@SchoolID", session.SchoolID);
        var value = await cmd.ExecuteScalarAsync(ct);
        var name = value as string ?? "";
        if (!string.IsNullOrWhiteSpace(name))
        {
            name = name.Trim();
            session.SchoolName = name;
            return name;
        }
        return (session.SchoolName ?? "").Trim();
    }
}
