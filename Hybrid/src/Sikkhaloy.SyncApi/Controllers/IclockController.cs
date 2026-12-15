using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Sikkhaloy.SyncApi.Services.DevicePush;

namespace Sikkhaloy.SyncApi.Controllers;

/// <summary>
/// What a ZKTeco PUSH / ADMS ("iclock") attendance device calls. No login: the device is known by its registered serial number (?SN=) and, in token
/// mode, by its secret, which comes as a path prefix (the device's server address can be https://host/dp/SECRET, then it calls /dp/SECRET/iclock/cdata)
/// or as the header X-Device-Token (a reverse proxy can add it). Replies are the plain text the device expects ("OK", the option list).
///   GET  iclock/cdata?SN=..        handshake: what the device should send
///   POST iclock/cdata?SN=..&amp;table=ATTLOG&amp;Stamp=..   the punches (other tables are acknowledged and dropped, except the user list below)
///   GET  iclock/getrequest?SN=..   command poll: queued user commands as "C:<id>:DATA UPDATE USERINFO ..." lines, or "OK" when there are none
///   POST iclock/cdata?SN=..&amp;table=OPERLOG|USERINFO   only USER lines (PIN / name / card / privilege) are kept, for "Compare with device"
///   POST iclock/querydata?SN=..&amp;tablename=user   push 3.x answer to the user-list query (same use)
///   POST iclock/cdata?SN=..&amp;table=OPERLOG|FINGERTMP|BIODATA, querydata tablename=biodata|templatev10|fingertmp
///        fingerprints (FP / FINGERTMP / BIODATA lines) for the server backup in Device_Finger_Print_Record; faces and photos are dropped
///   GET  iclock/getrequest?INFO=..   the device's fingerprint / face algorithm versions are noted (for a safe restore)
///   POST iclock/devicecmd?SN=..    command results ("ID=<id>&amp;Return=<code>&amp;CMD=..." lines): the queue marks them Done / Failed
///   GET  iclock/ping               "OK"
/// Refusals (unknown / switched off / wrong secret / address not allowed / HTTP when HTTPS is required) are all 403 with the same text.
/// </summary>
[ApiController]
[AllowAnonymous]
public sealed class IclockController : ControllerBase
{
    public const string TokenHeader = "X-Device-Token";

    private readonly DevicePushService _push;
    private readonly ILogger<IclockController> _log;
    private readonly DevicePushSecurity _security;

    public IclockController(DevicePushService push, ILogger<IclockController> log, DevicePushSecurity security)
    {
        _push = push;
        _log = log;
        _security = security;
    }

    private ContentResult Text(string text, int status = 200) =>
        new() { Content = text, ContentType = "text/plain; charset=utf-8", StatusCode = status };

    private ContentResult Refused() => Text("ERROR: not allowed", StatusCodes.Status403Forbidden);

