using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Sikkhaloy.LocalData.Sync;
using Sikkhaloy.Shared.Agent;

namespace Sikkhaloy.App.Services;

/// <summary>Result of one page step applied by the page itself.</summary>
public sealed class AgentStepResult
{
    public bool Ok { get; init; } = true;
    /// <summary>Stop the whole run (e.g. a filter option is missing); otherwise the step is only skipped.</summary>
    public bool Abort { get; init; }
    public string? Message { get; init; }

    public static readonly AgentStepResult Done = new();
    public static AgentStepResult Skip(string message) => new() { Ok = false, Message = message };
    public static AgentStepResult Stop(string message) => new() { Ok = false, Abort = true, Message = message };
}

/// <summary>Result of the page's own save, pressed by the driver after the user said "Yes".</summary>
public sealed class AgentSubmitResult
{
    public bool Ok { get; init; }
    public bool Partial { get; init; }
    public string Message { get; init; } = "";
    public string? ReceiptNo { get; init; }
}

/// <summary>
/// A page the assistant can drive (visual mode). The page applies each step through its own fields and handlers, so
/// the usual loading, validation and save code runs; the driver never touches page data directly.
/// </summary>
public interface IAgentPageTarget
{
    /// <summary>The page's current route, e.g. "/exam/input".</summary>
    string AgentRoute { get; }
    /// <summary>False while the page is still loading (initial lists, filters, student sheet...).</summary>
    bool AgentReady { get; }
    Task<AgentStepResult> AgentApplyAsync(AgentPageStep step);
    Task<AgentSubmitResult> AgentSubmitAsync();
}

public enum AgentDriveState { Idle, Loading, Opening, Filling, Asking, Saving, Done, Failed, Stopped }

/// <summary>
/// Visual (on-page) execution of an assistant card. Scoped per circuit (Web) / per BlazorWebView (desktop client).
/// Flow: plan (server validates the card, no charge) -> open the real page beside the open panel -> apply the steps
/// one by one with highlight + scroll -> ask "সাবমিট করবো?" -> on Yes: commit (claim + credits, same as confirm) ->
/// the page's own save -> finish (Executed, or Failed + refund). On No nothing is charged and the card stays open.
/// </summary>
public sealed class AgentPageDriver : IAsyncDisposable
{
    private const int ReadyTimeoutMs = 20_000;
    /// <summary>Highlight / scroll calls are decoration only: never wait long for the browser.</summary>
    private static readonly TimeSpan JsTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ImportTimeout = TimeSpan.FromSeconds(5);
    /// <summary>The page's own save normally takes seconds; after this the run stops waiting (no refund, see below).</summary>
    private static readonly TimeSpan SubmitTimeout = TimeSpan.FromMinutes(3);
    private static readonly HashSet<string> VisualTools =
    [
        "draft_marks", "draft_sms", "draft_fee_collect", "draft_notice", "draft_homework",
        "draft_exam_routine", "draft_class_routine", "draft_student_report"
    ];

    private readonly IAgentApiClient _api;
    private readonly AppSession _session;
    private readonly AiAssistantState _ai;
    private readonly AppLocale _locale;
    private readonly NavigationManager _nav;
    private readonly IJSRuntime _js;
    private IJSObjectReference? _module;
    private IAgentPageTarget? _target;
    private TaskCompletionSource<bool>? _answer;
    private CancellationTokenSource? _cts;
    private bool _prefLoaded;
    private bool _moduleFailed;
    private int _runId;

    public AgentPageDriver(IAgentApiClient api, AppSession session, AiAssistantState ai, AppLocale locale, NavigationManager nav, IJSRuntime js)
    {
        _api = api;
        _session = session;
        _ai = ai;
        _locale = locale;
        _nav = nav;
        _js = js;
    }

    public event Action? Changed;

