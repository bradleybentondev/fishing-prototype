namespace FishingGame.Core.Fish;

/// <summary>
/// One fish, as written in data/fish/*.json. Seasons, time windows and waters are hard gates:
/// outside them the fish never bites. Main factors drive the odds; minor modifiers only nudge them.
/// </summary>
public sealed record FishDefinition
{
    public required int FormatVersion { get; init; }
    public required string Id { get; init; }
    public required string Name { get; init; }

    /// <summary>Relative weight before any factor applies.</summary>
    public required double BaseWeight { get; init; }

    public required IReadOnlyList<Season> Seasons { get; init; }
    public required IReadOnlyList<TimeWindow> TimeWindows { get; init; }
    public required IReadOnlyList<WaterType> Waters { get; init; }

    /// <summary>2 or 3 strong factors: the rules players investigate.</summary>
    public required IReadOnlyList<Factor> MainFactors { get; init; }

    /// <summary>Weak factors that move the odds slightly. May be empty.</summary>
    public IReadOnlyList<Factor> MinorModifiers { get; init; } = [];

    public required SizeRange SizeCm { get; init; }

    /// <summary>Money paid when sold, spent on cosmetics and gear.</summary>
    public required int SellValue { get; init; }
}

/// <summary>In-game hours, 0 to 24. When From is later than To the window wraps past midnight.</summary>
public sealed record TimeWindow(double From, double To)
{
    public bool Contains(double hour) =>
        From < To ? hour >= From && hour < To : hour >= From || hour < To;
}

/// <summary>"When Kind is Is, multiply the weight by Multiplier." Is holds an enum name, or a bait id.</summary>
public sealed record Factor(FactorKind Kind, string Is, double Multiplier)
{
    public bool Matches(CastConditions c) => Kind switch
    {
        FactorKind.Weather => Enum.TryParse<Weather>(Is, true, out var w) && w == c.Weather,
        FactorKind.Tide => Enum.TryParse<Tide>(Is, true, out var t) && t == c.Tide,
        FactorKind.Bait => string.Equals(Is, c.BaitId, StringComparison.Ordinal),
        _ => false,
    };
}

public sealed record SizeRange(double Min, double Max);
