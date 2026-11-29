using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Push;

namespace Sikkhaloy.SyncApi.Services.Push;

public sealed partial class PushStore
{
    private int _audioState;

    /// <summary>Voice files live in the database. The API folder under inetpub is not writable by IIS.</summary>
    public async Task<bool> AudioReadyAsync(CancellationToken ct)
    {
        if (_audioState == 1)
            return true;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand(AudioSchemaSql, con) { CommandTimeout = 60 };
            await cmd.ExecuteNonQueryAsync(ct);
            _audioState = 1;
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (await AudioTablesExistAsync(ct))
            {
                _audioState = 1;
                return true;
            }
            _log.LogWarning(ex, "Push: audio tables are not ready.");
            return false;
        }
    }

    public async Task<bool> SaveAudioAsync(int schoolId, string fileName, string contentType, byte[] bytes, CancellationToken ct)
    {
        if (schoolId <= 0 || bytes.Length == 0 || !await AudioReadyAsync(ct))
            return false;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
INSERT INTO dbo.Hybrid_Push_Audio (SchoolID, FileName, ContentType, Bytes)
VALUES (@S, @N, @T, @B)
""", con);
            cmd.Parameters.AddWithValue("@S", schoolId);
            cmd.Parameters.Add("@N", System.Data.SqlDbType.NVarChar, 40).Value = fileName;
            cmd.Parameters.Add("@T", System.Data.SqlDbType.NVarChar, 40).Value = contentType;
            cmd.Parameters.Add("@B", System.Data.SqlDbType.VarBinary, -1).Value = bytes;
            await cmd.ExecuteNonQueryAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: saving audio for school {SchoolID} failed.", schoolId);
            return false;
        }
    }

    public async Task<bool> AudioOwnedAsync(int schoolId, string fileName, CancellationToken ct)
    {
        if (schoolId <= 0 || string.IsNullOrWhiteSpace(fileName) || !await AudioReadyAsync(ct))
            return false;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
SELECT CASE WHEN EXISTS (
    SELECT 1 FROM dbo.Hybrid_Push_Audio WHERE SchoolID = @S AND FileName = @N
) THEN 1 ELSE 0 END
""", con);
            cmd.Parameters.AddWithValue("@S", schoolId);
            cmd.Parameters.Add("@N", System.Data.SqlDbType.NVarChar, 40).Value = fileName;
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: audio lookup failed.");
            return false;
        }
    }

    public async Task<(byte[] Bytes, string Type)?> ReadAudioAsync(int schoolId, string fileName, CancellationToken ct)
    {
        if (schoolId <= 0 || string.IsNullOrWhiteSpace(fileName) || !await AudioReadyAsync(ct))
            return null;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
SELECT ContentType, Bytes FROM dbo.Hybrid_Push_Audio WHERE SchoolID = @S AND FileName = @N
""", con);
            cmd.Parameters.AddWithValue("@S", schoolId);
            cmd.Parameters.Add("@N", System.Data.SqlDbType.NVarChar, 40).Value = fileName;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct) || reader.IsDBNull(1))
                return null;
            var type = reader.IsDBNull(0) ? "audio/mpeg" : reader.GetString(0);
            return ((byte[])reader[1], string.IsNullOrWhiteSpace(type) ? "audio/mpeg" : type);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: reading audio failed.");
            return null;
        }
    }

    /// <summary>The school's saved incoming-call ringtone (api/push/audio/...), or null when it has none.</summary>
    public async Task<string?> SavedRingtoneAsync(int schoolId, CancellationToken ct)
    {
        if (schoolId <= 0 || !await AudioReadyAsync(ct))
            return null;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand(
                "SELECT TOP 1 AudioUrl FROM dbo.Hybrid_Push_Preset WHERE SchoolID = @S AND PresetKey = @K", con);
            cmd.Parameters.AddWithValue("@S", schoolId);
            cmd.Parameters.AddWithValue("@K", PushPresets.RingKey);
            var value = await cmd.ExecuteScalarAsync(ct);
            return value is null or DBNull || string.IsNullOrWhiteSpace(value.ToString()) ? null : value.ToString();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: reading the saved ringtone failed.");
            return null;
        }
    }

    public async Task<List<PushPresetDto>> ListPresetsAsync(int schoolId, CancellationToken ct)
    {
        var saved = new Dictionary<string, PushPresetDto>(StringComparer.OrdinalIgnoreCase);
        if (schoolId > 0 && await AudioReadyAsync(ct))
        {
            try
            {
                await using var con = _connections.Create();
                await con.OpenAsync(ct);
                await using var cmd = new SqlCommand("""
SELECT PresetKey, Title, Body, AudioUrl, RingtoneUrl
FROM dbo.Hybrid_Push_Preset
WHERE SchoolID = @S
""", con);
                cmd.Parameters.AddWithValue("@S", schoolId);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var key = reader.GetString(0);
                    saved[key] = new PushPresetDto
                    {
                        Key = key,
                        Title = reader.GetString(1),
                        Body = reader.GetString(2),
                        AudioUrl = reader.IsDBNull(3) ? null : reader.GetString(3),
                        RingtoneUrl = reader.IsDBNull(4) ? null : reader.GetString(4)
                    };
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Push: listing presets failed.");
            }
        }

        var list = new List<PushPresetDto>();
        foreach (var seed in PushPresets.Defaults)
        {
            if (!saved.TryGetValue(seed.Key, out var row))
            {
                list.Add(new PushPresetDto
                {
                    Key = seed.Key,
                    Label = seed.Label,
                    Title = seed.Title,
                    Body = seed.Body
                });
                continue;
            }
            row.Label = seed.Label;
            if (string.IsNullOrWhiteSpace(row.Title))
                row.Title = seed.Title;
            if (string.IsNullOrWhiteSpace(row.Body))
                row.Body = seed.Body;
            row.HasAudio = !string.IsNullOrWhiteSpace(row.AudioUrl);
            list.Add(row);
        }
        saved.TryGetValue(PushPresets.RingKey, out var ring);
        list.Add(new PushPresetDto
        {
            Key = PushPresets.RingKey,
            Label = "রিংটোন",
            Title = "রিংটোন",
            Body = "রিংটোন",
            AudioUrl = ring?.AudioUrl,
            HasAudio = !string.IsNullOrWhiteSpace(ring?.AudioUrl)
        });
        return list;
    }

    public async Task<bool> SavePresetAsync(int schoolId, PushPresetSaveRequest request, CancellationToken ct)
    {
        var seed = PushPresets.Find(request.Key);
        if (schoolId <= 0 || seed is null || !await AudioReadyAsync(ct))
            return false;
        var title = Cut(request.Title, 80);
        var body = Cut(request.Body, 500);
        if (string.IsNullOrWhiteSpace(title))
            title = seed.Title;
        if (string.IsNullOrWhiteSpace(body))
            body = seed.Body;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
MERGE dbo.Hybrid_Push_Preset AS t
USING (SELECT @S AS SchoolID, @K AS PresetKey) AS s
    ON t.SchoolID = s.SchoolID AND t.PresetKey = s.PresetKey
WHEN MATCHED THEN UPDATE SET
    Title = @T, Body = @B, AudioUrl = @A, RingtoneUrl = COALESCE(@R, t.RingtoneUrl), UpdatedAt = GETDATE()
WHEN NOT MATCHED THEN INSERT (SchoolID, PresetKey, Title, Body, AudioUrl, RingtoneUrl)
    VALUES (@S, @K, @T, @B, @A, @R);
""", con);
            cmd.Parameters.AddWithValue("@S", schoolId);
            cmd.Parameters.Add("@K", System.Data.SqlDbType.NVarChar, 20).Value = seed.Key;
            cmd.Parameters.Add("@T", System.Data.SqlDbType.NVarChar, 80).Value = title;
            cmd.Parameters.Add("@B", System.Data.SqlDbType.NVarChar, 500).Value = body;
            cmd.Parameters.Add("@A", System.Data.SqlDbType.NVarChar, 300).Value = (object?)Cut(request.AudioUrl, 300) ?? DBNull.Value;
            cmd.Parameters.Add("@R", System.Data.SqlDbType.NVarChar, 300).Value = (object?)Cut(request.RingtoneUrl, 300) ?? DBNull.Value;
            await cmd.ExecuteNonQueryAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Push: saving preset {Key} failed.", seed.Key);
            return false;
        }
    }

    private async Task<bool> AudioTablesExistAsync(CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
SELECT CASE WHEN OBJECT_ID(N'dbo.Hybrid_Push_Audio', N'U') IS NULL
              OR OBJECT_ID(N'dbo.Hybrid_Push_Preset', N'U') IS NULL
            THEN 0 ELSE 1 END
""", con);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) == 1;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private const string AudioSchemaSql = """
IF OBJECT_ID(N'dbo.Hybrid_Push_Audio', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hybrid_Push_Audio
    (
        AudioID      bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hybrid_Push_Audio PRIMARY KEY CLUSTERED,
        SchoolID     int            NOT NULL,
        FileName     nvarchar(40)   NOT NULL,
        ContentType  nvarchar(40)   NOT NULL,
        Bytes        varbinary(max) NOT NULL,
        CreatedAt    datetime       NOT NULL CONSTRAINT DF_Hybrid_Push_Audio_Created DEFAULT (GETDATE())
    );
END
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.Hybrid_Push_Audio') AND name = N'UX_Hybrid_Push_Audio_File')
    CREATE UNIQUE NONCLUSTERED INDEX UX_Hybrid_Push_Audio_File ON dbo.Hybrid_Push_Audio (SchoolID, FileName);

IF OBJECT_ID(N'dbo.Hybrid_Push_Preset', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Hybrid_Push_Preset
    (
        SchoolID     int            NOT NULL,
        PresetKey    nvarchar(20)   NOT NULL,
        Title        nvarchar(80)   NOT NULL CONSTRAINT DF_Hybrid_Push_Preset_Title DEFAULT (N''),
        Body         nvarchar(500)  NOT NULL CONSTRAINT DF_Hybrid_Push_Preset_Body DEFAULT (N''),
        AudioUrl     nvarchar(300)  NULL,
        RingtoneUrl  nvarchar(300)  NULL,
        UpdatedAt    datetime       NOT NULL CONSTRAINT DF_Hybrid_Push_Preset_Updated DEFAULT (GETDATE()),
        CONSTRAINT PK_Hybrid_Push_Preset PRIMARY KEY (SchoolID, PresetKey)
    );
END
""";
}
