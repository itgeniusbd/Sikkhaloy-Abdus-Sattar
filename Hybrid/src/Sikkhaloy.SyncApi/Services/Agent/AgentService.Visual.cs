using System.Text.Json;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.Shared.Auth;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>
/// Visual (on-page) execution. Same card, token, permission and limit checks as the background confirm, and the
/// same credit rule (charge when the user says "Yes", refund when the save fails):
/// 1) plan   - validates the card (no charge) and returns the page steps built from the stored payload;
/// 2) commit - on "Yes": claims the card (Proposed -> Executing, token cleared) and consumes the credits atomically;
/// 3) the client presses the page's own save button (the page's normal validation + save path runs);
/// 4) finish - Executed, or Failed + automatic refund. Only a visual-mode claim of the same user can be finished,
///    once, within <see cref="VisualFinishWindowHours"/> hours. An action whose finish never arrives stays Executing
///    and charged (like a background confirm whose request was cut off).
/// </summary>
public sealed partial class AgentService
{
    private const int VisualFinishWindowHours = 3;

    public async Task<AgentVisualPlanResult> VisualPlanAsync(SessionSnapshot s, AgentVisualRequest? request, CancellationToken ct)
    {
        var (fail, action, ctx) = await ValidateWriteAsync(s, request?.ActionId ?? 0, request?.Token, ct);
        if (fail is not null || action is null || ctx is null)
            return new AgentVisualPlanResult { Succeeded = false, Error = fail?.Error ?? "ai.actionNotFound", Message = fail?.Message };

        var (plan, error) = await _tools.BuildPagePlanAsync(s, action.ToolName, action.PayloadJson!, ct);
        if (plan is null)
            return new AgentVisualPlanResult { Succeeded = false, Error = "ai.visualUnsupported", Message = error ?? AgentMessages.Text("ai.visualUnsupported") };
        plan.ActionId = action.ActionID;
        plan.Credits = QuoteFromAction(action, ctx).Credits;
        return new AgentVisualPlanResult { Succeeded = true, Plan = plan };
    }

    public async Task<AgentActionResult> VisualCommitAsync(SessionSnapshot s, AgentVisualRequest? request, CancellationToken ct)
    {
        var (fail, action, ctx) = await ValidateWriteAsync(s, request?.ActionId ?? 0, request?.Token, ct);
        if (fail is not null || action is null || ctx is null)
            return fail ?? ActionFail("ai.actionNotFound");
        if (!AgentTools.SupportsVisual(action.ToolName))
            return ActionFail("ai.visualUnsupported");

        var quote = QuoteFromAction(action, ctx);
        var chargeFail = await ClaimAndChargeAsync(s, action, ctx, quote, visual: true, ct);
        if (chargeFail is not null)
            return chargeFail;
        return new AgentActionResult
        {
            Succeeded = true,
            CreditsCharged = quote.Credits,
            Meter = await _billing.GetMeterAsync(s, ct)
        };
    }

    /// <summary>
    /// page_steps save / print approved in the app ("Yes"): claims the step's action row and charges the rest of the
    /// tier. The app reports the click through <see cref="VisualFinishAsync"/> (failed click = automatic refund).
    /// </summary>
    public async Task<AgentActionResult> StepCommitAsync(SessionSnapshot s, AgentVisualRequest? request, CancellationToken ct)
    {
        var (fail, action, ctx) = await ValidateWriteAsync(s, request?.ActionId ?? 0, request?.Token, ct);
        if (fail is not null || action is null || ctx is null)
            return fail ?? ActionFail("ai.actionNotFound");
        if (action.ToolName != AgentToolNames.PageSteps)
            return ActionFail("ai.actionNotFound");

        var quote = QuoteFromAction(action, ctx);
        var chargeFail = await ClaimAndChargeAsync(s, action, ctx, quote, visual: true, ct);
        if (chargeFail is not null)
            return chargeFail;
        return new AgentActionResult
        {
            Succeeded = true,
            CreditsCharged = quote.Credits,
            Meter = await _billing.GetMeterAsync(s, ct)
        };
    }

