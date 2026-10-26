using System.Globalization;

namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>What the server knows about one punch when it decides whether the proof picture is worth keeping.</summary>
/// <param name="Rejected">The punch was refused (no attendance written).</param>
/// <param name="ReviewPending">The punch waits in the office review list.</param>
/// <param name="Flags">Punch flags (LowScore, RepeatImage, Mock, ConstantFix, LateArrived).</param>
/// <param name="Score">Face distance (lower is better); null when unknown.</param>
/// <param name="MaxDistance">The school's accepted face distance.</param>
/// <param name="LowScoreMargin">The school's low-score margin (a match closer than this to the limit is flagged).</param>
/// <param name="Phone">True for the teacher's own phone (GPS counts), false for the gate tablet.</param>
/// <param name="DistanceM">Distance from the school centre, metres.</param>
/// <param name="RadiusMeters">The geofence radius.</param>
/// <param name="AccuracyM">GPS accuracy, metres.</param>
/// <param name="LivenessRequired">The school asks for blink / head turn for this person.</param>
/// <param name="LivenessPassed">What the device reported.</param>
/// <param name="ClientPunchId">Id made by the device; drives the audit sample (the device derives the same sample from it).</param>
/// <param name="ImageSha256">Hash of the picture; only used for the sample when the device sent no id.</param>
public sealed record FaceProofFacts(
    bool Rejected, bool ReviewPending, IReadOnlyCollection<string> Flags, double? Score, double MaxDistance, double LowScoreMargin,
    bool Phone, double? DistanceM, double RadiusMeters, double? AccuracyM, bool LivenessRequired, bool? LivenessPassed,
    Guid ClientPunchId, byte[]? ImageSha256);

/// <summary>Keep or discard, and why (Why is a short code: Rejected, Review, Flagged, LowConfidence, WeakLiveness, GeofenceEdge, WeakGps, Sample, Confident, NoImage, Oversize, WriteFailed).</summary>
public sealed record FaceProofDecision(bool Keep, string Why);

/// <summary>
/// Which punches keep a proof picture. At school scale a picture for every punch is the biggest storage cost, and nobody ever looks at the pictures of
/// confident matches. The server keeps a picture only when somebody may need to verify the punch: refused, waiting for review, flagged (low score,
/// repeated picture, fake GPS), score near the limit, liveness not proven, phone punch near the edge of the area or with weak GPS. A confident clean
/// punch keeps no picture, except a small audit sample (<see cref="SamplePercent"/>, default 1 %).
/// The device may skip uploading the picture when it is clearly confident (<see cref="ClientSkipScore"/>) and the punch is not in the sample; the
/// server still decides by itself, so an old device that always uploads costs nothing extra.
/// Config (all optional): FaceProof:RetentionDays (14), FaceProof:SamplePercent (1, 0-2), FaceProof:ConfidentMargin (0 = the school's
/// LowScoreMargin), FaceProof:ClientSkip (true).
/// </summary>
public sealed class FaceProofPolicy
{
    public const int DefaultRetentionDays = 14;
    public const double DefaultSamplePercent = 1;
    public const double MaxSamplePercent = 2;
    /// <summary>A phone punch farther than this share of the radius from the centre counts as the edge of the area.</summary>
    public const double GeofenceEdgeFraction = 0.8;
    /// <summary>A phone GPS fix worse than this many metres is weak.</summary>
    public const double WeakGpsMeters = 60;
    /// <summary>The device skips the upload only when its own score is this much better than the confident line (so the server never disagrees on a hair).</summary>
    public const double ClientSkipGap = 0.03;
    /// <summary>The picture the device makes aims at this size (JPEG, 160 px) - see face-core.js.</summary>
    public const int TargetBytes = 8 * 1024;

    public int RetentionDays { get; init; } = DefaultRetentionDays;
    public double SamplePercent { get; init; } = DefaultSamplePercent;
    /// <summary>0 = use the school's low-score margin.</summary>
    public double ConfidentMargin { get; init; }
    public bool ClientSkip { get; init; } = true;

    public static FaceProofPolicy FromConfig(IConfiguration? config) => new()
    {
        RetentionDays = config?.GetValue("FaceProof:RetentionDays", DefaultRetentionDays) ?? DefaultRetentionDays,
        SamplePercent = Math.Clamp(config?.GetValue("FaceProof:SamplePercent", DefaultSamplePercent) ?? DefaultSamplePercent, 0, MaxSamplePercent),
        ConfidentMargin = Math.Clamp(config?.GetValue("FaceProof:ConfidentMargin", 0.0) ?? 0, 0, 0.5),
        ClientSkip = config?.GetValue("FaceProof:ClientSkip", true) ?? true
    };

    /// <summary>A match with a score at or under this is confident (never flagged low-score).</summary>
    public double ConfidentScore(double maxDistance, double lowScoreMargin) =>
        maxDistance - (ConfidentMargin > 0 ? Math.Max(ConfidentMargin, lowScoreMargin) : lowScoreMargin);

    /// <summary>What the device gets: skip the upload when its score is at or under this (0 = never skip).</summary>
    public double ClientSkipScore(double maxDistance, double lowScoreMargin) =>
        ClientSkip ? Math.Max(0, Math.Round(ConfidentScore(maxDistance, lowScoreMargin) - ClientSkipGap, 3)) : 0;

    /// <summary>
    /// Deterministic audit sample: the first 8 hex digits of the punch id as a number in [0, 1) against the percentage. The device computes the same
    /// thing (face-core.js sampleHit), so both agree without talking. Without an id the picture hash is used; with neither there is no sample.
    /// </summary>
    public bool IsSampled(Guid clientPunchId, byte[]? imageSha256)
    {
        if (SamplePercent <= 0)
            return false;
        string? hex = null;
        if (clientPunchId != Guid.Empty)
            hex = clientPunchId.ToString("N")[..8];
        else if (imageSha256 is { Length: >= 4 })
            hex = Convert.ToHexString(imageSha256, 0, 4);
        if (hex is null)
            return false;
        var share = uint.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 4294967296.0 * 100.0;
        return share < SamplePercent;
    }

    public FaceProofDecision Decide(FaceProofFacts f)
    {
        if (f.Rejected)
            return new(true, "Rejected");
        if (f.ReviewPending)
            return new(true, "Review");
        foreach (var flag in f.Flags)
            if (flag is "LowScore" or "RepeatImage" or "Mock" or "ConstantFix")
                return new(true, "Flagged");
        if (f.Score is null || f.Score.Value > ConfidentScore(f.MaxDistance, f.LowScoreMargin))
            return new(true, "LowConfidence");
        if (f.LivenessRequired && f.LivenessPassed != true)
            return new(true, "WeakLiveness");
        if (f.Phone)
        {
            if (f.DistanceM is null || (f.RadiusMeters > 0 && f.DistanceM.Value > f.RadiusMeters * GeofenceEdgeFraction))
                return new(true, "GeofenceEdge");
            if (f.AccuracyM is null || f.AccuracyM.Value > WeakGpsMeters)
                return new(true, "WeakGps");
        }
        return IsSampled(f.ClientPunchId, f.ImageSha256) ? new(true, "Sample") : new(false, "Confident");
    }
}