    private bool SecureEnough()
    {
        var o = _push.Options;
        if (o.AllowHttp || Request.IsHttps)
            return true;
        return o.TrustForwardedProto
            && string.Equals(Request.Headers["X-Forwarded-Proto"].ToString(), "https", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The common gate of every device call. Null result = go on (the device is in <paramref name="device"/>).</summary>
    private async Task<ContentResult?> GateAsync(string? sn, string? routeToken, bool touch, CancellationToken ct, Action<PushDevice> found)
    {
        var o = _push.Options;
        var ip = HttpContext.Connection.RemoteIpAddress;
        var ipText = ip?.ToString() ?? "?";
        if (!SecureEnough())
            return Text("ERROR: https required", StatusCodes.Status403Forbidden);
        if (!_push.Limiter.Hit("ip:" + ipText, o.IpPerMinute) || _push.Limiter.Peek("fail:" + ipText) >= o.FailedPerMinutePerIp)
            return Text("ERROR: slow down", StatusCodes.Status429TooManyRequests);

        var token = routeToken;
        if (string.IsNullOrEmpty(token))
            token = Request.Headers[TokenHeader].ToString();
        var (device, error) = await _push.AuthenticateAsync(sn, token, ip, ct);
        if (device is null)
        {
            _push.Limiter.Hit("fail:" + ipText, int.MaxValue);
            if (error == DevicePushService.AuthError.NoSchema)
                return Text("ERROR: not ready", StatusCodes.Status503ServiceUnavailable);
            return Refused();
        }
        if (!_push.Limiter.Hit("dev:" + device.DeviceID, o.DevicePerMinute))
            return Text("ERROR: slow down", StatusCodes.Status429TooManyRequests);
        if (touch)
            await _push.TouchAsync(device, ipText, DateTime.Now, ct);
        found(device);
        return null;
    }

    [HttpGet("iclock/cdata")]
    [HttpGet("dp/{token}/iclock/cdata")]
    public async Task<IActionResult> Handshake([FromQuery(Name = "SN")] string? sn, string? token, CancellationToken ct)
    {
        PushDevice? device = null;
        var refused = await GateAsync(sn, token, true, ct, d => device = d);
        if (refused is not null)
            return refused;
        var pushVer = Request.Query["pushver"].ToString();   // e.g. 2.4.1; only digits and dots are used
        var o = _push.Options;
        var options = Request.Query["options"].ToString();
        if (options.Length is > 0 and <= 2000)
            await _push.NoteDeviceInfoAsync(device!, null, options, ct);
        // Security PUSH (3.x, access control firmware): detected per serial; attendance devices keep the answer below unchanged.
        _security.NoteHandshake(device!.Serial, pushVer, Request.Query["DeviceType"].ToString(), DateTime.Now);
        if (_security.IsSecurity(device.Serial))
        {
            // Not registered yet: plain "OK", which makes the device register (POST /iclock/registry). Registered: registry=ok + settings.
            return SecurityText(_security.IsRegistered(device.Serial)
                ? _security.RegisteredHandshakeText(device.Serial, o.TimeZoneOffsetMinutes)
                : "OK");
        }
        var enrolments = await _push.AutoBackupBioAsync(device!, ct);   // AutoBackupBio: the device sends new users / fingerprints by itself
        return Text(DevicePushProtocol.HandshakeText(device!.Serial, device.AttStamp, o.TimeZoneOffsetMinutes, o.TimeZoneUnit, pushVer, enrolments));
    }

    [HttpPost("iclock/cdata")]
    [HttpPost("dp/{token}/iclock/cdata")]
    public async Task<IActionResult> Push(
        [FromQuery(Name = "SN")] string? sn, [FromQuery(Name = "table")] string? table, [FromQuery(Name = "Stamp")] string? stamp,
        string? token, CancellationToken ct)
    {
        PushDevice? device = null;
        var refused = await GateAsync(sn, token, false, ct, d => device = d);
        if (refused is not null)
            return refused;

        var tableUpper = (table ?? "").Trim().ToUpperInvariant();
        if (tableUpper == "RTLOG")
        {
            // Access control firmware (Security PUSH): punches arrive as rtlog events "time=..\tpin=..". Stored like ATTLOG lines.
            var events = await ReadSmallBodyAsync(_push.Options.MaxBodyBytes, ct);
            if (events is null)
                return Text("ERROR: too large", StatusCodes.Status413PayloadTooLarge);
            try
            {
                var result = await _push.IngestAsync(device!, DevicePushSecurityText.RtlogToAttLog(events), null, HttpContext.Connection.RemoteIpAddress?.ToString(), DateTime.Now, ct);
                _log.LogInformation("Device push: device {Device} rtlog received {Received}, new {New}, replays {Replays}, unreadable {Bad}, applied {Applied}, unmapped {Unmapped}.",
                    device!.DeviceID, result.Received, result.New, result.Replays, result.Bad, result.Applied, result.Unmapped);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "Device push: rtlog ingest failed for device {Device}.", device!.DeviceID);
            }
            return Text("OK");
        }

        if (!string.Equals(table, "ATTLOG", StringComparison.OrdinalIgnoreCase))
        {
            await _push.TouchAsync(device!, HttpContext.Connection.RemoteIpAddress?.ToString(), DateTime.Now, ct);
            var t = tableUpper;
            var tableName = Request.Query["tablename"].ToString().Trim().ToUpperInvariant();
            if (t == "TABLEDATA" && tableName is "USER" or "BIODATA" or "TEMPLATEV10")
                t = tableName;   // Security PUSH upload: table=tabledata&tablename=user|biodata
            if (t is "OPERLOG" or "USERINFO" or "USER" or "FINGERTMP" or "BIODATA" or "TEMPLATEV10" or "OPTIONS")
            {
                // OPERLOG / USERINFO / USER: the device's user list (answer to "Compare with device"): PIN / name / card / privilege of USER lines.
                // OPERLOG / FINGERTMP / BIODATA: fingerprints for the server backup (Device_Finger_Print_Record). Faces, photos and the operation log
                // are dropped. OPTIONS: only the fingerprint / face algorithm versions are kept. Never logged.
                var data = await ReadSmallBodyAsync(Math.Max(_push.Options.MaxBodyBytes, _push.Options.BioMaxBodyBytes), ct);
                if (data is not null)
                {
                    var now = DateTime.Now;
                    if (t == "OPTIONS")
                        await _push.NoteDeviceInfoAsync(device!, null, data, ct);
                    else
                    {
                        if (t is "OPERLOG" or "USERINFO" or "USER")
                            await _push.IngestDeviceUsersAsync(device!, data, now, ct);
                        if (t is not ("USERINFO" or "USER"))
                            await _push.IngestTemplatesAsync(device!, data, t == "OPERLOG" ? null : t, now, ct);
                    }
                }
            }
            return Text("OK");                         // other tables: acknowledged, never read or stored
        }

        var max = _push.Options.MaxBodyBytes;
        if (Request.ContentLength > max)
            return Text("ERROR: too large", StatusCodes.Status413PayloadTooLarge);
        var sizeLimit = HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeLimit is { IsReadOnly: false })
            sizeLimit.MaxRequestBodySize = max;

        string body;
        try
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await Request.Body.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > max)
                    return Text("ERROR: too large", StatusCodes.Status413PayloadTooLarge);
                buffer.Write(chunk, 0, read);
            }
            body = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (BadHttpRequestException)
        {
            return Text("ERROR: too large", StatusCodes.Status413PayloadTooLarge);
        }

        try
        {
            var result = await _push.IngestAsync(device!, body, stamp, HttpContext.Connection.RemoteIpAddress?.ToString(), DateTime.Now, ct);
            if (result.TooManyLines)
                return Text("ERROR: too many lines", StatusCodes.Status413PayloadTooLarge);
            // counts only: no PIN, name or time in the log
            _log.LogInformation("Device push: device {Device} received {Received}, new {New}, replays {Replays}, unreadable {Bad}, applied {Applied}, unmapped {Unmapped}.",
                device!.DeviceID, result.Received, result.New, result.Replays, result.Bad, result.Applied, result.Unmapped);
            return Text("OK");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Device push: ingest failed for device {Device}.", device!.DeviceID);
            return Text("ERROR: try again", StatusCodes.Status500InternalServerError);   // the device keeps the logs and sends them again
        }
    }

    [HttpGet("iclock/getrequest")]
    [HttpGet("dp/{token}/iclock/getrequest")]
    public async Task<IActionResult> GetRequest([FromQuery(Name = "SN")] string? sn, string? token, CancellationToken ct)
    {
        PushDevice? device = null;
        var refused = await GateAsync(sn, token, true, ct, d => device = d);
        if (refused is not null)
            return refused;
        var info = Request.Query["INFO"].ToString();   // "Ver x,users,fingers,logs,ip,FPVersion,FaceVersion,..." (only the versions are kept)
        if (info.Length is > 0 and <= 500)
            await _push.NoteDeviceInfoAsync(device!, info, null, ct);
        _security.NotePoll(device!.Serial, DateTime.Now);
        var text = await _push.NextCommandsAsync(device!, DateTime.Now, ct);   // "OK" = nothing queued (or the user sync script was not run)
        if (_security.IsSecurity(device.Serial))
            return SecurityText(DevicePushService.TranslatePollForSecurity(text));
        return Text(text);
    }

    [HttpPost("iclock/devicecmd")]
    [HttpPost("dp/{token}/iclock/devicecmd")]
    public async Task<IActionResult> DeviceCmd([FromQuery(Name = "SN")] string? sn, string? token, CancellationToken ct)
    {
        PushDevice? device = null;
        var refused = await GateAsync(sn, token, true, ct, d => device = d);
        if (refused is not null)
            return refused;
        var body = await ReadSmallBodyAsync(64 * 1024, ct);
        if (body is null)
            return Text("ERROR: too large", StatusCodes.Status413PayloadTooLarge);
        // Security PUSH: Return >= 0 means executed (attendance devices: 0 only, as before)
        await _push.ApplyCommandResultsAsync(device!, body, DateTime.Now, ct, _security.IsSecurity(device!.Serial));
        return Text("OK");                             // always OK: the device must not send the same results again and again
    }

    /// <summary>The request body as UTF-8 text, or null when it is larger than <paramref name="max"/> bytes.</summary>
    private async Task<string?> ReadSmallBodyAsync(int max, CancellationToken ct)
    {
        if (Request.ContentLength > max)
            return null;
        try
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[8 * 1024];
            int read;
            while ((read = await Request.Body.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > max)
                    return null;
                buffer.Write(chunk, 0, read);
            }
            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (BadHttpRequestException)
        {
            return null;
        }
    }

    /// <summary>Push 3.x answer to "DATA QUERY tablename=user|biodata,...": users or fingerprints in packs; the reply is "&lt;tablename&gt;=&lt;count&gt;".</summary>
    [HttpPost("iclock/querydata")]
    [HttpPost("dp/{token}/iclock/querydata")]
    public async Task<IActionResult> QueryData([FromQuery(Name = "SN")] string? sn, [FromQuery(Name = "tablename")] string? tableName, string? token, CancellationToken ct)
    {
        PushDevice? device = null;
        var refused = await GateAsync(sn, token, true, ct, d => device = d);
        if (refused is not null)
            return refused;
        var name = (tableName ?? "").Trim();
        var bio = name.ToLowerInvariant() is "biodata" or "templatev10" or "fingertmp";
        var body = await ReadSmallBodyAsync(bio ? Math.Max(_push.Options.MaxBodyBytes, _push.Options.BioMaxBodyBytes) : _push.Options.MaxBodyBytes, ct);
        if (body is null)
            return Text("ERROR: too large", StatusCodes.Status413PayloadTooLarge);
        var reply = name.Length is > 0 and <= 20 && name.All(char.IsAsciiLetterOrDigit) ? name : null;
        if (!bio && !name.Equals("user", StringComparison.OrdinalIgnoreCase))
            return Text(reply is not null ? reply + "=0" : "OK");   // other tables: not read
        var lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        if (bio)
            await _push.IngestTemplatesAsync(device!, body, name.ToUpperInvariant(), DateTime.Now, ct);   // fingerprints only; faces are dropped
        else
            await _push.IngestDeviceUsersAsync(device!, body, DateTime.Now, ct);
        return Text(reply + "=" + lines.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private ContentResult SecurityText(string text) =>
        new() { Content = text, ContentType = "application/push;charset=UTF-8", StatusCode = 200 };

    /// <summary>Security PUSH registration (POST /iclock/registry?SN=..): the device sends its parameters; the reply is "RegistryCode=...".
    /// Attendance devices never call this.</summary>
    [HttpPost("iclock/registry")]
    [HttpGet("iclock/registry")]
    [HttpPost("dp/{token}/iclock/registry")]
    [HttpGet("dp/{token}/iclock/registry")]
    public async Task<IActionResult> Registry([FromQuery(Name = "SN")] string? sn, string? token, CancellationToken ct)
    {
        PushDevice? device = null;
        var refused = await GateAsync(sn, token, true, ct, d => device = d);
        if (refused is not null)
            return refused;
        var body = await ReadSmallBodyAsync(64 * 1024, ct);
        var code = _security.Register(device!.Serial, body, DateTime.Now);
        return SecurityText("RegistryCode=" + code);
    }

    /// <summary>Security PUSH settings download (POST /iclock/push?SN=..), after registration.</summary>
    [HttpPost("iclock/push")]
    [HttpGet("iclock/push")]
    [HttpPost("dp/{token}/iclock/push")]
    [HttpGet("dp/{token}/iclock/push")]
    public async Task<IActionResult> PushConfig([FromQuery(Name = "SN")] string? sn, string? token, CancellationToken ct)
    {
        PushDevice? device = null;
        var refused = await GateAsync(sn, token, true, ct, d => device = d);
        if (refused is not null)
            return refused;
        _security.NotePushDownload(device!.Serial, DateTime.Now);
        return SecurityText(_security.PushConfigText(device.Serial, _push.Options.TimeZoneOffsetMinutes));
    }

    /// <summary>GET /iclock/rtdata?SN=..&amp;type=time: some firmware asks for the server time.</summary>
    [HttpGet("iclock/rtdata")]
    [HttpGet("dp/{token}/iclock/rtdata")]
    public async Task<IActionResult> RtData([FromQuery(Name = "SN")] string? sn, string? token, CancellationToken ct)
    {
        PushDevice? device = null;
        var refused = await GateAsync(sn, token, true, ct, d => device = d);
        if (refused is not null)
            return refused;
        return Text("OK");
    }

    [HttpGet("iclock/ping")]
    [HttpGet("dp/{token}/iclock/ping")]
    public IActionResult Ping() => Text("OK");
}