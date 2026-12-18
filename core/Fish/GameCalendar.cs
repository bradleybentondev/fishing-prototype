namespace FishingGame.Core.Fish;

/// <summary>
/// One global calendar, so every player in the world shares the same answers.
/// Seasons are meteorological Northern Hemisphere seasons; the tide runs a 7-day cycle from the Unix epoch.
/// </summary>
public static class GameCalendar
{
    public const double TideCycleDays = 7.0;

    public static Season SeasonAt(DateTime utc) => ToUtc(utc).Month switch
    {
        3 or 4 or 5 => Season.Spring,
        6 or 7 or 8 => Season.Summer,
        9 or 10 or 11 => Season.Autumn,
        _ => Season.Winter,
    };

    /// <summary>Each tide phase lasts a quarter of the cycle (42 hours).</summary>
    public static Tide TideAt(DateTime utc)
    {
        double days = (ToUtc(utc) - DateTime.UnixEpoch).TotalDays;
        double phase = ((days % TideCycleDays) + TideCycleDays) % TideCycleDays / TideCycleDays;
        return (int)(phase * 4) switch
        {
            0 => Tide.Low,
            1 => Tide.Rising,
            2 => Tide.High,
            _ => Tide.Falling,
        };
    }

    /// <summary>Synodic month, and a known new moon (2000-01-06 18:14 UTC).</summary>
    public const double LunarCycleDays = 29.530588853;
    private static readonly DateTime KnownNewMoon = new(2000, 1, 6, 18, 14, 0, DateTimeKind.Utc);

    /// <summary>New and full each last about a quarter of the cycle, centered on the true phase.</summary>
    public static MoonPhase MoonAt(DateTime utc)
    {
        double age = ((ToUtc(utc) - KnownNewMoon).TotalDays % LunarCycleDays + LunarCycleDays) % LunarCycleDays;
        double q = LunarCycleDays / 8;
        if (age < q || age >= LunarCycleDays - q) return MoonPhase.New;
        if (age < LunarCycleDays / 2 - q) return MoonPhase.Waxing;
        if (age < LunarCycleDays / 2 + q) return MoonPhase.Full;
        return MoonPhase.Waning;
    }

    public static DayPeriod PeriodAt(double hour)
    {
        hour = (hour % 24 + 24) % 24;
        return hour switch
        {
            >= 5 and < 8 => DayPeriod.Dawn,
            >= 8 and < 17 => DayPeriod.Day,
            >= 17 and < 20 => DayPeriod.Dusk,
            _ => DayPeriod.Night,
        };
    }

    private static DateTime ToUtc(DateTime t) =>
        t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : DateTime.SpecifyKind(t, DateTimeKind.Utc);
}
