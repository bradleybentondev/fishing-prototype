using FishingGame.Core.Fish;
using FishingGame.Core.World;

namespace FishingGame.Core.Tests;

public class ChumTests
{
    private static FishDefinition Fish(string id, Rarity rarity) => new()
    {
        FormatVersion = 1, Id = id, Name = id, Rarity = rarity, BaseWeight = 10,
        Seasons = [Season.Summer], Waters = [WaterType.Lake],
        MainFactors = [new(FactorKind.Bait, "worm", 2)],
        SizeCm = new SizeRange(10, 20), SellValue = 1,
    };

    private static readonly CastConditions Lake = new(Season.Summer, Tide.High, 12, Weather.Clear, WaterType.Lake, "worm");

    [Theory]
    [InlineData(Rarity.Common, Rarity.Uncommon)]
    [InlineData(Rarity.Uncommon, Rarity.Rare)]
    [InlineData(Rarity.Rare, Rarity.Legendary)]
    public void Chum_boosts_only_the_next_rarity_up(Rarity chum, Rarity boosted)
    {
        foreach (var r in Enum.GetValues<Rarity>())
        {
            var f = Fish("f", r);
            double plain = FishOdds.WeightFor(f, Lake);
            double chummed = FishOdds.WeightFor(f, Lake with { Chum = chum });
            Assert.Equal(r == boosted ? plain * FishOdds.ChumBoost : plain, chummed, 6);
        }
    }

    [Fact]
    public void Chum_never_opens_a_closed_gate()
    {
        var f = Fish("f", Rarity.Uncommon);
        Assert.Equal(0, FishOdds.WeightFor(f, Lake with { Season = Season.Winter, Chum = Rarity.Common }));
        Assert.Equal(0, FishOdds.WeightFor(f, Lake with { Water = WaterType.Pond, Chum = Rarity.Common }));
    }

    [Fact]
    public void Bites_come_faster_in_chum()
    {
        var tuning = new FishingTuning { MinWaitSeconds = 4, MaxWaitSeconds = 4 };
        double Wait(CastConditions c)
        {
            var s = new FishingSession([Fish("f", Rarity.Common)], tuning, new Random(1));
            var events = new List<FishingEvent>();
            s.Cast(0.5, c, events);
            double t = 0;
            while (t < 30)
            {
                events.Clear();
                s.Tick(0.01, false, events);
                t += 0.01;
                if (events.Any(e => e.Kind == FishingEventKind.Bite)) return t;
            }
            return double.PositiveInfinity;
        }

        double plain = Wait(Lake) - tuning.FlightSeconds;
        double chummed = Wait(Lake with { Chum = Rarity.Common }) - tuning.FlightSeconds;
        Assert.Equal(4, plain, 1);
        Assert.Equal(4 * tuning.ChumWaitFactor, chummed, 1);
    }

    [Fact]
    public void Thrown_chum_covers_its_slick_and_the_best_tier_wins()
    {
        var w = new WorldState(new Random(1));
        w.ThrowChum(Rarity.Common, WaterType.Lake, 0, 0);
        Assert.Equal(Rarity.Common, w.ConditionsAt(DateTime.UtcNow, WaterType.Lake, "worm", null, 3, 3).Chum);
        Assert.Contains(WorldEvent.Chum, w.ConditionsAt(DateTime.UtcNow, WaterType.Lake, "worm", null, 3, 3).EventSet);
        Assert.Null(w.ConditionsAt(DateTime.UtcNow, WaterType.Lake, "worm", null, 10, 0).Chum);
        Assert.Null(w.ConditionsAt(DateTime.UtcNow, WaterType.Pond, "worm", null, 0, 0).Chum);

        w.ThrowChum(Rarity.Uncommon, WaterType.Lake, 2, 0);
        Assert.Equal(Rarity.Uncommon, w.ConditionsAt(DateTime.UtcNow, WaterType.Lake, "worm", null, 1, 0).Chum);
    }

    [Fact]
    public void Chum_slicks_wear_off()
    {
        var w = new WorldState(new Random(1));
        w.ThrowChum(Rarity.Common, WaterType.Lake, 0, 0);
        w.Tick((WorldState.ChumHours - 0.1) * w.SecondsPerHour);
        Assert.Single(w.SpotEvents);
        w.Tick(0.2 * w.SecondsPerHour);
        Assert.Empty(w.SpotEvents);
    }
}
