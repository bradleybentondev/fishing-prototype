using FishingGame.Core.Fish;

namespace FishingGame.Core.Tests;

/// <summary>
/// Design rules for the shipped roster as a whole, so adding a fish can't quietly break them.
/// </summary>
public class RosterDesignTests
{
    private static readonly IReadOnlyList<FishDefinition> Roster =
        Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "data", "fish"), "*.json")
            .Select(f => FishLoader.Load(File.ReadAllText(f), f).Fish!)
            .ToList();

    private static bool BitesSometime(FishDefinition f, Season s, WaterType w) =>
        f.Seasons.Contains(s) && f.Waters.Contains(w);

    public static TheoryData<Season, WaterType> EverySeasonAndWater()
    {
        var data = new TheoryData<Season, WaterType>();
        foreach (var s in Enum.GetValues<Season>())
            foreach (var w in Enum.GetValues<WaterType>())
                data.Add(s, w);
        return data;
    }

    /// <summary>
    /// Gaps in the launch roster from the Fish roster sheet, pinned so they stay visible and no new gap slips in.
    /// Fill one by adding fish, then delete its line here.
    /// </summary>
    private static readonly Dictionary<(Season, WaterType), int> KnownGaps = new()
    {
        [(Season.Winter, WaterType.River)] = 0,
        [(Season.Winter, WaterType.Coast)] = 1,
        [(Season.Spring, WaterType.Offshore)] = 0,
        [(Season.Autumn, WaterType.Offshore)] = 1,
        [(Season.Winter, WaterType.Offshore)] = 0,
    };

    /// <summary>Seasons lock content for months, so a water should never be dead or a one-fish pool.</summary>
    [Theory]
    [MemberData(nameof(EverySeasonAndWater))]
    public void Every_water_has_at_least_two_fish_every_season_except_known_gaps(Season season, WaterType water)
    {
        var fish = Roster.Where(f => BitesSometime(f, season, water)).Select(f => f.Id).ToList();
        if (KnownGaps.TryGetValue((season, water), out var known))
            Assert.True(fish.Count >= known, $"{water} in {season} lost fish: {string.Join(", ", fish)}");
        else
            Assert.True(fish.Count >= 2, $"{water} in {season}: {string.Join(", ", fish)}");
    }

    /// <summary>Players spawn facing the lake: something must bite there at every daytime hour of every season.</summary>
    [Theory]
    [InlineData(Season.Spring)]
    [InlineData(Season.Summer)]
    [InlineData(Season.Autumn)]
    [InlineData(Season.Winter)]
    public void Lake_always_has_a_daytime_bite(Season season)
    {
        for (double hour = 8; hour < 18; hour += 0.5)
        {
            var c = new CastConditions(season, Tide.Low, hour, Weather.Clear, WaterType.Lake, "worm");
            Assert.True(Roster.Any(f => FishOdds.CanBite(f, c)), $"nothing bites in the lake at {hour} in {season}");
        }
    }

    /// <summary>
    /// Investigation only works if fish that share a water and season can be told apart by their main factors.
    /// </summary>
    [Fact]
    public void Fish_sharing_a_water_and_season_have_different_main_factors()
    {
        static string Key(FishDefinition f) =>
            string.Join("|", f.MainFactors.Select(m => $"{m.Kind}:{m.Is}:{(m.Multiplier > 1 ? "+" : "-")}").Order());

        foreach (var s in Enum.GetValues<Season>())
            foreach (var w in Enum.GetValues<WaterType>())
            {
                var clashes = Roster.Where(f => BitesSometime(f, s, w))
                    .GroupBy(Key).Where(g => g.Count() > 1)
                    .Select(g => string.Join(" & ", g.Select(f => f.Id)));
                Assert.True(!clashes.Any(), $"{w} in {s}: {string.Join("; ", clashes)}");
            }
    }

    [Fact]
    public void Every_bait_in_the_data_is_a_known_bait()
    {
        var unknown = Roster.SelectMany(f => f.MainFactors.Concat(f.MinorModifiers).Select(m => (f.Id, m)))
            .Where(x => x.m.Kind == FactorKind.Bait && FactorValues.Alternatives(x.m.Is).Any(b => !Baits.All.Contains(b)))
            .Select(x => $"{x.Id}: {x.m.Is}");
        Assert.Empty(unknown);
    }

    [Fact]
    public void Every_bait_is_the_main_factor_for_some_fish() =>
        Assert.All(Baits.All, bait =>
            Assert.Contains(Roster, f => f.MainFactors.Any(m => m.Kind == FactorKind.Bait && FactorValues.Alternatives(m.Is).Contains(bait) && m.Multiplier > 1)));

    [Fact]
    public void Launch_roster_matches_the_sheet()
    {
        Assert.Equal(31, Roster.Count);
        Assert.Equal(10, Roster.Count(f => f.Rarity == Rarity.Common));
        Assert.Equal(13, Roster.Count(f => f.Rarity == Rarity.Uncommon));
        Assert.Equal(8, Roster.Count(f => f.Rarity == Rarity.Rare));
    }

    /// <summary>A rare fish must be catchable at all: with every main factor met it should beat an unboosted common fish.</summary>
    [Fact]
    public void Rare_fish_win_when_all_their_factors_line_up()
    {
        double common = Roster.Where(f => f.Rarity == Rarity.Common).Max(f => f.BaseWeight);
        foreach (var f in Roster.Where(f => f.Rarity == Rarity.Rare))
        {
            double full = f.MainFactors.Aggregate(f.BaseWeight, (w, m) => w * m.Multiplier);
            Assert.True(full > common, $"{f.Id}: {full:0.#} with every factor vs {common} for a plain common fish");
        }
    }
}
