using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Face;
using Sikkhaloy.Shared.Push;
using Sikkhaloy.SyncApi.Services.Face.Voice;

namespace Sikkhaloy.SyncApi.Services.Push;

/// <summary>
/// Makes the spoken copy of a push text with the same natural-voice provider as the gate tablet (Piper / VoiceStudio / Azure / ElevenLabs
/// through <see cref="FaceVoiceService"/>: cached on disk by text, daily character limit per school) and saves it as a push voice file
/// (api/push/audio/{school}/{name}), the same place the uploaded voice announcements live. Numbers in the text are read as Bangla words
/// (<see cref="BanglaSpeech"/>). Any problem returns the payload as plain text, so a push is never lost because the voice failed.
/// </summary>
public sealed class PushVoiceMaker
{
    private static readonly TimeSpan VoiceTimeout = TimeSpan.FromSeconds(45);
    private const int MaxParts = 6;
    /// <summary>Phone text when only the voice is wanted. The full text stays in the notification list.</summary>
    public const string VoiceOnlyNotice = "\u09AD\u09AF\u09BC\u09C7\u09B8 \u09AC\u09BE\u09B0\u09CD\u09A4\u09BE \u098F\u09B8\u09C7\u099B\u09C7\u0964 \u09B6\u09C1\u09A8\u09A4\u09C7 \u099F\u09CD\u09AF\u09BE\u09AA \u0995\u09B0\u09C1\u09A8\u0964";

    private readonly FaceVoiceService _voice;
    private readonly EduConnectionFactory _connections;
    private readonly PushStore _store;
    private readonly ILogger<PushVoiceMaker> _log;

    public PushVoiceMaker(FaceVoiceService voice, EduConnectionFactory connections, PushStore store, ILogger<PushVoiceMaker> log)
    {
        _voice = voice;
        _connections = connections;
        _store = store;
        _log = log;
    }

    /// <summary>The server has a text-to-speech provider that is set up.</summary>
    public bool IsAvailable => _voice.Options.ReadyProviders().Count > 0;
    /// <summary>The push to send plus, when a spoken copy was wanted but could not be made, a short reason code (also in push-voice.log and as "novoice:code" in Hybrid_Push_Log.Status).</summary>
    public sealed record VoiceResult(PushPayload Payload, string? Failure);

    /// <summary>Outcome of <see cref="MakeAsync"/>: the saved voice path, or why there is none.</summary>
    public sealed record Made(string? Url, string? Failure = null, string? Detail = null)
    {
        public static Made Fail(string code, string detail) => new(null, code, detail);
    }

