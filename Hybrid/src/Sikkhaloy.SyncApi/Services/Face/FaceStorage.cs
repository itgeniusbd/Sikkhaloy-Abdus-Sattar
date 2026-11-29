using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>What <see cref="FaceStorage.CleanProofsAsync"/> did.</summary>
public sealed record FaceProofCleanup(int FilesDeleted, long BytesFreed, int RowsCleared, int MissingFiles, int OrphanFilesDeleted, int FoldersRemoved, int Failed);

/// <summary>What <see cref="FaceStorage.MigrateEnrolmentAsync"/> found / did (one-time move of the old database photos).</summary>
public sealed record FaceEnrolMigration(int RowsWithPhoto, long PhotoBytes, int RowsWithThumb, long ThumbBytes, int People, int ThumbsToWrite, int ThumbsWritten,
    int ThumbsAlreadyOnDisk, int RowsCleared, int Failed);

/// <summary>
/// Where the face pictures live, so the database only keeps what matching needs.
///   database : Hybrid_Face_Enroll.Descriptor (512 bytes per photo), nothing else about the picture.
///   disk     : App_Data\face-thumb\{school}\{S|T}{personId}.jpg   one small (128 px, a few KB) picture per person for the kiosk result card,
///              App_Data\face-proof\{school}\{yyyyMM}\{guid}.jpg   one small proof picture per punch that needs a look (kept N days).
/// Both folders are under the SyncApi content root, never under wwwroot. Everything here is static and takes the folders / connection as
/// arguments, so the service, the clean-up worker, the one-time tool and the tests share one implementation.
/// </summary>
public static class FaceStorage
{
    /// <summary>Server limit of a punch proof picture (the browser now makes about 4 KB at 160 px; older kiosks that still send 320 px / quality 0.8 are about 25 KB).</summary>
    public const int ProofMaxBytes = 48 * 1024;
    /// <summary>Server limit of the person thumbnail (the browser aims at 8 KB).</summary>
    public const int ThumbMaxBytes = 24 * 1024;
    /// <summary>Days a proof picture is kept (14; was 30). 0 (config FaceProof:RetentionDays) keeps them forever.</summary>
    public const int DefaultRetentionDays = FaceProofPolicy.DefaultRetentionDays;
    /// <summary>A punch still waiting for review keeps its proof this many times longer than the normal retention.</summary>
    public const int PendingRetentionFactor = 3;

    // ------------------------------------------------------------------ person thumbnails

    public static string ThumbPath(string thumbRoot, int schoolId, string kind, int personId) =>
        Path.Combine(thumbRoot, schoolId.ToString(CultureInfo.InvariantCulture), kind + personId.ToString(CultureInfo.InvariantCulture) + ".jpg");

