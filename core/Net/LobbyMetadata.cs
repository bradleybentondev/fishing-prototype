namespace FishingGame.Core.Net;

/// <summary>
/// Keys and encodings for Steam lobby metadata. Only the lobby owner can write it and every member can read it,
/// so it is where state lives that must survive a host handoff.
/// </summary>
public static class LobbyMetadata
{
    /// <summary>Every lobby carries this key; the browser filters on it, so other apps on the same app id never show up.</summary>
    public const string GameKey = "fg_game";
    public const string GameValue = "fishgame_v1";

    public const string Name = "fg_name";
    public const string Bans = "fg_bans";
    public const string Tags = "fg_tags";
    public const string ContentPacks = "fg_packs";

    /// <summary>Steam caps a lobby data value at 8 KB; 350 bans at up to 20 digits plus a comma is 7,350 bytes.</summary>
    public const int MaxBans = 350;

    public static string EncodeBans(IEnumerable<ulong> steamIds) =>
        string.Join(',', steamIds.Distinct().Order().Take(MaxBans));

    /// <summary>Parses the ban list, skipping anything that isn't a Steam ID. Never throws.</summary>
    public static IReadOnlyList<ulong> DecodeBans(string? value)
    {
        if (string.IsNullOrEmpty(value)) return [];
        var result = new List<ulong>();
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (result.Count >= MaxBans) break;
            if (ulong.TryParse(part, System.Globalization.NumberStyles.None, null, out var id) && id != 0) result.Add(id);
        }
        return result;
    }
}
