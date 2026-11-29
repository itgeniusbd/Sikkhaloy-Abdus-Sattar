using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Text;

namespace Sikkhaloy.App.Services;

/// <summary>A question the generic page driver asks before pressing a save / delete button.</summary>
public sealed class AgentUiAsk
{
    public string Text { get; init; } = "";
    public string Button { get; init; } = "";
    public bool Danger { get; init; }
}

/// <summary>What a run of page steps did.</summary>
public sealed class AgentUiRunResult
{
    public int Done { get; set; }
    public List<string> Skipped { get; } = [];
    public bool Stopped { get; set; }
    public bool Declined { get; set; }
    public bool Printed { get; set; }
    /// <summary>The action credit was asked for (once, right before the first save / print click).</summary>
    public bool Charged { get; set; }
    /// <summary>Why the charge was refused (no balance ...); the click was not made.</summary>
    public string? ChargeError { get; set; }
    /// <summary>The charged save / print click itself succeeded (false = refund).</summary>
    public bool ChargeOk { get; set; }
    internal bool ChargeOkSet { get; set; }
}

/// <summary>
/// Generic, page-independent driver for the assistant: opens pages (client-side navigation), reads the open page's
/// controls (ai-drive.js scan: selects with options, date / text / search inputs, checkboxes, buttons, tabs) and applies
/// simple steps the way a user would (native setter + input / change events, clicks, Enter), so each page's own Blazor
/// handlers run and re-render. No per-page code.
/// Safety: filters, search, show, tabs and print run at once; a save / send / pay style button (or an unknown one) is
/// pressed only after "সাবমিট করবো?" → হ্যাঁ; a delete / remove / reset style button needs a separate red confirm and is
/// never pressed automatically. Scoped per circuit (Web) / per BlazorWebView (desktop client).
/// </summary>
public sealed partial class AgentUiDriver : IAsyncDisposable
{
    private const int MaxControls = 70;
    private const int MaxOptions = 30;
    private const int MaxSteps = 15;
    private static readonly TimeSpan JsTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ImportTimeout = TimeSpan.FromSeconds(5);

    private readonly AppLocale _locale;
    private readonly NavigationManager _nav;
    private readonly IJSRuntime _js;
    private readonly AgentPageCatalog _catalog;
    private IJSObjectReference? _module;
    private bool _moduleFailed;
    private TaskCompletionSource<bool>? _answer;
    private Func<Task<string?>>? _beforeCharge;
    private CancellationTokenSource? _cts;
    private AgentPageContext? _last;

    public AgentUiDriver(AppLocale locale, NavigationManager nav, IJSRuntime js, AgentPageCatalog catalog)
    {
        _locale = locale;
        _nav = nav;
        _js = js;
        _catalog = catalog;
    }

    public event Action? Changed;

    public bool Running { get; private set; }
    public string? Status { get; private set; }
    public int StepIndex { get; private set; }
    public int StepTotal { get; private set; }
    public AgentUiAsk? Ask { get; private set; }

    public void Answer(bool yes) => _answer?.TrySetResult(yes);

    public void Stop()
    {
        _answer?.TrySetResult(false);
        _cts?.Cancel();
    }

    // ------------------------------------------------------------------ page context

    /// <summary>Route + title + controls of the open page (compact, no personal data), or null when unavailable.</summary>
    public async Task<AgentPageContext?> ScanAsync()
    {
        var route = CurrentPath();
        var page = new AgentPageContext { Route = route, Title = await _catalog.TitleForRouteAsync(route) };
        if (await ModuleAsync() is { } m)
        {
            try
            {
                var s = await m.InvokeAsync<AgentPageContext?>("scan", JsTimeout, MaxControls, MaxOptions);
                if (s is not null)
                {
                    page.Headings = s.Headings.Take(8).ToList();
                    page.Controls = s.Controls;
                    page.TableRows = s.TableRows;
                    page.Truncated = s.Truncated;
                    if (page.Title.Length == 0)
                        page.Title = s.Title;
                }
            }
            catch (Exception) { /* page without controls / old WebView: route + title only */ }
        }
        foreach (var c in page.Controls)
        {
            c.Label = Mask(c.Label);
            c.Value = c.Value is null ? null : Mask(c.Value);
            c.Options = c.Options.Select(Mask).ToList();
            AgentPageRules.Classify(c);
        }
        _last = page;
        return page;
    }

