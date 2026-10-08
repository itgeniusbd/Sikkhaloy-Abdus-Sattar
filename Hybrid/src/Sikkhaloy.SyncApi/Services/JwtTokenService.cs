using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Sikkhaloy.Shared.Auth;

namespace Sikkhaloy.SyncApi.Services;

public sealed class JwtTokenService
{
    public const string SchoolIdClaim = "school_id";
    public const string EducationYearIdClaim = "education_year_id";
    public const string RegistrationIdClaim = "registration_id";
    public const string RoleClaim = "office_role";
    public const string DeviceIdClaim = "device_id";
    public const string SchoolNameClaim = "school_name";
    public const string DisplayNameClaim = "display_name";
    public const string StudentIdClaim = "student_id";
    public const string StudentClassIdClaim = "student_class_id";
    public const string ClassIdClaim = "class_id";
    public const string StudentCodeClaim = "student_code";
    public const string ClassNameClaim = "class_name";
    public const string SectionNameClaim = "section_name";
    public const string TeacherIdClaim = "teacher_id";
    public const string EmployeeIdClaim = "employee_id";
    /// <summary>When the user last typed the password (unix seconds); carried over when a token is renewed.</summary>
    public const string AuthTimeClaim = "auth_time";

    /// <summary>Token lifetime when <c>Jwt:LifetimeHours</c> is not set (or not a positive number).</summary>
    public const int DefaultLifetimeHours = 24;
    /// <summary>
    /// How long after it ran out a token may still be renewed through api/auth/refresh (<c>Jwt:RefreshGraceHours</c>;
    /// 0 = only tokens that have not run out). The account is re-checked on every renewal.
    /// </summary>
    public const int DefaultRefreshGraceHours = 12;
    /// <summary>
    /// Renewals stop this many days after the last password login (<c>Jwt:MaxSessionDays</c>; 0 = no limit), so a
    /// saved login cannot be kept alive for ever without the password.
    /// </summary>
    public const int DefaultMaxSessionDays = 30;

    private readonly IConfiguration _configuration;

