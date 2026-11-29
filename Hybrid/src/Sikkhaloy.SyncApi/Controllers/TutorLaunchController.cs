using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Institution;
using Sikkhaloy.Shared.Teachers;
using Sikkhaloy.Shared.Students;
using Sikkhaloy.SyncApi.Services;

namespace Sikkhaloy.SyncApi.Controllers;

/// <summary>
/// Shikshalay Tutor single sign-on launch. A signed-in teacher, student, or school Admin/Sub-Admin asks for a 60-second,
/// single-use identity token (HS256, see ShikshalayTutor/docs/SSO-TOKEN-SPEC.md) and gets back the tutor-platform URL:
/// {TutorSso:BaseUrl}/sso?token=...
/// Config (never committed): TutorSso:SharedSecret (user-secrets / env, >= 32 chars), TutorSso:BaseUrl (default http://localhost:3000),
/// TutorSso:AllowedReturnUrls (whitelist for the authorize-page return_url; BaseUrl is always included),
/// TutorSso:Audience (default sikkhaloytutor.com), TutorSso:Issuer (default hybrid.sikkhaloy.com),
/// TutorSso:PublicApiBaseUrl (optional, for school logo_url; default http://127.0.0.1:5135 in Development).
/// Teacher/Student routes stay under the portal prefixes because Program.cs only lets those roles reach those prefixes.
/// Office Admin/Sub-Admin use admin-portal or /api/sync/tutor-sso/* (the latter is also opened for Teacher/Student).
/// </summary>
[ApiController]
[Authorize]
public sealed class TutorLaunchController : ControllerBase
{
    private const int TokenLifetimeSeconds = 60;

    private readonly IConfiguration _config;
    private readonly IHostEnvironment _env;
    private readonly TeacherPortalService _teachers;
    private readonly StudentPortalService _students;
    private readonly InstitutionService _institution;
    private readonly MasterDataService _masters;

    public TutorLaunchController(
        IConfiguration config,
        IHostEnvironment env,
        TeacherPortalService teachers,
        StudentPortalService students,
        InstitutionService institution,
        MasterDataService masters)
    {
        _config = config;
        _env = env;
        _teachers = teachers;
        _students = students;
        _institution = institution;
        _masters = masters;
    }

    public sealed record TutorLaunchResult(string Url);
    public sealed record TutorAuthorizeError(string Error, string? Message = null);

    [HttpGet("api/sync/teacher-portal/tutor-launch")]
    public async Task<IActionResult> Teacher([FromQuery] string? returnUrl, [FromQuery] string? state, [FromQuery] string? next, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!string.Equals(session.Role, "Teacher", StringComparison.OrdinalIgnoreCase) || session.TeacherID <= 0)
            return StatusCode(StatusCodes.Status403Forbidden, new TutorAuthorizeError("auth.forbidden"));

