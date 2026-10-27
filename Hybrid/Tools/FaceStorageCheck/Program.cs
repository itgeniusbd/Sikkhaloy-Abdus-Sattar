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
                            WHERE SchoolID = @S AND (Status = N'True' OR IsActive = 1 OR StartDate <= CONVERT(date, GETDATE()))
                            ORDER BY CASE WHEN StartDate <= CONVERT(date, GETDATE()) AND ISNULL(EndDate, '9999-12-31') >= CONVERT(date, GETDATE()) THEN 0
                                          WHEN IsActive = 1 THEN 1 WHEN Status = N'True' THEN 2 ELSE 3 END, StartDate DESC, EducationYearID DESC)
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

// ---- proof policy: which punches keep a picture (pure decisions, no database)
{
    var pol = new FaceProofPolicy();
    Check("policy: defaults are 14 days, 1 % sample, client skip on", pol.RetentionDays == 14 && pol.SamplePercent == 1 && pol.ClientSkip && FaceStorage.DefaultRetentionDays == 14);
    Check("policy: confident line = limit - margin (0.50 - 0.08 = 0.42), client skip line 0.39", Math.Abs(pol.ConfidentScore(0.5, 0.08) - 0.42) < 1e-9 && Math.Abs(pol.ClientSkipScore(0.5, 0.08) - 0.39) < 1e-9);
    Check("policy: ClientSkip off -> skip score 0 (the device always uploads)", new FaceProofPolicy { ClientSkip = false }.ClientSkipScore(0.5, 0.08) == 0);
    Check("policy: a bigger ConfidentMargin is stricter, a smaller one never loosens the school's margin", Math.Abs(new FaceProofPolicy { ConfidentMargin = 0.15 }.ConfidentScore(0.5, 0.08) - 0.35) < 1e-9
        && Math.Abs(new FaceProofPolicy { ConfidentMargin = 0.02 }.ConfidentScore(0.5, 0.08) - 0.42) < 1e-9);
    IConfiguration C(params (string, string)[] kv) => new ConfigurationBuilder().AddInMemoryCollection(kv.ToDictionary(x => x.Item1, x => (string?)x.Item2)).Build();
    var fromCfg = FaceProofPolicy.FromConfig(C(("FaceProof:RetentionDays", "7"), ("FaceProof:SamplePercent", "5"), ("FaceProof:ClientSkip", "false"), ("FaceProof:ConfidentMargin", "0.1")));
    Check("policy: config is read; SamplePercent is clamped to 2", fromCfg.RetentionDays == 7 && fromCfg.SamplePercent == 2 && !fromCfg.ClientSkip && fromCfg.ConfidentMargin == 0.1);
    Check("policy: negative SamplePercent -> 0; empty config -> defaults", FaceProofPolicy.FromConfig(C(("FaceProof:SamplePercent", "-3"))).SamplePercent == 0
        && FaceProofPolicy.FromConfig(C()).RetentionDays == 14 && FaceProofPolicy.FromConfig(null).SamplePercent == 1);

    // sample: first 8 hex digits of the punch id (face-core.js sampleHit does the same)
    Check("sample: id 00000000-... is in a 1 % sample", pol.IsSampled(Guid.Parse("00000000-0000-4000-8000-000000000000".Replace("00000000-0000", "00000000-0001")), null));
    Check("sample: id 02000000-... (0.78 %) is in, 03000000-... (1.17 %) is out", pol.IsSampled(Guid.Parse("02000000-1111-4111-8111-111111111111"), null) && !pol.IsSampled(Guid.Parse("03000000-1111-4111-8111-111111111111"), null));
    Check("sample: ffffffff-... is out; 0 % never samples; 100 % always", !pol.IsSampled(Guid.Parse("ffffffff-1111-4111-8111-111111111111"), null)
        && !new FaceProofPolicy { SamplePercent = 0 }.IsSampled(Guid.Parse("00000000-1111-4111-8111-111111111111"), null)
        && new FaceProofPolicy { SamplePercent = 100 }.IsSampled(Guid.Parse("ffffffff-1111-4111-8111-111111111111"), null));
    var hits = 0;
    for (var i = 0; i < 20000; i++) if (pol.IsSampled(Guid.NewGuid(), null)) hits++;
    Check("sample: 20 000 random ids at 1 % -> about 200 hits", hits is > 120 and < 280, hits.ToString());
    Check("sample: no id -> the picture hash decides; neither -> no sample", pol.IsSampled(Guid.Empty, [0, 0, 0, 1]) && !pol.IsSampled(Guid.Empty, [0xff, 0, 0, 0]) && !pol.IsSampled(Guid.Empty, null));

    FaceProofFacts F(bool rejected = false, bool review = false, string[]? flags = null, double? score = 0.30, bool phone = false, double? dist = 10, double? acc = 12,
        bool liveReq = false, bool? live = true, string id = "ffffffff-1111-4111-8111-111111111111") =>
        new(rejected, review, flags ?? [], score, 0.5, 0.08, phone, dist, 100, acc, liveReq, live, Guid.Parse(id), null);
    FaceProofDecision D(FaceProofFacts f) => pol.Decide(f);
    Check("decide: clean confident kiosk punch -> NO picture", D(F()) is { Keep: false, Why: "Confident" });
    Check("decide: clean confident phone punch well inside with good GPS -> NO picture", D(F(phone: true, dist: 30, acc: 15)) is { Keep: false });
    Check("decide: refused punch -> picture", D(F(rejected: true)) is { Keep: true, Why: "Rejected" });
    Check("decide: waiting for review -> picture", D(F(review: true)) is { Keep: true, Why: "Review" });
    foreach (var flag in new[] { "LowScore", "RepeatImage", "Mock", "ConstantFix" })
        Check($"decide: flag {flag} -> picture", D(F(flags: [flag])) is { Keep: true, Why: "Flagged" });
    Check("decide: LateArrived alone is not a reason", D(F(flags: ["LateArrived"])) is { Keep: false });
    Check("decide: score 0.43 (above the confident line 0.42) -> picture", D(F(score: 0.43)) is { Keep: true, Why: "LowConfidence" });
    Check("decide: score exactly 0.42 -> no picture; unknown score -> picture", D(F(score: 0.42)) is { Keep: false } && D(F(score: null)) is { Keep: true });
    Check("decide: liveness required but not proven -> picture", D(F(liveReq: true, live: false)) is { Keep: true, Why: "WeakLiveness" } && D(F(liveReq: true, live: null)) is { Keep: true }
        && D(F(liveReq: true, live: true)) is { Keep: false });
    Check("decide: phone at the edge of the area (81 of 100 m) -> picture, 80 m -> none", D(F(phone: true, dist: 81)) is { Keep: true, Why: "GeofenceEdge" } && D(F(phone: true, dist: 80)) is { Keep: false });
    Check("decide: phone with weak GPS (61 m) -> picture, 60 m -> none; the kiosk ignores GPS", D(F(phone: true, acc: 61)) is { Keep: true, Why: "WeakGps" } && D(F(phone: true, acc: 60)) is { Keep: false }
        && D(F(phone: false, dist: 99, acc: 140)) is { Keep: false });
    Check("decide: clean punch inside the audit sample -> picture (Sample)", D(F(id: "00000000-1111-4111-8111-111111111111")) is { Keep: true, Why: "Sample" });
}

