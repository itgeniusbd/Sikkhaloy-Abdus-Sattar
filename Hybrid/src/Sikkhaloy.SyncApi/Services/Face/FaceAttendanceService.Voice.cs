using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Auth;
using Sikkhaloy.Shared.Face;
using Sikkhaloy.SyncApi.Services.Face.Voice;

namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>Kiosk voice: the school's choice (settings page) and what the tablet is told (kiosk config). The audio itself is made by <see cref="FaceVoiceService"/>.</summary>
public sealed partial class FaceAttendanceService
{
    private FaceVoiceOptions VoiceOptions => FaceVoiceOptions.From(_config, _env.ContentRootPath);

    /// <summary>Settings page: the stored voice choice and which providers have a server-side key.</summary>
    private async Task FillVoiceAsync(SqlConnection con, FaceSettingsDto dto, int schoolId, CancellationToken ct)
    {
        var choice = await FaceVoiceStore.LoadAsync(con, null, schoolId, ct);
        dto.VoiceColumns = choice.Columns;
        dto.VoiceProvider = choice.Provider;
        dto.VoiceId = choice.VoiceId;
        dto.VoiceConsent = choice.Consent;
        dto.VoiceConsentBy = choice.ConsentBy;
        dto.VoiceConsentAt = choice.ConsentAt?.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        dto.VoiceWarm = choice.Warm;
        dto.VoiceReadyProviders = VoiceOptions.ReadyProviders();
    }

    /// <summary>The error key when the voice part of a settings save is not acceptable (provider, voice id, consent), else null. Null provider = an older client: nothing to check.</summary>
    public static string? ValidateVoice(FaceVoiceOptions options, FaceSettingsDto request)
    {
        if (request.VoiceProvider is null)
            return null;
        var provider = request.VoiceProvider.Trim().ToLowerInvariant();
        if (!FaceVoiceProviders.All.Contains(provider))
            return "face.voice.badProvider";
        var id = (request.VoiceId ?? "").Trim();
        if (provider != FaceVoiceProviders.Browser)
        {
            var bad = options.ValidateVoiceId(provider, id);
            if (bad is not null)
                return bad;
            if (FaceVoiceOptions.NeedsConsent(provider, id) && !request.VoiceConsent)
                return "face.voice.consent";
        }
        return null;
    }

    private async Task<FaceResult?> SaveVoiceAsync(SqlConnection con, SessionSnapshot session, FaceSettingsDto request, CancellationToken ct)
    {
        if (request.VoiceProvider is null)
            return null;
        var provider = request.VoiceProvider.Trim().ToLowerInvariant();
        if (!await FaceVoiceStore.HasColumnsAsync(con, null, ct))
            return provider == FaceVoiceProviders.Browser ? null : Fail("face.voice.noColumns");
        var id = provider == FaceVoiceProviders.Browser ? "" : (request.VoiceId ?? "").Trim();
        var consent = request.VoiceConsent && FaceVoiceOptions.NeedsConsent(provider, id);
        await FaceVoiceStore.SaveAsync(con, null, session.SchoolID, provider, id, consent, provider != FaceVoiceProviders.Browser && request.VoiceWarm, Trunc(session.UserName, 100), ct);
        return null;
    }

    /// <summary>Gate tablet config: the provider only when the school chose one AND the server has its key (otherwise the tablet keeps its own voice).</summary>
    private async Task FillKioskVoiceAsync(SqlConnection con, FaceKioskConfigDto config, int schoolId, CancellationToken ct)
    {
        try
        {
            var choice = await FaceVoiceStore.LoadAsync(con, null, schoolId, ct);
            var options = VoiceOptions;
            if (!choice.Columns || choice.Provider == FaceVoiceProviders.Browser || !options.IsReady(choice.Provider))
                return;
            if (FaceVoiceOptions.NeedsConsent(choice.Provider, choice.VoiceId) && !choice.Consent)
                return;          // a custom voice without the speaker's consent is never used
            config.VoiceProvider = choice.Provider;
            config.VoiceTag = FaceVoiceService.Tag(choice.Provider, options.EffectiveVoiceId(choice.Provider, choice.VoiceId, "bn"));
            config.VoiceWarm = choice.Warm;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face kiosk voice config failed (the tablet keeps its browser voice).");
        }
    }

