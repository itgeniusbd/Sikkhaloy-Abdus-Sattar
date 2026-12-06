using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Sikkhaloy.LocalData.Sync;

namespace Sikkhaloy.Web;

/// <summary>
/// Net call (in-app internet voice call). /net-call/answer is a plain static page (no Blazor circuit) that the guardian's
/// school app opens in its own call WebView after "accept"; the office page uses the same script from the Blazor page.
/// Both talk to /netcall-api/{id}/{action} on this origin, forwarded to SyncApi api/netcall/{id}/{action} with the
/// caller's or the guardian's own per-call key (X-NetCall-Key). No login cookie or JWT is involved.
/// </summary>
internal static partial class NetCallEndpoints
{
    private const string KeyHeader = "X-NetCall-Key";
    private const string AnswerAsset = "_content/Sikkhaloy.App/netcall/answer.html";
    private static readonly HashSet<string> PostActions = new(StringComparer.Ordinal) { "join", "offer", "answer", "accept", "reject", "end" };

    [GeneratedRegex("^[a-f0-9]{32}$")]
    private static partial Regex CallId();

    public static void MapNetCall(this WebApplication app)
    {
        app.MapGet("/net-call/answer", (IWebHostEnvironment env, HttpContext context) =>
        {
            var file = env.WebRootFileProvider.GetFileInfo(AnswerAsset);
            if (!file.Exists)
                return Results.NotFound();
            context.Response.Headers.CacheControl = "no-cache";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            return Results.File(file.CreateReadStream(), "text/html; charset=utf-8");
        }).AllowAnonymous();

        app.MapGet("/netcall-api/{id}/state", (string id, HttpContext context, IHttpClientFactory http) =>
            CallId().IsMatch(id) ? Forward(context, http, HttpMethod.Get, $"api/netcall/{id}/state") : Task.FromResult(Results.NotFound())).AllowAnonymous();

        app.MapPost("/netcall-api/{id}/{action}", (string id, string action, HttpContext context, IHttpClientFactory http) =>
            CallId().IsMatch(id) && PostActions.Contains(action)
                ? Forward(context, http, HttpMethod.Post, $"api/netcall/{id}/{action}")
                : Task.FromResult(Results.NotFound())).AllowAnonymous();
    }

    private static async Task<IResult> Forward(HttpContext context, IHttpClientFactory http, HttpMethod method, string path)
    {
        var ct = context.RequestAborted;
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            using var message = new HttpRequestMessage(method, path);
            message.Headers.TryAddWithoutValidation(KeyHeader, context.Request.Headers[KeyHeader].ToString());
            if (method == HttpMethod.Post)
            {
                using var buffer = new MemoryStream();
                await context.Request.Body.CopyToAsync(buffer, ct);
                if (buffer.Length > 64 * 1024)
                    return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                var content = new ByteArrayContent(buffer.Length == 0 ? Encoding.UTF8.GetBytes("{}") : buffer.ToArray());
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
            return Results.Text("{\"error\":\"netcall.network\"}", "application/json", Encoding.UTF8, StatusCodes.Status502BadGateway);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return Results.Text("{\"error\":\"netcall.network\"}", "application/json", Encoding.UTF8, StatusCodes.Status504GatewayTimeout);
        }
    }
}