// ---- proof policy through the service: StoreProof writes (or not) the file
{
    ConfigurationBuilder Cb(string sample) { var b = new ConfigurationBuilder(); b.AddInMemoryCollection(new Dictionary<string, string?> { ["FaceProof:SamplePercent"] = sample }); return b; }
    FaceAttendanceService Svc(string root, string sample) => new(new EduConnectionFactory(cfg), new FakeEnv(root), null!, NullLogger<FaceAttendanceService>.Instance, Cb(sample).Build());
    var sp = Path.Combine(temp, "policy");
    Directory.CreateDirectory(sp);
    var sv = Svc(sp, "0");
    var svSample = Svc(sp, "1");          // SamplePercent is capped at 2, so a sampled punch id is used below
    var when = new DateTime(2026, 6, 30, 9, 0, 0);
    var sampledId = Guid.Parse("00000000-2222-4222-8222-222222222222");      // share 0 % -> inside every sample
    FaceProofFacts Fx(bool rejected = false, bool review = false, double? score = 0.30, Guid? id = null) =>
        new(rejected, review, [], score, 0.5, 0.08, false, 5, 100, 10, false, true, id ?? Guid.Parse("ffffffff-2222-4222-8222-222222222222"), null);
    var tiny = Jpeg(4000, 0x21);
    var (pClean, dClean) = sv.StoreProof(School, when, tiny, Fx());      // sv has SamplePercent 0
    Check("store: clean confident punch -> no file, no path", pClean is null && dClean is { Keep: false, Why: "Confident" } && !Directory.Exists(Path.Combine(sv.ProofRoot, School.ToString())));
    var (pNone, dNone) = sv.StoreProof(School, when, null, Fx(rejected: true));
    Check("store: no image sent -> nothing to keep", pNone is null && dNone.Why == "NoImage");
    var (pLow, dLow) = sv.StoreProof(School, when, tiny, Fx(score: 0.44));
    Check("store: low-confidence punch -> file written, byte for byte", pLow is not null && File.ReadAllBytes(Path.Combine(sv.ProofRoot, pLow)).SequenceEqual(tiny) && dLow.Why == "LowConfidence");
    var (pRej, _) = sv.StoreProof(School, when, tiny, Fx(rejected: true));
    var (pRev, _) = sv.StoreProof(School, when, tiny, Fx(review: true));
    Check("store: refused and pending-review punches keep their picture", pRej is not null && pRev is not null && File.Exists(Path.Combine(sv.ProofRoot, pRej)) && File.Exists(Path.Combine(sv.ProofRoot, pRev)));
    var (pSample, dSample) = svSample.StoreProof(School, when, tiny, Fx(id: sampledId));
    Check("store: a clean 4 KB punch inside the audit sample is kept (Sample)", pSample is not null && dSample.Why == "Sample");
    var old20 = Jpeg(20 * 1024, 0x31);
    var (pBigSample, dBigSample) = svSample.StoreProof(School, when, old20, Fx(id: sampledId));
    Check("store: old client, 20 KB picture, would only be a sample -> dropped (Oversize)", pBigSample is null && dBigSample is { Keep: false, Why: "Oversize" });
    var (pBigEvid, dBigEvid) = sv.StoreProof(School, when, Jpeg(40 * 1024, 0x32), Fx(score: 0.47));
    Check("store: old client, 40 KB picture of a low-confidence punch -> kept as evidence (no resizer on the server)", pBigEvid is not null && dBigEvid.Keep && new FileInfo(Path.Combine(sv.ProofRoot, pBigEvid)).Length == 40 * 1024);
    var (pFail, dFail) = Svc(brokenRoot, "0").StoreProof(School, when, tiny, Fx(rejected: true));
    Check("store: unwritable folder -> no path, punch still fine (WriteFailed)", pFail is null && dFail.Why == "WriteFailed");
}

