namespace FishingGame.Core.Fish;

/// <summary>
/// Host-side catch roll. Pure and deterministic for a given Random, so it can be tested and replayed.
/// </summary>
public static class FishOdds
{
    /// <summary>Chum of one rarity multiplies the weight of fish one rarity above it by this.</summary>
    public const double ChumBoost = 3;

    /// <summary>True when chum of this tier boosts this fish: only the next rarity up.</summary>
    public static bool ChumBoosts(Rarity? chum, FishDefinition f) => chum is { } tier && f.Rarity == tier + 1;

    public static bool CanBite(FishDefinition f, CastConditions c) =>
        f.Seasons.Contains(c.Season)
        && f.Waters.Contains(c.Water)
        && f.TimeWindows.Any(w => w.Contains(c.TimeOfDayHours));

    /// <summary>Base weight times every matching factor. Zero when a gate is closed.</summary>
    public static double WeightFor(FishDefinition f, CastConditions c)
    {
        if (!CanBite(f, c)) return 0;
        double weight = f.BaseWeight;
        foreach (var factor in f.MainFactors) if (factor.Matches(c)) weight *= factor.Multiplier;
        foreach (var factor in f.MinorModifiers) if (factor.Matches(c)) weight *= factor.Multiplier;
        if (ChumBoosts(c.Chum, f)) weight *= ChumBoost;
        return weight;
    }

    /// <summary>Chance of each fish that can bite right now, summing to 1. Empty when nothing can bite.</summary>
    public static IReadOnlyList<(FishDefinition Fish, double Chance)> Chances(IEnumerable<FishDefinition> roster, CastConditions c)
    {
        var weighted = roster.Select(f => (Fish: f, Weight: WeightFor(f, c))).Where(x => x.Weight > 0).ToList();
        double total = weighted.Sum(x => x.Weight);
        return weighted.Select(x => (x.Fish, x.Weight / total)).ToList();
    }

    /// <summary>Picks one fish by weight, or null when nothing can bite here and now.</summary>
    public static FishDefinition? Roll(IReadOnlyList<FishDefinition> roster, CastConditions c, Random rng)
    {
        double total = 0;
        foreach (var f in roster) total += WeightFor(f, c);
        if (total <= 0) return null;

        double pick = rng.NextDouble() * total;
        FishDefinition? last = null;
        foreach (var f in roster)
        {
            double w = WeightFor(f, c);
            if (w <= 0) continue;
            last = f;
            if (pick < w) return f;
            pick -= w;
        }
        return last; // floating-point remainder lands on the last eligible fish
    }

    public static double RollSizeCm(FishDefinition f, Random rng) =>
        Math.Round(f.SizeCm.Min + rng.NextDouble() * (f.SizeCm.Max - f.SizeCm.Min), 1);
}
