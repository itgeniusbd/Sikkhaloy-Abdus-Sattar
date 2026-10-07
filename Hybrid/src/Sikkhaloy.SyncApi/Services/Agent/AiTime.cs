namespace Sikkhaloy.SyncApi.Services.Agent;

/// <summary>Asia/Dhaka calendar helpers (free quota resets on the 1st of each Dhaka month).</summary>
internal static class AiTime
{
    private static readonly TimeZoneInfo Dhaka = FindDhaka();

    private static TimeZoneInfo FindDhaka()
    {
        foreach (var id in new[] { "Asia/Dhaka", "Bangladesh Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch { /* try next id */ }
        }
        return TimeZoneInfo.CreateCustomTimeZone("BD+6", TimeSpan.FromHours(6), "Asia/Dhaka", "Asia/Dhaka");
    }

    public static DateTime DhakaNow => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Dhaka);

    /// <summary>First day of the current Asia/Dhaka month (date only).</summary>
    public static DateTime CurrentMonth
    {
        get
        {
            var now = DhakaNow;
            return new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        }
    }

    public static DateTime NextResetDate => CurrentMonth.AddMonths(1);

    public static DateTime DhakaToday => DhakaNow.Date;

    /// <summary>Start of today (Asia/Dhaka) expressed in the SQL server's local clock (SYSDATETIME()).</summary>
    public static DateTime TodayStartServerLocal
    {
        get
        {
            var startDhaka = DateTime.SpecifyKind(DhakaToday, DateTimeKind.Unspecified);
            var utc = TimeZoneInfo.ConvertTimeToUtc(startDhaka, Dhaka);
            return TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.Local);
        }
    }
}