        TeacherPortalDetailsDto? details = null;
        List<TeacherPortalSubjectDto>? subjects = null;
        try { details = await _teachers.GetDetailsAsync(session, ct); } catch { }
        try { subjects = await _teachers.GetSubjectsAsync(session, ct); } catch { }
        var name = First(details?.Name, session.DisplayName, session.UserName);
        var extra = PersonClaims(
            email: details?.Email,
            gender: details?.Gender,
            photoUrl: TeacherPhotoUrl(session),
            designation: details?.Designation,
            subjects: subjects?.Select(s => s.SubjectName),
            className: null,
            section: null,
            studentCode: null);
        return await LaunchAsync("teacher", "T" + session.TeacherID, session, name, details?.Phone, returnUrl, state, extra, ct, nextPath: next);
    }

    [HttpGet("api/sync/student-portal/tutor-launch")]
    public async Task<IActionResult> Student([FromQuery] string? returnUrl, [FromQuery] string? state, [FromQuery] string? next, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!session.IsStudent || session.StudentID <= 0)
            return StatusCode(StatusCodes.Status403Forbidden, new TutorAuthorizeError("auth.forbidden"));

        StudentPortalDetailsDto? details = null;
        try { details = await _students.GetDetailsAsync(session, ct); } catch { }
        var name = First(details?.StudentsName, session.DisplayName, session.UserName);
        var extra = PersonClaims(
            email: details?.Email,
            gender: details?.Gender,
            photoUrl: StudentPhotoUrl(session),
            designation: null,
            subjects: null,
            className: session.ClassName,
            section: session.SectionName,
            studentCode: First(details?.StudentCode, session.StudentCode));
        var phones = new List<string?>();
        if (!string.IsNullOrWhiteSpace(details?.Phone))
            phones.Add(details.Phone);
        try
        {
            foreach (var candidate in await _students.GetTutorLaunchPhonesAsync(session, ct))
                phones.Add(candidate);
        }
        catch { /* profile phone still used */ }
        var phone = phones.FirstOrDefault(c => NormalizePhone(c) is not null)
            ?? phones.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c));
        return await LaunchAsync("student", "S" + session.StudentID, session, name, phone, returnUrl, state, extra, ct, nextPath: next);
    }

    /// <summary>School Admin / Sub-Admin launch into Tutor as an Institution (dashboard button).</summary>
    [HttpGet("api/sync/admin-portal/tutor-launch")]
    public Task<IActionResult> Admin([FromQuery] string? returnUrl, [FromQuery] string? state, [FromQuery] string? next, CancellationToken ct)
        => InstitutionAsync(returnUrl, state, next, ct);

    /// <summary>Used by the /sso/tutor-authorize consent page. Picks institution, teacher, or student from the current session.</summary>
    [HttpGet("api/sync/tutor-sso/authorize")]
    public Task<IActionResult> Authorize([FromQuery] string? returnUrl, [FromQuery] string? state, [FromQuery] string? next, CancellationToken ct)
        => LaunchCurrentAsync(returnUrl, state, next, ct);

    [HttpGet("api/sync/tutor-sso/launch")]
    public Task<IActionResult> LaunchCurrent([FromQuery] string? returnUrl, [FromQuery] string? state, [FromQuery] string? next, CancellationToken ct)
        => LaunchCurrentAsync(returnUrl, state, next, ct);

    private async Task<IActionResult> LaunchCurrentAsync(string? returnUrl, string? state, string? next, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (session.IsTeacher && session.TeacherID > 0)
            return await Teacher(returnUrl, state, next, ct);
        if (session.IsStudent && session.StudentID > 0)
            return await Student(returnUrl, state, next, ct);
        return await InstitutionAsync(returnUrl, state, next, ct);
    }

    private async Task<IActionResult> InstitutionAsync(string? returnUrl, string? state, string? next, CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!IsSchoolOffice(session))
            return StatusCode(StatusCodes.Status403Forbidden, new TutorAuthorizeError(
                "auth.forbidden",
                "শুধু প্রতিষ্ঠানের অ্যাডমিন বা সাব-অ্যাডমিন শিক্ষালয় টিউটরে প্রতিষ্ঠান হিসেবে ঢুকতে পারেন।"));

        InstitutionDto? inst = null;
        OfficeProfileDto? profile = null;
        AdminInfoDto? admin = null;
        try { inst = await _institution.GetAsync(session, ct); } catch { /* fall back to session claims */ }
        try { profile = await _masters.GetProfileAsync(session, ct); } catch { }
        try { admin = await _masters.GetAdminAsync(session, ct); } catch { }

        var name = First(admin?.FirstName, profile?.DisplayName, session.DisplayName, session.UserName);
        if (!string.IsNullOrWhiteSpace(admin?.LastName))
            name = First((admin!.FirstName + " " + admin.LastName).Trim(), name);
        var phone = First(admin?.Phone, profile?.Phone, inst?.Phone);
        var address = JoinAddress(inst?.Address, inst?.LocalArea, inst?.City, inst?.State, inst?.PostalCode, profile?.Address);
        var email = First(admin?.Email, profile?.Email, inst?.Email);
        var schoolName = First(inst?.SchoolName, session.SchoolName);
        var logoUrl = PublicLogoUrl(session.SchoolID);
        var sub = $"I{session.SchoolID}:{session.RegistrationID}";
        var extra = new Dictionary<string, object>
        {
            ["office_role"] = session.Role ?? "",
        };
        if (!string.IsNullOrWhiteSpace(email)) extra["email"] = email;
        if (!string.IsNullOrWhiteSpace(address)) extra["address"] = address;
        if (!string.IsNullOrWhiteSpace(logoUrl)) extra["logo_url"] = logoUrl;
        if (!string.IsNullOrWhiteSpace(inst?.Website)) extra["website"] = inst!.Website!;
        if (!string.IsNullOrWhiteSpace(inst?.City)) extra["inst_city"] = inst!.City!;
        // SchoolInfo has no EIIN column in Hybrid; included only if a future field appears on the DTO via name logo dialog, etc.

        return await LaunchAsync("institution", sub, session, name, phone, returnUrl, state, extra, ct, schoolName, next);
    }

    private async Task<IActionResult> LaunchAsync(
        string role,
        string sub,
        SessionSnapshot session,
        string name,
        string? rawPhone,
        string? returnUrl,
        string? state,
        Dictionary<string, object>? extra,
        CancellationToken ct,
        string? schoolName = null,
        string? nextPath = null)
    {
        var secret = _config["TutorSso:SharedSecret"];
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 32)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new TutorAuthorizeError("tutor.notConfigured", "শিক্ষালয় টিউটর এখনো সংযুক্ত করা হয়নি (SSO secret সেট নেই)।"));

        if (!TryResolveReturn(returnUrl, out var dest, out var returnError))
            return BadRequest(new TutorAuthorizeError("tutor.badReturnUrl", returnError));

        var phone = NormalizePhone(rawPhone);
        if (phone is null)
        {
            if (role != "institution")
                return BadRequest(new TutorAuthorizeError("tutor.phoneMissing", "আপনার প্রোফাইলে সঠিক মোবাইল নম্বর নেই। নম্বর যোগ করে আবার চেষ্টা করুন।"));
            phone = SentinelPhone(session.SchoolID, sub);
        }

        var now = DateTime.UtcNow;
        var claims = new Dictionary<string, object>
        {
            ["sub"] = sub,
            ["inst"] = session.SchoolID,
            ["inst_name"] = schoolName ?? session.SchoolName ?? "",
            ["role"] = role,
            ["name"] = name,
            ["phone"] = phone,
            ["nonce"] = Base64Url(RandomNumberGenerator.GetBytes(24)),
        };
        if (extra is not null)
        {
            foreach (var kv in extra)
                claims[kv.Key] = kv.Value;
        }
        TrySafeNextPath(nextPath, out var next);
        if (next is not null)
            claims["return_url"] = next;

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _config["TutorSso:Issuer"] is { Length: > 0 } iss ? iss : "hybrid.sikkhaloy.com",
            Audience = _config["TutorSso:Audience"] is { Length: > 0 } aud ? aud : "sikkhaloytutor.com",
            IssuedAt = now,
            Expires = now.AddSeconds(TokenLifetimeSeconds),
            Claims = claims,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256),
        };
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityTokenHandler().CreateJwtSecurityToken(descriptor));

        var ub = new UriBuilder(dest!)
        {
            Query = MergeQuery(dest!, new Dictionary<string, string?>
            {
                ["token"] = token,
                ["state"] = string.IsNullOrWhiteSpace(state) ? null : state.Trim(),
                ["returnUrl"] = next,
            }),
        };
        Response.Headers.CacheControl = "no-store";
        await Task.CompletedTask;
        return Ok(new TutorLaunchResult(ub.Uri.ToString()));
    }

    private bool TryResolveReturn(string? returnUrl, out Uri? dest, out string? error)
    {
        dest = null;
        error = null;
        if (string.IsNullOrWhiteSpace(returnUrl))
        {
            var baseUrl = (_config["TutorSso:BaseUrl"] is { Length: > 0 } b ? b : "http://localhost:3000").TrimEnd('/');
            dest = new Uri(baseUrl + "/sso");
            return true;
        }

        if (!Uri.TryCreate(returnUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(uri.Fragment)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "ফিরে যাওয়ার ঠিকানা গ্রহণযোগ্য নয়।";
            return false;
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        if (!string.Equals(path, "/sso", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(path, "/login", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(path, "/signup", StringComparison.OrdinalIgnoreCase))
        {
            error = "ফিরে যাওয়ার পথ অনুমোদিত নয়।";
            return false;
        }

        var origin = uri.GetLeftPart(UriPartial.Authority);
        if (!AllowedOrigins().Any(o => string.Equals(o, origin, StringComparison.OrdinalIgnoreCase)))
        {
            error = "ফিরে যাওয়ার ডোমেইন অনুমোদিত নয়।";
            return false;
        }

        dest = uri;
        return true;
    }

    private IEnumerable<string> AllowedOrigins()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            raw = raw.Trim().TrimEnd('/');
            if (Uri.TryCreate(raw, UriKind.Absolute, out var u))
                seen.Add(u.GetLeftPart(UriPartial.Authority));
        }

        Add(_config["TutorSso:BaseUrl"] is { Length: > 0 } b ? b : "http://localhost:3000");
        Add("http://localhost:3000");
        Add("http://127.0.0.1:3000");
        var section = _config.GetSection("TutorSso:AllowedReturnUrls");
        foreach (var child in section.GetChildren()) Add(child.Value);
        var csv = _config["TutorSso:AllowedReturnUrls"];
        if (!string.IsNullOrWhiteSpace(csv) && section.GetChildren().All(c => c.Value is null))
        {
            foreach (var part in csv.Split(';', ',')) Add(part);
        }
        return seen;
    }

    private string? PublicLogoUrl(int schoolId)
    {
        if (schoolId <= 0) return null;
        var api = (_config["TutorSso:PublicApiBaseUrl"] ?? "").Trim().TrimEnd('/');
        if (api.Length == 0)
            api = _env.IsDevelopment() ? "http://127.0.0.1:5135" : "";
        if (api.Length == 0)
        {
            var req = Request;
            api = $"{req.Scheme}://{req.Host.Value}";
        }
        return $"{api}/api/public/institutes/{schoolId}/logo";
    }

    public static bool IsSchoolOffice(SessionSnapshot session) =>
        session.SchoolID > 0
        && !session.IsAuthority
        && (string.Equals(session.Role, "Admin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(session.Role, "Sub-Admin", StringComparison.OrdinalIgnoreCase));

    private static string First(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";

    private static string? JoinAddress(params string?[] parts)
    {
        var joined = string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
        return joined.Length == 0 ? null : joined;
    }

    /// <summary>01XXXXXXXXX from 01XXXXXXXXX, 8801XXXXXXXXX, +8801XXXXXXXXX; null when it is not a Bangladesh mobile.</summary>
    private static string? NormalizePhone(string? raw)
    {
        var d = new string((raw ?? "").Where(char.IsDigit).ToArray());
        if (d.StartsWith("880")) d = d[2..];
        if (d.Length == 10 && d[0] == '1') d = "0" + d;
        return d.Length == 11 && d.StartsWith("01") && d[2] >= '3' ? d : null;
    }


    private Dictionary<string, object> PersonClaims(
        string? email, string? gender, string? photoUrl, string? designation,
        IEnumerable<string>? subjects, string? className, string? section, string? studentCode)
    {
        var extra = new Dictionary<string, object>();
        if (!string.IsNullOrWhiteSpace(email)) extra["email"] = email.Trim();
        var g = NormalizeGender(gender);
        if (g is not null) extra["gender"] = g;
        if (!string.IsNullOrWhiteSpace(photoUrl)) extra["photo_url"] = photoUrl;
        if (!string.IsNullOrWhiteSpace(designation)) extra["designation"] = designation.Trim();
        var subj = (subjects ?? Array.Empty<string>())
            .Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
        if (subj.Count > 0) extra["subjects"] = string.Join(",", subj);
        if (!string.IsNullOrWhiteSpace(className)) extra["class_name"] = className.Trim();
        if (!string.IsNullOrWhiteSpace(section)) extra["section"] = section.Trim();
        if (!string.IsNullOrWhiteSpace(studentCode)) extra["student_code"] = studentCode.Trim();
        return extra;
    }

    private static string? NormalizeGender(string? raw)
    {
        var s = (raw ?? "").Trim().ToLowerInvariant();
        if (s is "m" or "male" or "পুরুষ" or "purush") return "Male";
        if (s is "f" or "female" or "নারী" or "মহিলা" or "nari" or "mohila") return "Female";
        return null;
    }

    private string? TeacherPhotoUrl(SessionSnapshot session)
    {
        var id = session.EmployeeID > 0 ? session.EmployeeID : session.TeacherID;
        if (session.SchoolID <= 0 || id <= 0) return null;
        return PublicApiBase() + $"/api/public/website/{session.SchoolID}/teachers/{id}/photo";
    }

    private string? StudentPhotoUrl(SessionSnapshot session)
    {
        if (session.SchoolID <= 0 || session.StudentID <= 0) return null;
        return PublicApiBase() + $"/api/public/website/{session.SchoolID}/students/{session.StudentID}/photo";
    }

    private string PublicApiBase()
    {
        var api = (_config["TutorSso:PublicApiBaseUrl"] ?? "").Trim().TrimEnd('/');
        if (api.Length == 0)
            api = _env.IsDevelopment() ? "http://127.0.0.1:5135" : $"{Request.Scheme}://{Request.Host.Value}";
        return api;
    }

    /// <summary>
    /// Safe in-app path on the tutor platform (e.g. /tutors). Rejects absolute URLs and protocol-relative paths.
    /// Passed as both the <c>return_url</c> token claim and the <c>returnUrl</c> query on /sso.
    /// </summary>
    internal static bool TrySafeNextPath(string? raw, out string? path)
    {
        path = null;
        var s = (raw ?? "").Trim();
        if (s.Length is 0 or > 200)
            return false;
        if (!s.StartsWith('/') || s.StartsWith("//") || s.Contains('\\') || s.Contains(':') || s.Contains('?') || s.Contains('#') || s.Contains(' '))
            return false;
        var trimmed = s.TrimEnd('/');
        if (trimmed.Length == 0)
            return false;
        string[] allowed = ["/tutors", "/student", "/teacher", "/institution", "/jobs"];
        foreach (var a in allowed)
        {
            if (string.Equals(trimmed, a, StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith(a + "/", StringComparison.OrdinalIgnoreCase))
            {
                path = trimmed;
                return true;
            }
        }
        return false;
    }

    /// <summary>Compact unique phone placeholder (≤ 20 chars) when the office profile has no Bangladesh mobile.</summary>
    internal static string SentinelPhone(int schoolId, string sub)
    {
        var raw = $"sso:{schoolId}:{sub}";
        if (raw.Length <= 20) return raw;
        var hex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
        return "sso" + hex[..17];
    }

    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string MergeQuery(Uri dest, Dictionary<string, string?> add)
    {
        var list = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(dest.Query)
            .SelectMany(kv => kv.Value, (kv, v) => (kv.Key, Value: v))
            .Where(p => p.Value is not null)
            .ToList();
        foreach (var kv in add)
        {
            if (string.IsNullOrWhiteSpace(kv.Value)) continue;
            list.RemoveAll(p => string.Equals(p.Key, kv.Key, StringComparison.OrdinalIgnoreCase));
            list.Add((kv.Key, kv.Value));
        }
        return string.Join("&", list.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value!)}"));
    }
}
