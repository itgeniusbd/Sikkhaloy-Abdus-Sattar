using System.Data;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face;

public sealed partial class FaceAttendanceService
{
    private const int PeopleCap = 400;
    private const int MaxProofBytes = FaceStorage.ProofMaxBytes;
    private const int MaxThumbBytes = FaceStorage.ThumbMaxBytes;
    private const int MaxProfilePhotoBytes = 4 * 1024 * 1024;

    /// <summary>Students (current class list) or teachers / staff with their enrolment count, for the enrolment page.</summary>
    public async Task<FacePeopleDto> ListPeopleAsync(
        SessionSnapshot session, string? kind, int classId, string? query, bool onlyMissing, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return new FacePeopleDto { SchemaReady = false };
            var like = "%" + (query ?? "").Trim().Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%";
            return kind == FaceKinds.Teacher
                ? await ListTeachersAsync(con, session, like, onlyMissing, ct)
                : await ListStudentsAsync(con, session, classId, like, onlyMissing, ct);
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face people list failed.");
            return new FacePeopleDto { LoadError = "face.dbError" };
        }
    }

    private static async Task<FacePeopleDto> ListStudentsAsync(
        SqlConnection con, SessionSnapshot session, int classId, string like, bool onlyMissing, CancellationToken ct)
    {
        var year = session.EducationYearID > 0 ? session.EducationYearID : await CurrentYearAsync(con, null, session.SchoolID, ct);
        var dto = new FacePeopleDto();

        await using (var classes = new SqlCommand("""
SELECT c.ClassID, ISNULL(c.Class, N'') AS Name
FROM dbo.CreateClass AS c
WHERE c.SchoolID = @SchoolID
  AND EXISTS (SELECT 1 FROM dbo.StudentsClass AS sc WHERE sc.SchoolID = @SchoolID AND sc.EducationYearID = @Year AND sc.ClassID = c.ClassID)
ORDER BY ISNULL(c.SN, 0), c.ClassID
""", con))
        {
            classes.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            classes.Parameters.Add("@Year", SqlDbType.Int).Value = year;
            await using var reader = await classes.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                dto.Classes.Add(new FaceClassOptionDto { ClassID = reader.GetInt32(0), Name = reader.GetString(1).Trim() });
        }

        const string filter = """
FROM dbo.StudentsClass AS sc
INNER JOIN dbo.Student AS s ON s.StudentID = sc.StudentID
LEFT JOIN dbo.CreateClass AS c ON c.ClassID = sc.ClassID
WHERE sc.SchoolID = @SchoolID AND sc.EducationYearID = @Year AND s.Status = N'Active'
  AND (@ClassID = 0 OR sc.ClassID = @ClassID)
  AND (@Like = N'%%' OR s.StudentsName LIKE @Like OR s.ID LIKE @Like)
  AND (@OnlyMissing = 0 OR NOT EXISTS (SELECT 1 FROM dbo.Hybrid_Face_Enroll AS e
        WHERE e.SchoolID = @SchoolID AND e.UserType = 'S' AND e.PersonID = s.StudentID AND e.IsActive = 1))
""";
        await using (var count = new SqlCommand("""
SELECT COUNT(*), ISNULL(SUM(x.E), 0) FROM (
SELECT DISTINCT s.StudentID,
       CASE WHEN EXISTS (SELECT 1 FROM dbo.Hybrid_Face_Enroll AS e
            WHERE e.SchoolID = @SchoolID AND e.UserType = 'S' AND e.PersonID = s.StudentID AND e.IsActive = 1) THEN 1 ELSE 0 END AS E
""" + "\n" + filter + ") AS x", con))
        {
            AddStudentFilter(count, session.SchoolID, year, classId, like, onlyMissing);
            await using var reader = await count.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                dto.Total = reader.GetInt32(0);
                dto.EnrolledPeople = reader.GetInt32(1);
            }
        }

        await using var list = new SqlCommand($"""
SELECT TOP ({PeopleCap}) s.StudentID, s.ID, s.StudentsName, ISNULL(c.Class, N'') AS ClassName, ISNULL(sc.RollNo, N'') AS RollNo,
       (SELECT COUNT(*) FROM dbo.Hybrid_Face_Enroll AS e
         WHERE e.SchoolID = @SchoolID AND e.UserType = 'S' AND e.PersonID = s.StudentID AND e.IsActive = 1) AS Enrolled,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.Student_Image AS i WHERE i.StudentImageID = s.StudentImageID AND DATALENGTH(i.Image) > 0)
                 THEN 1 ELSE 0 END AS bit) AS HasPhoto
{filter}
ORDER BY ISNULL(c.SN, 0), sc.ClassID, CASE WHEN ISNUMERIC(sc.RollNo) = 1 THEN CAST(sc.RollNo AS INT) ELSE 0 END, s.StudentID
""", con);
        AddStudentFilter(list, session.SchoolID, year, classId, like, onlyMissing);
        await using (var reader = await list.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var roll = reader.GetString(4).Trim();
                dto.People.Add(new FacePersonDto
                {
                    UserType = FaceKinds.Student,
                    PersonID = reader.GetInt32(0),
                    Code = reader.GetString(1).Trim(),
                    Name = reader.GetString(2).Trim(),
                    Info = reader.GetString(3).Trim() + (roll.Length > 0 ? " · #" + roll : ""),
                    Enrolled = reader.GetInt32(5),
                    HasProfilePhoto = reader.GetBoolean(6)
                });
            }
        }
        dto.Capped = dto.Total > dto.People.Count;
        return dto;
    }

    private static void AddStudentFilter(SqlCommand cmd, int schoolId, int year, int classId, string like, bool onlyMissing)
    {
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Year", SqlDbType.Int).Value = year;
        cmd.Parameters.Add("@ClassID", SqlDbType.Int).Value = classId;
        cmd.Parameters.Add("@Like", SqlDbType.NVarChar, 200).Value = like;
        cmd.Parameters.Add("@OnlyMissing", SqlDbType.Bit).Value = onlyMissing;
    }

    private static async Task<FacePeopleDto> ListTeachersAsync(
        SqlConnection con, SessionSnapshot session, string like, bool onlyMissing, CancellationToken ct)
    {
        var dto = new FacePeopleDto();
        const string filter = """
FROM dbo.VW_Emp_Info AS v
WHERE v.SchoolID = @SchoolID AND v.Job_Status = N'Active'
  AND (@Like = N'%%' OR LTRIM(RTRIM(ISNULL(v.FirstName, N'') + N' ' + ISNULL(v.LastName, N''))) LIKE @Like OR v.ID LIKE @Like)
  AND (@OnlyMissing = 0 OR NOT EXISTS (SELECT 1 FROM dbo.Hybrid_Face_Enroll AS e
        WHERE e.SchoolID = @SchoolID AND e.UserType = 'T' AND e.PersonID = v.EmployeeID AND e.IsActive = 1))
""";
        await using (var count = new SqlCommand("""
SELECT COUNT(*), ISNULL(SUM(x.E), 0) FROM (
SELECT v.EmployeeID,
       CASE WHEN EXISTS (SELECT 1 FROM dbo.Hybrid_Face_Enroll AS e
            WHERE e.SchoolID = @SchoolID AND e.UserType = 'T' AND e.PersonID = v.EmployeeID AND e.IsActive = 1) THEN 1 ELSE 0 END AS E
""" + "\n" + filter + ") AS x", con))
        {
            count.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            count.Parameters.Add("@Like", SqlDbType.NVarChar, 200).Value = like;
            count.Parameters.Add("@OnlyMissing", SqlDbType.Bit).Value = onlyMissing;
            await using var reader = await count.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                dto.Total = reader.GetInt32(0);
                dto.EnrolledPeople = Convert.ToInt32(reader.GetValue(1));
            }
        }

        await using var list = new SqlCommand($"""
SELECT TOP ({PeopleCap}) v.EmployeeID, ISNULL(v.ID, N''), LTRIM(RTRIM(ISNULL(v.FirstName, N'') + N' ' + ISNULL(v.LastName, N''))),
       ISNULL(v.Designation, N''),
       (SELECT COUNT(*) FROM dbo.Hybrid_Face_Enroll AS e
         WHERE e.SchoolID = @SchoolID AND e.UserType = 'T' AND e.PersonID = v.EmployeeID AND e.IsActive = 1) AS Enrolled,
       CAST(CASE WHEN DATALENGTH(v.Image) > 0 THEN 1 ELSE 0 END AS bit) AS HasPhoto
{filter}
ORDER BY v.ID
""", con);
        list.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
        list.Parameters.Add("@Like", SqlDbType.NVarChar, 200).Value = like;
        list.Parameters.Add("@OnlyMissing", SqlDbType.Bit).Value = onlyMissing;
        await using (var reader = await list.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                dto.People.Add(new FacePersonDto
                {
                    UserType = FaceKinds.Teacher,
                    PersonID = reader.GetInt32(0),
                    Code = reader.GetString(1).Trim(),
                    Name = reader.GetString(2).Trim(),
                    Info = reader.GetString(3).Trim(),
                    Enrolled = reader.GetInt32(4),
                    HasProfilePhoto = reader.GetBoolean(5)
                });
            }
        }
        dto.Capped = dto.Total > dto.People.Count;
        return dto;
    }

    /// <summary>The person's existing profile photo (base64 JPEG / PNG as stored) so the browser can build the face from it.</summary>
    public async Task<FaceProfilePhotoDto> GetProfilePhotoAsync(
        SessionSnapshot session, string? kind, int personId, CancellationToken ct)
    {
        if (!FaceKinds.IsValid(kind) || personId <= 0)
            return new FaceProfilePhotoDto { Error = "face.badRequest" };
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand(kind == FaceKinds.Student
                ? """
SELECT i.Image FROM dbo.Student AS s
INNER JOIN dbo.Student_Image AS i ON i.StudentImageID = s.StudentImageID
WHERE s.StudentID = @Id AND s.SchoolID = @SchoolID
"""
                : "SELECT Image FROM dbo.VW_Emp_Info WHERE EmployeeID = @Id AND SchoolID = @SchoolID", con);
            cmd.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
            var value = await cmd.ExecuteScalarAsync(ct);
            if (value is not byte[] bytes || bytes.Length == 0)
                return new FaceProfilePhotoDto { Error = "face.noPhoto" };
            if (bytes.Length > MaxProfilePhotoBytes)
                return new FaceProfilePhotoDto { Error = "face.photoTooBig" };
            return new FaceProfilePhotoDto { Jpeg = Convert.ToBase64String(bytes) };
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face profile photo load failed.");
            return new FaceProfilePhotoDto { Error = "face.dbError" };
        }
    }

    /// <summary>
    /// Save the enrolled faces of one person (consent required). Replaces the earlier photos unless Replace = false.
    /// The database keeps only the descriptors; the one small thumbnail per person goes to App_Data\face-thumb (FaceStorage). The full photo
    /// the old client also sent (FaceEnrollPhoto.Jpeg) is ignored: nothing ever read it.
    /// </summary>
    public async Task<FaceResult> EnrollAsync(SessionSnapshot session, FaceEnrollRequest? request, CancellationToken ct)
    {
        if (request is null || !FaceKinds.IsValid(request.UserType) || request.PersonID <= 0)
            return Fail("face.badRequest");
        if (!request.Consent)
            return Fail("face.needConsent");
        if (request.Photos.Count is 0 or > MaxPhotosPerPerson)
            return Fail("face.photoCount");

        var rows = new List<(byte[] Descriptor, byte[] Thumb)>();
        foreach (var photo in request.Photos)
        {
            var descriptor = FaceMath.ParseDescriptor(photo.Descriptor);
            if (descriptor is null)
                return Fail("face.badDescriptor");
            if (!TryDecode(photo.Thumb, MaxThumbBytes, out var thumb))
                return Fail("face.badImage");
            rows.Add((FaceMath.ToBytes(descriptor), thumb));
        }

        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return Fail("face.noSchema");
            await using var tx = (SqlTransaction)await con.BeginTransactionAsync(ct);

            await using (var exists = new SqlCommand(request.UserType == FaceKinds.Student
                ? "SELECT COUNT(*) FROM dbo.Student WHERE StudentID = @Id AND SchoolID = @SchoolID"
                : "SELECT COUNT(*) FROM dbo.Employee_Info WHERE EmployeeID = @Id AND SchoolID = @SchoolID", con, tx))
            {
                exists.Parameters.Add("@Id", SqlDbType.Int).Value = request.PersonID;
                exists.Parameters.Add("@SchoolID", SqlDbType.Int).Value = session.SchoolID;
                if (Convert.ToInt32(await exists.ExecuteScalarAsync(ct)) == 0)
                    return Fail("face.personNotFound");
            }

            if (request.Replace)
            {
                await using var delete = new SqlCommand(
                    "DELETE FROM dbo.Hybrid_Face_Enroll WHERE SchoolID = @SchoolID AND UserType = @Type AND PersonID = @Id", con, tx);
                AddPerson(delete, session.SchoolID, request.UserType, request.PersonID);
                await delete.ExecuteNonQueryAsync(ct);
            }
            else
            {
                await using var count = new SqlCommand(
                    "SELECT COUNT(*) FROM dbo.Hybrid_Face_Enroll WHERE SchoolID = @SchoolID AND UserType = @Type AND PersonID = @Id AND IsActive = 1", con, tx);
                AddPerson(count, session.SchoolID, request.UserType, request.PersonID);
                if (Convert.ToInt32(await count.ExecuteScalarAsync(ct)) + rows.Count > MaxPhotosPerPerson)
                    return Fail("face.photoCount");
            }

            // the thumbnail of the first photo goes to disk; only when the disk is not writable it stays in the database (the old way)
            var thumbOnDisk = FaceStorage.TryWriteThumb(ThumbRoot, session.SchoolID, request.UserType, request.PersonID, rows[0].Thumb, _log);
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                await using var insert = new SqlCommand("""
INSERT INTO dbo.Hybrid_Face_Enroll (SchoolID, UserType, PersonID, Descriptor, Photo, Thumb, ConsentAt, ConsentBy)
VALUES (@SchoolID, @Type, @Id, @Descriptor, NULL, @Thumb, GETDATE(), @User)
""", con, tx);
                AddPerson(insert, session.SchoolID, request.UserType, request.PersonID);
                insert.Parameters.Add("@Descriptor", SqlDbType.VarBinary, FaceMath.DescriptorBytes).Value = row.Descriptor;
                insert.Parameters.Add("@Thumb", SqlDbType.VarBinary, -1).Value = index == 0 && !thumbOnDisk ? row.Thumb : DBNull.Value;
                insert.Parameters.Add("@User", SqlDbType.NVarChar, 100).Value = Trunc(session.UserName, 100);
                await insert.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return new FaceResult { Succeeded = true, Id = rows.Count };
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face enrol failed.");
            return Fail("face.dbError");
        }
    }

    /// <summary>Remove every enrolled face of a person (staff who left, withdrawn consent).</summary>
    public async Task<FaceResult> DeleteEnrollmentAsync(SessionSnapshot session, string? kind, int personId, CancellationToken ct)
    {
        if (!FaceKinds.IsValid(kind) || personId <= 0)
            return Fail("face.badRequest");
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            if (!await SchemaReadyAsync(con, ct))
                return Fail("face.noSchema");
            await using var delete = new SqlCommand(
                "DELETE FROM dbo.Hybrid_Face_Enroll WHERE SchoolID = @SchoolID AND UserType = @Type AND PersonID = @Id", con);
            AddPerson(delete, session.SchoolID, kind!, personId);
            var removed = await delete.ExecuteNonQueryAsync(ct);
            FaceStorage.DeleteThumb(ThumbRoot, session.SchoolID, kind!, personId, _log);
            return new FaceResult { Succeeded = true, Id = removed };
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face enrolment delete failed.");
            return Fail("face.dbError");
        }
    }

    private static void AddPerson(SqlCommand cmd, int schoolId, string kind, int personId)
    {
        cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
        cmd.Parameters.Add("@Type", SqlDbType.Char, 1).Value = kind;
        cmd.Parameters.Add("@Id", SqlDbType.Int).Value = personId;
    }

    /// <summary>Decode a base64 image (an optional data: prefix is allowed) with a size cap and a JPEG / PNG magic check.</summary>
    internal static bool TryDecode(string? base64, int maxBytes, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(base64) || base64.Length > maxBytes * 4L / 3 + 200)
            return false;
        var text = base64.Trim();
        var comma = text.IndexOf(',');
        if (text.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
            text = text[(comma + 1)..];
        try
        {
            var decoded = Convert.FromBase64String(text);
            if (decoded.Length < 100 || decoded.Length > maxBytes)
                return false;
            var jpeg = decoded[0] == 0xFF && decoded[1] == 0xD8;
            var png = decoded[0] == 0x89 && decoded[1] == 0x50;
            if (!jpeg && !png)
                return false;
            bytes = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
