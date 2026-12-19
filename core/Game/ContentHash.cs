using System.Globalization;
using System.Text;
using FishingGame.Core.Fish;

namespace FishingGame.Core.Game;

/// <summary>
/// A stable 64-bit hash of everything in the fish data that changes a catch. The host refuses a Hello
/// whose hash differs, so every player in a lobby rolls from the same roster.
/// </summary>
public static class ContentHash
{
    public static ulong Of(IEnumerable<FishDefinition> roster)
    {
        var sb = new StringBuilder();
        foreach (var f in roster.OrderBy(f => f.Id, StringComparer.Ordinal))
        {
            sb.Append(f.Profile.Tug).Append('|').Append(f.Profile.Hookset).Append('|').Append(f.Profile.Tension).Append('|')
              .Append(f.Profile.WaitSeconds is { } w ? $"{N(w.Min)}-{N(w.Max)}" : "-").Append('|');
            sb.Append(f.Id).Append('|').Append(f.Rarity).Append('|').Append(N(f.BaseWeight)).Append('|')
              .AppendJoin(',', f.Seasons).Append('|').AppendJoin(',', f.Waters).Append('|')
              .AppendJoin(',', f.TimeWindows.Select(w => $"{N(w.From)}-{N(w.To)}")).Append('|');
            foreach (var m in f.MainFactors) sb.Append(m.Kind).Append('=').Append(m.Is).Append('x').Append(N(m.Multiplier)).Append(';');
            sb.Append('|');
            foreach (var m in f.MinorModifiers) sb.Append(m.Kind).Append('=').Append(m.Is).Append('x').Append(N(m.Multiplier)).Append(';');
            sb.Append('|').Append(N(f.SizeCm.Min)).Append('-').Append(N(f.SizeCm.Max)).Append('|').Append(f.SellValue).Append('|')
              .Append('\n');
        }
        // FNV-1a, 64 bit: stable across runs and machines, unlike string.GetHashCode.
        ulong hash = 14695981039346656037;
        foreach (byte b in Encoding.UTF8.GetBytes(sb.ToString())) { hash ^= b; hash *= 1099511628211; }
        return hash;
    }

    private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
}
