namespace FishingGame.Core.Fish;

/// <summary>
/// Parses factor values. A value may list alternatives with '|' ("dawn|dusk", "worm|cricket");
/// the factor matches when any of them holds. Values are snake_case: "fast_water", "after_rain".
/// </summary>
public static class FactorValues
{
    public static string[] Alternatives(string value) =>
        value.Split('|', StringSplitOptions.TrimEntries);

    public static bool TryParse<T>(string value, out T result) where T : struct, Enum
    {
        result = default;
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsDigit) || value.Any(char.IsUpper)) return false;
        return Enum.TryParse(value.Replace("_", ""), ignoreCase: true, out result) && Enum.IsDefined(result);
    }

    /// <summary>The snake_case data name of an enum value: SpotFeature.FastWater gives "fast_water".</summary>
    public static string Name<T>(T value) where T : struct, Enum =>
        string.Concat(value.ToString().Select((ch, i) => char.IsUpper(ch) && i > 0 ? "_" + char.ToLowerInvariant(ch) : char.ToLowerInvariant(ch).ToString()));

    public static bool IsValid(FactorKind kind, string value) => kind switch
    {
        FactorKind.Weather => TryParse<Weather>(value, out _),
        FactorKind.Tide => TryParse<Tide>(value, out _),
        FactorKind.Time => TryParse<DayPeriod>(value, out _),
        FactorKind.Spot => TryParse<SpotFeature>(value, out _),
        FactorKind.WaterTemp => TryParse<WaterTemp>(value, out _),
        FactorKind.Moon => TryParse<MoonPhase>(value, out _),
        FactorKind.Event => TryParse<WorldEvent>(value, out _),
        FactorKind.Bait => FishValidator.IsId(value),
        _ => false,
    };

    public static bool Holds(FactorKind kind, string value, CastConditions c) => kind switch
    {
        FactorKind.Weather => TryParse<Weather>(value, out var w) && w == c.Weather,
        FactorKind.Tide => TryParse<Tide>(value, out var t) && t == c.Tide,
        FactorKind.Time => TryParse<DayPeriod>(value, out var p) && p == c.Period,
        FactorKind.Spot => TryParse<SpotFeature>(value, out var s) && c.SpotSet.Contains(s),
        FactorKind.WaterTemp => TryParse<WaterTemp>(value, out var wt) && wt == c.Temperature,
        FactorKind.Moon => TryParse<MoonPhase>(value, out var m) && m == c.Moon,
        FactorKind.Event => TryParse<WorldEvent>(value, out var e) && c.EventSet.Contains(e),
        FactorKind.Bait => string.Equals(value, c.BaitId, StringComparison.Ordinal),
        _ => false,
    };
}
