namespace Sikkhaloy.SyncApi.Services.Agent.Llm;

/// <summary>Maps AI_Model.Provider to an adapter. Phase 1: Google (Gemini) only.</summary>
public sealed class LlmProviderFactory
{
    private readonly Dictionary<string, ILlmProvider> _providers;
    private readonly IAiProviderStatus _status;

    public LlmProviderFactory(IEnumerable<ILlmProvider> providers, IAiProviderStatus status)
    {
        _providers = providers.ToDictionary(p => p.Provider, StringComparer.OrdinalIgnoreCase);
        _status = status;
    }

    public ILlmProvider? Get(string provider) =>
        _status.IsReady(provider) && _providers.TryGetValue(provider, out var p) ? p : null;

    public bool AnyReady => _providers.Keys.Any(_status.IsReady);
}