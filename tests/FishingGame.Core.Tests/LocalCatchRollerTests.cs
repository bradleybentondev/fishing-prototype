using FishingGame.Core.Fish;

namespace FishingGame.Core.Tests;

public class LocalCatchRollerTests
{
    private static readonly FishDefinition[] Dock = Enumerable.Range(0, 10).Select(i => new FishDefinition
    {
        FormatVersion = 1, Id = $"dock_{i}", Name = $"Dock fish {i}", BaseWeight = 1,
        Seasons = [Season.Summer], Waters = [WaterType.Lake],
        TimeWindows = [new TimeWindow(6, i == 9 ? 10 : 18)],
        Rarity = i is 0 or 9 ? Rarity.Uncommon : Rarity.Common,
        MainFactors = i is 0 or 9 ? [new(FactorKind.Bait, "worm", 2)] : [],
        MinorModifiers = i is 0 or 9 ? [new(FactorKind.Weather, "rain", 3)] : [],
        Profile = new() { WaitSeconds = new(4, 8) },
        SizeCm = new(10, 20), SellValue = 1
    }).ToArray();

    private static readonly CastConditions Cast =
        new(Season.Summer, Tide.High, 12, Weather.Rain, WaterType.Lake, "worm", Chum: Rarity.Common);

    [Theory]
    [InlineData("worm", Weather.Rain, Rarity.Common, 18)]
    [InlineData("worm", Weather.Clear, Rarity.Common, 6)]
    [InlineData("fly", Weather.Rain, Rarity.Common, 9)]
    [InlineData("worm", Weather.Rain, null, 6)]
    public void Dock_rolls_preserve_weights_delay_and_size_sequence(string bait, Weather weather, Rarity? chum, int weight)
    {
        var conditions = Cast with { BaitId = bait, Weather = weather, Chum = chum };
        var tuning = new FishingTuning { BiteClues = true };
        ICatchRoller roller = new LocalCatchRoller(Dock, new Random(26));
        var expected = new Random(26);
        for (int i = 0; i < 200; i++)
        {
            // Eight ordinary fish, one boosted fish and one outside its time window.
            double pick = expected.NextDouble() * (weight + 8);
            int index = pick < weight ? 0 : 1 + (int)(pick - weight);
            var roll = roller.Roll(conditions, tuning);
            Assert.True(roll.HasValue);
            var (fish, delay) = roll.Value;
            Assert.Same(Dock[index], fish);
            Assert.Equal((4 + expected.NextDouble() * 4) * (chum is null ? 1 : .5), delay);
            Assert.Equal(FishOdds.RollSizeCm(fish, expected), roller.RollSizeCm(fish));
        }
    }

    [Fact]
    public void Chum_cannot_open_closed_water_or_season()
    {
        var roller = new LocalCatchRoller(Dock, new Random(26));
        Assert.Null(roller.Roll(Cast with { Water = WaterType.Coast }, new()));
        Assert.Null(roller.Roll(Cast with { Season = Season.Winter }, new()));
    }
}
