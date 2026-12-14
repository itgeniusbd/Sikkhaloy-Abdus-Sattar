using System.Net.Http.Headers;
using System.Text;
using Sikkhaloy.LocalData.Sync;

namespace Sikkhaloy.Web;

/// <summary>
/// Face attendance gate tablet. /attendance/gate-kiosk is a plain static page (no Blazor circuit, so it keeps working
/// when the internet drops); it talks to /face-api/kiosk/* on the same origin, which forwards to SyncApi api/face/kiosk/*
/// with the tablet's X-Face-Device token. Nothing here knows the school: the token decides it.
/// </summary>
internal static class FaceKioskEndpoints
{
    private const string DeviceHeader = "X-Face-Device";
    private const string KioskAsset = "_content/Sikkhaloy.App/face/kiosk.html";
    private const string KioskWorkerAsset = "_content/Sikkhaloy.App/face/kiosk-sw.js";
    private const string QrKioskAsset = "_content/Sikkhaloy.App/face/qr-kiosk.html";

    public static void MapFaceKiosk(this WebApplication app)
    {
        app.MapGet("/attendance/gate-kiosk", (IWebHostEnvironment env, HttpContext context) =>
        {
            var file = env.WebRootFileProvider.GetFileInfo(KioskAsset);
            if (!file.Exists)
                return Results.NotFound();
            context.Response.Headers.CacheControl = "no-cache";
            return Results.File(file.CreateReadStream(), "text/html; charset=utf-8");
        }).AllowAnonymous();

        // QR mode of the gate tablet: same device token (localStorage of this origin), cards instead of faces
        app.MapGet("/attendance/gate-kiosk-qr", (IWebHostEnvironment env, HttpContext context) =>
        {
            var file = env.WebRootFileProvider.GetFileInfo(QrKioskAsset);
            if (!file.Exists)
                return Results.NotFound();
            context.Response.Headers.CacheControl = "no-cache";
            return Results.File(file.CreateReadStream(), "text/html; charset=utf-8");
        }).AllowAnonymous();
        app.MapGet("/face-api/kiosk/qr-roster", (HttpContext context, IHttpClientFactory http) =>
            Forward(context, http, HttpMethod.Get, "api/face/kiosk/qr-roster")).AllowAnonymous();
        // the QR gate tablet's "attendance done today" list with small photos, and one person's photo (data URL) for the scan result card
        app.MapGet("/face-api/kiosk/qr-recent", (HttpContext context, IHttpClientFactory http) =>
            Forward(context, http, HttpMethod.Get, "api/face/kiosk/qr-recent" + context.Request.QueryString.Value)).AllowAnonymous();
        app.MapGet("/face-api/kiosk/qr-photo", (HttpContext context, IHttpClientFactory http) =>
            Forward(context, http, HttpMethod.Get, "api/face/kiosk/qr-photo" + context.Request.QueryString.Value)).AllowAnonymous();

        // the kiosk service worker (offline start): scope /attendance/ only, never cached by the browser itself
        app.MapGet("/attendance/gate-kiosk-sw.js", (IWebHostEnvironment env, HttpContext context) =>
        {
            var file = env.WebRootFileProvider.GetFileInfo(KioskWorkerAsset);
            if (!file.Exists)
                return Results.NotFound();
            context.Response.Headers.CacheControl = "no-cache";
            context.Response.Headers["Service-Worker-Allowed"] = "/attendance/";
            return Results.File(file.CreateReadStream(), "text/javascript; charset=utf-8");
        }).AllowAnonymous();

        app.MapGet("/face-api/kiosk/config", (HttpContext context, IHttpClientFactory http) =>
            Forward(context, http, HttpMethod.Get, "api/face/kiosk/config")).AllowAnonymous();
        app.MapGet("/face-api/kiosk/roster", (HttpContext context, IHttpClientFactory http) =>
            Forward(context, http, HttpMethod.Get, "api/face/kiosk/roster")).AllowAnonymous();
        app.MapGet("/face-api/kiosk/recent", (HttpContext context, IHttpClientFactory http) =>
            Forward(context, http, HttpMethod.Get, "api/face/kiosk/recent" + context.Request.QueryString.Value)).AllowAnonymous();
        app.MapGet("/face-api/kiosk/logo", (HttpContext context, IHttpClientFactory http) => ForwardLogo(context, http)).AllowAnonymous();
        app.MapPost("/face-api/kiosk/punch", (HttpContext context, IHttpClientFactory http) =>
            Forward(context, http, HttpMethod.Post, "api/face/kiosk/punch")).AllowAnonymous();
        // natural voice: JSON in, audio (MP3) out; the provider key never reaches the browser or this server
        app.MapPost("/face-api/kiosk/tts", (HttpContext context, IHttpClientFactory http) => ForwardAudio(context, http)).AllowAnonymous();
    }

