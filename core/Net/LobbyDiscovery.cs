using System.Globalization;

namespace FishingGame.Core.Net;

/// <summary>Who may find and join a lobby.</summary>
public enum LobbyVisibility
{
    /// <summary>Listed for everyone. Closed until the safety work (#15) is signed off.</summary>
    Public,

    /// <summary>Listed for the host's Steam friends, who can join from the list.</summary>
    FriendsOnly,

    /// <summary>Never listed. Joinable only by invite or by typing the lobby ID.</summary>
    Private,
}

/// <summary>Switches and texts for lobby discovery.</summary>
public static class LobbyDiscovery
{
    /// <summary>
    /// Public rooms stay closed until host removal, bans, reporting, blocks and chat filtering (issue #15) are signed off.
    /// While false, a public create falls back to friends-only and public lobbies are neither requested nor shown.
    /// </summary>
    public const bool PublicRoomsEnabled = false;

    public const string PublicClosedNote = "Public rooms open after safety review (#15). Hosting friends-only instead.";

    public const int MaxNameChars = 40;
    public const int MaxRegionChars = 8;
    public const int MaxResults = 50;

    public static string Encode(LobbyVisibility visibility) => visibility switch
    {
        LobbyVisibility.Public => "public",
        LobbyVisibility.FriendsOnly => "friends",
        _ => "private",
    };

    /// <summary>Anything unknown or missing reads as private, so an odd lobby is never listed by mistake.</summary>
    public static LobbyVisibility ParseVisibility(string? value) => value switch
    {
        "public" => LobbyVisibility.Public,
        "friends" => LobbyVisibility.FriendsOnly,
        _ => LobbyVisibility.Private,
    };

    /// <summary>What a host may actually use: public falls back to friends-only while public rooms are closed.</summary>
    public static LobbyVisibility Effective(LobbyVisibility requested, bool publicRoomsEnabled) =>
        requested == LobbyVisibility.Public && !publicRoomsEnabled ? LobbyVisibility.FriendsOnly : requested;

    /// <summary>Letters, digits, dash and underscore only, upper-cased, so regions compare the same everywhere.</summary>
    public static string CleanRegion(string? region)
    {
        if (string.IsNullOrWhiteSpace(region)) return "";
        var chars = region.Trim().Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(MaxRegionChars);
        return new string(chars.ToArray()).ToUpperInvariant();
    }

    /// <summary>Printable text of a bounded length, for names that other people typed.</summary>
    public static string CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var chars = name.Where(c => !char.IsControl(c)).Take(MaxNameChars);
        return new string(chars.ToArray()).Trim();
    }
}

