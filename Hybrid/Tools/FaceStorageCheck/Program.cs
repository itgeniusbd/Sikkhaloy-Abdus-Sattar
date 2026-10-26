using System.Transactions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Face;
using Sikkhaloy.SyncApi.Services;
using Sikkhaloy.SyncApi.Services.Face;

const int School = 1012;
var passed = 0; var failed = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) passed++; else failed++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(ok || detail == "" ? "" : "   -> " + detail)}");
}

var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["ConnectionStrings:EduHybrid"] = "Data Source=.; Initial Catalog=EduHybrid; Integrated Security=True; Encrypt=false; TrustServerCertificate=true; Connection Timeout=30;"
}).Build();
var connString = cfg.GetConnectionString("EduHybrid")!;
var temp = Path.Combine(Path.GetTempPath(), "face-storage-check-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
var contentRoot = Path.Combine(temp, "ok");
var brokenRoot = Path.Combine(temp, "broken");
Directory.CreateDirectory(contentRoot);
Directory.CreateDirectory(brokenRoot);
File.WriteAllText(Path.Combine(brokenRoot, "App_Data"), "a file where the folder should be");   // folder cannot be created

FaceAttendanceService Service(string root) =>
    new(new EduConnectionFactory(cfg), new FakeEnv(root), null!, NullLogger<FaceAttendanceService>.Instance);
var svc = Service(contentRoot);
var broken = Service(brokenRoot);
var thumbRoot = svc.ThumbRoot;
var proofRoot = svc.ProofRoot;
var session = new SessionSnapshot { SchoolID = School, UserName = "check", Role = "Authority" };
var ct = CancellationToken.None;

static string B64(byte[] b) => Convert.ToBase64String(b);
static byte[] Jpeg(int size, byte fill)               // not a real picture: the server only checks the size and the JPEG signature
{
    var b = new byte[size];
    Array.Fill(b, fill);
    b[0] = 0xFF; b[1] = 0xD8; b[2] = 0xFF; b[3] = 0xE0;
    return b;
}
static string Desc(float seed)
{
    var f = new float[128];
    for (var i = 0; i < f.Length; i++) f[i] = (float)Math.Sin(seed + i);
    var bytes = new byte[512];
    Buffer.BlockCopy(f, 0, bytes, 0, 512);
    return B64(bytes);
}
FaceEnrollPhoto Photo(float seed, int thumbSize, int fullSize = 0, byte fill = 0x11) =>
    new() { Descriptor = Desc(seed), Thumb = B64(Jpeg(thumbSize, fill)), Jpeg = fullSize == 0 ? "" : B64(Jpeg(fullSize, 0x22)) };

// ---- plain file helpers (no database)
{
    var bytes = Jpeg(5000, 7);
    Check("thumb: write ok", FaceStorage.TryWriteThumb(thumbRoot, School, "S", 4242, bytes));
    Check("thumb: read back equals", FaceStorage.TryReadThumb(thumbRoot, School, "S", 4242)?.SequenceEqual(bytes) == true);
    Check("thumb: replace is atomic (no .tmp left)", FaceStorage.TryWriteThumb(thumbRoot, School, "S", 4242, Jpeg(100, 1))
        && !Directory.EnumerateFiles(Path.Combine(thumbRoot, School.ToString()), "*.tmp").Any());
    Check("thumb: student and staff with the same id do not clash", FaceStorage.TryReadThumb(thumbRoot, School, "T", 4242) is null);
    FaceStorage.DeleteThumb(thumbRoot, School, "S", 4242);
    Check("thumb: delete", FaceStorage.TryReadThumb(thumbRoot, School, "S", 4242) is null);
    FaceStorage.DeleteThumb(thumbRoot, School, "S", 4242);
    Check("thumb: delete of a missing file is quiet", true);
    Check("thumb: unwritable folder -> false, no exception", !FaceStorage.TryWriteThumb(broken.ThumbRoot, School, "S", 1, bytes));
    Check("proof: path inside the folder is accepted", FaceStorage.ResolveProof(proofRoot, @"1012\202601\a.jpg") is not null);
    Check("proof: path traversal is refused", FaceStorage.ResolveProof(proofRoot, @"..\..\secret.jpg") is null);
}

TransactionManager.ImplicitDistributedTransactions = true;          // several connections (the service opens its own) share the one scope that is rolled back
using var scope = new TransactionScope(TransactionScopeOption.Required,
    new TransactionOptions { IsolationLevel = IsolationLevel.ReadCommitted, Timeout = TimeSpan.FromMinutes(10) }, TransactionScopeAsyncFlowOption.Enabled);
await using var con = new SqlConnection(connString);
await con.OpenAsync();

async Task<int> Exec(string sql, params (string, object?)[] p)
{
    await using var c = new SqlCommand(sql, con);
    foreach (var (n, v) in p) c.Parameters.AddWithValue(n, v ?? DBNull.Value);
    return await c.ExecuteNonQueryAsync();
}
async Task<object?> Scalar(string sql, params (string, object?)[] p)
{
    await using var c = new SqlCommand(sql, con);
    foreach (var (n, v) in p) c.Parameters.AddWithValue(n, v ?? DBNull.Value);
    var r = await c.ExecuteScalarAsync();
    return r is DBNull ? null : r;
}

var hasTables = (int)(await Scalar("SELECT COUNT(*) FROM sys.tables WHERE name IN (N'Hybrid_Face_Enroll', N'Hybrid_Face_Punch')"))! == 2;
if (!hasTables)
{
    Console.WriteLine("FAIL  the face tables are missing in EduHybrid (run Face_Attendance_Migration.sql on the local database first)");
    Environment.Exit(2);
}
var before = (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_Face_Enroll"))!;

// two students of the school that the roster lists (active, in a class of the latest year)
var students = new List<int>();
await using (var c = new SqlCommand("""
SELECT TOP (3) s.StudentID FROM dbo.Student s
INNER JOIN dbo.StudentsClass sc ON sc.StudentID = s.StudentID AND sc.SchoolID = s.SchoolID
WHERE s.SchoolID = @S AND s.Status = N'Active'
  AND sc.EducationYearID = (SELECT TOP (1) EducationYearID FROM dbo.Education_Year
                            WHERE SchoolID = @S AND (Status = N'True' OR IsActive = 1)
                            ORDER BY CASE WHEN Status = N'True' THEN 0 ELSE 1 END, EducationYearID DESC)
ORDER BY s.StudentID
""", con))
{
    c.Parameters.AddWithValue("@S", School);
    await using var r = await c.ExecuteReaderAsync();
    while (await r.ReadAsync()) students.Add(r.GetInt32(0));
}
if (students.Count < 3) { Console.WriteLine("FAIL  need 3 active students in school 1012"); Environment.Exit(2); }
int s1 = students[0], s2 = students[1], s3 = students[2];
Console.WriteLine($"rows in Hybrid_Face_Enroll before: {before} (the test starts from whatever is there; everything is rolled back)");

// ---- enrolment: descriptors only in the database, thumbnail on disk
var req = new FaceEnrollRequest { UserType = "S", PersonID = s1, Consent = true, Replace = true,
    Photos = [Photo(1, 6000, 30000), Photo(2, 6000, 30000, 0x33)] };
var res = await svc.EnrollAsync(session, req, ct);
Check("enrol: succeeded (old client, sends Jpeg too)", res.Succeeded && res.Id == 2, res.Error ?? "");
var rowInfo = new List<(bool Photo, bool Thumb, int Desc, int Bytes)>();
await using (var c = new SqlCommand("""
SELECT CAST(CASE WHEN Photo IS NULL THEN 0 ELSE 1 END AS bit), CAST(CASE WHEN Thumb IS NULL THEN 0 ELSE 1 END AS bit), DATALENGTH(Descriptor),
       ISNULL(DATALENGTH(Photo), 0) + ISNULL(DATALENGTH(Thumb), 0) + DATALENGTH(Descriptor)
FROM dbo.Hybrid_Face_Enroll WHERE SchoolID = @S AND UserType = 'S' AND PersonID = @P
""", con))
{
    c.Parameters.AddWithValue("@S", School); c.Parameters.AddWithValue("@P", s1);
    await using var r = await c.ExecuteReaderAsync();
    while (await r.ReadAsync()) rowInfo.Add((r.GetBoolean(0), r.GetBoolean(1), Convert.ToInt32(r.GetValue(2)), Convert.ToInt32(r.GetValue(3))));
}
Check("enrol: 2 rows written", rowInfo.Count == 2);
Check("enrol: Photo column is NULL in every row", rowInfo.All(x => !x.Photo));
Check("enrol: Thumb column is NULL in every row (it is on disk)", rowInfo.All(x => !x.Thumb));
Check("enrol: database data per photo = 512 bytes (descriptor only)", rowInfo.All(x => x.Desc == 512 && x.Bytes == 512), string.Join(",", rowInfo.Select(x => x.Bytes)));
var onDisk = FaceStorage.TryReadThumb(thumbRoot, School, "S", s1);
Check("enrol: ONE thumbnail file for the person, equal to the first photo's thumb", onDisk is not null && onDisk.SequenceEqual(Jpeg(6000, 0x11)));
Check("enrol: only one file written for two photos", Directory.EnumerateFiles(Path.Combine(thumbRoot, School.ToString()), "S" + s1 + "*").Count() == 1);

res = await svc.EnrollAsync(session, new FaceEnrollRequest { UserType = "S", PersonID = s1, Consent = true, Photos = [Photo(3, 5000)] }, ct);
Check("enrol: new client (Thumb only, no Jpeg) succeeds", res.Succeeded, res.Error ?? "");
Check("enrol: replace puts the new thumbnail on disk", FaceStorage.TryReadThumb(thumbRoot, School, "S", s1)!.SequenceEqual(Jpeg(5000, 0x11)));
Check("enrol: replace leaves a single row", (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_Face_Enroll WHERE SchoolID = @S AND PersonID = @P AND UserType = 'S'", ("@S", School), ("@P", s1)))! == 1);

res = await svc.EnrollAsync(session, new FaceEnrollRequest { UserType = "S", PersonID = s1, Consent = true, Photos = [Photo(4, 30 * 1024)] }, ct);
Check("enrol: thumbnail over the 24 KB limit is refused", !res.Succeeded && res.Error == "face.badImage", res.Error ?? "");
res = await svc.EnrollAsync(session, new FaceEnrollRequest { UserType = "S", PersonID = s1, Consent = true, Photos = [new FaceEnrollPhoto { Descriptor = Desc(5), Thumb = "" }] }, ct);
Check("enrol: missing thumbnail is refused", !res.Succeeded && res.Error == "face.badImage", res.Error ?? "");
res = await svc.EnrollAsync(session, new FaceEnrollRequest { UserType = "S", PersonID = s1, Consent = true, Photos = [new FaceEnrollPhoto { Descriptor = Desc(5), Thumb = B64(new byte[2000]) }] }, ct);
Check("enrol: not a JPEG is refused", !res.Succeeded && res.Error == "face.badImage", res.Error ?? "");
Check("enrol: refused calls left the earlier thumbnail alone", FaceStorage.TryReadThumb(thumbRoot, School, "S", s1)!.SequenceEqual(Jpeg(5000, 0x11)));
res = await svc.EnrollAsync(session, new FaceEnrollRequest { UserType = "S", PersonID = s1, Consent = false, Photos = [Photo(6, 5000)] }, ct);
Check("enrol: consent is still required", !res.Succeeded && res.Error == "face.needConsent");

// ---- roster reads the thumbnail from disk, falls back to a legacy database thumbnail
var device = new FaceDeviceInfo(1, School, "check", "Kiosk");
res = await svc.EnrollAsync(session, new FaceEnrollRequest { UserType = "S", PersonID = s2, Consent = true, Photos = [Photo(7, 4000, 0, 0x44)] }, ct);
// a legacy row: the picture is only in the database
await Exec("""
INSERT INTO dbo.Hybrid_Face_Enroll (SchoolID, UserType, PersonID, Descriptor, Photo, Thumb, ConsentAt, ConsentBy)
VALUES (@S, 'S', @P, @D, @Ph, @T, GETDATE(), N'legacy')
""", ("@S", School), ("@P", s3), ("@D", Convert.FromBase64String(Desc(8))), ("@Ph", Jpeg(30000, 0x55)), ("@T", Jpeg(3000, 0x66)));
var roster = await svc.GetRosterAsync(device, ct);
Check("roster: no error", string.IsNullOrEmpty(roster.Error), roster.Error ?? "");
var p1 = roster.People.FirstOrDefault(x => x.T == "S" && x.Id == s1);
var p2 = roster.People.FirstOrDefault(x => x.T == "S" && x.Id == s2);
var p3 = roster.People.FirstOrDefault(x => x.T == "S" && x.Id == s3);
Console.WriteLine($"roster: {roster.People.Count} people; found {(p1 is null ? 0 : 1) + (p2 is null ? 0 : 1) + (p3 is null ? 0 : 1)} of the 3 test students");
Check("roster: thumbnail comes from the file", p1 is not null && p1.Thumb == B64(Jpeg(5000, 0x11)));
Check("roster: second person (file) too", p2 is not null && p2.Thumb == B64(Jpeg(4000, 0x44)));
Check("roster: legacy person without a file still gets the database thumbnail", p3 is not null && p3.Thumb == B64(Jpeg(3000, 0x66)));
Check("roster: descriptors are still delivered", p1 is not null && p1.D.Count == 1 && p1.D[0] == Desc(3));
// the file wins over the legacy column once both exist
FaceStorage.TryWriteThumb(thumbRoot, School, "S", s3, Jpeg(2500, 0x77));
roster = await svc.GetRosterAsync(device, ct);
Check("roster: a disk thumbnail wins over the legacy column", roster.People.First(x => x.T == "S" && x.Id == s3).Thumb == B64(Jpeg(2500, 0x77)));
FaceStorage.DeleteThumb(thumbRoot, School, "S", s3);
// a thumbnail that is gone (not enrolled with one) is fine
FaceStorage.DeleteThumb(thumbRoot, School, "S", s2);
roster = await svc.GetRosterAsync(device, ct);
Check("roster: missing thumbnail file -> empty thumb, person still listed", roster.People.First(x => x.T == "S" && x.Id == s2).Thumb == "");

// ---- delete removes the file
res = await svc.DeleteEnrollmentAsync(session, "S", s1, ct);
Check("delete: rows removed", res.Succeeded && res.Id == 1);
Check("delete: thumbnail file removed", FaceStorage.TryReadThumb(thumbRoot, School, "S", s1) is null);

// ---- unwritable disk: the old way (thumb kept in the database) so the kiosk still has a picture
res = await broken.EnrollAsync(session, new FaceEnrollRequest { UserType = "S", PersonID = s1, Consent = true, Photos = [Photo(9, 4500), Photo(10, 4500)] }, ct);
Check("unwritable folder: enrolment still succeeds", res.Succeeded, res.Error ?? "");
var kept = new List<bool>();
await using (var c = new SqlCommand("SELECT CAST(CASE WHEN Thumb IS NULL THEN 0 ELSE 1 END AS bit) FROM dbo.Hybrid_Face_Enroll WHERE SchoolID = @S AND PersonID = @P AND UserType = 'S' ORDER BY EnrollID", con))
{
    c.Parameters.AddWithValue("@S", School); c.Parameters.AddWithValue("@P", s1);
    await using var r = await c.ExecuteReaderAsync();
    while (await r.ReadAsync()) kept.Add(r.GetBoolean(0));
}
Check("unwritable folder: first row keeps the thumbnail in the database, the second does not", kept.SequenceEqual([true, false]), string.Join(",", kept));
await svc.DeleteEnrollmentAsync(session, "S", s1, ct);

// ---- proof clean-up
await Exec("DELETE FROM dbo.Hybrid_Face_Punch WHERE SchoolID = @S AND PersonID = @P", ("@S", School), ("@P", s1));
var now = new DateTime(2026, 6, 30, 12, 0, 0);
string Proof(string month, string name, byte fill = 9, DateTime? written = null)
{
    var rel = Path.Combine(School.ToString(), month, name + ".jpg");
    var full = Path.Combine(proofRoot, rel);
    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
    File.WriteAllBytes(full, Jpeg(15000, fill));
    if (written is not null) File.SetLastWriteTime(full, written.Value);
    return rel;
}
async Task<long> Punch(string? path, int daysAgo, string review = "None")
{
    return Convert.ToInt64(await Scalar("""
INSERT INTO dbo.Hybrid_Face_Punch (SchoolID, UserType, PersonID, Source, Outcome, ReviewState, ImagePath, ServerTime)
OUTPUT INSERTED.PunchID VALUES (@S, 'S', @P, N'Kiosk', N'Applied', @R, @I, @T)
""", ("@S", School), ("@P", s1), ("@R", review), ("@I", path), ("@T", now.AddDays(-daysAgo))));
}
async Task<string?> PathOf(long id) => (string?)await Scalar("SELECT ImagePath FROM dbo.Hybrid_Face_Punch WHERE PunchID = @I", ("@I", id));

var outside = Path.Combine(temp, "outside.jpg");
File.WriteAllBytes(outside, Jpeg(100, 1));
var old1 = Proof("202604", "old1"); var old2 = Proof("202604", "old2"); var old3 = Proof("202603", "old3");
var recent = Proof("202606", "recent");
var pend = Proof("202605", "pending40");                    // Pending, 40 days: kept (limit is 3 x 30)
var pendOld = Proof("202603", "pending100");                // Pending, 100 days: goes
var locked = Proof("202604", "locked");
var idOld1 = await Punch(old1, 60); var idOld2 = await Punch(old2, 61, "Approved"); var idOld3 = await Punch(old3, 95, "Rejected");
var idRecent = await Punch(recent, 5);
var idPend = await Punch(pend, 40, "Pending"); var idPendOld = await Punch(pendOld, 100, "Pending");
var idMissing = await Punch(Path.Combine(School.ToString(), "202604", "never-existed.jpg"), 70);
var idTraversal = await Punch(@"..\..\outside.jpg", 70);
var idNoImage = await Punch(null, 80);
var idLocked = await Punch(locked, 62);
var orphanOld = Proof("202603", "orphan-old", 3, now.AddDays(-120));
var orphanNew = Proof("202606", "orphan-new", 3);
Directory.CreateDirectory(Path.Combine(proofRoot, School.ToString(), "202501"));                 // an empty old month folder

FaceProofCleanup r0;
await using (var c2 = new SqlConnection(connString))
{
    await c2.OpenAsync();
    r0 = await FaceStorage.CleanProofsAsync(c2, proofRoot, now, 0, ct);
    Check("cleanup: RetentionDays 0 keeps everything", r0.FilesDeleted == 0 && r0.RowsCleared == 0 && File.Exists(Path.Combine(proofRoot, old1)) && await PathOf(idOld1) == old1);

    using var hold = new FileStream(Path.Combine(proofRoot, locked), FileMode.Open, FileAccess.Read, FileShare.None);
    var r1 = await FaceStorage.CleanProofsAsync(c2, proofRoot, now, 30, ct, batchSize: 2);       // small batches: the paging must still reach every row
    Console.WriteLine($"cleanup #1: files {r1.FilesDeleted}, freed {r1.BytesFreed / 1024} KB, rows {r1.RowsCleared}, missing {r1.MissingFiles}, orphans {r1.OrphanFilesDeleted}, folders {r1.FoldersRemoved}, failed {r1.Failed}");
    Check("cleanup: old proofs deleted (60, 61, 95 and 100 day old)", new[] { old1, old2, old3, pendOld }.All(p => !File.Exists(Path.Combine(proofRoot, p))));
    Check("cleanup: their ImagePath is NULL, rows still there", await PathOf(idOld1) is null && await PathOf(idOld2) is null && await PathOf(idOld3) is null && await PathOf(idPendOld) is null
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_Face_Punch WHERE PunchID IN (@A,@B,@C,@D)", ("@A", idOld1), ("@B", idOld2), ("@C", idOld3), ("@D", idPendOld)))! == 4);
    Check("cleanup: a 5 day old proof stays", File.Exists(Path.Combine(proofRoot, recent)) && await PathOf(idRecent) == recent);
    Check("cleanup: a Pending review keeps its proof beyond the retention (40 days)", File.Exists(Path.Combine(proofRoot, pend)) && await PathOf(idPendOld) is null && await PathOf(idPend) == pend);
    Check("cleanup: a row whose file is already gone is cleared (counted as missing)", await PathOf(idMissing) is null && r1.MissingFiles >= 1);
    Check("cleanup: a path that leaves the proof folder deletes nothing outside", File.Exists(outside) && await PathOf(idTraversal) is null);
    Check("cleanup: a file that cannot be deleted keeps its row for the next run", r1.Failed == 1 && await PathOf(idLocked) == locked && File.Exists(Path.Combine(proofRoot, locked)));
    Check("cleanup: orphan file older than the long limit is swept, a new orphan stays", !File.Exists(Path.Combine(proofRoot, orphanOld)) && File.Exists(Path.Combine(proofRoot, orphanNew)));
    Check("cleanup: empty old month folder removed", !Directory.Exists(Path.Combine(proofRoot, School.ToString(), "202501")) && !Directory.Exists(Path.Combine(proofRoot, School.ToString(), "202603")));
    Check("cleanup: row without an image is untouched", await PathOf(idNoImage) is null);
    hold.Close();
}
await using (var c3 = new SqlConnection(connString))
{
    await c3.OpenAsync();
    var r2 = await FaceStorage.CleanProofsAsync(c3, proofRoot, now, 30, ct);
    Check("cleanup #2: the released file goes now", r2.FilesDeleted == 1 && r2.Failed == 0 && await PathOf(idLocked) is null && !File.Exists(Path.Combine(proofRoot, locked)));
    var r3 = await FaceStorage.CleanProofsAsync(c3, proofRoot, now, 30, ct);
    Check("cleanup #3: nothing left to do (idempotent)", r3.FilesDeleted == 0 && r3.RowsCleared == 0 && r3.OrphanFilesDeleted == 0 && r3.Failed == 0);
    var r4 = await FaceStorage.CleanProofsAsync(c3, proofRoot, now.AddDays(100), 30, ct);
    Check("cleanup: later on, the Pending 40 day old proof goes too", await PathOf(idPend) is null && !File.Exists(Path.Combine(proofRoot, pend)) && r4.FilesDeleted >= 1);
}

// ---- review: proof read of a deleted / missing / valid file
await Exec("UPDATE dbo.Hybrid_Face_Punch SET ImagePath = NULL WHERE PunchID = @I", ("@I", idRecent));
var proof = await svc.GetProofAsync(session, idRecent, ct);
Check("review: no ImagePath -> face.noPhoto", proof.Error == "face.noPhoto");
await Exec("UPDATE dbo.Hybrid_Face_Punch SET ImagePath = @P WHERE PunchID = @I", ("@I", idRecent), ("@P", Path.Combine(School.ToString(), "202606", "gone.jpg")));
proof = await svc.GetProofAsync(session, idRecent, ct);
Check("review: ImagePath whose file is gone -> face.proofGone (no exception)", proof.Error == "face.proofGone" && proof.Jpeg is null, proof.Error ?? "");
var live = Proof("202606", "live", 0x5A);
await Exec("UPDATE dbo.Hybrid_Face_Punch SET ImagePath = @P WHERE PunchID = @I", ("@I", idRecent), ("@P", live));
proof = await svc.GetProofAsync(session, idRecent, ct);
Check("review: existing file is returned", proof.Jpeg == B64(Jpeg(15000, 0x5A)) && proof.Error is null);
await Exec("UPDATE dbo.Hybrid_Face_Punch SET ImagePath = @P WHERE PunchID = @I", ("@I", idRecent), ("@P", @"..\..\outside.jpg"));
proof = await svc.GetProofAsync(session, idRecent, ct);
Check("review: path traversal is refused", proof.Jpeg is null && proof.Error == "face.noPhoto");

// ---- one-time move of old database photos
await Exec("DELETE FROM dbo.Hybrid_Face_Enroll WHERE SchoolID = @S AND PersonID IN (@A, @B, @C)", ("@S", School), ("@A", s1), ("@B", s2), ("@C", s3));
var migRoot = Path.Combine(temp, "mig");
async Task Legacy(int person, bool withThumb, byte fill)
{
    await Exec("""
INSERT INTO dbo.Hybrid_Face_Enroll (SchoolID, UserType, PersonID, Descriptor, Photo, Thumb, ConsentAt, ConsentBy)
VALUES (@S, 'S', @P, @D, @Ph, CASE WHEN @Has = 1 THEN @T END, GETDATE(), N'legacy')
""", ("@S", School), ("@P", person), ("@D", Convert.FromBase64String(Desc(person))), ("@Ph", Jpeg(30000, fill)), ("@T", Jpeg(3000, fill)), ("@Has", withThumb ? 1 : 0));
}
await Legacy(s1, true, 0x61); await Legacy(s1, true, 0x62); await Legacy(s2, false, 0x63); await Legacy(s3, true, 0x64);
FaceStorage.TryWriteThumb(migRoot, School, "S", s3, Jpeg(3000, 0x64));          // this person's file is already on disk

await using (var c4 = new SqlConnection(connString))
{
    await c4.OpenAsync();
    var dry = await FaceStorage.MigrateEnrolmentAsync(c4, migRoot, false, ct);
    Console.WriteLine($"migration preview: photo rows {dry.RowsWithPhoto} ({dry.PhotoBytes / 1024} KB), thumb rows {dry.RowsWithThumb} ({dry.ThumbBytes / 1024} KB), people {dry.People}, thumbs to write {dry.ThumbsToWrite}, already on disk {dry.ThumbsAlreadyOnDisk}");
    Check("migration preview: counts (4 photos, 3 thumbs, 3 people, 1 to write, 1 on disk) + the rows that existed", dry.RowsWithPhoto >= 4 && dry.RowsWithThumb >= 3 && dry.People >= 3 && dry.ThumbsToWrite >= 1 && dry.ThumbsAlreadyOnDisk >= 1);
    Check("migration preview: writes nothing (no file, no row changed)", !File.Exists(FaceStorage.ThumbPath(migRoot, School, "S", s1))
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_Face_Enroll WHERE SchoolID = @S AND PersonID = @P AND Photo IS NOT NULL", ("@S", School), ("@P", s1)))! == 2);

    var brokenRun = await FaceStorage.MigrateEnrolmentAsync(c4, Path.Combine(brokenRoot, "App_Data", "t"), true, ct);
    Check("migration: a disk that cannot be written keeps the database thumbnails (no data loss)", brokenRun.Failed >= 1
        && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_Face_Enroll WHERE SchoolID = @S AND PersonID = @P AND Thumb IS NOT NULL", ("@S", School), ("@P", s1)))! == 2);

    var run = await FaceStorage.MigrateEnrolmentAsync(c4, migRoot, true, ct);
    Console.WriteLine($"migration apply: written {run.ThumbsWritten}, rows cleared {run.RowsCleared}, failed {run.Failed}");
    Check("migration: thumbnail of the person's first row is on disk, byte for byte", FaceStorage.TryReadThumb(migRoot, School, "S", s1)?.SequenceEqual(Jpeg(3000, 0x61)) == true);
    Check("migration: person without a thumbnail gets no file", FaceStorage.TryReadThumb(migRoot, School, "S", s2) is null);
    Check("migration: existing file is not overwritten", FaceStorage.TryReadThumb(migRoot, School, "S", s3)?.SequenceEqual(Jpeg(3000, 0x64)) == true);
    Check("migration: Photo and Thumb are NULL for the three people, descriptors intact", (int)(await Scalar("""
SELECT COUNT(*) FROM dbo.Hybrid_Face_Enroll WHERE SchoolID = @S AND PersonID IN (@A, @B, @C) AND Photo IS NULL AND Thumb IS NULL AND DATALENGTH(Descriptor) = 512
""", ("@S", School), ("@A", s1), ("@B", s2), ("@C", s3)))! == 4);
    var again = await FaceStorage.MigrateEnrolmentAsync(c4, migRoot, true, ct);
    Check("migration: running again changes nothing (idempotent)", again.ThumbsWritten == 0 && again.RowsCleared == 0 && again.Failed == 0);
}

Console.WriteLine();
Console.WriteLine($"{passed} passed, {failed} failed  (database changes are rolled back: the scope is never completed)");
// leaving without scope.Complete() rolls everything back
GC.KeepAlive(scope);
try { Directory.Delete(temp, true); } catch { /* temp folder, best effort */ }
Environment.Exit(failed == 0 ? 0 : 1);

sealed class FakeEnv : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
{
    public FakeEnv(string root) { ContentRootPath = root; WebRootPath = root; }
    public string ApplicationName { get; set; } = "FaceStorageCheck";
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    public string WebRootPath { get; set; }
    public string EnvironmentName { get; set; } = "Development";
    public string ContentRootPath { get; set; }
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}