    /// <summary>One line for a gate tablet: the school's provider + voice, the cache, the provider. Error key in the result when the voice cannot be made (the tablet then speaks with the browser).</summary>
    public async Task<FaceVoiceAudio> SpeakForDeviceAsync(FaceVoiceService voice, FaceDeviceInfo device, string? text, string? lang, bool warm, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var choice = await FaceVoiceStore.LoadAsync(con, null, device.SchoolID, ct);
            if (!choice.Columns || choice.Provider == FaceVoiceProviders.Browser)
                return new(false, "face.voice.off");
            if (FaceVoiceOptions.NeedsConsent(choice.Provider, choice.VoiceId) && !choice.Consent)
                return new(false, "face.voice.consent");
            return await voice.SpeakAsync(device.SchoolID, choice.Provider, choice.VoiceId, text, lang, wantAudio: !warm, ct);
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face voice settings load failed.");
            return new(false, "face.dbError");
        }
    }

    /// <summary>Settings page "Test voice": the provider / voice of the form (not saved yet), cached like any other line.</summary>
    public async Task<FaceVoiceTestResult> TestVoiceAsync(FaceVoiceService voice, SessionSnapshot session, FaceVoiceTestRequest? request, CancellationToken ct)
    {
        if (request is null)
            return new() { Error = "face.badRequest" };
        var provider = (request.Provider ?? "").Trim().ToLowerInvariant();
        var error = ValidateVoice(voice.Options, new FaceSettingsDto { VoiceProvider = provider, VoiceId = request.VoiceId, VoiceConsent = request.Consent });
        if (error is not null)
            return new() { Error = error };
        if (provider == FaceVoiceProviders.Browser)
            return new() { Error = "face.voice.off" };
        var result = await voice.SpeakAsync(session.SchoolID, provider, request.VoiceId, request.Text, request.Lang, wantAudio: true, ct, "test");
        return result.Ok
            ? new FaceVoiceTestResult { Succeeded = true, AudioBase64 = Convert.ToBase64String(result.Audio!), Cached = result.Cached, Fallback = result.Fallback }
            : new FaceVoiceTestResult { Error = result.Error, Detail = result.Detail };
    }

    /// <summary>
    /// Face settings page and Push page: the school's bought AI credits, what ElevenLabs costs per 1000 characters and whether the balance is low. Reads only (no wallet is created).
    /// </summary>
    public async Task<FaceVoiceCreditsDto> VoiceCreditsAsync(SessionSnapshot session, CancellationToken ct)
    {
        var o = VoiceOptions;
        // the rate of the Authority page (database), else the server file, else 75 / 100: the same one the voice service charges with
        var rate = _credits is null ? new FaceVoiceRate(o.ElevenCreditsPer1000, o.ElevenLowCredits) : await _credits.RateAsync(o.ElevenCreditsPer1000, o.ElevenLowCredits, ct);
        var dto = new FaceVoiceCreditsDto { ElevenReady = o.IsReady(FaceVoiceProviders.ElevenLabs), PerThousand = rate.PerThousand };
        if (session.SchoolID <= 0)
            return dto;
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var choice = await FaceVoiceStore.LoadAsync(con, null, session.SchoolID, ct);
            dto.Applies = choice.Columns && choice.Provider == FaceVoiceProviders.ElevenLabs;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Face voice credits: the voice choice of the school could not be read.");
        }
        if (rate.PerThousand <= 0)
        {
            dto.Ready = true;
            return dto;
        }
        if (_credits is null)
            return dto;
        var state = await _credits.StateAsync(session.SchoolID, ct);
        dto.Ready = state.Ready;
        dto.Balance = state.Balance;
        dto.Zero = state.Ready && state.Balance <= 0;
        dto.Low = state.Ready && state.Balance > 0 && state.Balance < rate.LowCredits;
        dto.ApproxChars = state.Ready ? FaceVoiceCreditMath.CharsLeft(state.Balance, state.CarryMilli, rate.PerThousand) : 0;
        return dto;
    }
}