using FishingGame.Core.Fish;

namespace FishingGame.Core.Tests;

public class FishOddsTests
{
    private static FishDefinition Fish(string id, double baseWeight, params Factor[] main) => new()
    {
        FormatVersion = 1,
        Id = id,
        Name = id,
        BaseWeight = baseWeight,
        Seasons = [Season.Summer],
        TimeWindows = [new TimeWindow(6, 18)],
        Waters = [WaterType.Lake],
        MainFactors = main,
        SizeCm = new SizeRange(10, 20),
        SellValue = 1,
    };

    private static readonly CastConditions SunnyLake =
        new(Season.Summer, Tide.High, 12, Weather.Clear, WaterType.Lake, "worm");

    [Fact]
    public void Closed_gates_mean_zero_weight()
    {
        var f = Fish("a", 10, new(FactorKind.Weather, "rain", 3), new(FactorKind.Bait, "worm", 2));
        Assert.Equal(0, FishOdds.WeightFor(f, SunnyLake with { Season = Season.Winter }));
        Assert.Equal(0, FishOdds.WeightFor(f, SunnyLake with { Water = WaterType.Ocean }));
        Assert.Equal(0, FishOdds.WeightFor(f, SunnyLake with { TimeOfDayHours = 22 }));
    }

    [Fact]
    public void Matching_factors_multiply_the_base_weight()
    {
        var f = Fish("a", 10, new(FactorKind.Weather, "rain", 3), new(FactorKind.Bait, "worm", 2));
        Assert.Equal(20, FishOdds.WeightFor(f, SunnyLake), 6);
        Assert.Equal(60, FishOdds.WeightFor(f, SunnyLake with { Weather = Weather.Rain }), 6);
    }

    [Fact]
    public void Chances_sum_to_one()
    {
        var roster = new[]
        {
            Fish("a", 10, new(FactorKind.Weather, "clear", 2), new(FactorKind.Bait, "worm", 2)),
            Fish("b", 30, new(FactorKind.Weather, "rain", 3), new(FactorKind.Bait, "minnow", 2)),
        };
        var chances = FishOdds.Chances(roster, SunnyLake);
        Assert.Equal(1.0, chances.Sum(c => c.Chance), 9);
        Assert.Equal(40.0 / 70.0, chances.Single(c => c.Fish.Id == "a").Chance, 9);
    }

    [Fact]
    public void Roll_matches_chances_over_many_casts()
    {
        var roster = new[]
        {
            Fish("a", 10, new(FactorKind.Weather, "clear", 2), new(FactorKind.Bait, "worm", 2)),
            Fish("b", 30, new(FactorKind.Weather, "rain", 3), new(FactorKind.Bait, "minnow", 2)),
        };
        var rng = new Random(1234);
        int a = 0;
        const int casts = 20_000;
        for (int i = 0; i < casts; i++) if (FishOdds.Roll(roster, SunnyLake, rng)!.Id == "a") a++;
        Assert.InRange(a / (double)casts, 40.0 / 70.0 - 0.02, 40.0 / 70.0 + 0.02);
    }

    [Fact]
    public void Roll_returns_null_when_nothing_can_bite()
    {
        var roster = new[] { Fish("a", 10, new(FactorKind.Weather, "clear", 2), new(FactorKind.Bait, "worm", 2)) };
        Assert.Null(FishOdds.Roll(roster, SunnyLake with { Season = Season.Winter }, new Random(1)));
    }

    [Fact]
    public void Size_stays_in_range()
    {
        var f = Fish("a", 10, new(FactorKind.Weather, "clear", 2), new(FactorKind.Bait, "worm", 2));
        var rng = new Random(7);
        for (int i = 0; i < 1000; i++) Assert.InRange(FishOdds.RollSizeCm(f, rng), 10, 20);
    }
}