    public AgentDriveState State { get; private set; } = AgentDriveState.Idle;
    /// <summary>True from "do it on the page" until the user closes the result strip.</summary>
    public bool Active => State != AgentDriveState.Idle;
    public bool Running => State is AgentDriveState.Loading or AgentDriveState.Opening or AgentDriveState.Filling or AgentDriveState.Saving;
    public AgentPagePlan? Plan { get; private set; }
    public AgentConfirmCard? Card { get; private set; }
    public string Phase { get; private set; } = "";
    public int PhaseIndex { get; private set; }
    public int PhaseTotal { get; private set; }
    public int StepIndex { get; private set; }
    public int StepTotal { get; private set; }
    public string? Message { get; private set; }
    public List<string> Warnings { get; } = [];
    /// <summary>Visual mode preferred (panel setting, stored in localStorage). Default on.</summary>
    public bool VisualOn { get; private set; } = true;
    /// <summary>Very narrow screens keep the background confirm as the default.</summary>
    public bool Narrow { get; private set; }

    /// <summary>Money receipt to print once its page has loaded (fee card with "print receipt").</summary>
    public string? PendingPrintReceipt { get; private set; }

    public static bool Supports(AgentConfirmCard card) =>
        VisualTools.Contains(card.ToolName)
        && !(card.ToolName == "draft_sms" && string.Equals(card.Audience, "contacts", StringComparison.OrdinalIgnoreCase));

    /// <summary>Default action for a card: visual when supported, enabled and the screen is not too narrow.</summary>
    public bool PreferVisual(AgentConfirmCard card) => VisualOn && !Narrow && Supports(card);

    // ------------------------------------------------------------------ page registration

    public void Attach(IAgentPageTarget page)
    {
        _target = page;
    }

    public void Detach(IAgentPageTarget page)
    {
        if (ReferenceEquals(_target, page))
            _target = null;
    }

    /// <summary>True while this page is being filled by the assistant (pages may show a hint).</summary>
    public bool IsDriving(IAgentPageTarget page) => ReferenceEquals(_target, page) && State is AgentDriveState.Filling or AgentDriveState.Asking or AgentDriveState.Saving;

    /// <summary>A fee card confirmed in the background (or by voice) asked for its receipt: print it once its page has loaded.</summary>
    public void QueuePrint(string? receiptNo)
    {
        if (!string.IsNullOrWhiteSpace(receiptNo))
            PendingPrintReceipt = receiptNo.Trim();
    }

