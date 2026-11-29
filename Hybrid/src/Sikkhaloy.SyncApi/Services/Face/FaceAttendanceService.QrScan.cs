using System.Data;
using Microsoft.Data.SqlClient;
using Sikkhaloy.Shared.Face;
using Sikkhaloy.SyncApi.Services.Face.Voice;

namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>
/// The signed-in QR scan page (/attendance/qr-scan): the school's natural voice (the same choice as the face kiosk) and today's
/// "attendance done" slider with small photos. Read-only.
/// </summary>
public sealed partial class FaceAttendanceService
{
    private const int QrSliderPhotoMaxBytes = 300 * 1024;

    /// <summary>Provider + cache tag of the school's kiosk voice, or empty when the scanner keeps the browser voice.</summary>
    private async Task<(string Provider, string Tag)> LoadQrVoiceAsync(SqlConnection con, int schoolId, CancellationToken ct)
    {
        try
        {
            var choice = await FaceVoiceStore.LoadAsync(con, null, schoolId, ct);
            var options = VoiceOptions;
            if (!choice.Columns || choice.Provider == FaceVoiceProviders.Browser || !options.IsReady(choice.Provider))
                return ("", "");
            if (FaceVoiceOptions.NeedsConsent(choice.Provider, choice.VoiceId) && !choice.Consent)
                return ("", "");
            return (choice.Provider, FaceVoiceService.Tag(choice.Provider, options.EffectiveVoiceId(choice.Provider, choice.VoiceId, "bn")));
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "QR scan voice config failed (the page keeps the browser voice).");
            return ("", "");
        }
    }

    /// <summary>One spoken line for the signed-in scan page, with the school's face-kiosk voice.</summary>
    public async Task<FaceVoiceTestResult> SpeakForQrScanAsync(FaceVoiceService voice, int schoolId, FaceVoiceSpeakRequest? request, CancellationToken ct)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 300)
            return new() { Error = "face.voice.badText" };
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var choice = await FaceVoiceStore.LoadAsync(con, null, schoolId, ct);
            if (!choice.Columns || choice.Provider == FaceVoiceProviders.Browser)
                return new() { Error = "face.voice.off" };
            if (FaceVoiceOptions.NeedsConsent(choice.Provider, choice.VoiceId) && !choice.Consent)
                return new() { Error = "face.voice.consent" };
            var result = await voice.SpeakAsync(schoolId, choice.Provider, choice.VoiceId, request.Text, request.Lang, wantAudio: !request.Warm, ct, "kiosk");
            if (!result.Ok)
                return new() { Error = result.Error, Detail = result.Detail };
            return new()
            {
                Succeeded = true, Cached = result.Cached, Fallback = result.Fallback,
                AudioBase64 = result.Audio is null || request.Warm ? null : Convert.ToBase64String(result.Audio)
            };
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "QR scan voice failed.");
            return new() { Error = "face.dbError" };
        }
    }

    /// <summary>Today's attendance of the school (same list as the face kiosk slider) with a small photo per person.</summary>
    public async Task<FaceRecentDto> GetQrScanRecentAsync(int schoolId, int take, CancellationToken ct)
    {
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var dto = await LoadKioskRecentAsync(con, null, schoolId, DateTime.Today, take, 0, "P,L,LA", ct);
            if (!string.IsNullOrEmpty(dto.Error))
                return dto;
            var photos = new Dictionary<string, string>();
            var missingS = new List<int>();
            var missingT = new List<int>();
            foreach (var item in dto.Items)
            {
                var key = item.T + ":" + item.Id;
                if (photos.ContainsKey(key))
                    continue;
                if (FaceStorage.TryReadThumb(ThumbRoot, schoolId, item.T, item.Id) is { Length: > 0 } thumb)
                    photos[key] = "data:image/jpeg;base64," + Convert.ToBase64String(thumb);
                else if (item.T == FaceKinds.Teacher)
                    missingT.Add(item.Id);
                else
                    missingS.Add(item.Id);
            }
            if (missingS.Count > 0)
                await AddDbPhotosAsync(con, schoolId, FaceKinds.Student, missingS, photos, ct);
            if (missingT.Count > 0)
                await AddDbPhotosAsync(con, schoolId, FaceKinds.Teacher, missingT, photos, ct);
            dto.Photos = photos;
            return dto;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "QR scan recent list failed.");
            return new FaceRecentDto { Error = "face.dbError" };
        }
    }

    /// <summary>One small photo (face thumbnail, else the profile photo) for the scanned-person card; null = none.</summary>
    public async Task<string?> GetQrPhotoAsync(int schoolId, string kind, int personId, CancellationToken ct)
    {
        kind = kind == FaceKinds.Teacher ? FaceKinds.Teacher : FaceKinds.Student;
        if (personId <= 0)
            return null;
        if (FaceStorage.TryReadThumb(ThumbRoot, schoolId, kind, personId) is { Length: > 0 } thumb)
            return "data:image/jpeg;base64," + Convert.ToBase64String(thumb);
        try
        {
            await using var con = _connections.Create();
            await con.OpenAsync(ct);
            var photos = new Dictionary<string, string>();
            await AddDbPhotosAsync(con, schoolId, kind, [personId], photos, ct);
            return photos.GetValueOrDefault(kind + ":" + personId);
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "QR scan photo failed.");
            return null;
        }
    }

    private static async Task AddDbPhotosAsync(SqlConnection con, int schoolId, string kind, List<int> ids, Dictionary<string, string> photos, CancellationToken ct)
    {
        var list = string.Join(",", ids.Distinct().Take(KioskRecentMax).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var sql = kind == FaceKinds.Teacher
            ? $"SELECT v.EmployeeID, v.Image FROM dbo.VW_Emp_Info AS v WHERE v.SchoolID = @SchoolID AND v.EmployeeID IN ({list}) AND v.Image IS NOT NULL AND DATALENGTH(v.Image) <= @Max"
            : $"SELECT s.StudentID, i.Image FROM dbo.Student AS s INNER JOIN dbo.Student_Image AS i ON i.StudentImageID = s.StudentImageID WHERE s.SchoolID = @SchoolID AND s.StudentID IN ({list}) AND i.Image IS NOT NULL AND DATALENGTH(i.Image) <= @Max";
        try
        {
            await using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.Add("@SchoolID", SqlDbType.Int).Value = schoolId;
            cmd.Parameters.Add("@Max", SqlDbType.Int).Value = QrSliderPhotoMaxBytes;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (DataUrl(reader.IsDBNull(1) ? null : reader[1] as byte[]) is { } url)
                    photos[kind + ":" + reader.GetInt32(0)] = url;
            }
        }
        catch (SqlException)
        {
            // no photo is not an error: the slider shows the initial
        }
    }
}