    private static string Mask(string? s)
    {
        var t = BanglaPhone().Replace(s ?? "", "***");
        return t.Length > 80 ? t[..80] : t;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(\+?৮৮|\+?88)?[0০][1১][3-9৩-৯][0-9০-৯]{8}")]
    private static partial System.Text.RegularExpressions.Regex BanglaPhoneRx();
    private static System.Text.RegularExpressions.Regex BanglaPhone() => BanglaPhoneRx();

    // ------------------------------------------------------------------ open

    /// <summary>Client-side navigation, then waits until the new page has rendered and stopped loading.</summary>
    public async Task<bool> OpenAsync(string route, string? from = null, string? to = null)
    {
        var path = "/" + route.Trim().TrimStart('/');
        var query = "";
        if (AgentPageIndex.DateRangeRoutes.Contains(path) && (from is not null || to is not null))
        {
            var parts = new List<string>();
            if (from is not null) parts.Add("from=" + Uri.EscapeDataString(from));
            if (to is not null) parts.Add("to=" + Uri.EscapeDataString(to));
            query = "?" + string.Join("&", parts);
        }
        _nav.NavigateTo(path.TrimStart('/') + query);
        var waited = 0;
        while (!SameRoute(CurrentPath(), path) && waited < 6000)
        {
            await Task.Delay(100);
            waited += 100;
        }
        await SettleAsync(450, 8000);
        return SameRoute(CurrentPath(), path);
    }

    /// <summary>After opening: put a student ID into the page's ID / search box and search (Enter). Read-only.</summary>
    public async Task<bool> SearchIdAsync(string studentId)
    {
        if (await ModuleAsync() is not { } m)
            return false;
        try
        {
            var id = await m.InvokeAsync<string>("idInput", JsTimeout);
            if (string.IsNullOrWhiteSpace(id))
                return false;
            if (await m.InvokeAsync<string>("setValue", JsTimeout, id, studentId) != "ok")
                return false;
            await Task.Delay(150);
            await m.InvokeAsync<string>("enter", JsTimeout, id);
            await SettleAsync(450, 8000);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ steps

    /// <summary>
    /// Applies the assistant's steps on the open page (ids from the page context it was given).
    /// <paramref name="beforeCharge"/> runs once, right before the first save / print click (after the user's Yes);
    /// it charges the action's credits and returns an error text to stop without clicking.
    /// </summary>
    public async Task<AgentUiRunResult> RunAsync(IReadOnlyList<AgentUiStep> input, Func<Task<string?>>? beforeCharge = null)
    {
        var result = new AgentUiRunResult();
        var steps = input.Where(s => s.Op is "set" or "choose" or "check" or "uncheck" or "click" or "print").Take(MaxSteps).ToList();
        if (steps.Count == 0 || Running)
            return result;
        if (await ModuleAsync() is not { } m)
        {
            result.Skipped.Add(_locale.T("ai.ui.noScript"));
            return result;
        }
        Running = true;
        _beforeCharge = beforeCharge;
        StepIndex = 0;
        StepTotal = steps.Count;
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var route = CurrentPath();
        Notify();
        try
        {
            _last ??= await ScanAsync();
            foreach (var step in steps)
            {
                ct.ThrowIfCancellationRequested();
                if (!SameRoute(CurrentPath(), route) && step.Op != "print")
                {
                    // a step opened another page (e.g. a "details" button): stop, the user continues from there
                    result.Skipped.Add(_locale.T("ai.ui.pageChanged"));
                    break;
                }
                StepIndex++;
                var control = await ResolveAsync(step);
                Status = _locale.T("ai.ui.step", StepIndex, StepTotal, StepText(step, control));
                Notify();
                var outcome = await ApplyAsync(m, step, control, result, ct);
                if (outcome == "declined")
                {
                    result.Declined = true;
                    break;
                }
                if (outcome == ChargeFailed)
                {
                    result.Skipped.Add(result.ChargeError ?? "");
                    break;
                }
                if (outcome == "ok")
                    result.Done++;
                else if (outcome is not null)
                    result.Skipped.Add(outcome);
                await SettleAsync(350, 8000);
                await Task.Delay(220, ct);
                _last = await ScanAsync();
            }
        }
        catch (OperationCanceledException)
        {
            result.Stopped = true;
        }
        catch (Exception ex)
        {
            result.Skipped.Add(ex.Message);
        }
        finally
        {
            Running = false;
            _beforeCharge = null;
            Ask = null;
            Status = null;
            try { await m.InvokeAsync<bool>("target", JsTimeout, "", false); } catch (Exception) { /* ignore */ }
            Notify();
        }
        return result;
    }

    private string StepText(AgentUiStep step, AgentPageControl? c)
    {
        var label = c?.Label is { Length: > 0 } l ? l : step.Label ?? step.Control;
        return step.Op switch
        {
            "set" or "choose" => $"{label} → {step.Value}",
            "check" => $"☑ {label}",
            "uncheck" => $"☐ {label}",
            "print" => _locale.T("ai.ui.print"),
            _ => label
        };
    }

    /// <summary>Control by id in the latest scan; after a re-render the id may be gone, then by its label.</summary>
    private async Task<AgentPageControl?> ResolveAsync(AgentUiStep step)
    {
        var page = _last ?? await ScanAsync();
        if (page is null)
            return null;
        if (step.Op == "print" && string.IsNullOrWhiteSpace(step.Control))
            return page.Controls.Where(c => c.Kind == "button" && c.Print && !c.Disabled)
                .OrderBy(c => c.Write || c.Danger)
                .ThenByDescending(c => FuzzyText.Fold(c.Label).Trim() is "print" or "প্রিন্ট").FirstOrDefault();
        var byId = page.Controls.FirstOrDefault(c => c.Id == step.Control);
        if (byId is not null)
            return byId;
        var label = step.Label;
        if (string.IsNullOrWhiteSpace(label))
            return null;
        var want = FuzzyText.Tokens(label);
        return page.Controls
            .Select(c => (c, score: FuzzyText.PhraseScore(want, FuzzyText.Tokens(c.Label))))
            .Where(x => x.score >= 0.8)
            .OrderByDescending(x => x.score)
            .Select(x => x.c)
            .FirstOrDefault();
    }

    private const string ChargeFailed = "\u0001charge";

    /// <summary>First save / print click of the run: ask the server to charge the action (null = go on).</summary>
    private async Task<string?> ChargeOnceAsync(AgentUiRunResult result)
    {
        if (_beforeCharge is null || result.Charged)
            return null;
        result.Charged = true;
        string? error;
        try
        {
            error = await _beforeCharge();
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        if (error is null)
            return null;
        result.ChargeError = error;
        return ChargeFailed;
    }

    /// <summary>Records whether the charged click went through (only the first charged click counts).</summary>
    private static void MarkCharged(AgentUiRunResult result, string r)
    {
        if (result.Charged && result.ChargeError is null && !result.ChargeOkSet)
        {
            result.ChargeOk = r == "ok";
            result.ChargeOkSet = true;
        }
    }

    /// <summary>"ok", "declined", null (nothing to report) or a short reason why the step was skipped.</summary>
    private async Task<string?> ApplyAsync(IJSObjectReference m, AgentUiStep step, AgentPageControl? c, AgentUiRunResult result, CancellationToken ct)
    {
        if (c is null)
            return _locale.T("ai.ui.noControl", step.Label ?? step.Control);
        if (c.Disabled)
            return _locale.T("ai.ui.disabled", c.Label);
        // "Collect & Print", "Save & Print": a print that also saves is a save button (asks first)
        if (step.Op == "print" && (c.Write || c.Danger))
            step = new AgentUiStep { Op = "click", Control = c.Id, Label = c.Label };
        string r;
        switch (step.Op)
        {
            case "set":
            {
                if (c.Kind is not ("text" or "search" or "number" or "date" or "month" or "time" or "textarea"))
                    return _locale.T("ai.ui.noControl", c.Label);
                var value = NormalizeValue(c.Kind, step.Value);
                if (value is null)
                    return _locale.T("ai.ui.badValue", c.Label, step.Value ?? "");
                r = await m.InvokeAsync<string>("setValue", JsTimeout, c.Id, value);
                break;
            }
            case "choose":
            {
                if (c.Kind == "select")
                {
                    var opts = await m.InvokeAsync<List<string>?>("options", JsTimeout, c.Id) ?? c.Options;
                    var index = AgentPageRules.MatchOption(opts, step.Value);
                    if (index < 0)
                        return _locale.T("ai.ui.noOption", step.Value ?? "", c.Label, string.Join(", ", opts.Where(o => o.Length > 0).Take(8)));
                    r = await m.InvokeAsync<string>("choose", JsTimeout, c.Id, index);
                }
                else if (c.Kind is "radio" or "checkbox")
                {
                    r = await m.InvokeAsync<string>("check", JsTimeout, c.Id, true);
                }
                else if (c.Kind == "tab")
                {
                    r = await m.InvokeAsync<string>("click", JsTimeout, c.Id);
                }
                else
                {
                    return _locale.T("ai.ui.noControl", c.Label);
                }
                break;
            }
            case "check":
            case "uncheck":
                if (c.Kind is not ("checkbox" or "radio"))
                    return _locale.T("ai.ui.noControl", c.Label);
                r = await m.InvokeAsync<string>("check", JsTimeout, c.Id, step.Op == "check");
                break;
            case "print":
                if (!(c.Kind == "button" && c.Print))
                    return _locale.T("ai.ui.noPrint");
                if (await ChargeOnceAsync(result) is { } printCharge)
                    return printCharge;
                r = await m.InvokeAsync<string>("click", JsTimeout, c.Id);
                if (r == "ok") result.Printed = true;
                MarkCharged(result, r);
                break;
            case "click":
            {
                if (c.Kind is "checkbox" or "radio")
                {
                    r = await m.InvokeAsync<string>("click", JsTimeout, c.Id);
                    break;
                }
                if (c.Kind is not ("button" or "tab"))
                    return _locale.T("ai.ui.noControl", c.Label);
                if (c.Danger || c.Write)
                {
                    // never automatic: mark the button and ask in the panel
                    try { await m.InvokeAsync<bool>("target", JsTimeout, c.Id, true); } catch (Exception) { /* decoration */ }
                    Ask = new AgentUiAsk
                    {
                        Danger = c.Danger,
                        Button = string.IsNullOrWhiteSpace(c.Label) ? "?" : c.Label,
                        Text = c.Danger ? _locale.T("ai.ui.askDanger", string.IsNullOrWhiteSpace(c.Label) ? "?" : c.Label) : _locale.T("ai.drive.ask")
                    };
                    Notify();
                    _answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    bool yes;
                    await using (ct.Register(() => _answer.TrySetResult(false)))
                        yes = await _answer.Task;
                    _answer = null;
                    Ask = null;
                    try { await m.InvokeAsync<bool>("target", JsTimeout, "", false); } catch (Exception) { /* decoration */ }
                    Notify();
                    if (!yes)
                        return "declined";
                }
                var chargeable = c.Write || c.Print;
                if (chargeable && await ChargeOnceAsync(result) is { } clickCharge)
                    return clickCharge;
                r = await m.InvokeAsync<string>("click", JsTimeout, c.Id);
                if (r == "ok" && c.Print) result.Printed = true;
                if (chargeable)
                    MarkCharged(result, r);
                break;
            }
            default:
                return null;
        }
        return r switch
        {
            "ok" => "ok",
            "disabled" => _locale.T("ai.ui.disabled", c.Label),
            "rejected" => _locale.T("ai.ui.badValue", c.Label, step.Value ?? ""),
            _ => _locale.T("ai.ui.noControl", c.Label)
        };
    }

    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd", "yyyy-M-d", "d/M/yyyy", "dd/MM/yyyy", "d-M-yyyy", "dd-MM-yyyy", "d.M.yyyy", "d MMMM yyyy", "d MMM yyyy", "MMMM d yyyy", "MMM d yyyy"
    ];

    /// <summary>Value in the form the input type accepts (dates yyyy-MM-dd, months yyyy-MM, numbers ASCII), null if invalid.</summary>
    public static string? NormalizeValue(string kind, string? value)
    {
        var v = FuzzyText.Fold(value ?? "").Trim();
        // FuzzyText.Fold lower-cases: keep the original text for text boxes (only digits converted)
        if (kind is "text" or "search" or "textarea")
            return BengaliDigitsToAscii((value ?? "").Trim());
        switch (kind)
        {
            case "date":
                return DateTime.TryParseExact(v.Replace(",", ""), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var d)
                    ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
            case "month":
                if (DateTime.TryParseExact(v, ["yyyy-MM", "yyyy-M", "MMMM yyyy", "MMM yyyy", "M/yyyy", "MM/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var mo))
                    return mo.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                return null;
            case "time":
                return TimeSpan.TryParse(v, CultureInfo.InvariantCulture, out var t) ? $"{t.Hours:00}:{t.Minutes:00}" : null;
            case "number":
                return decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n.ToString(CultureInfo.InvariantCulture) : null;
            default:
                return v;
        }
    }

    private static string BengaliDigitsToAscii(string s) =>
        new(s.Select(ch => ch is >= '০' and <= '৯' ? (char)('0' + (ch - '০')) : ch).ToArray());

    // ------------------------------------------------------------------ docking / helpers

    /// <summary>Pads the page so the docked panel does not cover it.</summary>
    public async Task DockAsync(bool on)
    {
        if (await ModuleAsync() is not { } m)
            return;
        try { await m.InvokeVoidAsync("docked", JsTimeout, on); } catch (Exception) { /* ignore */ }
    }

    private async Task SettleAsync(int quietMs, int maxMs)
    {
        if (await ModuleAsync() is not { } m)
        {
            await Task.Delay(Math.Min(maxMs, 600));
            return;
        }
        try { await m.InvokeAsync<int>("settle", TimeSpan.FromMilliseconds(maxMs + 2000), quietMs, maxMs); }
        catch (Exception) { /* timeout / page gone: continue */ }
    }

    private string CurrentPath()
    {
        var rel = "/" + _nav.ToBaseRelativePath(_nav.Uri);
        var cut = rel.IndexOfAny(['?', '#']);
        return (cut >= 0 ? rel[..cut] : rel).TrimEnd('/') is { Length: > 0 } p ? p : "/";
    }

    private static bool SameRoute(string? a, string? b) =>
        string.Equals((a ?? "").TrimEnd('/'), (b ?? "").TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    private async Task<IJSObjectReference?> ModuleAsync()
    {
        if (_module is not null || _moduleFailed)
            return _module;
        try
        {
            _module = await _js.InvokeAsync<IJSObjectReference>("import", ImportTimeout, "./_content/Sikkhaloy.App/ai-drive.js?v=3");
        }
        catch (Exception)
        {
            _module = null;
            _moduleFailed = true;
        }
        return _module;
    }

    private void Notify() => Changed?.Invoke();

    public async ValueTask DisposeAsync()
    {
        _answer?.TrySetResult(false);
        _cts?.Cancel();
        _cts?.Dispose();
        if (_module is not null)
        {
            try { await _module.DisposeAsync(); } catch (Exception) { /* circuit gone */ }
        }
    }
}
