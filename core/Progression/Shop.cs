using FishingGame.Core.Fish;

namespace FishingGame.Core.Progression;

/// <summary>Prices and recipes. Every economy number lives here, for tuning.</summary>
public static class Shop
{
    public const int BucketCapacity = 10;
    public const int BaitPackSize = 10;
    public const string FreeBait = "worm";

    /// <summary>Price of a pack of BaitPackSize, or of a lure (bought once). Worms are free and not sold.</summary>
    public static readonly IReadOnlyDictionary<string, int> Prices = new Dictionary<string, int>
    {
        ["bread"] = 5, ["corn"] = 5, ["cricket"] = 6, ["fly"] = 8,
        ["minnow"] = 15, ["crayfish"] = 18, ["stink_bait"] = 20, ["roe"] = 25,
        ["squid"] = 30, ["clam"] = 35, ["eel"] = 45, ["live_bait"] = 60,
        ["small_lure"] = 40, ["shiny_lure"] = 80, ["large_lure"] = 150,
    };

    public static bool IsLure(string baitId) => baitId.EndsWith("_lure", StringComparison.Ordinal);

    /// <summary>Fish of one rarity needed to grind one chum of that rarity. Legendaries can't be ground.</summary>
    public static readonly IReadOnlyDictionary<Rarity, int> ChumRecipe = new Dictionary<Rarity, int>
    {
        [Rarity.Common] = 3, [Rarity.Uncommon] = 2, [Rarity.Rare] = 1,
    };

    /// <summary>Sell value times 0.8 at the species' smallest, up to 1.4 at its biggest. Never below 1 coin.</summary>
    public static int SalePrice(FishDefinition fish, double sizeCm)
    {
        double span = fish.SizeCm.Max - fish.SizeCm.Min;
        double t = span > 0 ? Math.Clamp((sizeCm - fish.SizeCm.Min) / span, 0, 1) : 0.5;
        return Math.Max(1, (int)Math.Round(fish.SellValue * (0.8 + 0.6 * t)));
    }
}
