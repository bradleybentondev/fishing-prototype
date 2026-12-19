using FishingGame.Core.Fish;

namespace FishingGame.Core.World;

/// <summary>A live event at a place, such as birds diving on bait fish. Ends at an in-game hour count.</summary>
public sealed record SpotEvent(WorldEvent Kind, WaterType Water, float X, float Z, float Radius, double EndsAtHour,
    Rarity? ChumTier = null, ulong ByPlayer = 0)
{
    public bool Covers(float x, float z) => (x - X) * (x - X) + (z - Z) * (z - Z) <= Radius * Radius;
}

/// <summary>
/// In-game clock, weather, rain memory and spot events. Season, tide and moon come from real UTC time
/// (GameCalendar); this is the part that moves within a session. The host will own one of these per lobby.
/// </summary>
public sealed class WorldState(Random rng, double startHour = 8)
{
    /// <summary>Real seconds per in-game hour: 30 makes a 12-minute day.</summary>
    public double SecondsPerHour { get; init; } = 30;

    /// <summary>
    /// A client's copy of the host's world: the clock runs locally between syncs, but weather and
    /// spot events only change when the host says so.
    /// </summary>
    public bool IsMirror { get; init; }
    private double _mirrorAfterRainEnds;

    /// <summary>Weather is re-rolled every this many in-game hours.</summary>
    public double WeatherHours { get; init; } = 2;

    /// <summary>"After rain" lasts this many in-game hours once rain or a storm ends.</summary>
    public double AfterRainHours { get; init; } = 3;

    private double _hoursUntilWeather = 2;
    private double _hoursSinceRain = double.PositiveInfinity;
    private readonly List<SpotEvent> _spotEvents = [];

    public double TimeOfDayHours { get; private set; } = startHour;

    /// <summary>In-game hours since the session started; never wraps. Spot events end on this clock.</summary>
    public double TotalHours { get; private set; }

    public Weather Weather { get; private set; } = Weather.Clear;
    public IReadOnlyList<SpotEvent> SpotEvents => _spotEvents;

    /// <summary>Debug overrides for testing; null uses the real calendar.</summary>
    public Season? SeasonOverride { get; set; }
    public Tide? TideOverride { get; set; }
    public MoonPhase? MoonOverride { get; set; }

    /// <summary>Debug: real calendar, then spring, summer, autumn, winter, then back to the real calendar.</summary>
    public void CycleSeasonOverride() => SeasonOverride = SeasonOverride switch
    {
        null => Season.Spring, Season.Spring => Season.Summer, Season.Summer => Season.Autumn,
        Season.Autumn => Season.Winter, _ => null,
    };

    public event Action<Weather>? WeatherChanged;
    public event Action<SpotEvent>? SpotEventStarted;

    /// <summary>Raining now, or rain ended within AfterRainHours. Rivers run murky and some fish feed.</summary>
    public bool AfterRain => IsRainy(Weather) || TotalHours < AfterRainEndsAtHour;

    /// <summary>
    /// The TotalHours at which the after-rain window ends: infinity while it rains, 0 when there is no window. It is on
    /// the shared clock, so a mirror and a new host after a handoff end the window at the same moment as the old host.
    /// </summary>
    public double AfterRainEndsAtHour => IsMirror ? _mirrorAfterRainEnds
        : IsRainy(Weather) ? double.PositiveInfinity
        : double.IsFinite(_hoursSinceRain) ? TotalHours + AfterRainHours - _hoursSinceRain
        : 0;

    public void Tick(double dtSeconds)
    {
        double hours = dtSeconds / SecondsPerHour;
        TimeOfDayHours = (TimeOfDayHours + hours) % 24;
        TotalHours += hours;
        if (!IsRainy(Weather)) _hoursSinceRain += hours;

        _hoursUntilWeather -= hours;
        if (!IsMirror && _hoursUntilWeather <= 0)
        {
            _hoursUntilWeather += WeatherHours;
            SetWeather(RollWeather());
        }
        _spotEvents.RemoveAll(e => e.EndsAtHour <= TotalHours);
    }

    public void SetWeather(Weather weather)
    {
        if (weather == Weather) return;
        if (IsRainy(Weather) && !IsRainy(weather)) _hoursSinceRain = 0;
        Weather = weather;
        WeatherChanged?.Invoke(weather);
    }

    public SpotEvent StartSpotEvent(WorldEvent kind, WaterType water, float x, float z, float radius, double durationHours) =>
        AddSpotEvent(new SpotEvent(kind, water, x, z, radius, TotalHours + durationHours));

    private SpotEvent AddSpotEvent(SpotEvent e)
    {
        _spotEvents.Add(e);
        SpotEventStarted?.Invoke(e);
        return e;
    }

