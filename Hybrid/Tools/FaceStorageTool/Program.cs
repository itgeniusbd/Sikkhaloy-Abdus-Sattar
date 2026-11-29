using Microsoft.Data.SqlClient;
using Sikkhaloy.SyncApi.Services.Face;

// One-time move of the OLD face enrolment pictures out of the database.
//
//   dotnet run -- --connection "<connection string>" --thumb-root "<SyncApi content root>\App_Data\face-thumb"            (dry run: nothing is written)
//   dotnet run -- --connection "<connection string>" --thumb-root "<SyncApi content root>\App_Data\face-thumb" --apply    (writes files, empties columns)
//
// What it does, per person who still has pictures in Hybrid_Face_Enroll:
//   1. writes the person's small thumbnail to {thumb-root}\{school}\{S|T}{personId}.jpg (only when that file does not exist yet),
//   2. checks the file is on disk with the same size,
//   3. only then sets Photo = NULL and Thumb = NULL on that person's rows (Photo was never read by anything; the thumbnail is what the gate shows).
// The face descriptors (what matching uses) are never touched. A person whose file could not be written keeps everything in the database.
// Running it again is harmless. After --apply, shrink the freed space with the optional step in Face_Storage_Migration.sql.
//
// The connection string is read from --connection or the environment variable FACE_STORAGE_CONNECTION (it is never printed).
// Run it against the LIVE database only yourself, after a backup; the tool was only run against the local test database.

string? Arg(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

var apply = args.Contains("--apply");
var connection = Arg("--connection") ?? Environment.GetEnvironmentVariable("FACE_STORAGE_CONNECTION");
var thumbRoot = Arg("--thumb-root");
if (args.Contains("--help") || string.IsNullOrWhiteSpace(connection) || string.IsNullOrWhiteSpace(thumbRoot))
{
    Console.WriteLine("Usage: FaceStorageTool --connection <connection string> --thumb-root <folder> [--apply]");
    Console.WriteLine("       (or set FACE_STORAGE_CONNECTION). Without --apply nothing is written.");
    return string.IsNullOrWhiteSpace(connection) || string.IsNullOrWhiteSpace(thumbRoot) ? 2 : 0;
}

await using var con = new SqlConnection(connection);
await con.OpenAsync();
Console.WriteLine($"Database: {con.Database}   Mode: {(apply ? "APPLY" : "dry run")}   Thumb folder: {thumbRoot}");
var r = await FaceStorage.MigrateEnrolmentAsync(con, thumbRoot!, apply, CancellationToken.None);
Console.WriteLine($"Photo column : {r.RowsWithPhoto} rows, {r.PhotoBytes / 1024.0 / 1024.0:0.00} MB");
Console.WriteLine($"Thumb column : {r.RowsWithThumb} rows, {r.ThumbBytes / 1024.0 / 1024.0:0.00} MB");
Console.WriteLine($"People with pictures: {r.People}; thumbnails already on disk: {r.ThumbsAlreadyOnDisk}; to write: {r.ThumbsToWrite}");
if (apply)
    Console.WriteLine($"Written: {r.ThumbsWritten}; rows emptied: {r.RowsCleared}; failed (left untouched): {r.Failed}");
else
    Console.WriteLine("Dry run: nothing was written. Add --apply to do it.");
return r.Failed == 0 ? 0 : 1;