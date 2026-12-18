using FishingGame.Core.Fish;
using FishingGame.Core.Progression;

namespace FishingGame.Core.Tests;

public sealed class SaveStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fg-save-" + Guid.NewGuid().ToString("N"));
    private string SavePath => Path.Combine(_dir, "save.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static PlayerProfile Sample()
    {
        var p = new PlayerProfile { Coins = 42 };
        p.Bait["minnow"] = 7;
        p.Lures.Add("small_lure");
        p.Bucket.Add(new BucketFish("bluegill", 18.5));
        p.Chum[Rarity.Uncommon] = 2;
        p.Journal["bluegill"] = new JournalEntry { Count = 3, BiggestCm = 21.2, FirstCaughtUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc) };
        return p;
    }

    [Fact]
    public void Save_and_load_round_trip()
    {
        Assert.True(SaveStore.Save(SavePath, Sample()));
        var r = SaveStore.Load(SavePath, new HashSet<string> { "bluegill" });

        Assert.Equal(LoadStatus.Loaded, r.Status);
        Assert.Empty(r.Warnings);
        Assert.Equal(42, r.Profile.Coins);
        Assert.Equal(7, r.Profile.BaitCount("minnow"));
        Assert.Contains("small_lure", r.Profile.Lures);
        Assert.Equal(new BucketFish("bluegill", 18.5), Assert.Single(r.Profile.Bucket));
        Assert.Equal(2, r.Profile.ChumCount(Rarity.Uncommon));
        Assert.Equal(3, r.Profile.Journal["bluegill"].Count);
        Assert.Equal(21.2, r.Profile.Journal["bluegill"].BiggestCm);
        Assert.False(File.Exists(SavePath + ".tmp"));
    }

    [Fact]
    public void A_missing_save_is_a_new_profile() =>
        Assert.Equal(LoadStatus.New, SaveStore.Load(SavePath).Status);

    [Fact]
    public void A_corrupt_save_is_backed_up_and_the_game_starts_fresh()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(SavePath, "{ not json");
        var r = SaveStore.Load(SavePath);
        Assert.Equal(LoadStatus.RecoveredFromCorrupt, r.Status);
        Assert.Equal(0, r.Profile.Coins);
        Assert.Equal("{ not json", File.ReadAllText(SavePath + ".bak"));
        Assert.True(r.CanSave);
    }

    [Fact]
    public void A_save_from_a_newer_game_is_never_overwritten()
    {
        Directory.CreateDirectory(_dir);
        string future = """{ "version": 99, "coins": 5000 }""";
        File.WriteAllText(SavePath, future);
        var r = SaveStore.Load(SavePath);
        Assert.Equal(LoadStatus.TooNew, r.Status);
        Assert.False(SaveStore.Save(SavePath, r.Profile, r));
        Assert.Equal(future, File.ReadAllText(SavePath));
    }

    [Fact]
    public void Nonsense_values_are_repaired()
    {
        string json = """
        {
          "version": 1, "coins": -50,
          "bait": { "minnow": -3, "dynamite": 5, "small_lure": 2, "corn": 4 },
          "lures": ["small_lure", "worm", "laser"],
          "chum": { "common": -1, "legendary": 3, "rare": 1 },
          "bucket": [ { "fishId": "bluegill", "sizeCm": 12 }, { "fishId": "deleted_fish", "sizeCm": 30 } ]
        }
        """;
        var r = SaveStore.Deserialize(json, new HashSet<string> { "bluegill" });
        Assert.Equal(LoadStatus.Loaded, r.Status);
        Assert.Equal(0, r.Profile.Coins);
        Assert.Equal(new Dictionary<string, int> { ["corn"] = 4 }, r.Profile.Bait);
        Assert.Equal(["small_lure"], r.Profile.Lures);
        Assert.Equal(new Dictionary<Rarity, int> { [Rarity.Rare] = 1 }, r.Profile.Chum);
        Assert.Equal("bluegill", Assert.Single(r.Profile.Bucket).FishId);
        Assert.Contains(r.Warnings, w => w.Contains("deleted_fish"));
    }

    [Fact]
    public void An_overfull_bucket_is_trimmed()
    {
        var p = new PlayerProfile();
        for (int i = 0; i < Shop.BucketCapacity + 5; i++) p.Bucket.Add(new BucketFish("bluegill", 10));
        var r = SaveStore.Deserialize(SaveStore.Serialize(p));
        Assert.Equal(Shop.BucketCapacity, r.Profile.Bucket.Count);
    }
}