/// <summary>
/// Everything the lobby browser shows about one lobby, read from its metadata. The owner writes it (Encode) and
/// anyone reads it (Decode); reading never throws, and a lobby that isn't ours comes back as null.
/// </summary>
public sealed record LobbyListing(
    ulong LobbyId,
    string Name,
    LobbyVisibility Visibility,
    string Region,
    int Players,
    int MaxPlayers,
    string Build,
    ushort Protocol,
    ulong ContentHash,
    bool NoSpoilers)
{
    public bool HasSpace => Players < MaxPlayers;

    /// <summary>The key and value pairs the lobby owner writes. Build is the existing game tag.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Encode() =>
    [
        new(LobbyMetadata.GameKey, Build),
        new(LobbyMetadata.Name, LobbyDiscovery.CleanName(Name)),
        new(LobbyMetadata.Visibility, LobbyDiscovery.Encode(Visibility)),
        new(LobbyMetadata.Region, LobbyDiscovery.CleanRegion(Region)),
        new(LobbyMetadata.Occupancy, EncodeOccupancy(Players, MaxPlayers)),
        new(LobbyMetadata.Protocol, Protocol.ToString(CultureInfo.InvariantCulture)),
        new(LobbyMetadata.ContentPacks, ContentHash.ToString("x16", CultureInfo.InvariantCulture)),
        new(LobbyMetadata.NoSpoilers, NoSpoilers ? "1" : "0"),
    ];

    public static string EncodeOccupancy(int players, int max) =>
        string.Create(CultureInfo.InvariantCulture, $"{players}/{max}");

    /// <summary>
    /// Reads a lobby's metadata. Null when the game tag or the occupancy is missing or nonsense. Everything else
    /// falls back to a safe default: unknown visibility is private, an unreadable protocol or hash fails the
    /// compatibility check, a missing name is empty.
    /// </summary>
    public static LobbyListing? Decode(ulong lobbyId, Func<string, string?> get)
    {
        var build = get(LobbyMetadata.GameKey);
        if (string.IsNullOrEmpty(build) || build.Length > ProtocolLimits.MaxBuildIdBytes) return null;
        if (!TryParseOccupancy(get(LobbyMetadata.Occupancy), out var players, out var max)) return null;

        ushort protocol = ushort.TryParse(get(LobbyMetadata.Protocol), NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : (ushort)0;
        var hashText = get(LobbyMetadata.ContentPacks);
        ulong hash = hashText is { Length: > 0 and <= 16 }
            && ulong.TryParse(hashText, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var h) ? h : 0;

        return new LobbyListing(
            lobbyId,
            LobbyDiscovery.CleanName(get(LobbyMetadata.Name)),
            LobbyDiscovery.ParseVisibility(get(LobbyMetadata.Visibility)),
            LobbyDiscovery.CleanRegion(get(LobbyMetadata.Region)),
            players, max, build, protocol, hash,
            get(LobbyMetadata.NoSpoilers) == "1");
    }

    public static bool TryParseOccupancy(string? text, out int players, out int max)
    {
        players = max = 0;
        if (string.IsNullOrEmpty(text) || text.Length > 8) return false;
        int slash = text.IndexOf('/');
        if (slash <= 0 || slash == text.Length - 1) return false;
        if (!int.TryParse(text.AsSpan(0, slash), NumberStyles.None, CultureInfo.InvariantCulture, out players)) return false;
        if (!int.TryParse(text.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out max)) return false;
        if (max is < 1 or > ProtocolLimits.MaxPlayers || players > max) { players = max = 0; return false; }
        return true;
    }

    /// <summary>One browser row: name, region, occupancy and the no-spoilers promise.</summary>
    public string Describe() =>
        $"{(Name.Length > 0 ? Name : "Lake")} · {(Region.Length > 0 ? Region : "any region")} · {Players}/{MaxPlayers}"
        + (NoSpoilers ? " · no spoilers" : "");
}

/// <summary>The build a lobby must match for this client to be able to play in it.</summary>
public readonly record struct LobbyCompat(string Build, ushort Protocol, ulong ContentHash);

/// <summary>What the lobby service is asked for. Public lobbies are only requested when the caller says so.</summary>
public sealed record LobbyQuery(string Game, bool IncludeFriends, bool IncludePublic, string? Region, bool RequireSpace);

/// <summary>Which listings the browser shows. Pure, so the rules can be tested without Steam.</summary>
public sealed record LobbyFilter
{
    public bool IncludeFriends { get; init; } = true;
    public bool IncludePublic { get; init; }

    /// <summary>Public listings never match while this is false, whatever IncludePublic says.</summary>
    public bool PublicRoomsEnabled { get; init; } = LobbyDiscovery.PublicRoomsEnabled;

    /// <summary>Only this region (case-insensitive); null or empty for any.</summary>
    public string? Region { get; init; }

    public bool RequireSpace { get; init; } = true;

    /// <summary>Only lobbies with this build, protocol and content hash; null skips the check.</summary>
    public LobbyCompat? Compatible { get; init; }

    /// <summary>Only rooms whose host asked players not to share discoveries.</summary>
    public bool NoSpoilersOnly { get; init; }

    public bool Matches(LobbyListing listing)
    {
        bool visible = listing.Visibility switch
        {
            LobbyVisibility.FriendsOnly => IncludeFriends,
            LobbyVisibility.Public => PublicRoomsEnabled && IncludePublic,
            _ => false,
        };
        if (!visible) return false;
        if (!string.IsNullOrEmpty(Region) && !string.Equals(listing.Region, LobbyDiscovery.CleanRegion(Region), StringComparison.Ordinal)) return false;
        if (RequireSpace && !listing.HasSpace) return false;
        if (NoSpoilersOnly && !listing.NoSpoilers) return false;
        if (Compatible is { } c && (listing.Build != c.Build || listing.Protocol != c.Protocol || listing.ContentHash != c.ContentHash)) return false;
        return true;
    }

    public IEnumerable<LobbyListing> Apply(IEnumerable<LobbyListing> listings) => listings.Where(Matches);
}
