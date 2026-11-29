using Microsoft.Data.SqlClient;

namespace Sikkhaloy.SyncApi.Services.Face;

public sealed partial class FaceAttendanceService
{
    /// <summary>Folder of the person thumbnails: SyncApi\App_Data\face-thumb (never under wwwroot).</summary>
    public string ThumbRoot => Path.Combine(_env.ContentRootPath, "App_Data", "face-thumb");

    /// <summary>One clean-up run of the proof pictures (see <see cref="FaceStorage.CleanProofsAsync"/>); the hosted worker calls this every few hours.</summary>
    public async Task<FaceProofCleanup> CleanProofsAsync(DateTime now, int retentionDays, CancellationToken ct)
    {
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        if (!await SchemaReadyAsync(con, ct))
            return new FaceProofCleanup(0, 0, 0, 0, 0, 0, 0);
        return await FaceStorage.CleanProofsAsync(con, ProofRoot, now, retentionDays, ct, log: _log);
    }
}