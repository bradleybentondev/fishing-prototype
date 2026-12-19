using FishingGame.Core.Fish;

namespace FishingGame.Core.Progression;

/// <summary>What the journal shows. Uncaught fish show only where and when; a first catch reveals what they like.</summary>
public static class Journal
{
    /// <summary>"Lake; spring and autumn": known for every fish, caught or not.</summary>
    public static string WhereAndWhen(FishDefinition f) =>
        $"{string.Join(", ", f.Waters.Select(w => w.ToString()))}; {When(f)}";

    /// <summary>"spring and autumn".</summary>
    public static string When(FishDefinition f) => Join(f.Seasons.Select(s => s.ToString().ToLowerInvariant()), "and");

    /// <summary>"Bites best: weeds, dawn or dusk, minnow." Built from the fish's main factors.</summary>
    public static string Hint(FishDefinition f) =>
        "Bites best: " + string.Join(", ", f.MainFactors.Select(Describe)) + ".";

    /// <summary>
    /// "Ferocious tug: set the hook Firm." for a caught fish that needs a hookset choice, or null when it needs none.
    /// Ferocious answers differ by species, so this is how players keep what they discovered.
    /// </summary>
    public static string? HooksetHint(FishDefinition f) => f.Profile.RequiresChoice
        ? $"{FishingSession.DisplayName(FishingSession.TugOf(f))} tug: set the hook {f.Profile.Hookset}."
        : null;

    public static string Describe(Factor factor)
    {
        var values = FactorValues.Alternatives(factor.Is).Select(v => v.Replace('_', ' ')).ToList();
        string any = Join(factor.Kind == FactorKind.Bait ? values.Select(v => Baits.DisplayName(v)) : values, "or");
        return factor.Kind switch
        {
            FactorKind.Spot => any == "deep" ? "deep water" : any,
            FactorKind.WaterTemp => $"{any} water",
            FactorKind.Tide => $"{any} tide",
            FactorKind.Moon => $"{any} moon",
            FactorKind.Event => any.Replace("school", "a school"),
            FactorKind.Weather => $"{any} weather",
            _ => any,
        };
    }

    /// <summary>Species caught in this water out of all that live there.</summary>
    public static (int Caught, int Total) Completion(IEnumerable<FishDefinition> roster, PlayerProfile profile, WaterType water)
    {
        var here = roster.Where(f => f.Waters.Contains(water)).ToList();
        return (here.Count(f => profile.Journal.ContainsKey(f.Id)), here.Count);
    }

    private static string Join(IEnumerable<string> items, string word)
    {
        var list = items.ToList();
        return list.Count <= 1 ? string.Concat(list) : string.Join(", ", list.Take(list.Count - 1)) + $" {word} " + list[^1];
    }
}