// ---- whole punches through the service (refused ones only: nothing is notified): the server decides, old clients still work
{
    await Exec("""
IF EXISTS (SELECT 1 FROM dbo.Hybrid_Face_Setting WHERE SchoolID = @S)
    UPDATE dbo.Hybrid_Face_Setting SET KioskEnabled = 1, Latitude = 23.8103, Longitude = 90.4125, RadiusMeters = 100, StudentLiveness = 0, TeacherLiveness = 0, MaxDistance = 0.5, LowScoreMargin = 0.08, RejectMock = 1 WHERE SchoolID = @S
ELSE
    INSERT INTO dbo.Hybrid_Face_Setting (SchoolID, KioskEnabled, TeacherPhoneEnabled) VALUES (@S, 1, 0);
UPDATE dbo.Hybrid_Face_Setting SET Latitude = 23.8103, Longitude = 90.4125, RadiusMeters = 100, MaxDistance = 0.5, LowScoreMargin = 0.08, RejectMock = 1, StudentLiveness = 0 WHERE SchoolID = @S;
""", ("@S", School));
    await Exec("DELETE FROM dbo.Hybrid_Face_Enroll WHERE SchoolID = @S AND PersonID = @P AND UserType = 'S'", ("@S", School), ("@P", s1));
    var en = await svc.EnrollAsync(session, new FaceEnrollRequest { UserType = "S", PersonID = s1, Consent = true, Replace = true, Photos = [Photo(1, 3000)] }, ct);
    Check("punch: test student enrolled", en.Succeeded, en.Error ?? "");
    string Live(float seed, double dist)
    {
        var f = new float[128];
        for (var i = 0; i < f.Length; i++) f[i] = (float)Math.Sin(seed + i) + (float)(dist / Math.Sqrt(128));
        var bytes = new byte[512];
        Buffer.BlockCopy(f, 0, bytes, 0, 512);
        return B64(bytes);
    }
    FacePunchRequest Rq(double dist, byte[]? image, bool? live = true, bool? mock = null) => new()
    {
        ClientPunchId = Guid.NewGuid(), UserType = "S", PersonID = s1, Descriptor = Live(1, dist), Image = image is null ? null : B64(image),
        Latitude = 23.8103, Longitude = 90.4125, AccuracyM = 10, LivenessPassed = live, MockLocation = mock
    };
    async Task<(string? Reason, string? Path, int Rows)> Run(FacePunchRequest r)
    {
        var res2 = await svc.PunchFromDeviceAsync(device, r, ct);
        var path = (string?)await Scalar("SELECT ImagePath FROM dbo.Hybrid_Face_Punch WHERE SchoolID = @S AND ClientPunchId = @C", ("@S", School), ("@C", r.ClientPunchId));
        var rows = (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_Face_Punch WHERE SchoolID = @S AND ClientPunchId = @C", ("@S", School), ("@C", r.ClientPunchId)))!;
        return (res2.Reason, path, rows);
    }
    var near = await Run(Rq(0.55, Jpeg(4000, 0x41)));
    Check("punch: a near miss (0.55) is logged for review and keeps its small picture", near.Reason == "NoMatch" && near.Rows == 1 && near.Path is not null && File.ReadAllBytes(Path.Combine(proofRoot, near.Path)).SequenceEqual(Jpeg(4000, 0x41)), $"{near.Reason} rows {near.Rows} path {near.Path}");
    var farR = await Run(Rq(0.95, Jpeg(4000, 0x42)));
    Check("punch: a clear stranger (0.95) is not logged and keeps no picture", farR.Reason == "NoMatch" && farR.Rows == 0 && farR.Path is null);
    var oldClient = await Run(Rq(0.55, Jpeg(30 * 1024, 0x43)));
    Check("punch: old client, 30 KB picture, near miss -> accepted and kept (server limit is 48 KB)", oldClient.Rows == 1 && oldClient.Path is not null && new FileInfo(Path.Combine(proofRoot, oldClient.Path)).Length == 30 * 1024, $"rows {oldClient.Rows} path {oldClient.Path}");
    var tooBig = await Run(Rq(0.55, Jpeg(60 * 1024, 0x44)));
    Check("punch: a picture over 48 KB is dropped, the refused punch is still logged without a picture", tooBig.Rows == 1 && tooBig.Path is null);
    var noImg = await Run(Rq(0.55, null));
    Check("punch: a client that skipped the picture -> punch still logged, no picture", noImg.Rows == 1 && noImg.Path is null);
    var mock = await Run(Rq(0.30, Jpeg(4000, 0x45), mock: true));
    Check("punch: fake GPS (refused) keeps its picture", mock.Reason == "Mock" && mock.Rows == 1 && mock.Path is not null, $"{mock.Reason} rows {mock.Rows}");
    await Exec("UPDATE dbo.Hybrid_Face_Setting SET StudentLiveness = 1 WHERE SchoolID = @S", ("@S", School));
    var weak = await Run(Rq(0.30, Jpeg(4000, 0x46), live: false));
    Check("punch: liveness not proven (refused) keeps its picture", weak.Reason == "Liveness" && weak.Rows == 1 && weak.Path is not null, $"{weak.Reason} rows {weak.Rows}");
    await Exec("UPDATE dbo.Hybrid_Face_Setting SET StudentLiveness = 0 WHERE SchoolID = @S", ("@S", School));

    var cfgDto = await svc.GetKioskConfigAsync(device, ct);
    Check("kiosk config: carries the skip score (0.39) and the sample (1 %)", Math.Abs(cfgDto.ProofSkipScore - 0.39) < 1e-9 && cfgDto.ProofSamplePercent == 1, $"{cfgDto.ProofSkipScore} {cfgDto.ProofSamplePercent}");
    var setDto = await svc.GetSettingsAsync(session, ct: ct);
    Check("settings: read-only policy (14 days, 1 %, confident 0.42)", setDto.ProofRetentionDays == 14 && setDto.ProofSamplePercent == 1 && Math.Abs(setDto.ProofConfidentScore - 0.42) < 1e-9, $"{setDto.ProofRetentionDays} {setDto.ProofSamplePercent} {setDto.ProofConfidentScore}");

    // review list: the near miss is Pending; clean applied punches are listed under "Clean" only
    await Exec("INSERT INTO dbo.Hybrid_Face_Punch (SchoolID, UserType, PersonID, Source, Outcome, ReviewState, Score, ServerTime) VALUES (@S, 'S', @P, N'Kiosk', N'Applied', N'None', 0.2, GETDATE())", ("@S", School), ("@P", s1));
    var pendList = await svc.ListReviewAsync(session, FaceReviewStates.Pending, 30, ct);
    var clean = await svc.ListReviewAsync(session, FaceReviewStates.Clean, 30, ct);
    var all = await svc.ListReviewAsync(session, "All", 30, ct);
    Check("review: Pending lists the near miss, not the clean punch", pendList.Rows.Count >= 1 && pendList.Rows.All(x => x.ReviewState == "Pending"));
    Check("review: Clean lists the clean applied punch with no picture, none of the pending ones", clean.Rows.Any(x => x.PersonID == s1 && x.Outcome == "Applied" && !x.HasImage) && clean.Rows.All(x => x.ReviewState == "None" && x.Outcome == "Applied"));
    Check("review: All still hides clean punches (it never did list them)", all.Rows.All(x => x.ReviewState != "None"));
    Check("review: page carries the retention (14 days) for the 'photo deleted' note", pendList.ProofRetentionDays == 14 && clean.ProofRetentionDays == 14);
}

// ---- retention: the default is 14 days (was 30); a pending review keeps its picture 3 x as long
{
    var rnow = new DateTime(2026, 6, 30, 12, 0, 0);
    string RProof(string name) { var rel = Path.Combine(School.ToString(), "202606", "r14-" + name + ".jpg"); var full = Path.Combine(proofRoot, rel); Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.WriteAllBytes(full, Jpeg(4000, 5)); return rel; }
    async Task<long> RPunch(string path, int daysAgo, string review = "None") => Convert.ToInt64(await Scalar("""
INSERT INTO dbo.Hybrid_Face_Punch (SchoolID, UserType, PersonID, Source, Outcome, ReviewState, ImagePath, ServerTime)
OUTPUT INSERTED.PunchID VALUES (@S, 'S', @P, N'Kiosk', N'Applied', @R, @I, @T)
""", ("@S", School), ("@P", s1), ("@R", review), ("@I", path), ("@T", rnow.AddDays(-daysAgo))));
    async Task<string?> RPathOf(long id) => (string?)await Scalar("SELECT ImagePath FROM dbo.Hybrid_Face_Punch WHERE PunchID = @I", ("@I", id));
    var f10 = RProof("d10"); var f13 = RProof("d13"); var f15 = RProof("d15"); var f20 = RProof("d20"); var p30 = RProof("p30"); var p41 = RProof("p41"); var p43 = RProof("p43");
    var i10 = await RPunch(f10, 10); var i13 = await RPunch(f13, 13); var i15 = await RPunch(f15, 15); var i20 = await RPunch(f20, 20);
    var j30 = await RPunch(p30, 30, "Pending"); var j41 = await RPunch(p41, 41, "Pending"); var j43 = await RPunch(p43, 43, "Pending");
    await using var c5 = new SqlConnection(connString);
    await c5.OpenAsync();
    var rr = await FaceStorage.CleanProofsAsync(c5, proofRoot, rnow, FaceStorage.DefaultRetentionDays, ct);
    Check("retention 14d: pictures of 10 and 13 days stay", File.Exists(Path.Combine(proofRoot, f10)) && File.Exists(Path.Combine(proofRoot, f13)) && await RPathOf(i10) == f10 && await RPathOf(i13) == f13);
    Check("retention 14d: pictures of 15 and 20 days are deleted, rows stay with ImagePath NULL", !File.Exists(Path.Combine(proofRoot, f15)) && !File.Exists(Path.Combine(proofRoot, f20))
        && await RPathOf(i15) is null && await RPathOf(i20) is null && (int)(await Scalar("SELECT COUNT(*) FROM dbo.Hybrid_Face_Punch WHERE PunchID IN (@A, @B)", ("@A", i15), ("@B", i20)))! == 2);
    Check("retention 14d: a Pending review keeps its picture 3 x as long (30 and 41 days stay, 43 goes)", File.Exists(Path.Combine(proofRoot, p30)) && File.Exists(Path.Combine(proofRoot, p41)) && !File.Exists(Path.Combine(proofRoot, p43))
        && await RPathOf(j30) == p30 && await RPathOf(j41) == p41 && await RPathOf(j43) is null);
    var rr2 = await FaceStorage.CleanProofsAsync(c5, proofRoot, rnow, FaceStorage.DefaultRetentionDays, ct);
    Check("retention 14d: running again does nothing (idempotent)", rr2.FilesDeleted == 0 && rr2.RowsCleared == 0 && rr2.Failed == 0);
    _ = rr;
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