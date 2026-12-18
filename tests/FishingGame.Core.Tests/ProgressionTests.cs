using FishingGame.Core.Fish;
using FishingGame.Core.Progression;

namespace FishingGame.Core.Tests;

public class ProgressionTests
{
    private static FishDefinition Fish(string id, Rarity rarity = Rarity.Common, int sellValue = 10, double min = 10, double max = 30) => new()
    {
        FormatVersion = 1, Id = id, Name = id, Rarity = rarity, BaseWeight = 10,
        Seasons = [Season.Summer], Waters = [WaterType.Lake],
        MainFactors = [new(FactorKind.Bait, "worm", 2)],
        SizeCm = new SizeRange(min, max), SellValue = sellValue,
    };

    private static readonly FishDefinition Perch = Fish("perch");
    private static readonly FishDefinition Bass = Fish("bass", Rarity.Uncommon, 20);
    private static readonly FishDefinition Pike = Fish("pike", Rarity.Rare, 50);

    private static PlayerProgress NewProgress(int coins = 0) =>
        new(new PlayerProfile { Coins = coins }, [Perch, Bass, Pike]);

    [Theory]
    [InlineData(10, 8)]
    [InlineData(20, 11)]
    [InlineData(30, 14)]
    [InlineData(99, 14)]
    public void Sale_price_scales_with_size(double sizeCm, int coins) =>
        Assert.Equal(coins, Shop.SalePrice(Perch, sizeCm));

    [Fact]
    public void Tiny_fish_still_sell_for_a_coin() =>
        Assert.Equal(1, Shop.SalePrice(Fish("g", sellValue: 1), 10));

    [Fact]
    public void Catches_fill_the_bucket_and_the_journal()
    {
        var p = NewProgress();
        var day = new DateTime(2026, 12, 18, 0, 0, 0, DateTimeKind.Utc);
        Assert.True(p.RecordCatch(Perch, 15, day));
        Assert.True(p.RecordCatch(Perch, 25, day.AddDays(1)));

        var entry = p.Profile.Journal["perch"];
        Assert.Equal(2, entry.Count);
        Assert.Equal(25, entry.BiggestCm);
        Assert.Equal(day, entry.FirstCaughtUtc);
        Assert.Equal(2, p.Profile.Bucket.Count);
    }

    [Fact]
    public void A_full_bucket_still_counts_in_the_journal()
    {
        var p = NewProgress();
        for (int i = 0; i < Shop.BucketCapacity; i++) Assert.True(p.RecordCatch(Perch, 15, DateTime.UtcNow));
        Assert.True(p.BucketFull);
        Assert.False(p.RecordCatch(Pike, 60, DateTime.UtcNow));
        Assert.Equal(Shop.BucketCapacity, p.Profile.Bucket.Count);
        Assert.Equal(1, p.Profile.Journal["pike"].Count);
    }

    [Fact]
    public void Selling_pays_and_empties_the_bucket()
    {
        var p = NewProgress();
        p.RecordCatch(Perch, 10, DateTime.UtcNow); // 8
        p.RecordCatch(Perch, 30, DateTime.UtcNow); // 14
        Assert.Equal(22, p.BucketValue);
        Assert.Equal(8, p.Sell(0));
        Assert.Equal(0, p.Sell(5));
        Assert.Equal(14, p.SellAll());
        Assert.Equal(22, p.Profile.Coins);
        Assert.Empty(p.Profile.Bucket);
        Assert.Equal(0, p.SellAll());
    }

    [Fact]
    public void Releasing_frees_a_slot_for_nothing()
    {
        var p = NewProgress();
        p.RecordCatch(Perch, 10, DateTime.UtcNow);
        Assert.True(p.Release(0));
        Assert.False(p.Release(0));
        Assert.Equal(0, p.Profile.Coins);
    }

    [Fact]
    public void Buying_bait_takes_coins_and_adds_a_pack()
    {
        var p = NewProgress(coins: 20);
        Assert.Equal(BuyResult.Bought, p.Buy("minnow"));
        Assert.Equal(20 - Shop.Prices["minnow"], p.Profile.Coins);
        Assert.Equal(Shop.BaitPackSize, p.Profile.BaitCount("minnow"));
        Assert.Equal(BuyResult.NotEnoughCoins, p.Buy("minnow"));
        Assert.Equal(BuyResult.NotForSale, p.Buy("worm"));
        Assert.Equal(BuyResult.UnknownItem, p.Buy("dynamite"));
    }

    [Fact]
    public void Lures_are_bought_once()
    {
        var p = NewProgress(coins: 500);
        Assert.False(p.HasBait("small_lure"));
        Assert.Equal(BuyResult.Bought, p.Buy("small_lure"));
        Assert.Equal(BuyResult.AlreadyOwned, p.Buy("small_lure"));
        Assert.Equal(500 - Shop.Prices["small_lure"], p.Profile.Coins);
        p.OnHooked("small_lure");
        Assert.True(p.HasBait("small_lure"));
    }

    [Fact]
    public void Bait_is_used_up_on_the_hook_and_worms_never_run_out()
    {
        var p = NewProgress(coins: 100);
        p.Buy("cricket");
        for (int i = 0; i < Shop.BaitPackSize; i++)
        {
            Assert.True(p.HasBait("cricket"));
            p.OnHooked("cricket");
        }
        Assert.False(p.HasBait("cricket"));
        Assert.DoesNotContain("cricket", p.Profile.Bait.Keys);
        p.OnHooked("cricket"); // already out: no negative counts
        Assert.Equal(0, p.Profile.BaitCount("cricket"));

        for (int i = 0; i < 50; i++) p.OnHooked("worm");
        Assert.True(p.HasBait("worm"));
    }

    [Fact]
    public void Every_shipped_bait_except_worms_has_a_price() =>
        Assert.Equal(Baits.All.Where(b => b != Shop.FreeBait).Order(), Shop.Prices.Keys.Order());

    [Fact]
    public void Grinding_follows_the_recipe_and_uses_the_cheapest_fish()
    {
        var p = NewProgress();
        p.RecordCatch(Perch, 30, DateTime.UtcNow);
        p.RecordCatch(Perch, 10, DateTime.UtcNow);
        Assert.False(p.CanGrind(Rarity.Common));
        p.RecordCatch(Perch, 12, DateTime.UtcNow);
        p.RecordCatch(Perch, 11, DateTime.UtcNow);
        p.RecordCatch(Bass, 20, DateTime.UtcNow);

        Assert.True(p.Grind(Rarity.Common));
        Assert.Equal(1, p.Profile.ChumCount(Rarity.Common));
        Assert.Equal(2, p.Profile.Bucket.Count);
        Assert.Contains(p.Profile.Bucket, b => b.FishId == "perch" && b.SizeCm == 30); // the big one is kept to sell
        Assert.False(p.Grind(Rarity.Uncommon)); // needs 2
        Assert.False(p.Grind(Rarity.Legendary));
    }

    [Fact]
    public void One_rare_makes_one_rare_chum_and_chum_is_spent_when_thrown()
    {
        var p = NewProgress();
        p.RecordCatch(Pike, 60, DateTime.UtcNow);
        Assert.True(p.Grind(Rarity.Rare));
        Assert.True(p.UseChum(Rarity.Rare));
        Assert.False(p.UseChum(Rarity.Rare));
        Assert.Empty(p.Profile.Chum);
    }
}