    private static async Task<IResult> ForwardLogo(HttpContext context, IHttpClientFactory http)
    {
        var ct = context.RequestAborted;
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, "api/face/kiosk/logo");
            message.Headers.TryAddWithoutValidation(DeviceHeader, context.Request.Headers[DeviceHeader].ToString());
            var client = http.CreateClient(SyncApiClient.HttpClientName);
            using var response = await client.SendAsync(message, ct);
            if (!response.IsSuccessStatusCode)
                return Results.StatusCode((int)response.StatusCode);
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            context.Response.Headers.CacheControl = "private, max-age=300";
            return Results.File(bytes, response.Content.Headers.ContentType?.MediaType ?? "image/png");
        }
        catch (HttpRequestException)
        {
            return Results.StatusCode(StatusCodes.Status502BadGateway);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
        }
    }

    private static async Task<IResult> ForwardAudio(HttpContext context, IHttpClientFactory http)
    {
        var ct = context.RequestAborted;
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "api/face/kiosk/tts");
            message.Headers.TryAddWithoutValidation(DeviceHeader, context.Request.Headers[DeviceHeader].ToString());
            using var buffer = new MemoryStream();
            await context.Request.Body.CopyToAsync(buffer, ct);
            var content = new ByteArrayContent(buffer.ToArray());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            message.Content = content;
            var client = http.CreateClient(SyncApiClient.HttpClientName);
            using var response = await client.SendAsync(message, ct);
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (response.Headers.TryGetValues("X-Voice-Cache", out var cache))
                context.Response.Headers["X-Voice-Cache"] = cache.First();
            var type = response.Content.Headers.ContentType?.MediaType ?? "application/json";
            context.Response.StatusCode = (int)response.StatusCode;
            return bytes.Length == 0 ? Results.Empty : Results.Bytes(bytes, type);
        }
        catch (HttpRequestException)
        {
            return Results.Text("{\"error\":\"face.network\"}", "application/json", Encoding.UTF8, StatusCodes.Status502BadGateway);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return Results.Text("{\"error\":\"face.network\"}", "application/json", Encoding.UTF8, StatusCodes.Status504GatewayTimeout);
        }
    }

    private static async Task<IResult> Forward(HttpContext context, IHttpClientFactory http, HttpMethod method, string path)
    {
        var ct = context.RequestAborted;
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            using var message = new HttpRequestMessage(method, path);
            message.Headers.TryAddWithoutValidation(DeviceHeader, context.Request.Headers[DeviceHeader].ToString());
            if (method == HttpMethod.Post)
            {
                using var buffer = new MemoryStream();
                await context.Request.Body.CopyToAsync(buffer, ct);
                var content = new ByteArrayContent(buffer.ToArray());
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                message.Content = content;
            }
            var client = http.CreateClient(SyncApiClient.HttpClientName);
            using var response = await client.SendAsync(message, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            return Results.Text(text, "application/json", Encoding.UTF8, (int)response.StatusCode);
        }
        catch (HttpRequestException)
        {
            return Results.Text("{\"reason\":\"NetworkError\",\"error\":\"face.network\"}", "application/json", Encoding.UTF8, StatusCodes.Status502BadGateway);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return Results.Text("{\"reason\":\"NetworkError\",\"error\":\"face.network\"}", "application/json", Encoding.UTF8, StatusCodes.Status504GatewayTimeout);
        }
    }
}
