using System.Data;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face.Voice;

/// <summary>What a school stored as its kiosk voice (Hybrid_Face_Setting.Voice* columns, Face_Voice_Migration.sql).</summary>
public sealed record FaceVoiceChoice(bool Columns, string Provider, string VoiceId, bool Consent, string? ConsentBy, bool Warm, DateTime? ConsentAt = null)
{
    public static readonly FaceVoiceChoice None = new(false, FaceVoiceProviders.Browser, "", false, null, false);
}

/// <summary>Reads / writes the voice columns of Hybrid_Face_Setting. Every call works before the migration was run (no columns = the browser voice).</summary>
public static class FaceVoiceStore
{
    public static async Task<bool> HasColumnsAsync(SqlConnection con, SqlTransaction? tx, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("SELECT CASE WHEN COL_LENGTH(N'dbo.Hybrid_Face_Setting', N'VoiceProvider') IS NOT NULL AND COL_LENGTH(N'dbo.Hybrid_Face_Setting', N'VoiceConsent') IS NOT NULL THEN 1 ELSE 0 END", con, tx);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
    }

    public static async Task<FaceVoiceChoice> LoadAsync(SqlConnection con, SqlTransaction? tx, int schoolId, CancellationToken ct)
    {
        if (!await HasColumnsAsync(con, tx, ct))
            return FaceVoiceChoice.None;
        await using var cmd = new SqlCommand("""
SELECT ISNULL(VoiceProvider, N'browser'), ISNULL(VoiceId, N''), VoiceConsent, VoiceConsentBy, VoiceWarm, VoiceConsentAt
FROM dbo.Hybrid_Face_Setting WHERE SchoolID = @SchoolID
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            return FaceVoiceChoice.None with { Columns = true };
        var provider = r.GetString(0).Trim().ToLowerInvariant();
        return new FaceVoiceChoice(true, FaceVoiceProviders.All.Contains(provider) ? provider : FaceVoiceProviders.Browser, r.GetString(1).Trim(),
            r.GetBoolean(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetBoolean(4), r.IsDBNull(5) ? null : r.GetDateTime(5));
    }

    /// <summary>
    /// Stores the choice (the Hybrid_Face_Setting row must exist). The consent time / name are only renewed when the consent is new or the voice id changed;
    /// without consent they are cleared.
    /// </summary>
    public static async Task SaveAsync(SqlConnection con, SqlTransaction? tx, int schoolId, string provider, string voiceId, bool consent, bool warm, string user, CancellationToken ct)
    {
        await using var cmd = new SqlCommand("""
UPDATE dbo.Hybrid_Face_Setting
SET VoiceConsentBy = CASE WHEN @Consent = 0 THEN NULL WHEN VoiceConsent = 1 AND ISNULL(VoiceId, N'') = @VoiceId AND VoiceConsentBy IS NOT NULL THEN VoiceConsentBy ELSE @User END,
    VoiceConsentAt = CASE WHEN @Consent = 0 THEN NULL WHEN VoiceConsent = 1 AND ISNULL(VoiceId, N'') = @VoiceId AND VoiceConsentAt IS NOT NULL THEN VoiceConsentAt ELSE GETDATE() END,
    VoiceProvider = @Provider, VoiceId = NULLIF(@VoiceId, N''), VoiceConsent = @Consent, VoiceWarm = @Warm
WHERE SchoolID = @SchoolID
""", con, tx);
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Provider", SqlDbType.NVarChar, 20).Value = provider;
        cmd.Parameters.Add("@VoiceId", SqlDbType.NVarChar, 100).Value = voiceId;
        cmd.Parameters.Add("@Consent", SqlDbType.Bit).Value = consent;
        cmd.Parameters.Add("@Warm", SqlDbType.Bit).Value = warm;
        cmd.Parameters.Add("@User", SqlDbType.NVarChar, 100).Value = user.Length > 100 ? user[..100] : user;
        await cmd.ExecuteNonQueryAsync(ct);
    }
}