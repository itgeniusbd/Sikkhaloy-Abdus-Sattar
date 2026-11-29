using Sikkhaloy.Shared.Face;

namespace Sikkhaloy.SyncApi.Services.Face;

public sealed partial class FaceAttendanceService
{
    /// <summary>
    /// Applies <see cref="FaceProofPolicy"/> to an uploaded picture: keeps it (writes the file, returns the relative path) only when the punch needs a
    /// look, otherwise discards it. A picture that is too big (an old client, over 8 KB) is only kept when it is real evidence (rejected / flagged /
    /// low confidence...); a picture that would have been kept just for the audit sample is dropped instead. No image library is used (the server
    /// cannot shrink a JPEG without one), so an evidence picture is stored as it came, up to <see cref="FaceStorage.ProofMaxBytes"/>.
    /// </summary>
    public (string? Path, FaceProofDecision Decision) StoreProof(int schoolId, DateTime when, byte[]? image, FaceProofFacts facts)
    {
        if (image is null)
            return (null, new FaceProofDecision(false, "NoImage"));
        var decision = ProofPolicy.Decide(facts);
        if (!decision.Keep)
            return (null, decision);
        if (decision.Why == "Sample" && image.Length > FaceProofPolicy.TargetBytes)
            return (null, new FaceProofDecision(false, "Oversize"));
        var path = TrySaveProof(schoolId, image, when);
        return path is null ? (null, new FaceProofDecision(false, "WriteFailed")) : (path, decision);
    }
}