using FishingGame.Core.Fish;

namespace FishingGame.Core.Progression;

public enum BuyResult { Bought, UnknownItem, NotForSale, AlreadyOwned, NotEnoughCoins }

/// <summary>
/// The rules for changing a profile: catching, selling, buying, bait use and chum.
/// Every change goes through here so the rules are tested once and the UI only calls them.
/// </summary>
public sealed class PlayerProgress(PlayerProfile profile, IReadOnlyList<FishDefinition> roster)
{
    private readonly Dictionary<string, FishDefinition> _byId = roster.ToDictionary(f => f.Id);

    public PlayerProfile Profile => profile;

    public FishDefinition? Fish(string id) => _byId.GetValueOrDefault(id);

    public bool BucketFull => profile.Bucket.Count >= Shop.BucketCapacity;

    /// <summary>Worms always; lures once owned; other bait while any is left.</summary>
    public bool HasBait(string baitId) =>
        baitId == Shop.FreeBait || (Shop.IsLure(baitId) ? profile.Lures.Contains(baitId) : profile.BaitCount(baitId) > 0);

    /// <summary>A fish took the bait. Consumable bait is used up; worms and lures are not.</summary>
    public void OnHooked(string baitId)
    {
        if (baitId == Shop.FreeBait || Shop.IsLure(baitId)) return;
        int left = profile.BaitCount(baitId) - 1;
        if (left > 0) profile.Bait[baitId] = left;
        else profile.Bait.Remove(baitId);
    }

    /// <summary>
    /// Records a landed fish in the journal and puts it in the bucket. Returns false when the bucket was full:
    /// the journal still counts it, but the fish goes back in the water.
    /// </summary>
    public bool RecordCatch(FishDefinition fish, double sizeCm, DateTime utc)
    {
        if (!profile.Journal.TryGetValue(fish.Id, out var entry))
            profile.Journal[fish.Id] = entry = new JournalEntry { FirstCaughtUtc = utc };
        entry.Count++;
        entry.BiggestCm = Math.Max(entry.BiggestCm, sizeCm);

        if (BucketFull) return false;
        profile.Bucket.Add(new BucketFish(fish.Id, sizeCm));
        return true;
    }

    public int PriceOf(BucketFish b) => Fish(b.FishId) is { } f ? Shop.SalePrice(f, b.SizeCm) : 0;

    public int BucketValue => profile.Bucket.Sum(PriceOf);

    /// <summary>Sells one fish from the bucket. Returns the coins earned, or 0 for a bad index.</summary>
    public int Sell(int index)
    {
        if (index < 0 || index >= profile.Bucket.Count) return 0;
        int coins = PriceOf(profile.Bucket[index]);
        profile.Bucket.RemoveAt(index);
        profile.Coins += coins;
        return coins;
    }

    public int SellAll()
    {
        int coins = BucketValue;
        profile.Bucket.Clear();
        profile.Coins += coins;
        return coins;
    }

    public bool Release(int index)
    {
        if (index < 0 || index >= profile.Bucket.Count) return false;
        profile.Bucket.RemoveAt(index);
        return true;
    }

    /// <summary>Buys a pack of bait or a lure.</summary>
    public BuyResult Buy(string itemId)
    {
        if (itemId == Shop.FreeBait) return BuyResult.NotForSale;
        if (!Shop.Prices.TryGetValue(itemId, out int price)) return BuyResult.UnknownItem;
        bool lure = Shop.IsLure(itemId);
        if (lure && profile.Lures.Contains(itemId)) return BuyResult.AlreadyOwned;
        if (profile.Coins < price) return BuyResult.NotEnoughCoins;

        profile.Coins -= price;
        if (lure) profile.Lures.Add(itemId);
        else profile.Bait[itemId] = profile.BaitCount(itemId) + Shop.BaitPackSize;
        return BuyResult.Bought;
    }

    /// <summary>How many fish of this rarity are in the bucket.</summary>
    public int InBucket(Rarity rarity) => profile.Bucket.Count(b => Fish(b.FishId)?.Rarity == rarity);

    public bool CanGrind(Rarity tier) => Shop.ChumRecipe.TryGetValue(tier, out int need) && InBucket(tier) >= need;

    /// <summary>
    /// Grinds the recipe's worth of fish of this rarity into one chum. Uses the cheapest fish first,
    /// so the valuable ones stay in the bucket to sell.
    /// </summary>
    public bool Grind(Rarity tier)
    {
        if (!CanGrind(tier)) return false;
        var used = profile.Bucket
            .Where(b => Fish(b.FishId)?.Rarity == tier)
            .OrderBy(PriceOf).ThenBy(b => b.SizeCm)
            .Take(Shop.ChumRecipe[tier])
            .ToList();
        foreach (var b in used) profile.Bucket.Remove(b);
        profile.Chum[tier] = profile.ChumCount(tier) + 1;
        return true;
    }

    /// <summary>Takes one chum of this tier to throw. False when there is none.</summary>
    public bool UseChum(Rarity tier)
    {
        int left = profile.ChumCount(tier);
        if (left <= 0) return false;
        if (left == 1) profile.Chum.Remove(tier);
        else profile.Chum[tier] = left - 1;
        return true;
    }
}
