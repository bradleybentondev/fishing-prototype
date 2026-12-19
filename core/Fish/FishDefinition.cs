namespace FishingGame.Core.Fish;

public enum TugClass { Light, Strong, Heavy }
public enum HookChoice { Timed = 0, Gentle = 1, Firm = 2 }

/// <summary>How a species bites and fights. Omitted profiles keep the original timed hook and manual fight.</summary>
public sealed record FishingProfile
{
    public TugClass? Tug { get; init; }
    public HookChoice Hookset { get; init; } = HookChoice.Timed;
    public bool Tension { get; init; } = true;

    /// <summary>
    /// With bite clues on, the bite wait is drawn from this range. Author ranges that overlap another fish
    /// with the same cue in the same water and season, so a clue narrows the guess without naming the species.
    /// Null uses a band of the tuning window chosen by the tug.
    /// </summary>
    public WaitRange? WaitSeconds { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool RequiresChoice => Hookset != HookChoice.Timed;
}

/// <summary>
/// One fish, as written in data/fish/*.json. Seasons, time windows and waters are hard gates:
/// outside them the fish never bites. Main factors drive the odds; minor modifiers only nudge them.
/// </summary>
public sealed record FishDefinition
{
    public required int FormatVersion { get; init; }
    public required string Id { get; init; }
    public required string Name { get; init; }

    public Rarity Rarity { get; init; } = Rarity.Common;

    /// <summary>Relative weight before any factor applies.</summary>
    public required double BaseWeight { get; init; }

    public required IReadOnlyList<Season> Seasons { get; init; }

    /// <summary>Hard time gates. Most fish bite all day and use a Time factor for their preferred hours instead.</summary>
    public IReadOnlyList<TimeWindow> TimeWindows { get; init; } = [new TimeWindow(0, 24)];
    public required IReadOnlyList<WaterType> Waters { get; init; }

    /// <summary>1 to 3 strong factors: the rules players investigate.</summary>
    public required IReadOnlyList<Factor> MainFactors { get; init; }

    /// <summary>Weak factors that move the odds slightly. May be empty.</summary>
    public IReadOnlyList<Factor> MinorModifiers { get; init; } = [];

    public required SizeRange SizeCm { get; init; }

    /// <summary>Bite cue, hookset, fight and wait. See docs/fishing-profiles.md.</summary>
    public FishingProfile Profile { get; init; } = new();

    /// <summary>Money paid when sold, spent on cosmetics and gear.</summary>
    public required int SellValue { get; init; }
}

/// <summary>In-game hours, 0 to 24. When From is later than To the window wraps past midnight.</summary>
public sealed record TimeWindow(double From, double To)
{
    public bool Contains(double hour) =>
        From < To ? hour >= From && hour < To : hour >= From || hour < To;
}

/// <summary>
/// "When Kind is Is, multiply the weight by Multiplier." Is holds a snake_case value or a bait id,
/// and may list alternatives with '|': "dawn|dusk" matches at dawn or at dusk.
/// </summary>
public sealed record Factor(FactorKind Kind, string Is, double Multiplier)
{
    public bool Matches(CastConditions c) =>
        FactorValues.Alternatives(Is).Any(v => FactorValues.Holds(Kind, v, c));
}

public sealed record SizeRange(double Min, double Max);
