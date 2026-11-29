using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;

namespace Sikkhaloy.SyncApi.Services;

/// <summary>Phone numbers used when minting a Shikshalay Tutor SSO token for a student.</summary>
public sealed partial class StudentPortalService
{
    /// <summary>
    /// SMS number first (Student.SMSPhoneNo), then guardian, father, and mother mobiles.
    /// Empty strings are omitted; the caller still validates a Bangladesh mobile.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetTutorLaunchPhonesAsync(SessionSnapshot session, CancellationToken ct)
    {
        var phones = new List<string>();
        if (!IsPortal(session))
            return phones;

        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand(
                "SELECT TOP 1 Student.SMSPhoneNo, Student.GuardianPhoneNumber, Student.FatherPhoneNumber, Student.MotherPhoneNumber " +
                "FROM dbo.Student WHERE Student.StudentID = @StudentID AND Student.SchoolID = @SchoolID",
                con);
            AddStudent(cmd, session);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return phones;

            foreach (var col in new[] { "SMSPhoneNo", "GuardianPhoneNumber", "FatherPhoneNumber", "MotherPhoneNumber" })
            {
                var value = Text(reader[col]);
                if (value.Length > 0 && !phones.Contains(value, StringComparer.OrdinalIgnoreCase))
                    phones.Add(value);
            }
        }
        catch (SqlException)
        {
        }

        return phones;
    }
}