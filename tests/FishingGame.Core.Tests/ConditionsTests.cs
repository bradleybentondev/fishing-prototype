using FishingGame.Core.Fish;
using FishingGame.Core.World;

namespace FishingGame.Core.Tests;

public class ConditionsTests
{
    private static CastConditions At(double hour = 12, WaterType water = WaterType.Lake, Season season = Season.Summer,
        SpotFeature[]? spots = null, WorldEvent[]? events = null, MoonPhase moon = MoonPhase.Waxing, string bait = "worm") =>
        new(season, Tide.High, hour, Weather.Clear, water, bait, spots?.ToHashSet(), events?.ToHashSet(), moon);

    [Theory]
    [InlineData(4.9, DayPeriod.Night)]
    [InlineData(5, DayPeriod.Dawn)]
    [InlineData(8, DayPeriod.Day)]
    [InlineData(17, DayPeriod.Dusk)]
    [InlineData(20, DayPeriod.Night)]
    public void Day_periods(double hour, DayPeriod expected) => Assert.Equal(expected, GameCalendar.PeriodAt(hour));

    [Fact]
    public void Alternatives_match_any_value()
    {
        var f = new Factor(FactorKind.Time, "dawn|dusk", 3);
        Assert.True(f.Matches(At(6)));
        Assert.True(f.Matches(At(18)));
        Assert.False(f.Matches(At(12)));
    }

    [Fact]
    public void Spot_factor_reads_the_landing_spot()
    {
        var f = new Factor(FactorKind.Spot, "fast_water", 3);
        Assert.True(f.Matches(At(spots: [SpotFeature.FastWater, SpotFeature.Rocks])));
        Assert.False(f.Matches(At()));
    }

    [Theory]
    [InlineData(Season.Summer, WaterType.Pond, false, WaterTemp.Warm)]
    [InlineData(Season.Spring, WaterType.Lake, false, WaterTemp.Cool)]
    [InlineData(Season.Spring, WaterType.River, false, WaterTemp.Cold)]
    [InlineData(Season.Spring, WaterType.Lake, true, WaterTemp.Cold)]
    [InlineData(Season.Winter, WaterType.Coast, false, WaterTemp.Cold)]
    [InlineData(Season.Summer, WaterType.River, true, WaterTemp.Cold)]
    public void Water_temperature(Season season, WaterType water, bool deep, WaterTemp expected) =>
        Assert.Equal(expected, At(season: season, water: water, spots: deep ? [SpotFeature.Deep] : null).Temperature);

    [Fact]
    public void Moon_and_event_factors()
    {
        Assert.True(new Factor(FactorKind.Moon, "new", 3).Matches(At(moon: MoonPhase.New)));
        Assert.False(new Factor(FactorKind.Moon, "new", 3).Matches(At(moon: MoonPhase.Full)));
        Assert.True(new Factor(FactorKind.Event, "after_rain", 3).Matches(At(events: [WorldEvent.AfterRain])));
    }

    [Theory]
    [InlineData(2000, 1, 6, MoonPhase.New)]
    [InlineData(2000, 1, 21, MoonPhase.Full)]
    [InlineData(2026, 12, 9, MoonPhase.New)]
    [InlineData(2026, 12, 24, MoonPhase.Full)]
    public void Moon_phase_follows_the_real_moon(int y, int m, int d, MoonPhase expected) =>
        Assert.Equal(expected, GameCalendar.MoonAt(new DateTime(y, m, d, 12, 0, 0, DateTimeKind.Utc)));

    [Fact]
    public void After_rain_lasts_three_hours_once_rain_stops()
    {
        var w = new WorldState(new Random(1)) { SecondsPerHour = 1, WeatherHours = 1000 };
        Assert.False(w.AfterRain);
        w.SetWeather(Weather.Rain);
        Assert.True(w.AfterRain);
        w.SetWeather(Weather.Clear);
        w.Tick(2.5);
        Assert.True(w.AfterRain);
        w.Tick(1);
        Assert.False(w.AfterRain);
    }

    [Fact]
    public void Spot_events_cover_their_area_and_expire()
    {
        var w = new WorldState(new Random(1)) { SecondsPerHour = 1, WeatherHours = 1000 };
        w.StartSpotEvent(WorldEvent.BirdsDiving, WaterType.Coast, 10, 10, 4, durationHours: 2);
        Assert.Contains(WorldEvent.BirdsDiving, w.ConditionsAt(DateTime.UtcNow, WaterType.Coast, "worm", null, 12, 11).EventSet);
        Assert.DoesNotContain(WorldEvent.BirdsDiving, w.ConditionsAt(DateTime.UtcNow, WaterType.Coast, "worm", null, 20, 20).EventSet);
        Assert.DoesNotContain(WorldEvent.BirdsDiving, w.ConditionsAt(DateTime.UtcNow, WaterType.Offshore, "worm", null, 10, 10).EventSet);
        w.Tick(2.1);
        Assert.Empty(w.SpotEvents);
    }

    [Fact]
    public void Names_round_trip_through_the_parser()
    {
        Assert.Equal("fast_water", FactorValues.Name(SpotFeature.FastWater));
        Assert.Equal("birds_diving", FactorValues.Name(WorldEvent.BirdsDiving));
        foreach (var f in Enum.GetValues<SpotFeature>())
            Assert.True(FactorValues.TryParse<SpotFeature>(FactorValues.Name(f), out var back) && back == f, f.ToString());
        foreach (var e in Enum.GetValues<WorldEvent>())
            Assert.True(FactorValues.TryParse<WorldEvent>(FactorValues.Name(e), out var back) && back == e, e.ToString());
    }
}
