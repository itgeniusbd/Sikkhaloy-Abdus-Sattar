using System.Collections.Concurrent;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Authority;

namespace Sikkhaloy.SyncApi.Services;

// Welcome / login-credential SMS sent to a newly created institution (Authority > Signup Institution).
// - Sent through the normal office gateway (SmsOfficeService -> SikkhaloySetting.SmsProvider, e.g. Novocom).
// - Logged like other authority SMS (SMS_Send_Record + SMS_OtherInfo) under the platform/authority SMS school,
//   so the Tr_SMS_Count trigger charges the platform SMS balance, never the new institution (which starts at 0).
// - The password only exists in memory for this send: the SMS record stores the same text with "******".
public sealed partial class AuthorityBasicService
{
    private const string SignupSmsPurpose = "Institution Signup Login SMS";
    private const int SignupSmsMaxChars = 134; // 2 Unicode SMS parts (67 chars each when concatenated)
    private const string DefaultPublicLoginUrl = "https://hybrid.sikkhaloy.com/login";
    private const string DefaultSupportPhone = "09638669966"; // hotline shown on the Support page / landing footer
    private const string PasswordMask = "******";
    private const string PasswordSlot = "\u0001PWD\u0001";
    private const int SignupSmsPerHour = 5;

    private static readonly ConcurrentDictionary<int, (DateTime Start, int Count)> SignupSmsRate = new();

    public async Task<AuthorityResult> ResendSignupLoginSmsAsync(
        SessionSnapshot session, SignupLoginSmsRequest? request, CancellationToken ct)
    {
        Guard(session);
        request ??= new SignupLoginSmsRequest();
        var userName = (request.UserName ?? "").Trim();
        var password = request.Password ?? "";
        if (request.SchoolId <= 0 || userName.Length == 0 || password.Length == 0)
            return Fail("ab.needUser");

        string schoolName;
        string schoolPhone;
        await using (var con = _connections.Create())
        {
            await con.OpenAsync(ct);
            await using (var cmd = new SqlCommand(
                "SELECT SchoolName, Phone, UserName FROM dbo.SchoolInfo WHERE SchoolID = @SchoolID", con))
            {
                cmd.Parameters.AddWithValue("@SchoolID", request.SchoolId);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                    return Fail("ab.smsNoSchool");
                if (!string.Equals(S(reader["UserName"]).Trim(), userName, StringComparison.OrdinalIgnoreCase))
                    return Fail("ab.smsNoSchool");
                schoolName = S(reader["SchoolName"]);
                schoolPhone = S(reader["Phone"]);
            }

            // Only resend the credentials that were actually created for this institution.
            await using (var check = new SqlCommand(
                "SELECT TOP 1 Password FROM dbo.AST WHERE SchoolID = @SchoolID AND UserName = @UserName", con))
            {
                check.Parameters.AddWithValue("@SchoolID", request.SchoolId);
                check.Parameters.AddWithValue("@UserName", userName);
                var stored = await check.ExecuteScalarAsync(ct);
                if (stored is string s && s.Length > 0 && !string.Equals(s, password, StringComparison.Ordinal))
                    return Fail("ab.smsPwdMismatch");
            }
        }

        var sms = await SendSignupLoginSmsAsync(
            request.SchoolId, schoolName, userName, password, request.Phone, schoolPhone, ct);
        return new AuthorityResult
        {
            Succeeded = sms.Status is "sent" or "local",
            Error = sms.Status is "sent" or "local" ? null : sms.Error,
            Id = request.SchoolId,
            Sms = sms
        };
    }

    private async Task<SignupSmsResult> SendSignupLoginSmsAsync(
        int schoolId, string schoolName, string userName, string password,
        string? principalPhone, string? institutionPhone, CancellationToken ct)
    {
        try
        {
            var phone = PickSignupMobile(principalPhone, institutionPhone, out var phoneError);
            if (phone is null)
                return new SignupSmsResult { Status = "skipped", Error = phoneError };

            var masked = MaskPhone(phone);
            if (!TakeSignupSmsSlot(schoolId))
                return new SignupSmsResult { Status = "failed", Error = "ab.smsTooMany", Phone = masked };

            var template = BuildSignupSmsTemplate(schoolName, userName, password.Length);
            var text = template.Replace(PasswordSlot, password, StringComparison.Ordinal);
            var logText = template.Replace(PasswordSlot, PasswordMask, StringComparison.Ordinal);
            var call = await _sms.TrySendAsync(phone, text, ct);
            if (string.IsNullOrWhiteSpace(call.Body))
                return new SignupSmsResult
                {
                    Status = "failed",
                    Error = string.IsNullOrWhiteSpace(call.Error) ? "ab.smsFail" : call.Error,
                    Phone = masked
                };

            var count = SmsCount(text);
            try
            {
                await using var con = _connections.Create();
                await con.OpenAsync(ct);
                var platformId = await GetPlatformSmsSchoolIdAsync(con, ct);
                var smsId = Guid.NewGuid();
                await using (var ins = new SqlCommand("""
INSERT INTO dbo.SMS_Send_Record
    (SMS_Send_ID, PhoneNumber, TextSMS, TextCount, SMSCount, PurposeOfSMS, Status, Date, SMS_Response)
VALUES
    (@ID, @Phone, @Text, @Len, @Count, @Purpose, @Status, GETDATE(), @Resp)
""", con))
                {
                    ins.Parameters.AddWithValue("@ID", smsId);
                    ins.Parameters.AddWithValue("@Phone", phone);
                    ins.Parameters.AddWithValue("@Text", logText);
                    ins.Parameters.AddWithValue("@Len", text.Length);
                    ins.Parameters.AddWithValue("@Count", count);
                    ins.Parameters.AddWithValue("@Purpose", SignupSmsPurpose);
                    ins.Parameters.AddWithValue("@Status", call.Local ? "Local" : "Sent");
                    var resp = call.Body!;
                    ins.Parameters.AddWithValue("@Resp", resp.Length > 50 ? resp[..50] : resp);
                    await ins.ExecuteNonQueryAsync(ct);
                }

                await using (var other = new SqlCommand("""
INSERT INTO dbo.SMS_OtherInfo (SMS_Send_ID, SchoolID, EducationYearID)
VALUES (@ID, @SchoolID, 0)
""", con))
                {
                    other.Parameters.AddWithValue("@ID", smsId);
                    other.Parameters.AddWithValue("@SchoolID", platformId);
                    try { await other.ExecuteNonQueryAsync(ct); }
                    catch { /* optional link row, same as Client SMS */ }
                }
            }
            catch
            {
                // The SMS already left the gateway; a logging failure must not report it as unsent.
            }

            return new SignupSmsResult
            {
                Status = call.Local ? "local" : "sent",
                Phone = masked,
                Parts = count
            };
        }
        catch (Exception ex)
        {
            return new SignupSmsResult { Status = "failed", Error = ex.Message };
        }
    }

