using FishingGame.Core.Fish;

namespace FishingGame.Core.World;

/// <summary>
/// In-game clock and weather. Season and tide come from real UTC time (GameCalendar); this is the part
/// that moves within a session. The host will own one of these per lobby.
/// </summary>
public sealed class WorldState(Random rng, double startHour = 8)
{
    /// <summary>Real seconds per in-game hour: 30 makes a 12-minute day.</summary>
    public double SecondsPerHour { get; init; } = 30;

    /// <summary>Weather is re-rolled every this many in-game hours.</summary>
    public double WeatherHours { get; init; } = 2;

    private double _hoursUntilWeather = 2;

    public double TimeOfDayHours { get; private set; } = startHour;
    public Weather Weather { get; private set; } = Weather.Clear;

    /// <summary>Debug overrides for testing; null uses the real calendar.</summary>
    public Season? SeasonOverride { get; set; }
    public Tide? TideOverride { get; set; }

    public event Action<Weather>? WeatherChanged;

    public void Tick(double dtSeconds)
    {
        double hours = dtSeconds / SecondsPerHour;
        TimeOfDayHours = (TimeOfDayHours + hours) % 24;
        _hoursUntilWeather -= hours;
        if (_hoursUntilWeather <= 0)
        {
            _hoursUntilWeather += WeatherHours;
            SetWeather(RollWeather());
        }
    }

    public void SetWeather(Weather weather)
    {
        if (weather == Weather) return;
        Weather = weather;
        WeatherChanged?.Invoke(weather);
    }

    public void AdvanceHours(double hours) => TimeOfDayHours = ((TimeOfDayHours + hours) % 24 + 24) % 24;

    public Season SeasonAt(DateTime utc) => SeasonOverride ?? GameCalendar.SeasonAt(utc);
    public Tide TideAt(DateTime utc) => TideOverride ?? GameCalendar.TideAt(utc);

    public CastConditions ConditionsAt(DateTime utc, WaterType water, string baitId) =>
        new(SeasonAt(utc), TideAt(utc), TimeOfDayHours, Weather, water, baitId);

    /// <summary>Clear 40%, cloudy 25%, rain 18%, fog 10%, storm 7%.</summary>
    private Weather RollWeather()
    {
        double r = rng.NextDouble();
        return r switch
        {
            < 0.40 => Weather.Clear,
            < 0.65 => Weather.Cloudy,
            < 0.83 => Weather.Rain,
            < 0.93 => Weather.Fog,
            _ => Weather.Storm,
        };
    }

    public static string FormatTime(double hours)
    {
        int h = (int)hours % 24;
        int m = (int)((hours - Math.Floor(hours)) * 60);
        return $"{h:00}:{m:00}";
    }
}
