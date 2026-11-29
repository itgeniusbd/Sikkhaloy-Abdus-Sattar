namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>Which LLM providers have an adapter in code and an API key in server config. Keys are never exposed.</summary>
public interface IAiProviderStatus
{
    bool IsSupported(string provider);
    bool IsConfigured(string provider);
    bool IsReady(string provider);
    IReadOnlyList<string> KnownProviders { get; }
    /// <summary>Server-side only (LLM adapters). Never log, return to a client, or put in an error message.</summary>
    string? ApiKeyFor(string provider);
}

/// <summary>
/// Reads provider keys only from configuration (appsettings.Secrets.json / environment variables):
///   Agent:Providers:Google:ApiKey   (alias: Gemini:ApiKey)
///   Agent:Providers:OpenAI:ApiKey   (adapter not implemented yet)
///   Agent:Providers:Anthropic:ApiKey (adapter not implemented yet)
/// </summary>
public sealed class ConfigAiProviderStatus : IAiProviderStatus
{
    public const string Google = "Google";
    public const string OpenAI = "OpenAI";
    public const string Anthropic = "Anthropic";

    private static readonly string[] Supported = [Google];
    private readonly IConfiguration _config;

    public ConfigAiProviderStatus(IConfiguration config)
    {
        _config = config;
    }

    public IReadOnlyList<string> KnownProviders { get; } = [Google, OpenAI, Anthropic];

    public bool IsSupported(string provider) =>
        Supported.Any(p => string.Equals(p, provider, StringComparison.OrdinalIgnoreCase));

    public bool IsConfigured(string provider) => !string.IsNullOrWhiteSpace(ApiKey(provider));

    public bool IsReady(string provider) => IsSupported(provider) && IsConfigured(provider);

    /// <summary>Server-side only. Never log or return this value.</summary>
    public string? ApiKeyFor(string provider) => ApiKey(provider);

    private string? ApiKey(string provider)
    {
        var key = _config[$"Agent:Providers:{provider}:ApiKey"];
        if (string.IsNullOrWhiteSpace(key) && string.Equals(provider, Google, StringComparison.OrdinalIgnoreCase))
            key = _config["Gemini:ApiKey"];
        return string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }

    /// <summary>Global kill switch from config (Agent:Enabled, default true). DB switch AI_Billing_Settings.IsEnabled also applies.</summary>
    public bool AgentEnabledInConfig => _config.GetValue("Agent:Enabled", true);
}