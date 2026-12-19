using System.Globalization;
using System.Text.Json;
using FishingGame.Core.Progression;

namespace FishingGame.Core.Social;

/// <summary>
/// What one player has chosen to hide. Blocks are permanent: they are kept in a local file, so they survive
/// restarts and apply in every lobby. Mutes last until the game closes. Neither is ever sent over the network, so
/// nobody else (not even the host) can see who a player has hidden.
///
/// The file is versioned JSON. Writes go to a temp file that then replaces the real one, so a crash mid-write
/// leaves the old list intact. Reads never throw: an unreadable file is copied to path.bak and the list starts empty.
/// A file from a newer game is left untouched: the list starts empty and saving is refused.
/// </summary>
public sealed class SocialFilter
{
    public const int Version = 1;

    /// <summary>A sanity cap on the file: a block list this long is damaged or hostile, and the rest is ignored.</summary>
    public const int MaxBlocks = 10_000;

    private sealed class FileData
    {
        public int Version { get; set; }

        // Steam IDs are 17 digits and don't survive a trip through a JSON number in every tool, so they are strings.
        public List<string>? Blocked { get; set; }
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly HashSet<ulong> _blocked = [];
    private readonly HashSet<ulong> _muted = [];

    /// <summary>A list that is kept only in memory (tests, or a game with no save folder).</summary>
    public SocialFilter() { }

    private SocialFilter(string path) { FilePath = path; }

    /// <summary>Where the blocks are saved; null for an in-memory list.</summary>
    public string? FilePath { get; }

    /// <summary>How the file loaded. New for an in-memory list or a missing file.</summary>
    public LoadStatus Status { get; private set; } = LoadStatus.New;

    /// <summary>True when the last attempt to save failed (disk full, folder locked). The blocks still apply this session.</summary>
    public bool SaveFailed { get; private set; }

    public IReadOnlyCollection<ulong> Blocked => _blocked;
    public IReadOnlyCollection<ulong> Muted => _muted;

    /// <summary>Raised after any block, unblock, mute or unmute that changed something.</summary>
    public event Action? Changed;

    public bool IsBlocked(ulong id) => _blocked.Contains(id);
    public bool IsMuted(ulong id) => _muted.Contains(id);

    /// <summary>What a blocked player is called wherever their name would show (roster, name tag, dialogs).</summary>
    public const string BlockedName = "Blocked player";

    /// <summary>The name to show for a player: the placeholder while they are blocked, otherwise their own.</summary>
    public string DisplayName(ulong id, string name) => _blocked.Contains(id) ? BlockedName : name;

    /// <summary>Whether chat from this player is dropped and their presence should be hidden or greyed.</summary>
    public bool IsHidden(ulong id) => _blocked.Contains(id) || _muted.Contains(id);

    /// <summary>Blocks permanently and saves. Returns false if the player was already blocked.</summary>
    public bool Block(ulong id)
    {
        if (id == 0 || !_blocked.Add(id)) return false;
        Save();
        Changed?.Invoke();
        return true;
    }

    public bool Unblock(ulong id)
    {
        if (!_blocked.Remove(id)) return false;
        Save();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Mutes until the game closes. Nothing is saved.</summary>
    public bool Mute(ulong id)
    {
        if (id == 0 || !_muted.Add(id)) return false;
        Changed?.Invoke();
        return true;
    }

    public bool Unmute(ulong id)
    {
        if (!_muted.Remove(id)) return false;
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Loads the list from a file. A missing file is an empty list; a corrupt one is kept as path.bak and
    /// replaced by an empty list. Never throws.
    /// </summary>
    public static SocialFilter Load(string path)
    {
        var filter = new SocialFilter(path);
        if (!File.Exists(path)) return filter;

        string json;
        try { json = File.ReadAllText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            filter.Backup();
            filter.Status = LoadStatus.RecoveredFromCorrupt;
            return filter;
        }

        filter.Status = filter.Parse(json);
        if (filter.Status == LoadStatus.RecoveredFromCorrupt) filter.Backup();
        return filter;
    }

    private LoadStatus Parse(string json)
    {
        FileData? data;
        try { data = JsonSerializer.Deserialize<FileData>(json, Json); }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException)
        {
            return LoadStatus.RecoveredFromCorrupt;
        }
        if (data is null || data.Version <= 0) return LoadStatus.RecoveredFromCorrupt;
        if (data.Version > Version) return LoadStatus.TooNew;

        foreach (var text in data.Blocked ?? [])
        {
            if (_blocked.Count >= MaxBlocks) break;
            if (text is not null && ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id != 0)
                _blocked.Add(id);
        }
        return LoadStatus.Loaded;
    }

    /// <summary>Writes the blocks now. Returns false when there is no file, the write failed, or the file is from a newer game.</summary>
    public bool Save()
    {
        if (FilePath is null) return true;
        if (Status == LoadStatus.TooNew) { SaveFailed = true; return false; }

        string temp = FilePath + ".tmp";
        try
        {
            var data = new FileData
            {
                Version = Version,
                Blocked = [.. _blocked.Order().Select(id => id.ToString(CultureInfo.InvariantCulture))],
            };
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
            File.WriteAllText(temp, JsonSerializer.Serialize(data, Json));
            File.Move(temp, FilePath, overwrite: true);
            SaveFailed = false;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SaveFailed = true;
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    private void Backup()
    {
        if (FilePath is null) return;
        try { File.Copy(FilePath, FilePath + ".bak", overwrite: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
