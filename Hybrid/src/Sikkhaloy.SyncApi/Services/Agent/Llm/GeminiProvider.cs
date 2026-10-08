using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sikkhaloy.SyncApi.Services.Agent.Llm;

/// <summary>
/// Google Gemini adapter (generateContent REST + function calling). The API key comes only from server config
/// (Agent:Providers:Google:ApiKey or Gemini:ApiKey) and is sent in the x-goog-api-key header, never in the URL.
/// Model turns are replayed exactly as received so Gemini 3 thought signatures and function-call ids survive.
/// </summary>
public sealed class GeminiProvider : ILlmProvider
{
    private const string DefaultBaseUrl = "https://generativelanguage.googleapis.com/v1beta";

    private readonly IHttpClientFactory _http;
    private readonly IAiProviderStatus _status;
    private readonly IConfiguration _config;

    public GeminiProvider(IHttpClientFactory http, IAiProviderStatus status, IConfiguration config)
    {
        _http = http;
        _status = status;
        _config = config;
    }

    public string Provider => ConfigAiProviderStatus.Google;

    public async Task<LlmResponse> GenerateAsync(string providerModelId, LlmRequest request, CancellationToken ct)
    {
        var key = _status.ApiKeyFor(Provider);
        if (string.IsNullOrWhiteSpace(key))
            return Fail(LlmErrorKind.NotConfigured, "Gemini API key is not configured.");

        var baseUrl = (_config["Agent:Providers:Google:BaseUrl"] ?? DefaultBaseUrl).TrimEnd('/');
        var url = $"{baseUrl}/models/{Uri.EscapeDataString(providerModelId)}:generateContent";
        var body = BuildBody(providerModelId, request);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var seconds = request.TimeoutSeconds <= 0 ? 60 : Math.Clamp(request.TimeoutSeconds, 10, 300);
        cts.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            var client = _http.CreateClient();
            // the default HttpClient limit (100 s) must not cut a longer photo read short; the token above is the limit
            client.Timeout = TimeSpan.FromSeconds(seconds + 15);
            using var message = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            };
            message.Headers.TryAddWithoutValidation("x-goog-api-key", key);
            using var res = await client.SendAsync(message, cts.Token);
            var text = await res.Content.ReadAsStringAsync(cts.Token);
            if (!res.IsSuccessStatusCode)
                return Fail(Classify(res.StatusCode, text), Scrub(ErrorMessage(text) ?? $"HTTP {(int)res.StatusCode}", key));
            return Parse(text);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Fail(LlmErrorKind.Timeout, "Gemini request timed out.");
        }
        catch (HttpRequestException ex)
        {
            return Fail(LlmErrorKind.Other, Scrub(ex.Message, key));
        }
        catch (JsonException)
        {
            return Fail(LlmErrorKind.Other, "Gemini returned an unreadable response.");
        }
    }

    private JsonObject BuildBody(string modelId, LlmRequest request)
    {
        var contents = new JsonArray();
        foreach (var m in request.Messages)
        {
            switch (m.Role)
            {
                case "model":
                    contents.Add(ModelContent(m));
                    break;
                case "tool":
                {
                    var parts = new JsonArray();
                    foreach (var r in m.ToolResults)
                    {
                        var fr = new JsonObject
                        {
                            ["name"] = r.Name,
                            ["response"] = AsObject(r.ResultJson)
                        };
                        if (IsProviderId(r.Id))
                            fr["id"] = r.Id;
                        parts.Add(new JsonObject { ["functionResponse"] = fr });
                    }
                    if (parts.Count > 0)
                        contents.Add(new JsonObject { ["role"] = "user", ["parts"] = parts });
                    break;
                }
                default:
                {
                    var parts = new JsonArray();
                    if (m.ImageBytes is { Length: > 0 } img)
                    {
                        parts.Add(new JsonObject
                        {
                            ["inlineData"] = new JsonObject
                            {
                                ["mimeType"] = string.IsNullOrWhiteSpace(m.ImageMimeType) ? "image/jpeg" : m.ImageMimeType,
                                ["data"] = Convert.ToBase64String(img)
                            }
                        });
                    }
                    parts.Add(new JsonObject { ["text"] = m.Text ?? "" });
                    contents.Add(new JsonObject { ["role"] = "user", ["parts"] = parts });
                    break;
                }
            }
        }

        var body = new JsonObject
        {
            ["contents"] = contents,
            ["generationConfig"] = GenerationConfig(modelId, request)
        };
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
            body["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = request.SystemPrompt }) };
        if (request.Tools.Count > 0)
        {
            var decls = new JsonArray();
            foreach (var t in request.Tools)
            {
                decls.Add(new JsonObject
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["parameters"] = t.Parameters.DeepClone()
                });
            }
            body["tools"] = new JsonArray(new JsonObject { ["functionDeclarations"] = decls });
            body["toolConfig"] = new JsonObject { ["functionCallingConfig"] = new JsonObject { ["mode"] = "AUTO" } };
        }
        return body;
    }

    private static JsonObject GenerationConfig(string modelId, LlmRequest request)
    {
        var gemini3 = modelId.StartsWith("gemini-3", StringComparison.OrdinalIgnoreCase);
        var config = new JsonObject
        {
            // Gemini 3 thinks before answering; leave headroom so thinking does not starve the answer.
            ["maxOutputTokens"] = gemini3 ? request.MaxOutputTokens + 1024 : request.MaxOutputTokens
        };
        if (gemini3)
            config["thinkingConfig"] = new JsonObject { ["thinkingLevel"] = "low" };
        else
            config["temperature"] = request.Temperature; // Gemini 3 recommends its default temperature
        if (request.JsonOutput)
            config["responseMimeType"] = "application/json";
        return config;
    }

    private JsonObject ModelContent(LlmMessage m)
    {
        if (!string.IsNullOrWhiteSpace(m.RawJson) && string.Equals(m.Provider, Provider, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (JsonNode.Parse(m.RawJson) is JsonObject raw)
                {
                    raw["role"] = "model";
                    return raw;
                }
            }
            catch (JsonException)
            {
            }
        }

        var parts = new JsonArray();
        if (!string.IsNullOrWhiteSpace(m.Text))
            parts.Add(new JsonObject { ["text"] = m.Text });
        foreach (var call in m.ToolCalls)
        {
            var fc = new JsonObject { ["name"] = call.Name, ["args"] = AsObject(call.ArgsJson) };
            if (IsProviderId(call.Id))
                fc["id"] = call.Id;
            parts.Add(new JsonObject { ["functionCall"] = fc });
        }
        if (parts.Count == 0)
            parts.Add(new JsonObject { ["text"] = "" });
        return new JsonObject { ["role"] = "model", ["parts"] = parts };
    }

    private LlmResponse Parse(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("not an object");
        var result = new LlmResponse { Ok = true };
        if (root["usageMetadata"] is JsonObject usage)
        {
            result.InputTokens = Int(usage["promptTokenCount"]);
            result.OutputTokens = Int(usage["candidatesTokenCount"]) + Int(usage["thoughtsTokenCount"]);
        }

        var content = (root["candidates"] as JsonArray)?.FirstOrDefault()?["content"] as JsonObject;
        if (content is null)
        {
            var blocked = root["promptFeedback"]?["blockReason"]?.GetValue<string>();
            return new LlmResponse
            {
                Ok = false,
                ErrorKind = blocked is null ? LlmErrorKind.Other : LlmErrorKind.Blocked,
                Error = blocked is null ? "Gemini returned no candidate." : "Blocked: " + blocked,
                InputTokens = result.InputTokens,
                OutputTokens = result.OutputTokens
            };
        }

        var text = new StringBuilder();
        var n = 0;
        foreach (var part in (content["parts"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (part["functionCall"] is JsonObject fc)
            {
                n++;
                var id = fc["id"]?.GetValue<string>();
                result.ToolCalls.Add(new LlmToolCall
                {
                    Id = string.IsNullOrWhiteSpace(id) ? $"local_{n}" : id!,
                    Name = fc["name"]?.GetValue<string>() ?? "",
                    ArgsJson = fc["args"]?.ToJsonString() ?? "{}"
                });
                continue;
            }
            if (part["thought"] is JsonValue thought && thought.TryGetValue<bool>(out var isThought) && isThought)
                continue;
            if (part["text"] is JsonValue t && t.TryGetValue<string>(out var s))
                text.Append(s);
        }

        result.Text = text.Length == 0 ? null : text.ToString().Trim();
        result.RawJson = content.ToJsonString();
        return result;
    }

    private static LlmErrorKind Classify(HttpStatusCode code, string body) => code switch
    {
        HttpStatusCode.NotFound => LlmErrorKind.ModelNotFound,
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => LlmErrorKind.Auth,
        HttpStatusCode.TooManyRequests => LlmErrorKind.RateLimited,
        HttpStatusCode.BadRequest when body.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase)
            || body.Contains("API key not valid", StringComparison.OrdinalIgnoreCase) => LlmErrorKind.Auth,
        HttpStatusCode.BadRequest when body.Contains("\"NOT_FOUND\"", StringComparison.OrdinalIgnoreCase)
            || body.Contains("is not found", StringComparison.OrdinalIgnoreCase) => LlmErrorKind.ModelNotFound,
        _ => LlmErrorKind.Other
    };

    private static string? ErrorMessage(string body)
    {
        try
        {
            var msg = JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>();
            return msg is null ? null : (msg.Length > 240 ? msg[..240] : msg);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string Scrub(string text, string key) =>
        string.IsNullOrEmpty(key) ? text : text.Replace(key, "***", StringComparison.Ordinal);

    private static bool IsProviderId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && !id.StartsWith("local_", StringComparison.Ordinal);

    private static JsonObject AsObject(string? json)
    {
        try
        {
            var node = JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            return node as JsonObject ?? new JsonObject { ["result"] = node };
        }
        catch (JsonException)
        {
            return new JsonObject { ["result"] = json ?? "" };
        }
    }

    private static int Int(JsonNode? node)
    {
        if (node is JsonValue v && v.TryGetValue<int>(out var i))
            return i;
        if (node is JsonValue l && l.TryGetValue<long>(out var x))
            return (int)Math.Min(int.MaxValue, x);
        return 0;
    }

    private static LlmResponse Fail(LlmErrorKind kind, string error) => new() { Ok = false, ErrorKind = kind, Error = error };
}