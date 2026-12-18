using FishingGame.Core.Fish;
using FishingGame.Core.World;

namespace FishingGame.Core.Tests;

public class WorldStateTests
{
    [Fact]
    public void Clock_advances_and_wraps_at_midnight()
    {
        var w = new WorldState(new Random(1), startHour: 23) { SecondsPerHour = 30 };
        w.Tick(60);
        Assert.Equal(1, w.TimeOfDayHours, 6);
        Assert.Equal("01:00", WorldState.FormatTime(w.TimeOfDayHours));
    }

    [Fact]
    public void Weather_changes_over_a_long_session()
    {
        var w = new WorldState(new Random(7));
        var seen = new HashSet<Weather> { w.Weather };
        w.WeatherChanged += x => seen.Add(x);
        for (int i = 0; i < 24 * 30 * 10; i++) w.Tick(1);
        Assert.True(seen.Count >= 4, $"saw {string.Join(",", seen)}");
    }

    [Fact]
    public void Overrides_replace_the_real_calendar()
    {
        var w = new WorldState(new Random(1)) { SeasonOverride = Season.Summer, TideOverride = Tide.Rising };
        var c = w.ConditionsAt(new DateTime(2026, 12, 18, 0, 0, 0, DateTimeKind.Utc), WaterType.Pond, "worm");
        Assert.Equal(Season.Summer, c.Season);
        Assert.Equal(Tide.Rising, c.Tide);
        Assert.Equal(WaterType.Pond, c.Water);
    }

    [Fact]
    public void Advance_hours_handles_negative_values() 
    {
        var w = new WorldState(new Random(1), startHour: 1);
        w.AdvanceHours(-3);
        Assert.Equal(22, w.TimeOfDayHours, 6);
    }
}