    /// <summary>
    /// Picks the richest Bangla template that still fits 2 SMS parts. The password position is a
    /// placeholder so the sent text and the masked log copy are always the same template.
    /// </summary>
    private string BuildSignupSmsTemplate(string schoolName, string userName, int passwordLength)
    {
        var url = LoginUrlForSms();
        var support = (_config["App:SupportPhone"] ?? DefaultSupportPhone).Trim();
        var name = (schoolName ?? "").Trim();
        var core = $"ইউজার: {userName}\nপাসওয়ার্ড: {PasswordSlot}\nলগইন: {url}";
        var help = support.Length > 0 ? "\nসহায়তা: " + support : "";

        var candidates = new List<string>();
        if (name.Length > 0)
        {
            candidates.Add($"আসসালামু আলাইকুম, {name} শিক্ষালয় সফটওয়্যারে স্বাগতম।\n{core}\nপ্রথম লগইনের পর পাসওয়ার্ড পরিবর্তন করুন।{help}");
            candidates.Add($"{name}: শিক্ষালয়ে স্বাগতম!\n{core}\nপাসওয়ার্ড বদলে নিন।{help}");
            candidates.Add($"{name}\n{core}\nপাসওয়ার্ড বদলে নিন।{help}");
        }
        candidates.Add($"শিক্ষালয়ে স্বাগতম!\n{core}\nপাসওয়ার্ড বদলে নিন।{help}");
        candidates.Add($"শিক্ষালয়ে স্বাগতম!\n{core}{help}");
        candidates.Add($"শিক্ষালয়ে স্বাগতম!\n{core}");

        foreach (var candidate in candidates)
            if (candidate.Length - PasswordSlot.Length + passwordLength <= SignupSmsMaxChars)
                return candidate;
        return core;
    }

    private string LoginUrlForSms()
    {
        var url = (_config["App:PublicLoginUrl"] ?? "").Trim();
        if (url.Length == 0)
            url = DefaultPublicLoginUrl;
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = url[8..];
        else if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            url = url[7..];
        return url.TrimEnd('/');
    }

    private static string? PickSignupMobile(string? principalPhone, string? institutionPhone, out string? error)
    {
        error = null;
        if (!string.IsNullOrWhiteSpace(principalPhone))
        {
            var p = NormalizeBdMobile(principalPhone);
            if (p is null)
                error = "ab.smsBadPhone";
            return p;
        }

        foreach (var part in ParsePhones(institutionPhone ?? ""))
        {
            var m = NormalizeBdMobile(part);
            if (m is not null)
                return m;
        }
        error = "ab.smsNoPhone";
        return null;
    }

    /// <summary>Returns the 11-digit 01XXXXXXXXX form, or null when not a valid BD mobile.</summary>
    internal static string? NormalizeBdMobile(string? raw)
    {
        var digits = new string((raw ?? "")
            .Select(ch => ch is >= '০' and <= '৯' ? (char)('0' + (ch - '০')) : ch)
            .Where(char.IsAsciiDigit)
            .ToArray());
        if (digits.Length == 13 && digits.StartsWith("8801", StringComparison.Ordinal))
            digits = digits[2..];
        return digits.Length == 11 && digits.StartsWith("01", StringComparison.Ordinal) && digits[2] is >= '3' and <= '9'
            ? digits
            : null;
    }

    private static string MaskPhone(string phone) =>
        phone.Length >= 7 ? phone[..3] + new string('*', phone.Length - 6) + phone[^3..] : phone;

    private static bool TakeSignupSmsSlot(int schoolId)
    {
        var now = DateTime.UtcNow;
        var allowed = false;
        SignupSmsRate.AddOrUpdate(schoolId,
            _ => { allowed = true; return (now, 1); },
            (_, cur) =>
            {
                if (now - cur.Start > TimeSpan.FromHours(1))
                {
                    allowed = true;
                    return (now, 1);
                }
                allowed = cur.Count < SignupSmsPerHour;
                return allowed ? (cur.Start, cur.Count + 1) : cur;
            });
        return allowed;
    }
}
