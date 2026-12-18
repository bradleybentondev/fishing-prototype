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

    private static DateTime ToUtc(DateTime t) =>
        t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : DateTime.SpecifyKind(t, DateTimeKind.Utc);
}