    public JwtTokenService(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public TimeSpan Lifetime => TimeSpan.FromHours(ReadPositive("Jwt:LifetimeHours", DefaultLifetimeHours));

    private int ReadPositive(string key, int fallback) =>
        int.TryParse(_configuration[key], out var value) && value > 0 ? value : fallback;

    private int ReadNonNegative(string key, int fallback) =>
        int.TryParse(_configuration[key], out var value) && value >= 0 ? value : fallback;

    /// <param name="authTime">When the password was last checked; null = now (a password login).</param>
    public (string Token, DateTimeOffset ExpiresAt) Create(SessionSnapshot session, DateTimeOffset? authTime = null)
    {
        var key = _configuration["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is missing.");
        var issuer = _configuration["Jwt:Issuer"] ?? "sikkhaloy-hybrid";
        var now = DateTimeOffset.UtcNow;
        var expires = now.Add(Lifetime);
        var signedIn = authTime is { } given && given <= now ? given : now;

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, session.UserName),
            new Claim(ClaimTypes.Name, session.UserName),
            new Claim(SchoolIdClaim, session.SchoolID.ToString()),
            new Claim(EducationYearIdClaim, session.EducationYearID.ToString()),
            new Claim(RegistrationIdClaim, session.RegistrationID.ToString()),
            new Claim(RoleClaim, session.Role),
            new Claim(DeviceIdClaim, session.DeviceId),
            new Claim(SchoolNameClaim, session.SchoolName ?? ""),
            new Claim(DisplayNameClaim, session.DisplayName ?? ""),
            new Claim(StudentIdClaim, session.StudentID.ToString()),
            new Claim(StudentClassIdClaim, session.StudentClassID.ToString()),
            new Claim(ClassIdClaim, session.ClassID.ToString()),
            new Claim(StudentCodeClaim, session.StudentCode ?? ""),
            new Claim(ClassNameClaim, session.ClassName ?? ""),
            new Claim(SectionNameClaim, session.SectionName ?? ""),
            new Claim(TeacherIdClaim, session.TeacherID.ToString()),
            new Claim(EmployeeIdClaim, session.EmployeeID.ToString()),
            new Claim(AuthTimeClaim, signedIn.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64)
        };

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer,
            issuer,
            claims,
            expires: expires.UtcDateTime,
            signingCredentials: credentials);

        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }

    /// <summary>When the user behind this token last typed the password (null for tokens made before this claim).</summary>
    public static DateTimeOffset? AuthTimeOf(ClaimsPrincipal user)
    {
        var text = user.FindFirstValue(AuthTimeClaim);
        return long.TryParse(text, out var seconds) && seconds > 0
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;
    }

    /// <summary>
    /// Checks a token sent to api/auth/refresh. The signature, issuer and audience must be valid exactly as for every
    /// other call; only the expiry is relaxed: a token that ran out at most <c>Jwt:RefreshGraceHours</c> ago is still
    /// accepted (desktop background sync after the PC was switched off for a while). Renewal ends
    /// <c>Jwt:MaxSessionDays</c> after the last password login. The caller must still re-check the account.
    /// </summary>
    public RefreshCheck CheckForRefresh(string? accessToken)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
            return RefreshCheck.Refused("login.expired");

        var key = _configuration["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is missing.");
        var issuer = _configuration["Jwt:Issuer"] ?? "sikkhaloy-hybrid";
        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = false,
            ValidateIssuerSigningKey = true,
            ValidIssuer = issuer,
            ValidAudience = issuer,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            NameClaimType = ClaimTypes.Name,
            RoleClaimType = RoleClaim
        };

        ClaimsPrincipal principal;
        SecurityToken validated;
        try
        {
            principal = new JwtSecurityTokenHandler { MapInboundClaims = false }
                .ValidateToken(accessToken.Trim(), parameters, out validated);
        }
        catch (Exception)
        {
            return RefreshCheck.Refused("login.expired");
        }

        if (validated.ValidTo == DateTime.MinValue)
            return RefreshCheck.Refused("login.expired");

        var now = DateTimeOffset.UtcNow;
        var expires = new DateTimeOffset(DateTime.SpecifyKind(validated.ValidTo, DateTimeKind.Utc));
        var grace = TimeSpan.FromHours(ReadNonNegative("Jwt:RefreshGraceHours", DefaultRefreshGraceHours));
        if (expires.Add(grace) < now)
            return RefreshCheck.Refused("login.expired");

        // tokens made before auth_time existed: count from when they were issued
        var signedIn = AuthTimeOf(principal)
                       ?? (validated.ValidFrom > DateTime.MinValue
                           ? new DateTimeOffset(DateTime.SpecifyKind(validated.ValidFrom, DateTimeKind.Utc))
                           : expires.Subtract(Lifetime));
        var maxDays = ReadNonNegative("Jwt:MaxSessionDays", DefaultMaxSessionDays);
        if (maxDays > 0 && signedIn.AddDays(maxDays) < now)
            return RefreshCheck.Refused("login.expired");

        return new RefreshCheck(true, null, principal, signedIn);
    }

    public static SessionSnapshot FromPrincipal(ClaimsPrincipal user)
    {
        var role = ClaimValue(user, RoleClaim, ClaimTypes.Role, "role",
            "http://schemas.microsoft.com/ws/2008/06/identity/claims/role");
        // Some hosts map custom claims; also accept Category-style Admin values.
        if (string.IsNullOrWhiteSpace(role))
            role = ClaimValue(user, "Category", "category");

        return new SessionSnapshot
        {
            UserName = FirstNonEmpty(
                user.Identity?.Name,
                ClaimValue(user, ClaimTypes.Name, JwtRegisteredClaimNames.UniqueName, "unique_name", "name",
                    JwtRegisteredClaimNames.Sub, ClaimTypes.NameIdentifier)),
            Role = role,
            SchoolID = FirstInt(user, SchoolIdClaim, "schoolid", "SchoolID"),
            RegistrationID = FirstInt(user, RegistrationIdClaim, "registrationid", "RegistrationID"),
            EducationYearID = FirstInt(user, EducationYearIdClaim, "educationyearid", "EducationYearID"),
            DeviceId = ClaimValue(user, DeviceIdClaim),
            SchoolName = ClaimValue(user, SchoolNameClaim),
            DisplayName = ClaimValue(user, DisplayNameClaim),
            StudentID = FirstInt(user, StudentIdClaim),
            StudentClassID = FirstInt(user, StudentClassIdClaim),
            ClassID = FirstInt(user, ClassIdClaim),
            StudentCode = ClaimValue(user, StudentCodeClaim),
            ClassName = ClaimValue(user, ClassNameClaim),
            SectionName = ClaimValue(user, SectionNameClaim),
            TeacherID = FirstInt(user, TeacherIdClaim),
            EmployeeID = FirstInt(user, EmployeeIdClaim)
        };
    }

    private static int ParseInt(string? value) => int.TryParse(value, out var parsed) ? parsed : 0;

    private static int FirstInt(ClaimsPrincipal user, params string[] names)
    {
        var text = ClaimValue(user, names);
        if (ParseInt(text) > 0)
            return ParseInt(text);

        foreach (var claim in user.Claims)
        {
            var type = claim.Type ?? "";
            foreach (var name in names)
            {
                if (type.Contains(name, StringComparison.OrdinalIgnoreCase))
                {
                    var n = ParseInt(claim.Value);
                    if (n > 0)
                        return n;
                }
            }
        }

        return 0;
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            var text = (value ?? "").Trim();
            if (text.Length > 0)
                return text;
        }

        return "";
    }

    private static string ClaimValue(ClaimsPrincipal user, params string[] names)
    {
        foreach (var name in names)
        {
            var value = user.FindFirstValue(name);
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }

        foreach (var claim in user.Claims)
        {
            var type = claim.Type ?? "";
            foreach (var name in names)
            {
                if (type.Equals(name, StringComparison.OrdinalIgnoreCase)
                    || type.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase)
                    || type.EndsWith(":" + name, StringComparison.OrdinalIgnoreCase))
                {
                    var value = (claim.Value ?? "").Trim();
                    if (value.Length > 0)
                        return value;
                }
            }
        }

        return "";
    }
}

/// <summary>Result of <see cref="JwtTokenService.CheckForRefresh"/>.</summary>
public sealed record RefreshCheck(bool Ok, string? Error, ClaimsPrincipal? Principal, DateTimeOffset AuthTime)
{
    public static RefreshCheck Refused(string error) => new(false, error, null, default);
}
