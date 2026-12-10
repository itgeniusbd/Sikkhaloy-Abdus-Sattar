using Microsoft.AspNetCore.Mvc;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.SyncApi.Services;

namespace Sikkhaloy.SyncApi.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly AuthService _auth;
    private readonly JwtTokenService _tokens;
    private readonly RefreshTokenStore _refresh;
    private readonly ILogger<AuthController> _log;

    public AuthController(AuthService auth, JwtTokenService tokens, RefreshTokenStore refresh, ILogger<AuthController> log)
    {
        _auth = auth;
        _tokens = tokens;
        _refresh = refresh;
        _log = log;
    }

    [HttpPost("login")]
    public async Task<ActionResult<LoginResponse>> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _auth.LoginAsync(request, cancellationToken);
            if (!result.Succeeded || result.Session is null)
                return Ok(result);

            await AttachTokensAsync(result, authTime: null, existingRefresh: null, cancellationToken);
            return Ok(result);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Login failed after the account check for {UserName}", request?.UserName);
            return Ok(new LoginResponse { Succeeded = false, Error = "login.failed" });
        }
    }

    [HttpPost("enter-school")]
    [Microsoft.AspNetCore.Authorization.Authorize]
    public async Task<ActionResult<LoginResponse>> EnterSchool([FromBody] Sikkhaloy.Shared.Authority.EnterSchoolRequest request, CancellationToken cancellationToken)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var result = await _auth.EnterSchoolAsync(session, request.SchoolID, request.EducationYearID, cancellationToken);
        if (!result.Succeeded || result.Session is null)
            return Ok(result);

        // Enter-school becomes an office (Admin) session: keep the short office token policy, no long-lived refresh.
        var stamp = await _auth.GetPasswordStampAsync(result.Session.UserName, cancellationToken);
        var (token, expires) = _tokens.Create(result.Session, JwtTokenService.AuthTimeOf(User), stamp);
        result.AccessToken = token;
        result.ExpiresAt = expires;
        return Ok(result);
    }

    /// <summary>
    /// Renews a token for the same session. Admin / Sub-Admin still use the short access token and the 12-hour grace /
    /// 30-day cap. Student and Teacher can send a long-lived refresh token (or, for older logins, the access token
    /// itself within the persistent grace window). The account is re-checked, and a password change refuses the old stamp.
    /// </summary>
    [HttpPost("refresh")]
    [Microsoft.AspNetCore.Authorization.AllowAnonymous]
    public async Task<ActionResult<LoginResponse>> Refresh([FromBody] RefreshRequest? request, CancellationToken cancellationToken)
    {
        var header = Request.Headers.Authorization.ToString();
        var bearer = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        var refreshToken = request?.RefreshToken;

        if (!string.IsNullOrWhiteSpace(refreshToken))
        {
            var stored = await _refresh.TryReadAsync(refreshToken, cancellationToken);
            if (stored is null)
                return Ok(new LoginResponse { Succeeded = false, Error = "login.expired" });

            SessionSnapshot session;
            DateTimeOffset? authTime = null;
            if (!string.IsNullOrWhiteSpace(bearer))
            {
                var check = _tokens.CheckForRefresh(bearer);
                session = check.Ok && check.Principal is not null
                    ? JwtTokenService.FromPrincipal(check.Principal)
                    : new SessionSnapshot { UserName = stored.UserName, DeviceId = stored.DeviceId };
                if (check.Ok)
                    authTime = check.AuthTime;
                if (!string.IsNullOrWhiteSpace(check.PasswordStamp))
                {
                    var stamp = await _auth.GetPasswordStampAsync(stored.UserName, cancellationToken);
                    if (!JwtTokenService.StampMatches(check.PasswordStamp, stamp))
                    {
                        _refresh.Revoke(refreshToken);
                        return Ok(new LoginResponse { Succeeded = false, Error = "login.expired" });
                    }
                }
            }
            else
            {
                session = new SessionSnapshot { UserName = stored.UserName, DeviceId = stored.DeviceId };
            }

            if (string.IsNullOrWhiteSpace(session.UserName))
                session.UserName = stored.UserName;

            var result = await _auth.RefreshAsync(session, cancellationToken);
            if (!result.Succeeded || result.Session is null)
            {
                if (result.Error is "login.userNotFound" or "login.notApproved" or "login.locked")
                    _refresh.Revoke(refreshToken);
                return Ok(result);
            }

            _refresh.Revoke(refreshToken);
            await AttachTokensAsync(result, authTime, existingRefresh: null, cancellationToken);
            return Ok(result);
        }

        var accessCheck = _tokens.CheckForRefresh(bearer);
        if (!accessCheck.Ok || accessCheck.Principal is null)
            return Ok(new LoginResponse { Succeeded = false, Error = accessCheck.Error ?? "login.expired" });

        var accessSession = JwtTokenService.FromPrincipal(accessCheck.Principal);
        var currentStamp = await _auth.GetPasswordStampAsync(accessSession.UserName, cancellationToken);
        if (!JwtTokenService.StampMatches(accessCheck.PasswordStamp, currentStamp))
            return Ok(new LoginResponse { Succeeded = false, Error = "login.expired" });

        var renewed = await _auth.RefreshAsync(accessSession, cancellationToken);
        if (!renewed.Succeeded || renewed.Session is null)
            return Ok(renewed);

        await AttachTokensAsync(renewed, accessCheck.AuthTime, existingRefresh: null, cancellationToken);
        return Ok(renewed);
    }

    [HttpPost("logout")]
    [Microsoft.AspNetCore.Authorization.AllowAnonymous]
    public async Task<IActionResult> Logout([FromBody] RefreshRequest? request, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(request?.RefreshToken))
            _refresh.Revoke(request.RefreshToken);
        await Task.CompletedTask;
        return Ok();
    }

    [HttpPost("switch-year")]
    [Microsoft.AspNetCore.Authorization.Authorize]
    public async Task<ActionResult<LoginResponse>> SwitchYear([FromBody] SwitchYearRequest request, CancellationToken cancellationToken)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var result = await _auth.SwitchYearAsync(session, request.EducationYearID, cancellationToken);
        if (!result.Succeeded || result.Session is null)
            return Ok(result);

        await AttachTokensAsync(result, JwtTokenService.AuthTimeOf(User), existingRefresh: null, cancellationToken);
        return Ok(result);
    }

    /// <summary>Brothers / sisters of the signed-in student (same school, same guardian SMS phone).</summary>
    [HttpGet("siblings")]
    [Microsoft.AspNetCore.Authorization.Authorize]
    public async Task<ActionResult<IReadOnlyList<StudentSiblingDto>>> Siblings(CancellationToken cancellationToken)
    {
        var session = JwtTokenService.FromPrincipal(User);
        return Ok(await _auth.GetSiblingsAsync(session, cancellationToken));
    }

    /// <summary>Switches a student session to one of the caller's siblings without a password (list re-checked on the server).</summary>
    [HttpPost("switch-student")]
    [Microsoft.AspNetCore.Authorization.Authorize]
    public async Task<ActionResult<LoginResponse>> SwitchStudent([FromBody] SwitchStudentRequest request, CancellationToken cancellationToken)
    {
        var session = JwtTokenService.FromPrincipal(User);
        var result = await _auth.SwitchStudentAsync(session, request.StudentID, cancellationToken);
        if (!result.Succeeded || result.Session is null)
            return Ok(result);

        await AttachTokensAsync(result, JwtTokenService.AuthTimeOf(User), existingRefresh: null, cancellationToken);
        return Ok(result);
    }

    private async Task AttachTokensAsync(
        LoginResponse result,
        DateTimeOffset? authTime,
        string? existingRefresh,
        CancellationToken cancellationToken)
    {
        if (result.Session is null)
            return;

        string? stamp = null;
        try
        {
            stamp = await _auth.GetPasswordStampAsync(result.Session.UserName, cancellationToken);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Password stamp could not be read for {UserName}; issuing a token without it", result.Session.UserName);
        }

        var (token, expires) = _tokens.Create(result.Session, authTime, stamp);
        result.AccessToken = token;
        result.ExpiresAt = expires;

        if (!AuthSessionPolicy.IsPersistentRole(result.Session.Role))
            return;

        try
        {
            if (!string.IsNullOrWhiteSpace(existingRefresh))
                _refresh.Revoke(existingRefresh);

            result.RefreshToken = await _refresh.IssueAsync(
                result.Session.UserName,
                result.Session.DeviceId,
                _tokens.PersistentRefreshLifetime,
                cancellationToken);
        }
        catch (Exception ex)
        {
            // Student/Teacher must still get a normal access token if App_Data\\auth-refresh is not writable.
            _log.LogError(ex, "Refresh token could not be stored for {UserName}; continuing with a normal login", result.Session.UserName);
            result.RefreshToken = null;
        }
    }
}
