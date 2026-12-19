using FishingGame.Core.Fish;

namespace FishingGame.Core.Tests;

public class FishingSessionTests
{
    private const double Dt = 1.0 / 60;
    private static readonly FishingTuning Tuning = new();

    private static IReadOnlyList<FishDefinition> Roster(params FishDefinition[] fish) => fish;

    private static FishDefinition Fish(string id, double minCm = 10, double maxCm = 25) => new()
    {
        FormatVersion = 1, Id = id, Name = id, BaseWeight = 10,
        Seasons = [Season.Summer], TimeWindows = [new TimeWindow(0, 24)], Waters = [WaterType.Lake],
        MainFactors = [new(FactorKind.Weather, "rain", 2), new(FactorKind.Bait, "worm", 2)],
        SizeCm = new SizeRange(minCm, maxCm), SellValue = 1,
    };

    private static readonly CastConditions Lake = new(Season.Summer, Tide.High, 12, Weather.Clear, WaterType.Lake, "worm");

    /// <summary>Ticks until an event of one of the kinds arrives, or the time limit passes.</summary>
    private static FishingEvent? RunUntil(FishingSession s, Func<FishingSession, bool> reel, double maxSeconds, params FishingEventKind[] kinds)
    {
        var events = new List<FishingEvent>();
        for (double t = 0; t < maxSeconds; t += Dt)
        {
            events.Clear();
            s.Tick(Dt, reel(s), events);
            var hit = events.FirstOrDefault(e => kinds.Contains(e.Kind));
            if (hit is not null) return hit;
        }
        return null;
    }

    private static FishingSession HookedSession(FishDefinition fish, int seed)
    {
        var s = new FishingSession(Roster(fish), Tuning, new Random(seed));
        var events = new List<FishingEvent>();
        s.Cast(0.5, Lake, events);
        Assert.NotNull(RunUntil(s, _ => false, 30, FishingEventKind.Bite));
        s.PressHook(events, fish.Profile.Hookset);
        Assert.Contains(s.State, new[] { FishingState.Reeling, FishingState.AutoReeling });
        return s;
    }

    [Fact]
    public void Full_loop_cast_land_bite_hook()
    {
        var s = new FishingSession(Roster(Fish("a")), Tuning, new Random(1));
        var events = new List<FishingEvent>();
        Assert.True(s.Cast(1, Lake, events));
        Assert.Equal(FishingState.Casting, s.State);
        Assert.Equal(Tuning.MaxCastMeters, s.CastDistance);
        Assert.False(s.Cast(1, Lake, events));

        Assert.NotNull(RunUntil(s, _ => false, 5, FishingEventKind.Landed));
        Assert.Equal(FishingState.Waiting, s.State);
        Assert.NotNull(RunUntil(s, _ => false, 30, FishingEventKind.Bite));
        Assert.Equal(FishingState.Biting, s.State);

        events.Clear();
        s.PressHook(events);
        Assert.Equal(FishingEventKind.Hooked, events.Single().Kind);
        Assert.InRange(s.HookedSizeCm, 10, 25);
        Assert.Equal(Tuning.StartProgress, s.Progress);
    }

    [Fact]
    public void Nothing_bites_outside_the_season()
    {
        var s = new FishingSession(Roster(Fish("a")), Tuning, new Random(1));
        s.Cast(0.5, Lake with { Season = Season.Winter }, []);
        var e = RunUntil(s, _ => false, Tuning.NothingBitesSeconds + 2, FishingEventKind.NothingBiting, FishingEventKind.Bite);
        Assert.Equal(FishingEventKind.NothingBiting, e!.Kind);
        Assert.Equal(FishingState.Idle, s.State);
    }

    [Fact]
    public void Ignoring_a_bite_misses_it()
    {
        var s = new FishingSession(Roster(Fish("a")), Tuning, new Random(2));
        s.Cast(0.5, Lake, []);
        RunUntil(s, _ => false, 30, FishingEventKind.Bite);
        var e = RunUntil(s, _ => false, 2, FishingEventKind.Missed);
        Assert.NotNull(e);
        Assert.Equal(FishingState.Idle, s.State);
    }

    [Fact]
    public void Hooking_during_the_wait_spooks_the_fish()
    {
        var s = new FishingSession(Roster(Fish("a")), Tuning, new Random(3));
        s.Cast(0.5, Lake, []);
        RunUntil(s, _ => false, 5, FishingEventKind.Landed);
        var events = new List<FishingEvent>();
        s.PressHook(events);
        Assert.Equal(FishingEventKind.TooEarly, events.Single().Kind);
        Assert.Equal(FishingState.Waiting, s.State);
    }

