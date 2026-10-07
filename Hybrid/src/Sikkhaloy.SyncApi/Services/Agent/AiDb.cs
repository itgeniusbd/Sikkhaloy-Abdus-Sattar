using Microsoft.Data.SqlClient;

namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>Small reader / parameter helpers for the AI tables.</summary>
internal static class AiDb
{
    public static bool Has(SqlDataReader r, string name)
    {
        for (var i = 0; i < r.FieldCount; i++)
        {
            if (string.Equals(r.GetName(i), name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static object? Raw(SqlDataReader r, string name)
    {
        if (!Has(r, name))
            return null;
        var v = r[name];
        return v is DBNull ? null : v;
    }

    public static int Int(SqlDataReader r, string name, int fallback = 0) =>
        Raw(r, name) is { } v ? Convert.ToInt32(v) : fallback;

    public static long Long(SqlDataReader r, string name, long fallback = 0) =>
        Raw(r, name) is { } v ? Convert.ToInt64(v) : fallback;

    public static int? NInt(SqlDataReader r, string name) =>
        Raw(r, name) is { } v ? Convert.ToInt32(v) : null;

    public static decimal Dec(SqlDataReader r, string name, decimal fallback = 0m) =>
        Raw(r, name) is { } v ? Convert.ToDecimal(v) : fallback;

    public static decimal? NDec(SqlDataReader r, string name) =>
        Raw(r, name) is { } v ? Convert.ToDecimal(v) : null;

    public static bool Bool(SqlDataReader r, string name, bool fallback = false) =>
        Raw(r, name) is { } v ? Convert.ToBoolean(v) : fallback;

    public static string Str(SqlDataReader r, string name, string fallback = "") =>
        Raw(r, name)?.ToString() ?? fallback;

    public static string? NStr(SqlDataReader r, string name) => Raw(r, name)?.ToString();

    public static DateTime? NDate(SqlDataReader r, string name) =>
        Raw(r, name) is { } v ? Convert.ToDateTime(v) : null;

    public static DateTime Date(SqlDataReader r, string name) =>
        Raw(r, name) is { } v ? Convert.ToDateTime(v) : DateTime.MinValue;

    public static object Db(object? value) => value ?? DBNull.Value;

    public static bool IsDuplicateKey(SqlException ex) => ex.Number is 2601 or 2627;
}