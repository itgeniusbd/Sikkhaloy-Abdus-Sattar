using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sikkhaloy.Shared.Agent;
using Sikkhaloy.SyncApi.Services;
using Sikkhaloy.SyncApi.Services.Agent;

namespace Sikkhaloy.SyncApi.Controllers;

/// <summary>
/// AI assistant (Phase 1). School, session and user always come from the JWT. Writes happen only through
/// POST confirm with the single-use card token. Errors are returned as ai.* keys with Bengali text.
/// </summary>
[ApiController]
[Authorize]
[Route("api/agent")]
public sealed class AgentController : ControllerBase
{
    private readonly AgentService _agent;
    private readonly AgentVoiceService _voice;

    public AgentController(AgentService agent, AgentVoiceService voice)
    {
        _agent = agent;
        _voice = voice;
    }

    /// <summary>Conversation mode: the reply spoken in the school's voice (ElevenLabs billed in AI credits like the kiosk), else UseBrowser.</summary>
    [HttpPost("speak")]
    public async Task<ActionResult<AgentSpeakResult>> Speak([FromBody] AgentSpeakRequest? request, CancellationToken ct) =>
        Ok(await _voice.SpeakAsync(JwtTokenService.FromPrincipal(User), request, ct));

    /// <summary>Server speech-to-text fallback (off unless AgentVoice:Stt:Enabled; credit-billed). The audio is not stored.</summary>
    [HttpPost("transcribe")]
    [RequestSizeLimit(6_000_000)]
    public async Task<ActionResult<AgentTranscribeResult>> Transcribe([FromBody] AgentTranscribeRequest? request, CancellationToken ct) =>
        Ok(await _voice.TranscribeAsync(JwtTokenService.FromPrincipal(User), request, ct));

    [HttpGet("status")]
    public async Task<ActionResult<AgentStatusDto>> Status(CancellationToken ct) =>
        Ok(await _agent.StatusAsync(JwtTokenService.FromPrincipal(User), ct));

    [HttpPost("chat")]
    public async Task<ActionResult<AgentChatResponse>> Chat([FromBody] AgentChatRequest? request, CancellationToken ct) =>
        Ok(await _agent.ChatAsync(JwtTokenService.FromPrincipal(User), request, ct));

    /// <summary>Phase 3 OCR: mark-sheet photo (base64) -> marks preview card(s). The image is not stored.</summary>
    [HttpPost("ocr")]
    [RequestSizeLimit(8_000_000)]
    public async Task<ActionResult<AgentChatResponse>> Ocr([FromBody] AgentOcrRequest? request, CancellationToken ct) =>
        Ok(await _agent.OcrMarksAsync(JwtTokenService.FromPrincipal(User), request, ct));

    /// <summary>Progress of a long photo read ("3/8 parts"), only for the caller's own request id.</summary>
    [HttpGet("ocr/progress/{id}")]
    public ActionResult<AgentOcrProgressDto> OcrProgress(string id) =>
        Ok(_agent.OcrProgressOf(JwtTokenService.FromPrincipal(User), id));

    [HttpPost("propose")]
    public async Task<ActionResult<AgentActionResult>> Propose([FromBody] AgentProposeRequest? request, CancellationToken ct) =>
        Ok(await _agent.ProposeAsync(JwtTokenService.FromPrincipal(User), request, ct));

    [HttpPost("confirm")]
    public async Task<ActionResult<AgentActionResult>> Confirm([FromBody] AgentConfirmRequest? request, CancellationToken ct) =>
        Ok(await _agent.ConfirmAsync(JwtTokenService.FromPrincipal(User), request, ct));

    [HttpPost("cancel")]
    public async Task<ActionResult<AgentActionResult>> Cancel([FromBody] AgentCancelRequest? request, CancellationToken ct) =>
        Ok(await _agent.CancelAsync(JwtTokenService.FromPrincipal(User), request, ct));

    /// <summary>Visual mode: validate the card (no charge) and return the page steps.</summary>
    [HttpPost("visual/plan")]
    public async Task<ActionResult<AgentVisualPlanResult>> VisualPlan([FromBody] AgentVisualRequest? request, CancellationToken ct) =>
        Ok(await _agent.VisualPlanAsync(JwtTokenService.FromPrincipal(User), request, ct));

    /// <summary>Visual mode "Yes": claim the card and charge the credits; the page's own save runs next.</summary>
    [HttpPost("visual/commit")]
    public async Task<ActionResult<AgentActionResult>> VisualCommit([FromBody] AgentVisualRequest? request, CancellationToken ct) =>
        Ok(await _agent.VisualCommitAsync(JwtTokenService.FromPrincipal(User), request, ct));

    /// <summary>The app answered a message itself (local "open X page"): charge the message credit.</summary>
    [HttpPost("charge-turn")]
    public async Task<ActionResult<AgentChatResponse>> ChargeTurn([FromBody] AgentChargeTurnRequest? request, CancellationToken ct) =>
        Ok(await _agent.ChargeLocalTurnAsync(JwtTokenService.FromPrincipal(User), request, ct));

    /// <summary>page_steps save / print "Yes": charge the rest of the action's tier (finish via visual/finish).</summary>
    [HttpPost("step/commit")]
    public async Task<ActionResult<AgentActionResult>> StepCommit([FromBody] AgentVisualRequest? request, CancellationToken ct) =>
        Ok(await _agent.StepCommitAsync(JwtTokenService.FromPrincipal(User), request, ct));

    /// <summary>Visual mode result of the page's save: Executed, or Failed with an automatic refund.</summary>
    [HttpPost("visual/finish")]
    public async Task<ActionResult<AgentActionResult>> VisualFinish([FromBody] AgentVisualFinishRequest? request, CancellationToken ct) =>
        Ok(await _agent.VisualFinishAsync(JwtTokenService.FromPrincipal(User), request, ct));
}
