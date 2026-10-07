namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Picks the model for a request and quotes credits (plan 4.11 / 4.12):
/// school task model (OCR) -> school default -> fallback chain (max 3 hops, cycle-safe) -> global default -> first usable.
/// Credits: weight = the category's credit tier from model TaskWeightsJson -> settings ToolWeightsJson ->
/// AgentActionTiers defaults (unknown action 2). A message turn costs the answer tier (1) x multiplier; an action
/// costs its tier x multiplier in total (message credit + the rest on successful execution).
/// </summary>
public static class AiModelResolver
{
    public const int MaxFallbackHops = 3;

    public static bool IsUsable(AiModelRow model, string taskKey, Func<string, bool> providerReady, DateTime today)
    {
        if (!model.IsEnabled)
            return false;
        if (string.Equals(model.Status, "Retired", StringComparison.OrdinalIgnoreCase)
            || string.Equals(model.Status, "ProviderError", StringComparison.OrdinalIgnoreCase))
            return false;
        if (model.DeprecatedAfter is { } after && today >= after.Date)
            return false;
        if (!providerReady(model.Provider))
            return false;
        if (taskKey == AiTaskKeys.OcrMarks && !model.SupportsVision)
            return false;
        return true;
    }

    public static AiQuote? Quote(
        IReadOnlyList<AiModelRow> models, AiSettings settings, AiWalletState? wallet, string taskKey,
        Func<string, bool> providerReady, DateTime today)
    {
        var byId = models.ToDictionary(m => m.ModelID);
        var preferred = new List<int?>();
        if (taskKey == AiTaskKeys.OcrMarks)
            preferred.Add(wallet?.OcrModelID);
        preferred.Add(wallet?.DefaultModelID);
        preferred.Add(settings.DefaultModelID);

        var first = preferred.FirstOrDefault(id => id is > 0);
        foreach (var id in preferred)
        {
            if (id is not > 0 || !byId.TryGetValue(id.Value, out var start))
                continue;
            var picked = Follow(start, byId, taskKey, providerReady, today);
            if (picked is not null)
                return Build(picked, settings, taskKey, switched: picked.ModelID != first);
        }

        var any = models
            .Where(m => IsUsable(m, taskKey, providerReady, today))
            .OrderBy(m => m.SortOrder)
            .ThenBy(m => m.ModelID)
            .FirstOrDefault();
        return any is null ? null : Build(any, settings, taskKey, switched: first is > 0);
    }

    private static AiModelRow? Follow(
        AiModelRow start, Dictionary<int, AiModelRow> byId, string taskKey, Func<string, bool> providerReady, DateTime today)
    {
        var seen = new HashSet<int>();
        var current = start;
        for (var hop = 0; hop <= MaxFallbackHops && current is not null; hop++)
        {
            if (!seen.Add(current.ModelID))
                return null;
            if (IsUsable(current, taskKey, providerReady, today))
                return current;
            current = current.FallbackModelID is > 0 && byId.TryGetValue(current.FallbackModelID.Value, out var next) ? next : null;
        }
        return null;
    }

    public static AiQuote Build(AiModelRow model, AiSettings settings, string taskKey, bool switched = false)
    {
        var key = taskKey == AiTaskKeys.Chat ? AiTaskKeys.Answer : taskKey;
        var multiplier = Math.Max(1, model.Multiplier);
        var weight = TaskWeight(model, settings, key);
        var turn = TaskWeight(model, settings, AiTaskKeys.Answer) * multiplier;
        return new AiQuote
        {
            Model = model,
            TaskKey = taskKey,
            TaskWeight = weight,
            Multiplier = multiplier,
            TurnCredits = turn,
            Credits = AiTaskKeys.IsTurn(taskKey) ? turn : Math.Max(0, weight * multiplier - turn),
            Switched = switched
        };
    }

    /// <summary>Credit tier of a task: model TaskWeightsJson -> settings ToolWeightsJson -> AgentActionTiers default (unknown action 2).</summary>
    public static int TaskWeight(AiModelRow model, AiSettings settings, string taskKey) =>
        Math.Clamp(AiWeights.Read(model.TaskWeightsJson, taskKey) ?? AiWeights.Read(settings.ToolWeightsJson, taskKey)
                   ?? Sikkhaloy.Shared.Agent.AgentActionTiers.DefaultOf(taskKey),
            Sikkhaloy.Shared.Agent.AgentActionTiers.MinCredits, Sikkhaloy.Shared.Agent.AgentActionTiers.MaxCredits);

    /// <summary>Revenue per credit for margin checks: the custom purchase price (falls back to 1 BDT).</summary>
    public static decimal RevenuePerCredit(AiSettings settings) => settings.PricePerCredit > 0 ? settings.PricePerCredit : 1m;

    /// <summary>Worst-case revenue per credit: the cheapest active pack (BDT per credit). Falls back to 1 BDT.</summary>
    public static decimal MinRevenuePerCredit(IEnumerable<(int Credits, decimal PriceBdt, bool IsActive)> packs)
    {
        var rates = packs.Where(p => p.IsActive && p.Credits > 0).Select(p => p.PriceBdt / p.Credits).ToList();
        return rates.Count == 0 ? 1m : rates.Min();
    }

    /// <summary>Expected real cost (BDT) of one task; uses the higher of current and announced next price.</summary>
    public static decimal CostPerTaskBdt(AiModelRow model, AiSettings settings, bool ocr)
    {
        var costIn = Math.Max(model.CostInputPer1M, model.NextCostInputPer1M ?? 0m);
        var costOut = Math.Max(model.CostOutputPer1M, model.NextCostOutputPer1M ?? 0m);
        var tokensIn = ocr ? settings.OcrInputTokens : settings.AvgInputTokens;
        var tokensOut = ocr ? settings.OcrOutputTokens : settings.AvgOutputTokens;
        return (tokensIn * costIn + tokensOut * costOut) / 1_000_000m * settings.UsdToBdt;
    }

    /// <summary>Margin percent = (1 - cost / (weight x multiplier x revenue per credit)) x 100.</summary>
    public static decimal MarginPercent(AiModelRow model, AiSettings settings, decimal revenuePerCredit, bool ocr)
    {
        var weight = TaskWeight(model, settings, ocr ? AiTaskKeys.OcrMarks : AiTaskKeys.Answer);
        var revenue = weight * Math.Max(1, model.Multiplier) * revenuePerCredit;
        if (revenue <= 0m)
            return -100m;
        var cost = CostPerTaskBdt(model, settings, ocr);
        return Math.Round((1m - cost / revenue) * 100m, 1);
    }

    public static string MarginLevel(decimal marginPercent, AiSettings settings) =>
        marginPercent < 0m ? "loss" : marginPercent < settings.MinMarginWarnPercent ? "warn" : "ok";
}