    /// <summary>Chum thrown by a player: a slick of this tier at a point. Shared by everyone fishing there.</summary>
    public SpotEvent ThrowChum(Rarity tier, WaterType water, float x, float z, ulong byPlayer = 0) =>
        AddSpotEvent(new SpotEvent(WorldEvent.Chum, water, x, z, ChumRadius, TotalHours + ChumHours, tier, byPlayer));

    /// <summary>Mirror only: takes the host's clock, weather and debug overrides.</summary>
    public void ApplySync(double totalHours, double timeOfDay, Weather weather, double afterRainEndsAtHour,
        Season? season, Tide? tide, MoonPhase? moon)
    {
        TotalHours = totalHours;
        TimeOfDayHours = timeOfDay;
        _mirrorAfterRainEnds = afterRainEndsAtHour;
        SeasonOverride = season;
        TideOverride = tide;
        MoonOverride = moon;
        if (weather != Weather) { Weather = weather; WeatherChanged?.Invoke(weather); }
        _spotEvents.RemoveAll(e => e.EndsAtHour <= TotalHours);
    }

    /// <summary>
    /// Mirror only: adds a spot event the host started. An identical event already here is not added again (a rejoin or
    /// a new host sends every live event once more). Returns whether the event is new.
    /// </summary>
    public bool ApplySpotEvent(SpotEvent e)
    {
        if (e.EndsAtHour <= TotalHours || _spotEvents.Contains(e)) return false;
        AddSpotEvent(e);
        return true;
    }

    /// <summary>
    /// Host handoff: sets the clock, weather, rain memory, debug overrides and live spot events exactly, as the new
    /// host copies them from the world it had been mirroring. The after-rain window keeps its original end
    /// (afterRainEndsAtHour, on the same clock as totalHours; 0 for none). Raises no events, because nobody is listening yet and
    /// a replayed chum slick must not look like a new throw. Works on a host's world and on a mirror.
    /// </summary>
    public void Restore(double totalHours, double timeOfDay, Weather weather, double afterRainEndsAtHour,
        Season? season, Tide? tide, MoonPhase? moon, IEnumerable<SpotEvent> spotEvents)
    {
        TotalHours = Math.Max(0, totalHours);
        TimeOfDayHours = ((timeOfDay % 24) + 24) % 24;
        Weather = weather;
        _mirrorAfterRainEnds = afterRainEndsAtHour;
        // Hours since rain that make the window end at the same hour as before: AfterRainHours - (hours left).
        _hoursSinceRain = !IsRainy(weather) && double.IsFinite(afterRainEndsAtHour) && afterRainEndsAtHour > TotalHours
            ? AfterRainHours - (afterRainEndsAtHour - TotalHours)
            : double.PositiveInfinity;
        _hoursUntilWeather = WeatherHours;
        SeasonOverride = season;
        TideOverride = tide;
        MoonOverride = moon;
        _spotEvents.Clear();
        foreach (var e in spotEvents) if (e.EndsAtHour > TotalHours) _spotEvents.Add(e);
    }

    /// <summary>Chum slick radius in meters and how long it lasts in in-game hours.</summary>
    public const float ChumRadius = 6;
    public const double ChumHours = 3;

    public void AdvanceHours(double hours) => TimeOfDayHours = ((TimeOfDayHours + hours) % 24 + 24) % 24;

    public Season SeasonAt(DateTime utc) => SeasonOverride ?? GameCalendar.SeasonAt(utc);
    public Tide TideAt(DateTime utc) => TideOverride ?? GameCalendar.TideAt(utc);
    public MoonPhase MoonAt(DateTime utc) => MoonOverride ?? GameCalendar.MoonAt(utc);

    /// <summary>Everything a cast landing at (x, z) in this water, on these spots, with this bait would see.</summary>
    public CastConditions ConditionsAt(DateTime utc, WaterType water, string baitId,
        IReadOnlySet<SpotFeature>? spots = null, float x = 0, float z = 0)
    {
        var events = new HashSet<WorldEvent>();
        if (AfterRain) events.Add(WorldEvent.AfterRain);
        Rarity? chum = null;
        foreach (var e in _spotEvents)
        {
            if (e.Water != water || !e.Covers(x, z)) continue;
            events.Add(e.Kind);
            if (e.ChumTier is { } tier && (chum is null || tier > chum)) chum = tier;
        }
        return new(SeasonAt(utc), TideAt(utc), TimeOfDayHours, Weather, water, baitId, spots, events, MoonAt(utc), chum);
    }

    private static bool IsRainy(Weather w) => w is Weather.Rain or Weather.Storm;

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
