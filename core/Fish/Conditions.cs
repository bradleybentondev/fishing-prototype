namespace FishingGame.Core.Fish;

/// <summary>Real-calendar season, from one global Northern Hemisphere calendar.</summary>
public enum Season { Spring, Summer, Autumn, Winter }

public enum Weather { Clear, Cloudy, Rain, Storm, Fog }

public enum WaterType { Pond, River, Lake, Ocean }

/// <summary>Phase of the 7-day real-time tide cycle.</summary>
public enum Tide { Low, Rising, High, Falling }

/// <summary>The things a factor can test.</summary>
public enum FactorKind { Weather, Tide, Bait }

/// <summary>
/// Everything the host knows about one cast at the moment of the roll.
/// Season and tide come from real UTC time; time of day is the in-game clock.
/// </summary>
public sealed record CastConditions(
    Season Season,
    Tide Tide,
    double TimeOfDayHours,
    Weather Weather,
    WaterType Water,
    string BaitId)
{
    public static CastConditions At(DateTime utcNow, double timeOfDayHours, Weather weather, WaterType water, string baitId) =>
        new(GameCalendar.SeasonAt(utcNow), GameCalendar.TideAt(utcNow), timeOfDayHours, weather, water, baitId);
}
