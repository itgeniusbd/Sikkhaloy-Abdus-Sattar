using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using Sikkhaloy.SyncApi.Services;

namespace Sikkhaloy.SyncApi.Controllers;

/// <summary>
/// "ShikkhaloyTutor" single sign-on launch. A signed-in teacher or student asks for a 60-second, single-use identity token
/// (HS256, see ShikshalayTutor/docs/SSO-TOKEN-SPEC.md) and gets back the tutor-platform URL to open: {TutorSso:BaseUrl}/sso?token=...
/// Config (never committed): TutorSso:SharedSecret (user-secrets / env, >= 32 chars), TutorSso:BaseUrl (default http://localhost:3000),
/// TutorSso:Audience (default sikkhaloytutor.com), TutorSso:Issuer (default hybrid.sikkhaloy.com).
/// The two routes sit under the portal prefixes because the role guard in Program.cs only lets Teacher/Student tokens reach those.
/// </summary>
[ApiController]
[Authorize]
public sealed class TutorLaunchController : ControllerBase
{
    private const int TokenLifetimeSeconds = 60;

    private readonly IConfiguration _config;
    private readonly TeacherPortalService _teachers;
    private readonly StudentPortalService _students;

    public TutorLaunchController(IConfiguration config, TeacherPortalService teachers, StudentPortalService students)
    {
        _config = config;
        _teachers = teachers;
        _students = students;
    }

    public sealed record TutorLaunchResult(string Url);

    [HttpGet("api/sync/teacher-portal/tutor-launch")]
    public async Task<IActionResult> Teacher(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!string.Equals(session.Role, "Teacher", StringComparison.OrdinalIgnoreCase) || session.TeacherID <= 0)
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "auth.forbidden" });

        var details = await _teachers.GetDetailsAsync(session, ct);
        var name = First(details?.Name, session.DisplayName, session.UserName);
        return Launch("teacher", "T" + session.TeacherID, session, name, details?.Phone);
    }

    [HttpGet("api/sync/student-portal/tutor-launch")]
    public async Task<IActionResult> Student(CancellationToken ct)
    {
        var session = JwtTokenService.FromPrincipal(User);
        if (!session.IsStudent || session.StudentID <= 0)
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "auth.forbidden" });

        var details = await _students.GetDetailsAsync(session, ct);
        var name = First(details?.StudentsName, session.DisplayName, session.UserName);
        return Launch("student", "S" + session.StudentID, session, name, details?.Phone);
    }

    private IActionResult Launch(string role, string sub, Sikkhaloy.Shared.Auth.SessionSnapshot session, string name, string? rawPhone)
    {
        var secret = _config["TutorSso:SharedSecret"];
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 32)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = "tutor.notConfigured" });

        var phone = NormalizePhone(rawPhone);
        if (phone is null)
            return BadRequest(new { error = "tutor.phoneMissing" });

        var baseUrl = (_config["TutorSso:BaseUrl"] is { Length: > 0 } b ? b : "http://localhost:3000").TrimEnd('/');
        var now = DateTime.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _config["TutorSso:Issuer"] is { Length: > 0 } iss ? iss : "hybrid.sikkhaloy.com",
            Audience = _config["TutorSso:Audience"] is { Length: > 0 } aud ? aud : "sikkhaloytutor.com",
            IssuedAt = now,
            Expires = now.AddSeconds(TokenLifetimeSeconds),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = sub,
                ["inst"] = session.SchoolID,
                ["inst_name"] = session.SchoolName ?? "",
                ["role"] = role,
                ["name"] = name,
                ["phone"] = phone,
                ["nonce"] = Base64Url(RandomNumberGenerator.GetBytes(24)),
            },
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256),
        };
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityTokenHandler().CreateJwtSecurityToken(descriptor));
        Response.Headers.CacheControl = "no-store";
        return Ok(new TutorLaunchResult($"{baseUrl}/sso?token={Uri.EscapeDataString(token)}"));
    }

    private static string First(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";

    /// <summary>01XXXXXXXXX from 01XXXXXXXXX, 8801XXXXXXXXX, +8801XXXXXXXXX; null when it is not a Bangladesh mobile.</summary>
    private static string? NormalizePhone(string? raw)
    {
        var d = new string((raw ?? "").Where(char.IsDigit).ToArray());
        if (d.StartsWith("880")) d = d[2..];
        if (d.Length == 10 && d[0] == '1') d = "0" + d;
        return d.Length == 11 && d.StartsWith("01") && d[2] >= '3' ? d : null;
    }

    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