    public bool TakePrint(string? receiptNo)
    {
        if (string.IsNullOrWhiteSpace(receiptNo) || PendingPrintReceipt is null
            || !string.Equals(PendingPrintReceipt, receiptNo.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;
        PendingPrintReceipt = null;
        return true;
    }

    // ------------------------------------------------------------------ preference

    public async Task LoadPrefAsync()
    {
        if (_prefLoaded)
            return;
        var m = await ModuleAsync();
        if (m is null)
            return;
        try
        {
            VisualOn = await m.InvokeAsync<bool>("getPref", JsTimeout);
            Narrow = await m.InvokeAsync<int>("width", JsTimeout) is > 0 and < 340;
            _prefLoaded = true;
        }
        catch (Exception) { /* keep defaults */ }
    }

    public async Task SetVisualAsync(bool on)
    {
        VisualOn = on;
        var m = await ModuleAsync();
        if (m is not null)
        {
            try { await m.InvokeVoidAsync("setPref", JsTimeout, on); } catch (Exception) { /* ignore */ }
        }
        Notify();
    }

    // ------------------------------------------------------------------ user answers

    public void Answer(bool yes) => _answer?.TrySetResult(yes);

    /// <summary>Stop button: before the save only (once the page's save started it runs to the end).</summary>
    public void Stop()
    {
        if (State == AgentDriveState.Asking)
        {
            Answer(false);
            return;
        }
        if (State is AgentDriveState.Loading or AgentDriveState.Opening or AgentDriveState.Filling)
            _cts?.Cancel();
    }

    /// <summary>Closes the finished strip (Done / Failed / Stopped).</summary>
    public async Task DismissAsync()
    {
        if (Running || State == AgentDriveState.Asking)
            return;
        State = AgentDriveState.Idle;
        Plan = null;
        Card = null;
        Message = null;
        Warnings.Clear();
        await DrivingAsync(false);
        Notify();
    }

    // ------------------------------------------------------------------ run

    public async Task RunAsync(AgentConfirmCard card)
    {
        if (Running || State == AgentDriveState.Asking || string.IsNullOrWhiteSpace(_session.AccessToken))
            return;
        var token = _session.AccessToken;
        _runId++;
        Warnings.Clear();
        Message = null;
        Plan = null;
        Card = card;
        Phase = "";
        PhaseIndex = PhaseTotal = StepIndex = StepTotal = 0;
        State = AgentDriveState.Loading;
        _ai.IsOpen = true;
        Notify();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        // multi-page plans (class routine: Routine Create, then Routine Assign per class): the user says Yes once, at the
        // first submit; the later pages are filled and saved without asking again (all inside the same charged action)
        var multi = new MultiRun();
        try
        {
            var pr = await _api.VisualPlanAsync(token, new AgentVisualRequest { ActionId = card.ActionId, Token = card.Token }, ct);
            if (!pr.Succeeded || pr.Plan is null)
            {
                var status = CardStatusFor(pr.Error);
                if (status is not null)
                    card.Status = status;
                Finish(AgentDriveState.Failed, _locale.T("ai.drive.fallback", pr.Message ?? pr.Error ?? _locale.T("ai.unavailable")));
                return;
            }
            Plan = pr.Plan;
            await DrivingAsync(true);

            State = AgentDriveState.Opening;
            Notify();
            var target = await OpenPageAsync(Plan.Route, ct);
            if (target is null)
            {
                Finish(AgentDriveState.Failed, _locale.T("ai.drive.fallback", _locale.T("ai.drive.noPage")));
                return;
            }

            // fill
            State = AgentDriveState.Filling;
            var fill = Plan.Steps.Where(x => x.Op is not ("submit" or "page")).ToList();
            var totals = fill.GroupBy(x => x.Phase).ToDictionary(g => g.Key, g => g.Count());
            var done = new Dictionary<string, int>();
            var pace = PaceMs(fill.Count);
            StepTotal = fill.Count;
            var submits = Plan.Steps.Count(x => x.Op == "submit");
            multi.LaterTotal = Math.Max(0, submits - 1);
            var skipped = 0;
            string? aborted = null;
            var submitSeen = false;
            foreach (var step in Plan.Steps)
            {
                ct.ThrowIfCancellationRequested();
                if (step.Op == "page")
                {
                    State = AgentDriveState.Opening;
                    Phase = "page";
                    Notify();
                    var next = await OpenPageAsync(step.Value, ct);
                    State = AgentDriveState.Filling;
                    Notify();
                    if (next is null)
                    {
                        if (!multi.Committed)
                        {
                            Finish(AgentDriveState.Failed, _locale.T("ai.drive.fallback", _locale.T("ai.drive.noPage")));
                            return;
                        }
                        multi.Failures.Add(_locale.T("ai.drive.noPage"));
                        await FinishMultiAsync(token, card, multi, stopped: true);
                        return;
                    }
                    target = next;
                    continue;
                }
                if (!ReferenceEquals(_target, target))
                {
                    if (!multi.Committed)
                    {
                        Finish(AgentDriveState.Stopped, _locale.T("ai.drive.left"));
                        return;
                    }
                    multi.Failures.Add(_locale.T("ai.drive.left"));
                    await FinishMultiAsync(token, card, multi, stopped: true);
                    return;
                }

                if (step.Op == "submit")
                {
                    if (!submitSeen)
                    {
                        submitSeen = true;
                        if (skipped > 0)
                            Warnings.Insert(0, _locale.T("ai.drive.skipped", skipped));
                        skipped = 0;
                        if (aborted is not null)
                        {
                            Finish(AgentDriveState.Failed, _locale.T("ai.drive.fallback", _locale.T("ai.drive.failed", aborted)));
                            return;
                        }

                        // ask before the real submit (the user may edit the page meanwhile)
                        State = AgentDriveState.Asking;
                        Phase = "submit";
                        Notify();
                        await MarkAsync(step.Target, true);
                        _answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        bool yes;
                        await using (ct.Register(() => _answer.TrySetResult(false)))
                            yes = await _answer.Task;
                        _answer = null;
                        await MarkAsync(step.Target, false);
                        if (!yes)
                        {
                            Finish(AgentDriveState.Stopped, _locale.T("ai.drive.stopped"));
                            return;
                        }
                        if (!ReferenceEquals(_target, target))
                        {
                            Finish(AgentDriveState.Stopped, _locale.T("ai.drive.left"));
                            return;
                        }

                        // Yes: claim + credits (same as the background confirm), then the page's own save, then finish / refund
                        State = AgentDriveState.Saving;
                        Notify();
                        var commit = await _api.VisualCommitAsync(token, new AgentVisualRequest { ActionId = card.ActionId, Token = card.Token }, CancellationToken.None);
                        if (!commit.Succeeded)
                        {
                            _ai.SetMeter(commit.Meter);
                            var status = CardStatusFor(commit.Error);
                            if (status is not null)
                                card.Status = status;
                            _ai.Items.Add(new AiChatItem { Role = "error", Text = commit.Message ?? commit.Error ?? _locale.T("ai.unavailable"), NeedsPack = commit.NeedsPack });
                            Finish(AgentDriveState.Failed, commit.Message ?? commit.Error ?? _locale.T("ai.unavailable"));
                            return;
                        }
                        card.Status = "Executing";
                        multi.Commit = commit;

                        var (result, slow) = await SubmitAsync(target, step);
                        if (slow)
                        {
                            // the save may still finish on the page: do not refund or claim success; the action stays Executing
                            _ai.SetMeter(commit.Meter);
                            var slowText = _locale.T("ai.drive.slow");
                            _ai.Items.Add(new AiChatItem { Role = "error", Text = slowText });
                            Finish(AgentDriveState.Failed, slowText);
                            return;
                        }
                        if (!result.Ok || submits == 1)
                        {
                            await FinishSingleAsync(token, card, commit, result);
                            return;
                        }
                        multi.First = result;
                        State = AgentDriveState.Filling;
                        Notify();
                        continue;
                    }

                    // a later page (e.g. one class of a class routine): saved without asking again
                    var label = string.IsNullOrWhiteSpace(step.Value) ? _locale.T("ai.drive.part") : step.Value;
                    if (aborted is not null)
                    {
                        multi.Failures.Add(label + ": " + aborted);
                        aborted = null;
                        continue;
                    }
                    if (skipped > 0)
                        multi.Failures.Add(label + ": " + _locale.T("ai.drive.skipped", skipped));
                    skipped = 0;
                    State = AgentDriveState.Saving;
                    Phase = "submit";
                    Notify();
                    var (later, laterSlow) = await SubmitAsync(target, step);
                    if (later.Ok)
                        multi.LaterOk++;
                    else
                        multi.Failures.Add(label + ": " + (string.IsNullOrWhiteSpace(later.Message) ? _locale.T("ai.unavailable") : later.Message));
                    if (laterSlow)
                    {
                        await FinishMultiAsync(token, card, multi, stopped: true);
                        return;
                    }
                    State = AgentDriveState.Filling;
                    Notify();
                    continue;
                }

                if (aborted is not null)
                    continue; // the rest of this page part cannot be saved; its submit is skipped and listed
                done[step.Phase] = done.GetValueOrDefault(step.Phase) + 1;
                Phase = step.Phase;
                PhaseIndex = done[step.Phase];
                PhaseTotal = totals.GetValueOrDefault(step.Phase, 1);
                StepIndex++;
                Notify();

                var r = await target.AgentApplyAsync(step);
                if (!r.Ok)
                {
                    if (r.Abort)
                    {
                        if (!multi.Committed)
                        {
                            Finish(AgentDriveState.Failed, _locale.T("ai.drive.fallback", _locale.T("ai.drive.failed", r.Message ?? "")));
                            return;
                        }
                        aborted = r.Message ?? _locale.T("ai.unavailable");
                        continue;
                    }
                    skipped++;
                    if (!string.IsNullOrWhiteSpace(r.Message) && Warnings.Count < 8)
                        Warnings.Add(r.Message);
                }
                await WaitReadyAsync(target, ct);
                await FocusAsync(step.Target, pace >= 180);
                await Task.Delay(pace, ct);
            }
            if (multi.Committed)
                await FinishMultiAsync(token, card, multi, stopped: false);
        }
        catch (OperationCanceledException)
        {
            if (multi.Committed && multi.First is not null)
            {
                await FinishMultiAsync(token, card, multi, stopped: true);
                return;
            }
            Finish(AgentDriveState.Stopped, _locale.T("ai.drive.stopped"));
        }
        catch (Exception ex)
        {
            if (multi.Committed && multi.First is not null)
            {
                multi.Failures.Add(ex.Message);
                await FinishMultiAsync(token, card, multi, stopped: true);
                return;
            }
            if (State == AgentDriveState.Saving && Card is { } c && c.Status == "Executing")
            {
                // the page's save may or may not have run: report it as failed (refund) only if finish was not sent yet
                try
                {
                    await _api.VisualFinishAsync(token, new AgentVisualFinishRequest { ActionId = c.ActionId, Ok = false, Message = ex.Message }, CancellationToken.None);
                    c.Status = "Failed";
                }
                catch (Exception) { /* keep Executing */ }
            }
            Finish(AgentDriveState.Failed, _locale.T("ai.drive.failed", ex.Message));
        }
    }

    private sealed class MultiRun
    {
        public AgentActionResult? Commit;
        public AgentSubmitResult? First;
        public int LaterTotal;
        public int LaterOk;
        public List<string> Failures { get; } = [];
        public bool Committed => Commit is not null;
    }

    private async Task<(AgentSubmitResult Result, bool Slow)> SubmitAsync(IAgentPageTarget target, AgentPageStep step)
    {
        try
        {
            await FocusAsync(step.Target, true);
            // success is only what the page's own save returned (its real API result)
            return (await target.AgentSubmitAsync().WaitAsync(SubmitTimeout), false);
        }
        catch (TimeoutException)
        {
            return (new AgentSubmitResult { Ok = false, Message = _locale.T("ai.drive.slow") }, true);
        }
        catch (Exception ex)
        {
            return (new AgentSubmitResult { Ok = false, Message = ex.Message }, false);
        }
    }

    /// <summary>One page save (all cards except multi-page routines): Executed, or Failed + refund.</summary>
    private async Task FinishSingleAsync(string token, AgentConfirmCard card, AgentActionResult commit, AgentSubmitResult result)
    {
        var fin = await _api.VisualFinishAsync(token, new AgentVisualFinishRequest
        {
            ActionId = card.ActionId,
            Ok = result.Ok,
            Partial = result.Partial,
            Message = result.Message,
            ReceiptNo = result.ReceiptNo
        }, CancellationToken.None);
        // the panel's credit meter changes only now, after the page's save answered (failed save = refunded)
        _ai.SetMeter(fin.Meter ?? commit.Meter);

        if (result.Ok)
        {
            card.Status = "Executed";
            _ai.Items.Add(new AiChatItem
            {
                Role = "info",
                Text = string.IsNullOrWhiteSpace(result.Message) ? _locale.T("ai.status.Executed") : result.Message,
                CreditsCharged = commit.CreditsCharged
            });
            if (Plan?.PrintAfter == true && !string.IsNullOrWhiteSpace(result.ReceiptNo))
            {
                PendingPrintReceipt = result.ReceiptNo.Trim();
                Warnings.Add(_locale.T("ai.drive.printing"));
            }
            Finish(AgentDriveState.Done, string.IsNullOrWhiteSpace(result.Message) ? _locale.T("ai.drive.done") : result.Message);
            // the result is also in the chat: fold the strip away after a moment (panel stays open)
            var run = _runId;
            await Task.Delay(8000);
            if (run == _runId && State == AgentDriveState.Done)
                await DismissAsync();
        }
        else
        {
            card.Status = "Failed";
            var text = _locale.T("ai.drive.failed", result.Message) + (fin.Succeeded && fin.Error == "ai.failed" ? " " + (fin.Message ?? "") : "");
            _ai.Items.Add(new AiChatItem { Role = "error", Text = text.Trim() });
            Finish(AgentDriveState.Failed, text.Trim());
        }
    }

    /// <summary>
    /// Multi-page result: the first save (e.g. routine name / days / periods) succeeded. Executed when at least one later
    /// page saved too (Partial when some did not or the run stopped, all listed); Failed + refund when none did.
    /// </summary>
    private async Task FinishMultiAsync(string token, AgentConfirmCard card, MultiRun multi, bool stopped)
    {
        var ok = multi.LaterTotal == 0 || multi.LaterOk > 0;
        var partial = ok && (multi.Failures.Count > 0 || stopped || multi.LaterOk < multi.LaterTotal);
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(multi.First?.Message))
            parts.Add(multi.First!.Message);
        if (multi.LaterTotal > 0)
            parts.Add(_locale.T("ai.drive.multiDone", multi.LaterOk, multi.LaterTotal));
        if (multi.Failures.Count > 0)
            parts.Add(_locale.T("ai.drive.multiFailed", string.Join("; ", multi.Failures.Take(6)) + (multi.Failures.Count > 6 ? " …" : "")));
        if (stopped)
            parts.Add(_locale.T("ai.drive.multiStopped"));
        if (!ok)
            parts.Add(_locale.T("ai.drive.multiNone"));
        var message = string.Join(" ", parts).Trim();

        AgentActionResult? fin = null;
        try
        {
            fin = await _api.VisualFinishAsync(token, new AgentVisualFinishRequest
            {
                ActionId = card.ActionId,
                Ok = ok,
                Partial = partial,
                Message = message
            }, CancellationToken.None);
        }
        catch (Exception) { /* the action stays Executing (charged) until it is known */ }
        _ai.SetMeter(fin?.Meter ?? multi.Commit?.Meter);
        if (ok)
        {
            card.Status = "Executed";
            _ai.Items.Add(new AiChatItem { Role = "info", Text = message, CreditsCharged = multi.Commit?.CreditsCharged ?? 0 });
            Finish(AgentDriveState.Done, message);
        }
        else
        {
            card.Status = "Failed";
            var text = (message + (fin is { Succeeded: true, Error: "ai.failed" } ? " " + (fin.Message ?? "") : "")).Trim();
            _ai.Items.Add(new AiChatItem { Role = "error", Text = text });
            Finish(AgentDriveState.Failed, text);
        }
    }

    private void Finish(AgentDriveState state, string message)
    {
        State = state;
        Message = message;
        Phase = "";
        _ = MarkAsync(null, false);
        _ai.Notify();
        Notify();
    }

    private static string? CardStatusFor(string? error) => error switch
    {
        "ai.actionExpired" => "Expired",
        "ai.actionNotPending" or "ai.actionNotFound" or "ai.badToken" or "ai.tampered" or "ai.sessionChanged" => "Cancelled",
        _ => null
    };

    /// <summary>Shorter pauses for long plans (a whole class of marks) so the run stays within ~10 seconds.</summary>
    private static int PaceMs(int steps) => Math.Clamp(steps <= 0 ? 400 : 9000 / steps, 45, 450);

    private async Task<IAgentPageTarget?> OpenPageAsync(string route, CancellationToken ct)
    {
        if (!(_target is { } t && SameRoute(t.AgentRoute, route) && SameRoute(CurrentPath(), route)))
            _nav.NavigateTo(route.TrimStart('/'));
        var waited = 0;
        while (waited < ReadyTimeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            if (_target is { } page && SameRoute(page.AgentRoute, route) && page.AgentReady)
                return page;
            await Task.Delay(100, ct);
            waited += 100;
        }
        return null;
    }

    private async Task WaitReadyAsync(IAgentPageTarget target, CancellationToken ct)
    {
        var waited = 0;
        while (!target.AgentReady && waited < ReadyTimeoutMs)
        {
            await Task.Delay(60, ct);
            waited += 60;
        }
    }

    private string CurrentPath()
    {
        var rel = "/" + _nav.ToBaseRelativePath(_nav.Uri);
        var cut = rel.IndexOfAny(['?', '#']);
        return cut >= 0 ? rel[..cut] : rel;
    }

    private static bool SameRoute(string? a, string? b) =>
        string.Equals((a ?? "").TrimEnd('/'), (b ?? "").TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ JS (highlight / scroll only)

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
            _module = null; // prerendering / old WebView / script not reachable: run without decoration
            _moduleFailed = true;
        }
        return _module;
    }

    private async Task FocusAsync(string? key, bool smooth)
    {
        if (string.IsNullOrWhiteSpace(key) || await ModuleAsync() is not { } m)
            return;
        try { await m.InvokeAsync<bool>("focus", JsTimeout, key, smooth); } catch (Exception) { /* ignore */ }
    }

    private async Task MarkAsync(string? key, bool on)
    {
        if (await ModuleAsync() is not { } m)
            return;
        try { await m.InvokeAsync<bool>("mark", JsTimeout, key ?? "", on); } catch (Exception) { /* ignore */ }
    }

    private async Task DrivingAsync(bool on)
    {
        if (await ModuleAsync() is not { } m)
            return;
        try { await m.InvokeVoidAsync("driving", JsTimeout, on); } catch (Exception) { /* ignore */ }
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
