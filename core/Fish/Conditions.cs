namespace FishingGame.Core.Fish;

/// <summary>Real-calendar season, from one global Northern Hemisphere calendar.</summary>
public enum Season { Spring, Summer, Autumn, Winter }

public enum Weather { Clear, Cloudy, Rain, Storm, Fog }

public enum WaterType { Pond, River, Lake, Coast, Offshore }

/// <summary>Phase of the 7-day real-time tide cycle.</summary>
public enum Tide { Low, Rising, High, Falling }

/// <summary>Part of the in-game day: dawn 5-8, day 8-17, dusk 17-20, night 20-5.</summary>
public enum DayPeriod { Dawn, Day, Dusk, Night }

/// <summary>Real moon phase from UTC time.</summary>
public enum MoonPhase { New, Waxing, Full, Waning }

public enum WaterTemp { Cold, Cool, Warm }

/// <summary>What is under and around the bobber where it lands. A spot can have several.</summary>
public enum SpotFeature { Shallow, Deep, Weeds, Rocks, Mud, Sand, Cover, FastWater, RiverMouth, Surface }

/// <summary>Things happening in the world: rain that just passed, or a moving event at a place.</summary>
public enum WorldEvent { AfterRain, BirdsDiving, School, Chum }

public enum Rarity { Common, Uncommon, Rare, Legendary }

/// <summary>The things a factor can test.</summary>
public enum FactorKind { Weather, Tide, Bait, Time, Spot, WaterTemp, Moon, Event }

/// <summary>
/// Everything the host knows about one cast at the moment of the roll.
/// Season, tide and moon come from real UTC time; time of day is the in-game clock;
/// spots and spot events come from where the bobber lands.
/// </summary>
public sealed record CastConditions(
    Season Season,
    Tide Tide,
    double TimeOfDayHours,
    Weather Weather,
    WaterType Water,
    string BaitId,
    IReadOnlySet<SpotFeature>? Spots = null,
    IReadOnlySet<WorldEvent>? Events = null,
    MoonPhase Moon = MoonPhase.Waxing,
    Rarity? Chum = null)
{
    public IReadOnlySet<SpotFeature> SpotSet => Spots ?? EmptySpots;
    public IReadOnlySet<WorldEvent> EventSet => Events ?? EmptyEvents;

    public DayPeriod Period => GameCalendar.PeriodAt(TimeOfDayHours);
    public WaterTemp Temperature => WaterTemperature.For(Season, Water, SpotSet);

    private static readonly IReadOnlySet<SpotFeature> EmptySpots = new HashSet<SpotFeature>();
    private static readonly IReadOnlySet<WorldEvent> EmptyEvents = new HashSet<WorldEvent>();
}

/// <summary>
/// Water temperature from season and place. Rivers and deep water run one step colder; this is how
/// "cold water" fish can bite in spring and autumn.
/// </summary>
public static class WaterTemperature
{
    public static WaterTemp For(Season season, WaterType water, IReadOnlySet<SpotFeature> spots)
    {
        int t = season switch { Season.Summer => 2, Season.Winter => 0, _ => 1 };
        if (water == WaterType.River) t--;
        if (spots.Contains(SpotFeature.Deep)) t--;
        return (WaterTemp)Math.Clamp(t, 0, 2);
    }
}
