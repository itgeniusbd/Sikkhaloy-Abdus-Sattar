using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Sikkhaloy.SyncApi.Services.Agent.Llm;

/// <summary>Provider-neutral chat turn. Stored in dbo.AI_Agent_Message.ContentJson (never contains phone numbers).</summary>
public sealed class LlmMessage
{
    /// <summary>user / model / tool</summary>
    public string Role { get; set; } = "user";
    public string? Text { get; set; }
    public List<LlmToolCall> ToolCalls { get; set; } = [];
    public List<LlmToolResult> ToolResults { get; set; } = [];
    /// <summary>Provider that produced <see cref="RawJson"/> (model turns only).</summary>
    public string? Provider { get; set; }
    /// <summary>Provider-native content for exact replay (e.g. Gemini thought signatures on function calls).</summary>
    public string? RawJson { get; set; }

    /// <summary>Optional inline image for a user turn (OCR). Memory only: never serialized or stored.</summary>
    [JsonIgnore]
    public byte[]? ImageBytes { get; set; }

    [JsonIgnore]
    public string? ImageMimeType { get; set; }
}

public sealed class LlmToolCall
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ArgsJson { get; set; } = "{}";
}

public sealed class LlmToolResult
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ResultJson { get; set; } = "{}";
}

public sealed class LlmToolDef
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>JSON schema (OpenAPI subset: type/properties/required/items/enum/description).</summary>
    public JsonObject Parameters { get; set; } = new() { ["type"] = "object", ["properties"] = new JsonObject() };
}

public sealed class LlmRequest
{
    public string SystemPrompt { get; set; } = "";
    public List<LlmMessage> Messages { get; set; } = [];
    public List<LlmToolDef> Tools { get; set; } = [];
    public int MaxOutputTokens { get; set; } = 1024;
    public double Temperature { get; set; } = 0.2;
    /// <summary>Ask the provider for a JSON-only answer (e.g. OCR extraction).</summary>
    public bool JsonOutput { get; set; }
    /// <summary>Per-call time limit in seconds (0 = provider default 60 s; clamped to 10..300). Big photo reads use more.</summary>
    public int TimeoutSeconds { get; set; }
}

public enum LlmErrorKind
{
    None,
    NotConfigured,
    ModelNotFound,
    Auth,
    RateLimited,
    Blocked,
    Timeout,
    Other
}

public sealed class LlmResponse
{
    public bool Ok { get; set; }
    public LlmErrorKind ErrorKind { get; set; }
    /// <summary>Short diagnostic without secrets (never contains the API key).</summary>
    public string? Error { get; set; }
    public string? Text { get; set; }
    public List<LlmToolCall> ToolCalls { get; set; } = [];
    public string? RawJson { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
}

/// <summary>One LLM vendor. Add OpenAI / Anthropic later by implementing this and registering it in <see cref="LlmProviderFactory"/>.</summary>
public interface ILlmProvider
{
    string Provider { get; }
    Task<LlmResponse> GenerateAsync(string providerModelId, LlmRequest request, CancellationToken ct);
}