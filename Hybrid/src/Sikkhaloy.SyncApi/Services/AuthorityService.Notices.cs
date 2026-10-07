using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Authority;

namespace Sikkhaloy.SyncApi.Services;

public sealed partial class AuthorityService
{
    public Task<List<AuthNoticeDto>> ListActiveNoticesAsync(CancellationToken ct) =>
        // Show_Date/End_Date are DATE columns; compare with today's date so the notice still shows on its last day.
        QueryNoticesAsync("WHERE CAST(GETDATE() AS date) BETWEEN Show_Date AND End_Date", swallow: true, ct);

    public async Task<List<AuthNoticeDto>> ListNoticesAsync(SessionSnapshot session, CancellationToken ct)
    {
        if (!session.IsAuthority)
            throw new InvalidOperationException("auth.forbidden");
        return await QueryNoticesAsync("", swallow: false, ct);
    }

    public async Task<AuthorityResult> SaveNoticeAsync(SessionSnapshot session, AuthNoticeSaveRequest? request, CancellationToken ct)
    {
        if (!session.IsAuthority)
            return Fail("auth.forbidden");
        var title = (request?.Title ?? "").Trim();
        var notice = (request?.Notice ?? "").Trim();
        if (title.Length == 0 || notice.Length == 0)
            return Fail("an.needText");
        if (!TryParseNoticeDate(request?.From, out var from) || !TryParseNoticeDate(request?.To, out var to))
            return Fail("an.needTitle");
        if (to < from)
            return Fail("an.badRange");
        if (title.Length > 500 || notice.Length > 4000)
            return Fail("an.tooLong");
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        if ((request?.Id ?? 0) > 0)
        {
            await using var upd = new SqlCommand("""
UPDATE dbo.Notice_Admin
SET Notice_Title = @Title, Notice = @Notice, Show_Date = @From, End_Date = @To
WHERE AdminNoticeID = @Id
""", con);
            upd.Parameters.Add("@Id", System.Data.SqlDbType.Int).Value = request!.Id;
            AddNoticeParams(upd, title, notice, from, to);
            if (await upd.ExecuteNonQueryAsync(ct) == 0)
                return Fail("an.notFound");
        }
        else
        {
            await using var ins = new SqlCommand("""
INSERT INTO dbo.Notice_Admin (Notice_Title, Notice, Show_Date, End_Date, RegistrationID)
VALUES (@Title, @Notice, @From, @To, @Reg)
""", con);
            AddNoticeParams(ins, title, notice, from, to);
            ins.Parameters.Add("@Reg", System.Data.SqlDbType.Int).Value = session.RegistrationID;
            await ins.ExecuteNonQueryAsync(ct);
        }
        return new AuthorityResult { Succeeded = true, Message = "an.saved" };
    }

    public async Task<AuthorityResult> DeleteNoticeAsync(SessionSnapshot session, int id, CancellationToken ct)
    {
        if (!session.IsAuthority)
            return Fail("auth.forbidden");
        if (id <= 0)
            return Fail("an.needTitle");
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("DELETE FROM dbo.Notice_Admin WHERE AdminNoticeID = @Id", con);
        cmd.Parameters.Add("@Id", System.Data.SqlDbType.Int).Value = id;
        return await cmd.ExecuteNonQueryAsync(ct) > 0
            ? new AuthorityResult { Succeeded = true, Message = "an.deleted" }
            : Fail("an.notFound");
    }

    /// <summary>Typed parameters (nvarchar for Bangla text, date for the display range) shared by insert/update.</summary>
    private static void AddNoticeParams(SqlCommand cmd, string title, string notice, DateTime from, DateTime to)
    {
        cmd.Parameters.Add("@Title", System.Data.SqlDbType.NVarChar, 500).Value = title;
        cmd.Parameters.Add("@Notice", System.Data.SqlDbType.NVarChar, 4000).Value = notice;
        cmd.Parameters.Add("@From", System.Data.SqlDbType.Date).Value = from.Date;
        cmd.Parameters.Add("@To", System.Data.SqlDbType.Date).Value = to.Date;
    }

