using System.Text;
using System.Text.RegularExpressions;

namespace Sikkhaloy.SyncApi.Services.DevicePush;

/// <summary>
/// Diagnostic trace of the raw device calls (/iclock/... and /dp/{secret}/iclock/...), one text file per serial number in
/// App_Data/device-push/trace/&lt;SN&gt;.log. Each entry: time, method, path (the device secret is hidden), query, a few headers, the request body
/// (first bytes), the HTTP status and the reply body (first bytes). Written for every device call, also calls to paths that do not exist (404),
/// e.g. /iclock/registry on an older build, and refused calls.
/// Config: DevicePush:Trace (default true), DevicePush:TraceSerials (',' separated; empty = every device), DevicePush:TraceMaxKb (per file, default 2048;
/// the previous file is kept as .1.log).
/// Never throws into the request.
/// </summary>
internal sealed partial class DevicePushTrace
{
    private readonly bool _enabled;
    private readonly HashSet<string> _only;
    private readonly long _maxBytes;
    private readonly string _dir;
    private readonly object _lock = new();
    private readonly ILogger<DevicePushTrace> _log;
    private DateTime _lastWarn = DateTime.MinValue;

    public DevicePushTrace(IConfiguration config, IWebHostEnvironment env, ILogger<DevicePushTrace> log)
    {
        _log = log;
        _enabled = !string.Equals(config["DevicePush:Trace"], "false", StringComparison.OrdinalIgnoreCase);
        _only = new HashSet<string>((config["DevicePush:TraceSerials"] ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);
        var kb = int.TryParse(config["DevicePush:TraceMaxKb"], out var k) && k is >= 64 and <= 102400 ? k : 2048;
        _maxBytes = kb * 1024L;
        _dir = Path.Combine(env.ContentRootPath, "App_Data", "device-push", "trace");
    }

    public bool Enabled => _enabled;

    public string Directory => _dir;

    [GeneratedRegex(@"^/dp/[^/]+(/.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex TokenPath();

    /// <summary>True for a device path: /iclock/... or /dp/{secret}/iclock/...</summary>
    public static bool IsDevicePath(PathString path)
    {
        if (path.StartsWithSegments("/iclock", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!path.StartsWithSegments("/dp", StringComparison.OrdinalIgnoreCase))
            return false;
        var rest = path.Value ?? "";
        var i = rest.IndexOf('/', 4);
        return i > 0 && rest.AsSpan(i).StartsWith("/iclock", StringComparison.OrdinalIgnoreCase);
    }

    public static string HideSecret(string path)
    {
        var m = TokenPath().Match(path);
        return m.Success ? "/dp/***" + m.Groups[1].Value : path;
    }

    public bool Wants(string? sn) => _enabled && (_only.Count == 0 || (sn is not null && _only.Contains(sn)));

    public void Write(string? sn, string entry)
    {
        if (!Wants(sn))
            return;
        var name = SafeName(sn);
        lock (_lock)
        {
            try
            {
                System.IO.Directory.CreateDirectory(_dir);
                var file = Path.Combine(_dir, name + ".log");
                var info = new FileInfo(file);
                if (info.Exists && info.Length > _maxBytes)
                {
                    var old = Path.Combine(_dir, name + ".1.log");
                    File.Move(file, old, true);
                }
                File.AppendAllText(file, entry, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (DateTime.Now - _lastWarn > TimeSpan.FromMinutes(10))
                {
                    _lastWarn = DateTime.Now;
                    _log.LogWarning(ex, "Device push: the request trace could not be written.");
                }
            }
        }
    }

    private static string SafeName(string? sn)
    {
        var s = (sn ?? "").Trim();
        if (s.Length == 0)
            return "_no-sn";
        var sb = new StringBuilder();
        foreach (var c in s)
            sb.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_');
        var name = sb.ToString();
        return name.Length > 60 ? name[..60] : name;
    }

    /// <summary>Body bytes as text: printable characters kept, CR/LF/TAB shown as \\r \\n \\t so one record stays readable, others as \\xNN.</summary>
    public static string Show(byte[] bytes, int max)
    {
        var sb = new StringBuilder();
        var n = Math.Min(bytes.Length, max);
        var text = Encoding.UTF8.GetString(bytes, 0, n);
        foreach (var c in text)
        {
            if (c == '\n') sb.Append("\\n");
            else if (c == '\r') sb.Append("\\r");
            else if (c == '\t') sb.Append("\\t");
            else if (char.IsControl(c)) sb.Append("\\x").Append(((int)c).ToString("X2"));
            else sb.Append(c);
        }
        if (bytes.Length > max)
            sb.Append(" ... (").Append(bytes.Length).Append(" bytes total)");
        return sb.ToString();
    }
}

/// <summary>Middleware that records every device call through <see cref="DevicePushTrace"/>.</summary>
internal sealed class DevicePushTraceMiddleware
{
    private const int MaxRequestBody = 3000;
    private const int MaxResponseBody = 2000;
    private static readonly string[] HeaderNames = ["User-Agent", "Content-Type", "Cookie", "Accept", "X-Forwarded-Proto"];

    private readonly RequestDelegate _next;
    private readonly DevicePushTrace _trace;

    public DevicePushTraceMiddleware(RequestDelegate next, DevicePushTrace trace)
    {
        _next = next;
        _trace = trace;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var req = context.Request;
        if (!_trace.Enabled || !DevicePushTrace.IsDevicePath(req.Path))
        {
            await _next(context);
            return;
        }

        var sn = req.Query["SN"].ToString();
        if (sn.Length == 0) sn = req.Query["sn"].ToString();
        if (!_trace.Wants(sn))
        {
            await _next(context);
            return;
        }

        byte[] reqBody = [];
        long reqLength = 0;
        try
        {
            if (req.ContentLength is null or > 0 || req.Headers.ContainsKey("Transfer-Encoding"))
            {
                req.EnableBuffering();
                using var ms = new MemoryStream();
                var buf = new byte[8192];
                int read;
                while ((read = await req.Body.ReadAsync(buf)) > 0)
                {
                    reqLength += read;
                    if (ms.Length < MaxRequestBody)
                        ms.Write(buf, 0, (int)Math.Min(read, MaxRequestBody - ms.Length));
                    if (reqLength > 64L * 1024 * 1024)
                        break;
                }
                req.Body.Position = 0;
                reqBody = ms.ToArray();
            }
        }
        catch (Exception)
        {
            try { req.Body.Position = 0; } catch (Exception) { }
        }

        var original = context.Response.Body;
        var capture = new CaptureStream(original, MaxResponseBody);
        context.Response.Body = capture;
        var started = DateTime.Now;
        try
        {
            await _next(context);
        }
        finally
        {
            context.Response.Body = original;
            try
            {
                var sb = new StringBuilder();
                sb.Append("==== ").Append(started.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(' ').Append(req.Method).Append(' ')
                  .Append(DevicePushTrace.HideSecret(req.Path.Value ?? "")).Append(req.QueryString.Value).Append('\n');
                sb.Append("  from ").Append(context.Connection.RemoteIpAddress?.ToString() ?? "?");
                foreach (var h in HeaderNames)
                {
                    var v = req.Headers[h].ToString();
                    if (v.Length > 0)
                        sb.Append(" | ").Append(h).Append(": ").Append(v.Length > 200 ? v[..200] : v);
                }
                sb.Append('\n');
                if (reqLength > 0 || reqBody.Length > 0)
                    sb.Append("  body (").Append(reqLength).Append(" bytes): ").Append(DevicePushTrace.Show(reqBody, MaxRequestBody)).Append('\n');
                sb.Append("  -> ").Append(context.Response.StatusCode).Append(' ').Append(context.Response.ContentType ?? "")
                  .Append(": ").Append(DevicePushTrace.Show(capture.Captured, MaxResponseBody)).Append('\n');
                _trace.Write(sn, sb.ToString());
            }
            catch (Exception)
            {
                // diagnostics only
            }
        }
    }

    /// <summary>Passes writes through and keeps the first bytes for the trace.</summary>
    private sealed class CaptureStream : Stream
    {
        private readonly Stream _inner;
        private readonly MemoryStream _kept = new();
        private readonly int _max;

        public CaptureStream(Stream inner, int max) { _inner = inner; _max = max; }

        public byte[] Captured => _kept.ToArray();

        private void Keep(ReadOnlySpan<byte> data)
        {
            if (_kept.Length >= _max) return;
            var n = (int)Math.Min(data.Length, _max - _kept.Length);
            _kept.Write(data[..n]);
        }

        public override void Write(byte[] buffer, int offset, int count) { Keep(buffer.AsSpan(offset, count)); _inner.Write(buffer, offset, count); }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) { Keep(buffer.AsSpan(offset, count)); return _inner.WriteAsync(buffer, offset, count, ct); }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) { Keep(buffer.Span); return _inner.WriteAsync(buffer, ct); }
        public override void Write(ReadOnlySpan<byte> buffer) { Keep(buffer); _inner.Write(buffer); }
        public override void Flush() => _inner.Flush();
        public override Task FlushAsync(CancellationToken ct) => _inner.FlushAsync(ct);
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => _inner.SetLength(value);
    }
}