    [Fact]
    public void Cancel_returns_to_idle()
    {
        var s = new FishingSession(Roster(Fish("a")), Tuning, new Random(4));
        var events = new List<FishingEvent>();
        s.Cast(0.5, Lake, events);
        s.Cancel(events);
        Assert.Equal(FishingState.Idle, s.State);
        Assert.Equal(FishingEventKind.Cancelled, events.Last().Kind);
    }

    [Fact]
    public void Never_reeling_lets_the_fish_get_away()
    {
        var s = HookedSession(Fish("a"), 5);
        Assert.Equal(FishingEventKind.GotAway, RunUntil(s, _ => false, 60, FishingEventKind.GotAway, FishingEventKind.Caught, FishingEventKind.LineSnapped)!.Kind);
    }

    /// <summary>Reel while the fish rests, let go while it thrashes or when tension gets high.</summary>
    private static bool Skilled(FishingSession s) => !s.FishThrashing && !s.FishWindingUp && s.Tension < 0.75;

    private static bool Mashing(FishingSession s) => true;

    private static double CatchRate(FishDefinition fish, Func<FishingSession, bool> strategy, int trials = 200)
    {
        int caught = 0;
        for (int seed = 0; seed < trials; seed++)
        {
            var s = HookedSession(fish, seed);
            var e = RunUntil(s, strategy, 120, FishingEventKind.Caught, FishingEventKind.GotAway, FishingEventKind.LineSnapped);
            if (e?.Kind == FishingEventKind.Caught) caught++;
        }
        return caught / (double)trials;
    }

    public static TheoryData<string> ShippedFish()
    {
        var data = new TheoryData<string>();
        foreach (var f in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "data", "fish"), "*.json").Order())
            data.Add(Path.GetFileName(f));
        return data;
    }

    private static FishDefinition LoadShipped(string file)
    {
        var fish = FishLoader.Load(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "fish", file)), file).Fish!;
        // Same fish, opened up to the test conditions so it always bites.
        return fish with
        {
            Seasons = [Season.Summer], TimeWindows = [new TimeWindow(0, 24)], Waters = [WaterType.Lake],
        };
    }

    [Theory]
    [MemberData(nameof(ShippedFish))]
    public void Skilled_play_lands_almost_every_shipped_fish(string file) =>
        Assert.InRange(CatchRate(LoadShipped(file), Skilled), 0.9, 1.0);

    [Fact]
    public void Mashing_the_reel_snaps_the_line_on_the_strongest_fish() =>
        Assert.InRange(CatchRate(LoadShipped("striped_bass.json"), Mashing), 0, 0.2);

    [Fact]
    public void Strength_grows_with_species_and_individual_size()
    {
        var small = Fish("small", 10, 25);
        var big = Fish("big", 45, 120);
        Assert.True(FishingSession.StrengthOf(big, 45) > FishingSession.StrengthOf(small, 25));
        Assert.True(FishingSession.StrengthOf(big, 120) > FishingSession.StrengthOf(big, 45));
        Assert.InRange(FishingSession.StrengthOf(big, 120), 0.4, 1.2);
    }
}

public class FishingWindupTests
{
    [Fact]
    public void Every_thrash_is_preceded_by_a_windup()
    {
        var fish = FishLoader.Load(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "fish", "striped_bass.json")), "bass").Fish!
            with { Seasons = [Season.Summer], TimeWindows = [new TimeWindow(0, 24)], Waters = [WaterType.Lake] };
        var c = new CastConditions(Season.Summer, Tide.High, 12, Weather.Clear, WaterType.Lake, "minnow");
        var s = new FishingSession([fish], new FishingTuning(), new Random(11));
        var ev = new List<FishingEvent>();
        s.Cast(0.5, c, ev);
        while (s.State != FishingState.Biting) s.Tick(1.0 / 60, false, ev);
        s.PressHook(ev);

        bool wasWindingUp = false, sawThrashStart = false, prevThrash = s.FishThrashing;
        for (int i = 0; i < 60 * 20 && s.State == FishingState.Reeling; i++)
        {
            s.Tick(1.0 / 60, false, ev);
            if (s.FishThrashing && !prevThrash) { Assert.True(wasWindingUp); sawThrashStart = true; }
            wasWindingUp = s.FishWindingUp;
            prevThrash = s.FishThrashing;
        }
        Assert.True(sawThrashStart);
    }
}
