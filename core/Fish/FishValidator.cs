using System.Text.RegularExpressions;

namespace FishingGame.Core.Fish;

/// <summary>
/// Enforces the design rules on fish data. Error messages are written for content authors, modders included.
/// </summary>
public static partial class FishValidator
{
    public const int CurrentFormatVersion = 1;
    public const int MinMainFactors = 1;
    public const int MaxMainFactors = 3;

    /// <summary>A main factor must at least halve or multiply the odds by 1.5.</summary>
    public const double MainFactorMinBoost = 1.5;
    public const double MainFactorMaxPenalty = 0.67;

    /// <summary>Minor modifiers stay inside this band, so they nudge and never decide.</summary>
    public const double MinorMin = 0.8;
    public const double MinorMax = 1.25;

    /// <summary>An authored bite wait must span at least this many seconds, so it stays a clue and not a fingerprint.</summary>
    public const double MinWaitSpreadSeconds = 1;
    public const double MaxWaitSeconds = 60;

    [GeneratedRegex("^[a-z][a-z0-9_]{1,47}$")]
    private static partial Regex IdPattern();

    public static IReadOnlyList<string> Validate(FishDefinition f)
    {
        var errors = new List<string>();
        void Err(string m) => errors.Add($"{f.Id}: {m}");

        var profile = f.Profile;
        if (!Enum.IsDefined(profile.Hookset)) Err("profile.hookset must be timed, gentle or firm");
        if (profile.Tug is { } tug && !Enum.IsDefined(tug)) Err("profile.tug must be light, strong or heavy");
        if (profile.RequiresChoice)
        {
            if (profile.Tug is null) Err("profile.tug is required for hookset selection");
            if (profile.Tug == TugClass.Light && profile.Hookset != HookChoice.Gentle)
                Err("light tugs require a gentle hookset");
            if (profile.Tug == TugClass.Strong && profile.Hookset != HookChoice.Firm)
                Err("strong tugs require a firm hookset");
        }

        if (f.FormatVersion != CurrentFormatVersion)
            Err($"formatVersion is {f.FormatVersion}, expected {CurrentFormatVersion}");
        if (!IdPattern().IsMatch(f.Id ?? ""))
            Err("id must be 2-48 chars of lowercase letters, digits and underscores, starting with a letter");
        if (string.IsNullOrWhiteSpace(f.Name))
            Err("name is empty");
        if (!(f.BaseWeight > 0) || double.IsInfinity(f.BaseWeight))
            Err("baseWeight must be a positive number");

        if (f.Seasons.Count == 0) Err("seasons is empty, so the fish never bites");
        if (f.Seasons.Distinct().Count() != f.Seasons.Count) Err("seasons has duplicates");
        if (f.Waters.Count == 0) Err("waters is empty, so the fish never bites");
        if (f.Waters.Distinct().Count() != f.Waters.Count) Err("waters has duplicates");

        if (f.TimeWindows.Count == 0) Err("timeWindows is empty, so the fish never bites");
        foreach (var w in f.TimeWindows)
        {
            if (w.From is < 0 or > 24 || w.To is < 0 or > 24) Err($"time window {w.From}-{w.To} is outside 0-24");
            if (w.From == w.To) Err($"time window {w.From}-{w.To} is empty");
        }

        if (f.MainFactors.Count is < MinMainFactors or > MaxMainFactors)
            Err($"has {f.MainFactors.Count} main factors; it needs {MinMainFactors} to {MaxMainFactors}");
        foreach (var m in f.MainFactors)
        {
            CheckFactorValue(m, Err);
            if (m.Multiplier > MainFactorMaxPenalty && m.Multiplier < MainFactorMinBoost)
                Err($"main factor {Describe(m)} is too weak: use at least x{MainFactorMinBoost} or at most x{MainFactorMaxPenalty}");
            if (!(m.Multiplier > 0)) Err($"main factor {Describe(m)} must have a positive multiplier");
        }

        foreach (var m in f.MinorModifiers)
        {
            CheckFactorValue(m, Err);
            if (m.Multiplier is < MinorMin or > MinorMax)
                Err($"minor modifier {Describe(m)} is x{m.Multiplier}; keep it between x{MinorMin} and x{MinorMax}");
        }

        var all = f.MainFactors.Concat(f.MinorModifiers).ToList();
        foreach (var dup in all.GroupBy(x => (x.Kind, x.Is)).Where(g => g.Count() > 1))
            Err($"factor {dup.Key.Kind}={dup.Key.Is} appears more than once");

        if (!(f.SizeCm.Min > 0) || f.SizeCm.Max < f.SizeCm.Min)
            Err("sizeCm needs 0 < min <= max");
        if (f.SellValue < 0) Err("sellValue is negative");

        if (f.Bite is { } bite)
        {
            if (!Enum.IsDefined(bite.Tug)) Err("bite.tug must be light, strong or heavy");
            var w = bite.WaitSeconds;
            if (w is null) Err("bite.waitSeconds is missing");
            else if (!(w.Min > 0) || !(w.Max >= w.Min) || w.Max > MaxWaitSeconds)
                Err($"bite.waitSeconds needs 0 < min <= max <= {MaxWaitSeconds}");
            else if (w.Max - w.Min < MinWaitSpreadSeconds)
                Err($"bite.waitSeconds spans {w.Max - w.Min}s; make it at least {MinWaitSpreadSeconds}s so the wait stays a clue");
        }

        return errors;
    }

    /// <summary>Validates a whole roster, including ids that clash across files.</summary>
    public static IReadOnlyList<string> ValidateRoster(IEnumerable<FishDefinition> roster)
    {
        var list = roster.ToList();
        var errors = list.SelectMany(Validate).ToList();
        foreach (var dup in list.GroupBy(f => f.Id).Where(g => g.Count() > 1))
            errors.Add($"{dup.Key}: id is used by {dup.Count()} fish");
        return errors;
    }

    public static bool IsId(string? value) => IdPattern().IsMatch(value ?? "");

    private static void CheckFactorValue(Factor f, Action<string> err)
    {
        var parts = FactorValues.Alternatives(f.Is ?? "");
        foreach (var bad in parts.Where(p => !FactorValues.IsValid(f.Kind, p)))
            err($"factor {Describe(f)} has an unknown value '{bad}'");
        if (parts.Distinct().Count() != parts.Length) err($"factor {Describe(f)} repeats a value");
    }

    private static string Describe(Factor f) => $"{f.Kind.ToString().ToLowerInvariant()}={f.Is}";
}