    /// <summary>Write (or replace) the thumbnail; false when the folder cannot be written (the caller then keeps the picture in the database).</summary>
    public static bool TryWriteThumb(string thumbRoot, int schoolId, string kind, int personId, byte[] jpeg, ILogger? log = null)
    {
        try
        {
            var full = ThumbPath(thumbRoot, schoolId, kind, personId);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(temp, jpeg);
            File.Move(temp, full, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.LogError(ex, "Face thumbnail could not be saved for school {School} (check write rights on {Root}).", schoolId, thumbRoot);
            return false;
        }
    }

    /// <summary>The thumbnail of a person, or null when there is none (or it cannot be read).</summary>
    public static byte[]? TryReadThumb(string thumbRoot, int schoolId, string kind, int personId)
    {
        try
        {
            var full = ThumbPath(thumbRoot, schoolId, kind, personId);
            return File.Exists(full) ? File.ReadAllBytes(full) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void DeleteThumb(string thumbRoot, int schoolId, string kind, int personId, ILogger? log = null)
    {
        try
        {
            File.Delete(ThumbPath(thumbRoot, schoolId, kind, personId));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.LogWarning(ex, "Face thumbnail could not be deleted for school {School}.", schoolId);
        }
    }

    // ------------------------------------------------------------------ proof pictures

    /// <summary>The proof file for a stored relative path, or null when the path would leave the proof folder.</summary>
    public static string? ResolveProof(string proofRoot, string relative)
    {
        var root = Path.GetFullPath(proofRoot) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(proofRoot, relative));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    /// <summary>
    /// Delete the proof pictures older than <paramref name="retentionDays"/> and clear Hybrid_Face_Punch.ImagePath of those rows (the punch row
    /// itself, its score and its review decision stay). A punch that is still Pending keeps its picture for PendingRetentionFactor times as long.
    /// Pictures that no row points to any more (older than that longer limit) are removed by a sweep of the old month folders, and empty folders go.
    /// Safe to run any time and as often as wanted: a row is cleared only after its file is gone, a file that cannot be deleted is left for the next run.
    /// retentionDays &lt;= 0 does nothing.
    /// </summary>
    public static async Task<FaceProofCleanup> CleanProofsAsync(SqlConnection con, string proofRoot, DateTime now, int retentionDays,
        CancellationToken ct, int batchSize = 500, ILogger? log = null)
    {
        if (retentionDays <= 0)
            return new FaceProofCleanup(0, 0, 0, 0, 0, 0, 0);
        var cut = now.AddDays(-retentionDays);
        var pendingCut = now.AddDays(-(double)retentionDays * PendingRetentionFactor);
        int files = 0, rows = 0, missing = 0, failed = 0;
        long bytes = 0;
        long last = 0;
        while (!ct.IsCancellationRequested)
        {
            var batch = new List<(long Id, string Path)>();
            await using (var select = new SqlCommand($"""
SELECT TOP ({Math.Clamp(batchSize, 1, 5000)}) PunchID, ImagePath
FROM dbo.Hybrid_Face_Punch
WHERE PunchID > @Last AND ImagePath IS NOT NULL AND ServerTime < @Cut
  AND (ReviewState <> N'Pending' OR ServerTime < @PendingCut)
ORDER BY PunchID
""", con) { CommandTimeout = 120 })
            {
                select.Parameters.Add("@Last", SqlDbType.BigInt).Value = last;
                select.Parameters.Add("@Cut", SqlDbType.DateTime).Value = cut;
                select.Parameters.Add("@PendingCut", SqlDbType.DateTime).Value = pendingCut;
                await using var reader = await select.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    batch.Add((reader.GetInt64(0), reader.GetString(1)));
            }
            if (batch.Count == 0)
                break;
            last = batch[^1].Id;

            var done = new List<long>(batch.Count);
            foreach (var (id, relative) in batch)
            {
                var full = ResolveProof(proofRoot, relative);
                try
                {
                    if (full is not null && File.Exists(full))
                    {
                        bytes += new FileInfo(full).Length;
                        File.Delete(full);
                        files++;
                    }
                    else
                    {
                        missing++;
                    }
                    done.Add(id);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;
                    log?.LogWarning(ex, "Face proof file could not be deleted (PunchID {Id}); it is tried again next run.", id);
                }
            }

            foreach (var chunk in done.Chunk(500))
            {
                // ids are numbers read from the database; they go in as a literal list to clear 500 rows in one statement
                var list = string.Join(",", chunk.Select(i => i.ToString(CultureInfo.InvariantCulture)));
                await using var update = new SqlCommand($"UPDATE dbo.Hybrid_Face_Punch SET ImagePath = NULL WHERE PunchID IN ({list})", con) { CommandTimeout = 120 };
                rows += await update.ExecuteNonQueryAsync(ct);
            }
            if (batch.Count < Math.Clamp(batchSize, 1, 5000))
                break;
        }

        var (orphans, folders) = SweepOldFolders(proofRoot, pendingCut, ct);
        return new FaceProofCleanup(files, bytes, rows, missing, orphans, folders, failed);
    }

    /// <summary>Remove files older than <paramref name="cut"/> in the month folders up to that month, then the empty folders.</summary>
    private static (int Files, int Folders) SweepOldFolders(string proofRoot, DateTime cut, CancellationToken ct)
    {
        var files = 0;
        var folders = 0;
        if (!Directory.Exists(proofRoot))
            return (0, 0);
        var lastMonth = cut.ToString("yyyyMM", CultureInfo.InvariantCulture);
        try
        {
            foreach (var school in Directory.EnumerateDirectories(proofRoot))
            {
                foreach (var month in Directory.EnumerateDirectories(school))
                {
                    ct.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(month);
                    if (string.CompareOrdinal(name, lastMonth) > 0)
                        continue;
                    foreach (var file in Directory.EnumerateFiles(month))
                    {
                        if (File.GetLastWriteTime(file) >= cut)
                            continue;
                        File.Delete(file);
                        files++;
                    }
                    if (!Directory.EnumerateFileSystemEntries(month).Any())
                    {
                        Directory.Delete(month);
                        folders++;
                    }
                }
                if (!Directory.EnumerateFileSystemEntries(school).Any())
                {
                    Directory.Delete(school);
                    folders++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort: whatever could not be removed is tried again at the next run
        }
        return (files, folders);
    }

    // ------------------------------------------------------------------ one-time move of the old database photos

    /// <summary>
    /// Old enrolments kept a 320 px photo (never read by anything) and a 96 px thumbnail in Hybrid_Face_Enroll. This moves one thumbnail per person
    /// to disk (only when the file does not exist yet) and, with <paramref name="apply"/>, empties Photo and Thumb of the rows whose thumbnail is safely
    /// on disk (Photo of the rest as well, it is unused). Without apply nothing is written anywhere: the result only says what would happen.
    /// The descriptors (what matching uses) are never touched. Run it per database, as many times as wanted.
    /// </summary>
    public static async Task<FaceEnrolMigration> MigrateEnrolmentAsync(SqlConnection con, string thumbRoot, bool apply, CancellationToken ct, ILogger? log = null)
    {
        int rowsPhoto = 0, rowsThumb = 0, people = 0, toWrite = 0, written = 0, onDisk = 0, cleared = 0, failed = 0;
        long photoBytes = 0, thumbBytes = 0;

        var work = new List<(int School, string Kind, int Person, long FirstThumbEnrollId)>();
        await using (var scan = new SqlCommand("""
SELECT COUNT(CASE WHEN Photo IS NOT NULL THEN 1 END), ISNULL(SUM(CAST(DATALENGTH(Photo) AS bigint)), 0),
       COUNT(CASE WHEN Thumb IS NOT NULL THEN 1 END), ISNULL(SUM(CAST(DATALENGTH(Thumb) AS bigint)), 0)
FROM dbo.Hybrid_Face_Enroll
""", con) { CommandTimeout = 300 })
        await using (var reader = await scan.ExecuteReaderAsync(ct))
        {
            await reader.ReadAsync(ct);
            rowsPhoto = reader.GetInt32(0);
            photoBytes = reader.GetInt64(1);
            rowsThumb = reader.GetInt32(2);
            thumbBytes = reader.GetInt64(3);
        }
        await using (var persons = new SqlCommand("""
SELECT SchoolID, UserType, PersonID, MIN(CASE WHEN Thumb IS NOT NULL THEN EnrollID END)
FROM dbo.Hybrid_Face_Enroll
WHERE Photo IS NOT NULL OR Thumb IS NOT NULL
GROUP BY SchoolID, UserType, PersonID
""", con) { CommandTimeout = 300 })
        await using (var reader = await persons.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                work.Add((reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2), reader.IsDBNull(3) ? 0 : reader.GetInt64(3)));
        }
        people = work.Count;

        foreach (var (school, kind, person, thumbEnrollId) in work)
        {
            ct.ThrowIfCancellationRequested();
            var safe = true;               // the person's database pictures may be emptied
            if (thumbEnrollId != 0)
            {
                var file = ThumbPath(thumbRoot, school, kind, person);
                if (File.Exists(file))
                {
                    onDisk++;
                }
                else
                {
                    toWrite++;
                    safe = false;
                    if (apply)
                    {
                        byte[]? thumb = null;
                        await using (var get = new SqlCommand("SELECT Thumb FROM dbo.Hybrid_Face_Enroll WHERE EnrollID = @Id", con))
                        {
                            get.Parameters.Add("@Id", SqlDbType.BigInt).Value = thumbEnrollId;
                            if (await get.ExecuteScalarAsync(ct) is byte[] bytes && bytes.Length > 0)
                                thumb = bytes;
                        }
                        if (thumb is not null && TryWriteThumb(thumbRoot, school, kind, person, thumb, log) && File.Exists(file) && new FileInfo(file).Length == thumb.Length)
                        {
                            written++;
                            safe = true;
                        }
                        else
                        {
                            failed++;
                        }
                    }
                }
            }
            if (!apply || !safe)
                continue;
            await using var clear = new SqlCommand("""
UPDATE dbo.Hybrid_Face_Enroll SET Photo = NULL, Thumb = NULL
WHERE SchoolID = @SchoolID AND UserType = @Type AND PersonID = @Id AND (Photo IS NOT NULL OR Thumb IS NOT NULL)
""", con) { CommandTimeout = 120 };
            clear.Parameters.Add("@SchoolID", SqlDbType.Int).Value = school;
            clear.Parameters.Add("@Type", SqlDbType.Char, 1).Value = kind;
            clear.Parameters.Add("@Id", SqlDbType.Int).Value = person;
            cleared += await clear.ExecuteNonQueryAsync(ct);
        }
        return new FaceEnrolMigration(rowsPhoto, photoBytes, rowsThumb, thumbBytes, people, toWrite, written, onDisk, cleared, failed);
    }
}