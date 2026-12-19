using FishingGame.Core.Fish;
using FishingGame.Core.Game;

namespace FishingGame.Core.Tests;

/// <summary>C1: authored bite clues on five spring-lake fish, and size-based defaults for the rest.</summary>
public class BiteClueTests
{
    private static readonly IReadOnlyList<FishDefinition> Roster =
        Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "data", "fish"), "*.json")
            .Select(f => FishLoader.Load(File.ReadAllText(f), f).Fish!)
            .ToList();

    private static readonly string[] SpringLake = ["yellow_perch", "walleye", "largemouth_bass", "northern_pike", "lake_trout"];

    private static readonly FishingTuning Clues = new() { BiteClues = true };

    private static FishDefinition Get(string id) => Roster.Single(f => f.Id == id);

    private static bool Overlap(WaitRange a, WaitRange b) => a.Min < b.Max && b.Min < a.Max;

    [Fact]
    public void Five_lake_species_share_spring_and_all_have_authored_clues()
    {
        foreach (var id in SpringLake)
        {
            var f = Get(id);
            Assert.Contains(Season.Spring, f.Seasons);
            Assert.Contains(WaterType.Lake, f.Waters);
            Assert.NotNull(f.Bite);
        }
    }

    [Fact]
    public void Every_authored_clue_has_a_lookalike_so_no_tug_and_wait_names_a_species()
    {
        foreach (var id in SpringLake)
        {
            var f = Get(id);
            Assert.Contains(SpringLake.Where(o => o != id).Select(Get), o =>
                o.Bite!.Tug == f.Bite!.Tug && Overlap(o.Bite.WaitSeconds, f.Bite.WaitSeconds));
        }
    }

    [Fact]
    public void Spring_lake_uses_two_tug_classes_and_keeps_heavy_for_rarer_fish()
    {
        var tugs = SpringLake.Select(id => FishingSession.TugOf(Get(id))).ToHashSet();
        Assert.Equal(new HashSet<Tug> { Tug.Light, Tug.Strong }, tugs);
        Assert.Equal(Tug.Heavy, FishingSession.TugOf(Get("muskellunge")));
    }

    [Fact]
    public void Authored_tug_ignores_maximum_length()
    {
        // The size rule would call a 70 cm walleye Strong and a 110 cm pike Heavy.
        Assert.Equal(Tug.Light, FishingSession.TugOf(Get("walleye")));
        Assert.Equal(Tug.Strong, FishingSession.TugOf(Get("northern_pike")));
        Assert.Equal("Light", FishingSession.TugFor(Get("walleye")));
    }

    [Fact]
    public void Every_fish_resolves_a_clue_inside_the_tuning_wait_window()
    {
        foreach (var f in Roster)
        {
            var w = FishingSession.WaitRangeFor(f, Clues);
            Assert.True(Enum.IsDefined(FishingSession.TugOf(f)), f.Id);
            Assert.True(w.Min >= Clues.MinWaitSeconds - 1e-9 && w.Max <= Clues.MaxWaitSeconds + 1e-9, $"{f.Id}: {w}");
            Assert.True(w.Max - w.Min >= FishValidator.MinWaitSpreadSeconds, $"{f.Id}: {w}");
        }
    }

    [Fact]
    public void Fish_without_a_profile_keep_the_size_based_clue()
    {
        var unauthored = Roster.Where(f => f.Bite is null).ToList();
        Assert.Equal(Roster.Count - SpringLake.Length, unauthored.Count);
        foreach (var f in unauthored)
        {
            var expected = f.SizeCm.Max switch { <= 40 => Tug.Light, <= 85 => Tug.Strong, _ => Tug.Heavy };
            Assert.Equal(expected, FishingSession.TugOf(f));
        }
        // 2.5 + 6.5 * 0.2 .. 2.5 + 6.5 * 0.8 for a Strong default.
        var strong = FishingSession.WaitRangeFor(Get("smallmouth_bass"), Clues);
        Assert.Equal(3.8, strong.Min, 9);
        Assert.Equal(7.7, strong.Max, 9);
    }

    [Theory]
    [InlineData("walleye")]
    [InlineData("lake_trout")]
    public void Bite_clue_waits_land_inside_the_authored_range(string id)
    {
        var fish = Get(id);
        var conditions = new CastConditions(Season.Spring, Tide.High, 12, Weather.Clear, WaterType.Lake, "minnow");
        for (int seed = 0; seed < 25; seed++)
        {
            var s = new FishingSession([fish], Clues, new Random(seed));
            var events = new List<FishingEvent>();
            s.Cast(0.5, conditions, events);
            double waited = 0;
            for (double t = 0; t < 30 && !events.Any(e => e.Kind == FishingEventKind.Bite); t += 0.01)
            {
                if (s.State == FishingState.Waiting) waited += 0.01;
                events.Clear();
                s.Tick(0.01, false, events);
            }
            Assert.Equal(FishingState.Biting, s.State);
            Assert.InRange(waited, fish.Bite!.WaitSeconds.Min - 0.05, fish.Bite.WaitSeconds.Max + 0.05);
        }
    }

    [Fact]
    public void Solo_waits_ignore_authored_profiles_when_bite_clues_are_off()
    {
        var authored = Get("walleye");
        var plain = authored with { Bite = null };
        var conditions = new CastConditions(Season.Spring, Tide.High, 12, Weather.Clear, WaterType.Lake, "minnow");
        double BiteTime(FishDefinition f)
        {
            var s = new FishingSession([f], new FishingTuning(), new Random(7));
            var events = new List<FishingEvent>();
            s.Cast(0.5, conditions, events);
            for (int i = 0; i < 3000; i++)
            {
                events.Clear();
                s.Tick(0.01, false, events);
                if (events.Any(e => e.Kind == FishingEventKind.Bite)) return i;
            }
            return -1;
        }
        Assert.NotEqual(-1, BiteTime(plain));
        Assert.Equal(BiteTime(plain), BiteTime(authored));
    }

    [Fact]
    public void All_five_can_bite_in_a_spring_lake_with_the_lake_scene_baits()
    {
        var caught = new HashSet<string>();
        var rng = new Random(3);
        SpotFeature[][] spots = [[], [SpotFeature.Weeds], [SpotFeature.Rocks], [SpotFeature.Deep]];
        foreach (var bait in new[] { Baits.All[0], Baits.All[5] })
            foreach (var spot in spots)
                foreach (double hour in new[] { 6.0, 12, 18, 23 })
                {
                    var c = new CastConditions(Season.Spring, Tide.High, hour, Weather.Cloudy, WaterType.Lake, bait,
                        spot.ToHashSet());
                    for (int i = 0; i < 200; i++)
                        if (FishOdds.Roll(Roster, c, rng) is { } f) caught.Add(f.Id);
                }
        foreach (var id in SpringLake) Assert.Contains(id, caught);
    }

    [Fact]
    public void Changing_a_bite_profile_changes_the_content_hash()
    {
        var changed = Roster.Select(f => f.Id == "walleye"
            ? f with { Bite = f.Bite! with { Tug = Tug.Strong } } : f).ToList();
        var removed = Roster.Select(f => f.Id == "walleye" ? f with { Bite = null } : f).ToList();
        Assert.NotEqual(ContentHash.Of(Roster), ContentHash.Of(changed));
        Assert.NotEqual(ContentHash.Of(Roster), ContentHash.Of(removed));
    }

    private static string Json(string bite) => $$"""
        { "formatVersion": 1, "id": "test_fish", "name": "Test", "baseWeight": 10,
          "seasons": ["spring"], "waters": ["lake"],
          "mainFactors": [{ "kind": "bait", "is": "worm", "multiplier": 2 }],
          "sizeCm": { "min": 10, "max": 20 }, "sellValue": 1, "bite": {{bite}} }
        """;

    [Fact]
    public void Loader_reads_a_bite_profile()
    {
        var r = FishLoader.Load(Json("""{ "tug": "heavy", "waitSeconds": { "min": 3, "max": 6 } }"""), "t.json");
        Assert.True(r.Ok, string.Join("\n", r.Errors));
        Assert.Equal(new BiteProfile(Tug.Heavy, new WaitRange(3, 6)), r.Fish!.Bite);
    }

    [Theory]
    [InlineData("""{ "tug": "ferocious", "waitSeconds": { "min": 3, "max": 6 } }""")]
    [InlineData("""{ "tug": "light" }""")]
    [InlineData("""{ "tug": "light", "waitSeconds": { "min": 0, "max": 6 } }""")]
    [InlineData("""{ "tug": "light", "waitSeconds": { "min": 6, "max": 3 } }""")]
    [InlineData("""{ "tug": "light", "waitSeconds": { "min": 3, "max": 3.5 } }""")]
    [InlineData("""{ "tug": "light", "waitSeconds": { "min": 3, "max": 90 } }""")]
    [InlineData("""{ "tug": "light", "waitSeconds": { "min": 3, "max": 6 }, "extra": 1 }""")]
    public void Loader_rejects_bad_bite_profiles(string bite)
    {
        Assert.False(FishLoader.Load(Json(bite), "t.json").Ok);
    }
}