    public async Task<AgentActionResult> VisualFinishAsync(SessionSnapshot s, AgentVisualFinishRequest? request, CancellationToken ct)
    {
        if (!AgentPermissionGuard.IsAgentUser(s))
            return ActionFail("ai.forbidden");
        if (!await _billing.IsReadyAsync(ct))
            return ActionFail("ai.notInstalled");
        if (request is null || request.ActionId <= 0)
            return ActionFail("ai.actionNotFound");
        var action = await _store.GetActionAsync(request.ActionId, s, ct);
        if (action is null)
            return ActionFail("ai.actionNotFound");

        var message = AiBillingService.Trim((request.Message ?? "").Trim(), 300);
        var status = request.Ok ? AgentActionStatus.Executed : AgentActionStatus.Failed;
        var resultJson = JsonSerializer.Serialize(new
        {
            mode = "visual",
            ok = request.Ok,
            partial = request.Ok && request.Partial,
            message,
            receipt_no = string.IsNullOrWhiteSpace(request.ReceiptNo) ? null : AiBillingService.Trim(request.ReceiptNo.Trim(), 50)
        }, AgentStore.Json);

        // single transition: only this user's visual claim that is still running and recent
        await using (var con = _connections.Create())
        {
            await con.OpenAsync(ct);
            await using var cmd = new SqlCommand("""
UPDATE dbo.AI_Agent_Action
SET Status = @Status, ResultJson = @Result, Error = @Error, ExecutedAt = SYSDATETIME()
WHERE ActionID = @ID AND SchoolID = @SchoolID AND RegistrationID = @RegID
  AND Status = N'Executing' AND ResultJson = @Marker
  AND ConfirmedAt >= DATEADD(HOUR, -@Hours, SYSDATETIME())
""", con);
            cmd.Parameters.AddWithValue("@ID", action.ActionID);
            cmd.Parameters.AddWithValue("@SchoolID", s.SchoolID);
            cmd.Parameters.AddWithValue("@RegID", s.RegistrationID);
            cmd.Parameters.AddWithValue("@Status", status);
            cmd.Parameters.Add("@Result", System.Data.SqlDbType.NVarChar, -1).Value = resultJson;
            cmd.Parameters.AddWithValue("@Error", request.Ok ? DBNull.Value : (message.Length == 0 ? "page save failed" : message));
            cmd.Parameters.Add("@Marker", System.Data.SqlDbType.NVarChar, -1).Value = VisualMarker;
            cmd.Parameters.AddWithValue("@Hours", VisualFinishWindowHours);
            if (await cmd.ExecuteNonQueryAsync(ct) != 1)
                return ActionFail("ai.actionNotPending");
        }

        if (!request.Ok)
        {
            await _billing.RefundAsync(s.SchoolID, s.RegistrationID, action.ActionID, "auto refund (visual): " + message, ct);
            await _store.AddNoteAsync(action.ConversationID, s.SchoolID, $"(কার্ড #{action.ActionID} পেজে সম্পন্ন হয়নি: {message})", ct);
            return new AgentActionResult
            {
                Succeeded = true,
                Error = "ai.failed",
                Message = AgentMessages.Text("ai.failed"),
                Meter = await _billing.GetMeterAsync(s, ct)
            };
        }

        await _store.AddNoteAsync(action.ConversationID, s.SchoolID, $"(কার্ড #{action.ActionID} পেজে দেখিয়ে সম্পন্ন হয়েছে: {message})", ct);
        await _billing.CheckThresholdsAsync(s.SchoolID, ct);
        return new AgentActionResult
        {
            Succeeded = true,
            Message = message,
            CreditsCharged = action.CreditsCharged ?? 0,
            Meter = await _billing.GetMeterAsync(s, ct)
        };
    }
}
