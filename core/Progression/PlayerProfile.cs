using FishingGame.Core.Fish;

namespace FishingGame.Core.Progression;

/// <summary>A fish sitting in the player's bucket, waiting to be sold, released or ground into chum.</summary>
public sealed record BucketFish(string FishId, double SizeCm);

/// <summary>What the journal remembers about one species.</summary>
public sealed class JournalEntry
{
    public int Count { get; set; }
    public double BiggestCm { get; set; }
    public DateTime FirstCaughtUtc { get; set; }
}

/// <summary>
/// Everything one player owns. Saves are local, so this is client-owned: the host decides catches,
/// and the client records them here (see docs/network-messages.md).
/// </summary>
public sealed class PlayerProfile
{
    public int Coins { get; set; }

    /// <summary>Consumable bait counts by bait id. Worms are free and never stored.</summary>
    public Dictionary<string, int> Bait { get; } = [];

    /// <summary>Lures are bought once and kept.</summary>
    public HashSet<string> Lures { get; } = [];

    public List<BucketFish> Bucket { get; } = [];

    public Dictionary<Rarity, int> Chum { get; } = [];

    public Dictionary<string, JournalEntry> Journal { get; } = [];

    public int ChumCount(Rarity tier) => Chum.GetValueOrDefault(tier);
    public int BaitCount(string baitId) => Bait.GetValueOrDefault(baitId);
}
