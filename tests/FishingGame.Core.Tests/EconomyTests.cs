using FishingGame.Core.Fish;
using FishingGame.Core.Progression;

namespace FishingGame.Core.Tests;

/// <summary>
/// Pacing checks on the shipped roster and prices, so a price or sell-value change can't quietly
/// make the shop trivial or the climb a grind. Numbers are first guesses; tune them after playtests.
/// </summary>
public class EconomyTests
{
    private static readonly IReadOnlyList<FishDefinition> Roster =
        Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "data", "fish"), "*.json")
            .Select(f => FishLoader.Load(File.ReadAllText(f), f).Fish!)
            .ToList();

    /// <summary>Average sale price of a common fish at a middle size.</summary>
    private static double AverageCommonSale =>
        Roster.Where(f => f.Rarity == Rarity.Common)
              .Average(f => Shop.SalePrice(f, (f.SizeCm.Min + f.SizeCm.Max) / 2));

    [Fact]
    public void The_first_bait_pack_takes_a_few_commons()
    {
        double catches = Shop.Prices.Where(p => !Shop.IsLure(p.Key)).Min(p => p.Value) / AverageCommonSale;
        Assert.InRange(catches, 0.5, 3);
    }

    [Fact]
    public void The_large_lure_is_a_long_term_goal()
    {
        double catches = Shop.Prices["large_lure"] / AverageCommonSale;
        Assert.InRange(catches, 15, 60);
    }

    public static TheoryData<string> RareFish()
    {
        var data = new TheoryData<string>();
        foreach (var f in Roster.Where(f => f.Rarity == Rarity.Rare)) data.Add(f.Id);
        return data;
    }

    /// <summary>
    /// In every season and water a rare fish lives in, with no special conditions, uncommon chum must make it
    /// noticeably more likely but must not make it the usual catch. Waters with only rares are skipped.
    /// </summary>
    [Theory]
    [MemberData(nameof(RareFish))]
    public void Uncommon_chum_helps_rares_without_making_them_common(string id)
    {
        var rare = Roster.Single(f => f.Id == id);
        foreach (var season in rare.Seasons)
        foreach (var water in rare.Waters)
        {
            var c = new CastConditions(season, Tide.High, 12, Weather.Clear, water, Shop.FreeBait);
            // Where only rares live (offshore), chum boosts everyone equally: it speeds bites but can't shift odds.
            if (Roster.Where(f => f.Seasons.Contains(season) && f.Waters.Contains(water)).All(f => f.Rarity == Rarity.Rare)) continue;
            double Chance(CastConditions cc) => FishOdds.Chances(Roster, cc).Where(x => x.Fish.Id == id).Sum(x => x.Chance);
            double plain = Chance(c), chummed = Chance(c with { Chum = Rarity.Uncommon });
            Assert.True(chummed >= plain * 1.5, $"{id} in {water}/{season}: {plain:P1} -> {chummed:P1}");
            Assert.True(chummed <= 0.6, $"{id} in {water}/{season}: chum makes it {chummed:P1}");
        }
    }
}