    /// <summary>
    /// <paramref name="payload"/> with its voice attached when its <see cref="PushPayload.VoiceMode"/> asks for one; the same payload as
    /// text when the voice cannot be made (not set up, daily limit, provider down, timeout). Every fallback is logged with its reason
    /// (application log and App_Data\face-voice\push-voice.log).
    /// </summary>
    public async Task<VoiceResult> ApplyAsync(PushPayload payload, int schoolId, CancellationToken ct)
    {
        var mode = PushModes.Normalize(payload.VoiceMode);
        if (mode == PushModes.Text || schoolId <= 0 || !string.IsNullOrWhiteSpace(payload.AudioUrl))
            return new VoiceResult(payload, null);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string failure;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(VoiceTimeout);
            var made = await MakeAsync(schoolId, payload.Body, cts.Token);
            if (made.Url is not null)
            {
                Note(schoolId, "ok", $"mode={mode} {clock.ElapsedMilliseconds} ms {made.Url}{(made.Detail is null ? "" : " " + made.Detail)}", false);
                var ringtone = await _store.SavedRingtoneAsync(schoolId, ct);
                return new VoiceResult(payload.WithVoice(made.Url, mode == PushModes.Voice, VoiceOnlyNotice, ringtone), null);
            }
            failure = made.Failure ?? "unknown";
            Note(schoolId, failure, $"mode={mode} {clock.ElapsedMilliseconds} ms {made.Detail}", true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            failure = "timeout";
            Note(schoolId, failure, $"mode={mode} gave up after {clock.ElapsedMilliseconds} ms (limit {VoiceTimeout.TotalSeconds:0} s)", true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failure = "error";
            Note(schoolId, failure, $"mode={mode} {ex.GetType().Name}: {ex.Message}", true);
        }
        // Keep it a voice call: the phone speaks payload.Body. The failure code still goes on the log (novoice:...).
        return new VoiceResult(payload.AsSpokenCall(), failure);
    }

    /// <summary>Saved voice path for the text, or the reason there is none.</summary>
    public async Task<Made> MakeAsync(int schoolId, string? text, CancellationToken ct)
    {
        var options = _voice.Options;
        if (!options.Enabled)
            return Made.Fail("off", "FaceVoice:Enabled is false on this server");
        var (provider, voiceId, normal) = await ChooseAsync(schoolId, options, ct);
        if (provider is null)
            return Made.Fail("noprovider", "no ready provider (FaceVoice:Azure:Key / FaceVoice:VoiceStudio:BaseUrl missing in appsettings.Secrets.json?)");
        var spoken = BanglaSpeech.Prepare(text);
        if (spoken.Length == 0)
            return Made.Fail("emptytext", "the text to speak is empty");
        var parts = BanglaSpeech.Split(spoken, Math.Max(20, options.MaxChars));
        if (parts.Count == 0)
            return Made.Fail("emptytext", "the text to speak is empty");
        if (parts.Count > MaxParts)
            return Made.Fail("toolong", $"{parts.Count} parts of up to {options.MaxChars} chars (limit {MaxParts})");
        // ElevenLabs is paid with the school's AI credits. When they do not cover this text, ALL parts use the normal voice (one voice per push); no normal voice = text ("nocredit").
        var creditFallback = false;
        if (!await _voice.HasCreditAsync(schoolId, provider, spoken.Length, ct))
        {
            var (normalProvider, normalVoice) = options.NormalVoice();
            if (normalProvider is null)
                return Made.Fail("nocredit", $"provider={provider} the AI credits of the school are finished (recharge on the AI billing page) and there is no normal voice to fall back to");
            provider = normalProvider;
            voiceId = normalVoice;
            normal = true;
            creditFallback = true;
        }
        var results = await Task.WhenAll(parts.Select(part => _voice.SpeakAsync(schoolId, provider, voiceId, part, "bn", true, ct, "push")));
        // The free Azure voice failed (quota / 429, key, timeout, ...): the whole message is made again with VoiceStudio / Piper, so one push never mixes two voices.
        var studioFallback = false;
        if (normal && provider == FaceVoiceProviders.Azure && results.Any(r => !r.Ok || r.Audio is not { Length: > 0 }) && options.IsReady(FaceVoiceProviders.VoiceStudio))
        {
            var why = results.First(r => !r.Ok || r.Audio is not { Length: > 0 }).Error ?? "empty";
            Note(schoolId, "azure-failed", $"the free Azure voice failed ({why}); VoiceStudio / Piper speaks instead", true);
            results = await Task.WhenAll(parts.Select(part => _voice.SpeakAsync(schoolId, FaceVoiceProviders.VoiceStudio, "", part, "bn", true, ct, "push")));
            studioFallback = true;
        }
        for (var i = 0; i < results.Length; i++)
        {
            if (results[i].Ok && results[i].Audio is { Length: > 0 })
                continue;
            var error = results[i].Error ?? "empty";
            var code = error.StartsWith("face.voice.", StringComparison.Ordinal) ? error["face.voice.".Length..] : error;
            return Made.Fail(code.Length > 12 ? code[..12] : code, $"provider={provider} part {i + 1}/{results.Length} error={error}");
        }
        var merged = Merge(results.Select(r => r.Audio!).ToList());
        if (merged is null)
            return Made.Fail("merge", "the clips could not be joined (different WAV formats?)");
        var name = Guid.NewGuid().ToString("N") + merged.Value.Ext;
        if (!await _store.SaveAudioAsync(schoolId, name, merged.Value.Type, merged.Value.Bytes, ct))
            return Made.Fail("save", "the voice file could not be saved in Hybrid_Push_Audio (see the Push: saving audio warning)");
        var detail = creditFallback || results.Any(r => r.Fallback) ? "fallback=normal-voice reason=nocredit (ElevenLabs AI credits finished)" : null;
        if (studioFallback)
            detail = (detail is null ? "" : detail + " ") + "fallback=voicestudio reason=azure-failed";
        return new Made($"api/push/audio/{schoolId}/{name}", null, detail);
    }

    private static readonly object FileLock = new();

    /// <summary>One line in the application log and in App_Data\face-voice\push-voice.log (never the notice text).</summary>
    private void Note(int schoolId, string code, string detail, bool warn)
    {
        var line = $"{DateTime.Now.ToString("yyyy-MM-dd hh:mm:ss tt", System.Globalization.CultureInfo.InvariantCulture)} school={schoolId} voice={code} {detail}";
        if (warn)
            _log.LogWarning("Push voice: {Line}", line);
        else
            _log.LogInformation("Push voice: {Line}", line);
        try
        {
            var path = Path.Combine(_voice.Options.CacheRoot, "push-voice.log");
            lock (FileLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                    File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, line + Environment.NewLine);
            }
        }
        catch (Exception)
        {
            // the application log above still has the line
        }
    }
    /// <summary>
    /// The school's gate voice when it chose one (and may use it), else the server's FREE / normal voice: Azure bn-BD-PradeepNeural (FaceVoice:Azure:FreeVoice) when Azure is set up,
    /// else VoiceStudio / Piper. Normal = the free voice was picked (not the school's own choice), so a failed Azure call may fall back to VoiceStudio.
    /// </summary>
    private async Task<(string? Provider, string VoiceId, bool Normal)> ChooseAsync(int schoolId, FaceVoiceOptions options, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var choice = await FaceVoiceStore.LoadAsync(con, null, schoolId, ct);
            if (choice.Columns && choice.Provider != FaceVoiceProviders.Browser && options.IsReady(choice.Provider)
                && (!FaceVoiceOptions.NeedsConsent(choice.Provider, choice.VoiceId) || choice.Consent))
                return (choice.Provider, choice.VoiceId, false);
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Push voice: the school's voice choice could not be read.");
        }
        var (normalProvider, normalVoice) = options.NormalVoice();
        if (normalProvider is not null)
            return (normalProvider, normalVoice, true);
        var ready = options.ReadyProviders();
        return ready.Count > 0 ? (ready[0], "", false) : (null, "", false);
    }

    /// <summary>One clip as it is; several WAV clips (a long text) joined into one WAV; several MP3 clips joined end to end.</summary>
    private static (byte[] Bytes, string Type, string Ext)? Merge(List<byte[]> clips)
    {
        if (clips.Count == 1)
            return IsWav(clips[0]) ? (clips[0], "audio/wav", ".wav") : (clips[0], "audio/mpeg", ".mp3");
        if (clips.All(c => !IsWav(c)))
            return (clips.SelectMany(c => c).ToArray(), "audio/mpeg", ".mp3");
        if (!clips.All(IsWav))
            return null;
        byte[]? format = null;
        using var data = new MemoryStream();
        foreach (var clip in clips)
        {
            if (!TryReadWav(clip, out var fmt, out var pcm) || (format is not null && !fmt.AsSpan().SequenceEqual(format)))
                return null;
            format ??= fmt;
            data.Write(pcm);
        }
        using var wav = new MemoryStream();
        using (var w = new BinaryWriter(wav, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            w.Write("RIFF"u8);
            w.Write((uint)(4 + 8 + format!.Length + 8 + data.Length));
            w.Write("WAVE"u8);
            w.Write("fmt "u8);
            w.Write((uint)format.Length);
            w.Write(format);
            w.Write("data"u8);
            w.Write((uint)data.Length);
            w.Write(data.GetBuffer(), 0, (int)data.Length);
        }
        return (wav.ToArray(), "audio/wav", ".wav");
    }

    private static bool IsWav(byte[] b) => b.Length > 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F';

    private static bool TryReadWav(byte[] b, out byte[] fmt, out byte[] pcm)
    {
        fmt = [];
        pcm = [];
        var pos = 12;
        while (pos + 8 <= b.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(b, pos, 4);
            var size = (long)BitConverter.ToUInt32(b, pos + 4);
            var start = pos + 8;
            var length = (int)Math.Min(size, b.Length - start);
            if (id == "fmt ")
                fmt = b.AsSpan(start, length).ToArray();
            else if (id == "data")
            {
                pcm = b.AsSpan(start, length).ToArray();
                return fmt.Length >= 16;
            }
            pos = start + length + (length % 2);
        }
        return false;
    }
}