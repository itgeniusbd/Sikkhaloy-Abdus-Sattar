using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Sikkhaloy.SyncApi.Services.Face;

/// <summary>Pure helpers for face attendance: descriptor parsing / distance, haversine, hash distance.</summary>
public static class FaceMath
{
    public const int DescriptorLength = 128;
    public const int DescriptorBytes = DescriptorLength * sizeof(float);
    private const double EarthRadiusMeters = 6371008.8;

    /// <summary>Base64 of 128 little-endian float32 → array, or null when malformed (wrong size, NaN, absurd values).</summary>
    public static float[]? ParseDescriptor(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64) || base64.Length > 1200)
            return null;
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64.Trim());
        }
        catch (FormatException)
        {
            return null;
        }
        return FromBytes(bytes);
    }

    public static float[]? FromBytes(byte[]? bytes)
    {
        if (bytes is null || bytes.Length != DescriptorBytes)
            return null;
        var result = new float[DescriptorLength];
        MemoryMarshal.Cast<byte, float>(bytes).CopyTo(result);
        foreach (var value in result)
        {
            if (float.IsNaN(value) || float.IsInfinity(value) || Math.Abs(value) > 8f)
                return null;
        }
        return result;
    }

    public static byte[] ToBytes(float[] descriptor)
    {
        var bytes = new byte[DescriptorBytes];
        MemoryMarshal.AsBytes(descriptor.AsSpan()).CopyTo(bytes);
        return bytes;
    }

    /// <summary>Euclidean distance between two descriptors (face-api.js: same person is usually below 0.5).</summary>
    public static double Distance(float[] a, float[] b)
    {
        double sum = 0;
        for (var i = 0; i < DescriptorLength; i++)
        {
            var d = a[i] - b[i];
            sum += d * d;
        }
        return Math.Sqrt(sum);
    }

    /// <summary>Smallest distance from <paramref name="live"/> to any of the enrolled descriptors; null when there are none.</summary>
    public static double? BestDistance(float[] live, IEnumerable<float[]> enrolled)
    {
        double? best = null;
        foreach (var item in enrolled)
        {
            var d = Distance(live, item);
            if (best is null || d < best)
                best = d;
        }
        return best;
    }

    /// <summary>Great-circle distance in meters.</summary>
    public static double Haversine(double lat1, double lon1, double lat2, double lon2)
    {
        static double Rad(double deg) => deg * Math.PI / 180.0;
        var dLat = Rad(lat2 - lat1);
        var dLon = Rad(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthRadiusMeters * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    public static bool IsValidLatLon(double? lat, double? lon) =>
        lat is >= -90 and <= 90 && lon is >= -180 and <= 180
        && !double.IsNaN(lat.Value) && !double.IsNaN(lon.Value);

    /// <summary>64 hex chars → 32 bytes, or null.</summary>
    public static byte[]? ParseHash(string? hex)
    {
        if (hex is null || hex.Length != 64)
            return null;
        try
        {
            return Convert.FromHexString(hex);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Number of differing bits between two 256-bit hashes; int.MaxValue when either is missing.</summary>
    public static int HashDistance(byte[]? a, byte[]? b)
    {
        if (a is null || b is null || a.Length != b.Length)
            return int.MaxValue;
        var count = 0;
        for (var i = 0; i < a.Length; i++)
            count += BitOperations.PopCount((uint)(a[i] ^ b[i]));
        return count;
    }

    public static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLower(CultureInfo.InvariantCulture);
}
