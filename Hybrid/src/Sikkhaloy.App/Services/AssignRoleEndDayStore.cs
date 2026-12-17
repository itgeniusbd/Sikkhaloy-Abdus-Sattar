using Microsoft.EntityFrameworkCore;
using Sikkhaloy.LocalData;
using Sikkhaloy.LocalData.Entities;

namespace Sikkhaloy.App.Services;

/// <summary>
/// Institution preference: the End Day (1-31, default 10) that the Assign Payment Role / Pay Order auto-fill puts in
/// End Date. Stored per SchoolID in this installation's local SQLite (the offline snapshot table, key
/// "pref:assign-role-endday:{SchoolID}"); Hybrid has no schema-free server setting store, so nothing is written to SQL Server.
/// </summary>
public sealed class AssignRoleEndDayStore(IDbContextFactory<LocalDbContext> dbFactory)
{
    public const int DefaultDay = 10;
    public const int MinDay = 1;
    public const int MaxDay = 31;

    private static string Key(int schoolId) => "pref:assign-role-endday:" + schoolId;

    public static int Clamp(int day) => Math.Clamp(day, MinDay, MaxDay);

    public async Task<int> LoadAsync(int schoolId)
    {
        if (schoolId <= 0)
            return DefaultDay;
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var key = Key(schoolId);
            var raw = await db.ApiSnapshots.AsNoTracking()
                .Where(x => x.CacheKey == key)
                .Select(x => x.PayloadJson)
                .FirstOrDefaultAsync();
            return int.TryParse(raw, out var day) && day >= MinDay && day <= MaxDay ? day : DefaultDay;
        }
        catch
        {
            return DefaultDay;
        }
    }

    public async Task<bool> SaveAsync(int schoolId, int day)
    {
        if (schoolId <= 0)
            return false;
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var key = Key(schoolId);
            var row = await db.ApiSnapshots.FindAsync([key]);
            if (row is null)
            {
                db.ApiSnapshots.Add(new CachedApiSnapshot
                {
                    CacheKey = key,
                    PayloadJson = Clamp(day).ToString(),
                    PulledUtc = DateTime.UtcNow
                });
            }
            else
            {
                row.PayloadJson = Clamp(day).ToString();
                row.PulledUtc = DateTime.UtcNow;
            }
            await db.SaveChangesAsync();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>End date for the month of <paramref name="month"/>: the end day, or the last day of a shorter month.</summary>
    public static DateTime EndDate(DateTime month, int endDay) =>
        new(month.Year, month.Month, Math.Min(Clamp(endDay), DateTime.DaysInMonth(month.Year, month.Month)));

    /// <summary>Default End Date of a new row: the institution end day of the current month (next month when that day has passed).</summary>
    public static DateTime DefaultEnd(int endDay)
    {
        var end = EndDate(DateTime.Today, endDay);
        return end < DateTime.Today ? EndDate(DateTime.Today.AddMonths(1), endDay) : end;
    }

    /// <summary>Digits in the page language (Bangla digits for bn), for button texts such as 1-7.</summary>
    public static string Digits(int value, bool bengali)
    {
        var text = value.ToString();
        if (!bengali)
            return text;
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] is >= '0' and <= '9')
                chars[i] = (char)('\u09E6' + (chars[i] - '0'));
        }
        return new string(chars);
    }
}