    private static bool TryParseNoticeDate(string? value, out DateTime date)
    {
        var text = (value ?? "").Trim();
        if (DateTime.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out date)
            || DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out date))
        {
            date = date.Date;
            return true;
        }
        return false;
    }

    public async Task<AuthUnreadDto> GetUnreadAsync(SessionSnapshot session, CancellationToken ct)
    {
        if (!session.IsAuthority)
            throw new InvalidOperationException("auth.forbidden");
        return new AuthUnreadDto { Count = await CountUnreadAsync(ct) };
    }

    public async Task<AuthMessagePageDto> GetMessagesAsync(SessionSnapshot session, CancellationToken ct)
    {
        if (!session.IsAuthority)
            throw new InvalidOperationException("auth.forbidden");
        var dto = new AuthMessagePageDto { Unread = await CountUnreadAsync(ct) };
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        try
        {
            await using var support = new SqlCommand("""
SELECT Public_Support.SupportID, Public_Support_Title.Support_Title,
       Admin.FirstName + ' ' + ISNULL(Admin.LastName, '') AS Name,
       SchoolInfo.SchoolName, Public_Support.Message, Public_Support.Sent_Date, ISNULL(Public_Support.Is_Read, 0) AS Is_Read
FROM dbo.Public_Support
INNER JOIN dbo.Public_Support_Title ON Public_Support.SupportTitleID = Public_Support_Title.SupportTitleID
INNER JOIN dbo.SchoolInfo ON Public_Support.SchoolID = SchoolInfo.SchoolID
INNER JOIN dbo.Admin ON Public_Support.RegistrationID = Admin.RegistrationID
ORDER BY Public_Support.Sent_Date DESC
""", con);
            await using (var reader = await support.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    dto.Support.Add(new AuthSupportRowDto
                    {
                        Id = I(reader["SupportID"]),
                        SchoolName = S(reader["SchoolName"]),
                        Name = S(reader["Name"]).Trim(),
                        Subject = S(reader["Support_Title"]),
                        Message = S(reader["Message"]),
                        SentDate = Dt(reader["Sent_Date"]),
                        IsRead = Convert.ToBoolean(reader["Is_Read"])
                    });
                }
            }
        }
        catch
        {
        }

        try
        {
            await using var contact = new SqlCommand("""
SELECT ContactUsID, Name, Email, MobileNo, Subject, Message, Sent_Date, ISNULL(Is_Read, 0) AS Is_Read
FROM dbo.Public_Contact_US
ORDER BY ContactUsID DESC
""", con);
            await using var reader = await contact.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                dto.Contact.Add(new AuthContactRowDto
                {
                    Id = I(reader["ContactUsID"]),
                    Name = S(reader["Name"]),
                    Email = S(reader["Email"]),
                    Mobile = S(reader["MobileNo"]),
                    Subject = S(reader["Subject"]),
                    Message = S(reader["Message"]),
                    SentDate = Dt(reader["Sent_Date"]),
                    IsRead = Convert.ToBoolean(reader["Is_Read"])
                });
            }
        }
        catch
        {
        }

        return dto;
    }

    public async Task<AuthorityResult> MarkMessageReadAsync(SessionSnapshot session, AuthMessageReadRequest? request, CancellationToken ct)
    {
        if (!session.IsAuthority)
            return Fail("auth.forbidden");
        var id = request?.Id ?? 0;
        if (id <= 0)
            return Fail("msg.empty");
        var kind = (request?.Kind ?? "").Trim();
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        if (kind.Equals("contact", StringComparison.OrdinalIgnoreCase))
        {
            await using var cmd = new SqlCommand("UPDATE dbo.Public_Contact_US SET Is_Read = 1 WHERE ContactUsID = @Id", con);
            cmd.Parameters.AddWithValue("@Id", id);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        else
        {
            await using var cmd = new SqlCommand("UPDATE dbo.Public_Support SET Is_Read = 1 WHERE SupportID = @Id", con);
            cmd.Parameters.AddWithValue("@Id", id);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        return new AuthorityResult { Succeeded = true };
    }

    public async Task<AuthorityResult> DeleteContactAsync(SessionSnapshot session, int id, CancellationToken ct)
    {
        if (!session.IsAuthority)
            return Fail("auth.forbidden");
        if (id <= 0)
            return Fail("msg.empty");
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("DELETE FROM dbo.Public_Contact_US WHERE ContactUsID = @Id", con);
        cmd.Parameters.AddWithValue("@Id", id);
        await cmd.ExecuteNonQueryAsync(ct);
        return new AuthorityResult { Succeeded = true, Message = "an.deleted" };
    }

    /// <summary>
    /// Deletes one institution support ticket (dbo.Public_Support, the table the Support tab reads).
    /// The table has no soft-delete column and nothing references it, so this is a hard delete like
    /// the contact delete. The ticket also disappears from that institution's Support History.
    /// </summary>
    public async Task<AuthorityResult> DeleteSupportAsync(SessionSnapshot session, int id, CancellationToken ct)
    {
        if (!session.IsAuthority)
            return Fail("auth.forbidden");
        if (id <= 0)
            return Fail("msg.empty");
        await using var con = _connections.Create();
        await con.OpenAsync(ct);
        await using var cmd = new SqlCommand("DELETE FROM dbo.Public_Support WHERE SupportID = @Id", con);
        cmd.Parameters.AddWithValue("@Id", id);
        var rows = await cmd.ExecuteNonQueryAsync(ct);
        return rows > 0
            ? new AuthorityResult { Succeeded = true, Message = "msg.deleted" }
            : Fail("msg.notFound");
    }

    private async Task<int> CountUnreadAsync(CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
SELECT
  (SELECT COUNT(*) FROM dbo.Public_Support WHERE Is_Read = 0) +
  (SELECT COUNT(*) FROM dbo.Public_Contact_US WHERE Is_Read = 0)
""", con);
            return I(await cmd.ExecuteScalarAsync(ct));
        }
        catch
        {
            return 0;
        }
    }

    private async Task<List<AuthNoticeDto>> QueryNoticesAsync(string where, bool swallow, CancellationToken ct)
    {
        var list = new List<AuthNoticeDto>();
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            foreach (var extra in new[] { ", Insert_Date", "" })
            {
                try
                {
                    list.Clear();
                    await using var cmd = new SqlCommand($"""
SELECT AdminNoticeID, Notice_Title, Notice, Show_Date, End_Date{extra}
FROM dbo.Notice_Admin
{where}
ORDER BY AdminNoticeID DESC
""", con);
                    await using var reader = await cmd.ExecuteReaderAsync(ct);
                    while (await reader.ReadAsync(ct))
                        list.Add(ReadNotice(reader));
                    return list;
                }
                catch
                {
                    if (extra.Length == 0 && !swallow)
                        throw;
                }
            }
        }
        catch when (swallow)
        {
        }
        return list;
    }

    private static AuthNoticeDto ReadNotice(SqlDataReader reader) => new()
    {
        Id = I(reader["AdminNoticeID"]),
        Title = S(reader["Notice_Title"]),
        Notice = S(reader["Notice"]),
        ShowDate = Dt(reader["Show_Date"]),
        EndDate = Dt(reader["End_Date"]),
        InsertDate = Dt(NameOrNull(reader, "Insert_Date"))
    };

    private static object NameOrNull(SqlDataReader reader, string name)
    {
        try { return reader[name]; }
        catch { return DBNull.Value; }
    }
}
