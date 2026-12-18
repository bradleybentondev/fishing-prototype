using System.Text.Json;
using System.Text.Json.Serialization;
using FishingGame.Core.Fish;

namespace FishingGame.Core.Progression;

public enum LoadStatus
{
    /// <summary>No save yet: a new profile.</summary>
    New,
    Loaded,
    /// <summary>The save could not be read. It was copied to a .bak file and a new profile started.</summary>
    RecoveredFromCorrupt,
    /// <summary>The save is from a newer game. A new profile is used, and saving is refused so the file survives.</summary>
    TooNew,
}

public sealed record LoadResult(PlayerProfile Profile, LoadStatus Status, IReadOnlyList<string> Warnings)
{
    public bool CanSave => Status != LoadStatus.TooNew;
}

/// <summary>
/// Local save as versioned JSON. Writes go to a temp file that then replaces the save, so a crash mid-write
/// leaves the old save intact. Reads never throw: bad files are backed up and the game starts fresh.
/// </summary>
public static class SaveStore
{
    public const int Version = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private sealed class SaveData
    {
        public int Version { get; set; }
        public int Coins { get; set; }
        public Dictionary<string, int>? Bait { get; set; }
        public List<string>? Lures { get; set; }
        public List<BucketFish>? Bucket { get; set; }
        public Dictionary<Rarity, int>? Chum { get; set; }
        public Dictionary<string, JournalEntry>? Journal { get; set; }
    }

    public static string Serialize(PlayerProfile p) => JsonSerializer.Serialize(new SaveData
    {
        Version = Version,
        Coins = p.Coins,
        Bait = new(p.Bait),
        Lures = p.Lures.Order().ToList(),
        Bucket = [.. p.Bucket],
        Chum = new(p.Chum),
        Journal = new(p.Journal),
    }, Json);

    /// <summary>
    /// Parses a save. Values that make no sense are repaired rather than rejected: unknown fish leave the bucket,
    /// negative counts become zero, an overfull bucket is trimmed. knownFish null skips the fish check.
    /// </summary>
    public static LoadResult Deserialize(string json, IReadOnlySet<string>? knownFish = null)
    {
        SaveData? data;
        try { data = JsonSerializer.Deserialize<SaveData>(json, Json); }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException)
        {
            return new(new PlayerProfile(), LoadStatus.RecoveredFromCorrupt, [$"Save unreadable: {e.Message}"]);
        }
        if (data is null || data.Version <= 0)
            return new(new PlayerProfile(), LoadStatus.RecoveredFromCorrupt, ["Save has no version"]);
        if (data.Version > Version)
            return new(new PlayerProfile(), LoadStatus.TooNew, [$"Save is version {data.Version}; this game reads up to {Version}"]);

        var warnings = new List<string>();
        var p = new PlayerProfile { Coins = Math.Max(0, data.Coins) };
        foreach (var (id, n) in data.Bait ?? []) if (n > 0 && Baits.All.Contains(id) && !Shop.IsLure(id)) p.Bait[id] = n;
        foreach (var id in data.Lures ?? []) if (Shop.IsLure(id) && Baits.All.Contains(id)) p.Lures.Add(id);
        foreach (var (tier, n) in data.Chum ?? []) if (n > 0 && Shop.ChumRecipe.ContainsKey(tier)) p.Chum[tier] = n;
        foreach (var b in data.Bucket ?? [])
        {
            if (b?.FishId is null || (knownFish is not null && !knownFish.Contains(b.FishId)))
            {
                warnings.Add($"Dropped unknown fish '{b?.FishId}' from the bucket");
                continue;
            }
            if (p.Bucket.Count < Shop.BucketCapacity) p.Bucket.Add(b with { SizeCm = Math.Max(0, b.SizeCm) });
        }
        foreach (var (id, e) in data.Journal ?? [])
            if (e is not null && e.Count > 0) p.Journal[id] = e;
        return new(p, LoadStatus.Loaded, warnings);
    }

    /// <summary>Loads from disk. A missing file is a new profile; a corrupt one is kept as path.bak.</summary>
    public static LoadResult Load(string path, IReadOnlySet<string>? knownFish = null)
    {
        if (!File.Exists(path)) return new(new PlayerProfile(), LoadStatus.New, []);
        string json;
        try { json = File.ReadAllText(path); }
        catch (IOException e) { return Backup(path, new(new PlayerProfile(), LoadStatus.RecoveredFromCorrupt, [e.Message])); }

        var result = Deserialize(json, knownFish);
        return result.Status == LoadStatus.RecoveredFromCorrupt ? Backup(path, result) : result;
    }

    /// <summary>Writes the save. Returns false when refused (TooNew) or when the write failed.</summary>
    public static bool Save(string path, PlayerProfile profile, LoadResult? loadedFrom = null)
    {
        if (loadedFrom is { CanSave: false }) return false;
        string temp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(temp, Serialize(profile));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static LoadResult Backup(string path, LoadResult result)
    {
        try { File.Copy(path, path + ".bak", overwrite: true); }
        catch (IOException) { }
        return result;
    }
}
