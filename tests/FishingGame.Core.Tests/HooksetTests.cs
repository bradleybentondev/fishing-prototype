using FishingGame.Core.Fish;
using FishingGame.Core.Game;
using FishingGame.Core.Net;
using FishingGame.Core.Progression;

namespace FishingGame.Core.Tests;

/// <summary>
/// #24: Gentle and Firm hooksets resolved from tug clues, through the host, for the host's own seat and a guest,
/// at 0 and 200 ms RTT, with duplicate input, for every profile combination.
/// </summary>
public class HooksetTests
{
    private const ulong HostPeer = 1, AnglerId = 2, WatcherId = 3;

    /// <summary>Every profile: the two timed ones and each tug's choice, with and without a fight.</summary>
    public static readonly string[] Profiles =
    [
        """{"tension":false}""",
        "{}",
        """{"tug":"light","hookset":"gentle","tension":false}""",
        """{"tug":"light","hookset":"gentle","tension":true}""",
        """{"tug":"strong","hookset":"firm","tension":false}""",
        """{"tug":"strong","hookset":"firm","tension":true}""",
        """{"tug":"heavy","hookset":"gentle","tension":false}""",
        """{"tug":"heavy","hookset":"gentle","tension":true}""",
        """{"tug":"heavy","hookset":"firm","tension":false}""",
        """{"tug":"heavy","hookset":"firm","tension":true}""",
    ];

    public static IEnumerable<object[]> Matrix(bool choiceOnly)
    {
        foreach (var profile in Profiles)
        {
            if (choiceOnly && !profile.Contains("hookset")) continue;
            foreach (bool hostSeat in new[] { true, false })
                foreach (double rtt in new[] { 0, .2 })
                    yield return [profile, hostSeat, rtt];
        }
    }

    public static IEnumerable<object[]> AllProfiles() => Matrix(choiceOnly: false);
    public static IEnumerable<object[]> ChoiceProfiles() => Matrix(choiceOnly: true);

    [Theory]
    [MemberData(nameof(AllProfiles))]
    public void Correct_hookset_lands_once_and_a_duplicate_changes_nothing(string json, bool hostSeat, double rtt)
    {
        var r = new Rig(json, hostSeat, rtt);
        r.WaitForBite();
        r.Angler.Hook(r.Fish.Profile.Hookset);
        r.Angler.Hook(r.Fish.Profile.Hookset); // a double press, or a resent packet
        r.Step(.1 + rtt);
        Assert.Equal(r.Fish.Profile.Tension ? FishingState.Reeling : FishingState.AutoReeling, r.Angler.Line.State);
        r.PlayOut();

        Assert.Single(r.Own, e => e.Kind == FishingEventKind.Hooked);
        Assert.Equal(r.Fish.Id, Assert.Single(r.Own, e => e.Kind == FishingEventKind.Caught).Fish!.Id);
        Assert.Empty(r.Refusals); // the repeat arrived while the line was busy and is ignored silently
        r.AssertSpeciesHiddenUntilCaught();
        if (!r.Fish.Profile.Tension) Assert.DoesNotContain(r.Lines, l => l == FishingState.Reeling); // landed without a fight
    }

    [Theory]
    [MemberData(nameof(ChoiceProfiles))]
    public void Wrong_hookset_ends_the_bite_without_naming_the_fish(string json, bool hostSeat, double rtt)
    {
        var r = new Rig(json, hostSeat, rtt);
        r.WaitForBite();
        var wrong = r.Fish.Profile.Hookset == HookChoice.Gentle ? HookChoice.Firm : HookChoice.Gentle;
        r.Angler.Hook(wrong);
        r.Angler.Hook(wrong);
        r.Step(.2 + rtt);

        Assert.Equal(FishingState.Idle, r.Angler.Line.State);
        var miss = Assert.Single(r.Own, e => e.Kind == FishingEventKind.WrongHookset);
        Assert.Null(miss.Fish);
        Assert.DoesNotContain(r.Own, e => e.Kind is FishingEventKind.Hooked or FishingEventKind.Caught or FishingEventKind.Missed);
        // The duplicate is stale, not "too late": the wrong-hookset message stays the one the player reads.
        Assert.Equal(RejectCode.Stale, Assert.Single(r.Refusals).Code);
        Assert.Null(HookFeedback.Refused(r.Refusals[0]));
        r.AssertSpeciesHiddenUntilCaught();

        string text = HookFeedback.Ended(miss.Kind, r.Angler.CurrentBite)!;
        Assert.StartsWith("Wrong hookset.", text);
        Assert.DoesNotContain(r.Fish.Name, text);
    }

    [Theory]
    [MemberData(nameof(AllProfiles))]
    public void A_hook_after_the_bite_expired_is_too_late_once(string json, bool hostSeat, double rtt)
    {
        var r = new Rig(json, hostSeat, rtt);
        r.WaitForBite();
        r.Step(5, () => r.Host.LineState(AnglerId) == FishingState.Idle);
        Assert.Equal(FishingState.Idle, r.Host.LineState(AnglerId));
        r.Angler.Hook(r.Fish.Profile.Hookset);
        r.Angler.Hook(r.Fish.Profile.Hookset);
        r.Step(.2 + rtt);

        Assert.Null(Assert.Single(r.Own, e => e.Kind == FishingEventKind.Missed).Fish);
        Assert.DoesNotContain(r.Own, e => e.Kind is FishingEventKind.Hooked or FishingEventKind.Caught);
        Assert.Equal([RejectCode.TooLate, RejectCode.Stale], r.Refusals.Select(m => m.Code));
        Assert.StartsWith("Too late.", HookFeedback.Refused(r.Refusals[0]));
        Assert.StartsWith("Too slow.", HookFeedback.Ended(FishingEventKind.Missed, r.Angler.CurrentBite));
        r.AssertSpeciesHiddenUntilCaught();
    }

    [Theory]
    [MemberData(nameof(AllProfiles))]
    public void Cancelling_after_a_correct_hook_lands_nothing(string json, bool hostSeat, double rtt)
    {
        var r = new Rig(json, hostSeat, rtt);
        r.WaitForBite();
        r.Angler.Hook(r.Fish.Profile.Hookset);
        r.Step(.05 + rtt / 2); // the hook has reached the host; auto-reel lasts 0.65 s
        Assert.NotEqual(FishingState.Idle, r.Host.LineState(AnglerId));
        r.Angler.Cancel();
        r.Angler.Cancel();
        r.Step(2);

        Assert.Equal(FishingState.Idle, r.Angler.Line.State);
        Assert.Single(r.Own, e => e.Kind == FishingEventKind.Cancelled);
        Assert.DoesNotContain(r.Own, e => e.Kind == FishingEventKind.Caught);
        Assert.Equal("Reeled in.", HookFeedback.Ended(FishingEventKind.Cancelled, null));
        r.AssertSpeciesHiddenUntilCaught();
    }

    [Fact]
    public void Ferocious_bites_with_opposite_answers_send_identical_clues()
    {
        // The host keeps the answer: a gentle and a firm ferocious fish look the same on the wire.
        byte[] Clue(string hookset)
        {
            var r = new Rig($$"""{"tug":"heavy","hookset":"{{hookset}}","tension":true}""", hostSeat: false, rtt: 0);
            r.WaitForBite();
            var bite = r.Angler.CurrentBite!;
            Assert.Equal("Heavy", bite.Tug); // the wire value stays Heavy
            return ServerCodec.Encode(bite with { Seconds = 0, CastId = 0 });
        }
        Assert.Equal(Clue("gentle"), Clue("firm"));
    }

    [Fact]
    public void Heavy_is_presented_as_ferocious_and_prompts_never_give_the_answer()
    {
        var heavy = new BiteSignal(AnglerId, "Heavy", 3, 1, RequiresChoice: true);
        Assert.Equal("Ferocious tug! Space: Gentle | Shift+Space: Firm", HookFeedback.Prompt(heavy));
        Assert.Equal("Light tug! Press Space", HookFeedback.Prompt(heavy with { Tug = "Light", RequiresChoice = false }));
        Assert.Equal("Ferocious", FishingSession.DisplayName("Heavy"));
        Assert.Equal("Strong", FishingSession.DisplayName(TugClass.Strong));
        Assert.Equal("Heavy", FishingSession.TugFor(new FishDefinition
        {
            FormatVersion = 1, Id = "big", Name = "Big", BaseWeight = 1, Seasons = [Season.Spring],
            Waters = [WaterType.Lake], MainFactors = [], SizeCm = new(100, 200), SellValue = 1,
        }));

        // Light and Strong teach the public rule; Ferocious points at the journal instead of an answer.
        Assert.Contains("Light tugs want a Gentle set", HookFeedback.Ended(FishingEventKind.WrongHookset, heavy with { Tug = "Light" }));
        Assert.Contains("Strong tugs want a Firm set", HookFeedback.Ended(FishingEventKind.WrongHookset, heavy with { Tug = "Strong" }));
        string ferocious = HookFeedback.Ended(FishingEventKind.WrongHookset, heavy)!;
        Assert.Contains("journal", ferocious);
        Assert.DoesNotContain("Gentle", ferocious);
        Assert.DoesNotContain("Firm", ferocious);
    }

    [Fact]
    public void Shipped_ferocious_fish_need_opposite_hooksets_that_the_journal_records_once_caught()
    {
        var roster = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "data", "fish"), "*.json")
            .Select(f => FishLoader.Load(File.ReadAllText(f), f)).ToList();
        Assert.All(roster, r => Assert.True(r.Ok, string.Join("; ", r.Errors)));
        var ferocious = roster.Select(r => r.Fish!)
            .Where(f => FishingSession.TugOf(f) == TugClass.Heavy && f.Profile.RequiresChoice).ToList();

        Assert.Equal(new HashSet<HookChoice> { HookChoice.Gentle, HookChoice.Firm }, ferocious.Select(f => f.Profile.Hookset).ToHashSet());
        Assert.All(ferocious, f => Assert.True(f.Profile.Tension, f.Id)); // same cue flags, so only the species decides
        var muskie = ferocious.Single(f => f.Id == "muskellunge");
        Assert.Equal("Ferocious tug: set the hook Firm.", Journal.HooksetHint(muskie));
        Assert.Equal("Ferocious tug: set the hook Gentle.", Journal.HooksetHint(ferocious.Single(f => f.Id == "lake_sturgeon")));
        Assert.Equal("Light tug: set the hook Gentle.", Journal.HooksetHint(roster.Single(r => r.Fish!.Id == "walleye").Fish!));
        Assert.Null(Journal.HooksetHint(roster.Single(r => r.Fish!.Id == "yellow_perch").Fish!));
    }

    [Fact]
    public void New_wire_values_round_trip()
    {
        var news = new FishingNews(AnglerId, FishingEventKind.WrongHookset, "", 0, 7);
        Assert.True(ServerCodec.TryDecode(ServerCodec.Encode(news), out var decoded, out _));
        Assert.Equal(news, decoded);
        var late = new ActionRejected(MessageType.HookSet, RejectCode.TooLate);
        Assert.True(ServerCodec.TryDecode(ServerCodec.Encode(late), out decoded, out _));
        Assert.Equal(late, decoded);
    }

    /// <summary>A host, the angler (host seat or guest) and a second player watching, on one delayed hub.</summary>
    private sealed class Rig
    {
        private const double Dt = .025;
        private readonly LoopbackHub _hub;
        public GameHost Host { get; }
        public GameClient Angler { get; }
        public FishDefinition Fish { get; }
        public List<FishingEvent> Own { get; } = [];
        public List<FishingEvent> Seen { get; } = [];
        public List<ActionRejected> Refusals { get; } = [];
        public List<BiteSignal> Clues { get; } = [];
        public List<FishingState> Lines { get; } = [];

        public Rig(string json, bool hostSeat, double rtt)
        {
            Fish = Fixture(json);
            _hub = new LoopbackHub { OneWayDelaySeconds = rtt / 2 };
            Host = new GameHost(_hub.Connect(HostPeer), [Fish], new Random(7), new FishingTuning { BiteClues = true })
            {
                LocalPlayerId = hostSeat ? AnglerId : WatcherId,
                RandomSpotEvents = false,
            };
            Angler = Join(AnglerId);
            var watcher = Join(WatcherId);
            Angler.OwnNews += Own.Add;
            Angler.Refused += Refusals.Add;
            watcher.OtherNews += (id, e) => { if (id == Angler.Id) Seen.Add(e); };
            watcher.BiteReceived += Clues.Add;
            Step(.5 + rtt);
            Assert.True(Angler.Welcomed && watcher.Welcomed);
            Angler.Cast(0, .5, "worm");
        }

        private readonly List<GameClient> _clients = [];

        private GameClient Join(ulong id)
        {
            var c = new GameClient(_hub.Connect(id), HostPeer, [Fish]);
            Host.AddMember(id);
            c.Connect();
            _clients.Add(c);
            return c;
        }

        public void Step(double seconds, Func<bool>? until = null)
        {
            for (double t = 0; t < seconds; t += Dt)
            {
                _hub.Advance(Dt);
                Host.Tick(Dt);
                foreach (var c in _clients) c.Tick(Dt);
                if (Lines.Count == 0 || Lines[^1] != Angler.Line.State) Lines.Add(Angler.Line.State);
                if (until?.Invoke() == true) return;
            }
        }

        public void WaitForBite()
        {
            Step(30, () => Angler.Line.State == FishingState.Biting && Angler.CurrentBite != null);
            Assert.Equal(FishingState.Biting, Angler.Line.State);
            Assert.Equal(Fish.Profile.RequiresChoice, Angler.CurrentBite!.RequiresChoice);
            Assert.Equal(Fish.Profile.Tension, Angler.CurrentBite.Tension);
            Assert.Equal(FishingSession.TugFor(Fish), Angler.CurrentBite.Tug);
        }

        public void PlayOut()
        {
            Step(30, () =>
            {
                if (Angler.Line.State == FishingState.Reeling)
                    Angler.SetReeling(!Angler.Line.Thrashing && !Angler.Line.WindingUp && Angler.Line.Tension < .7);
                return Own.Any(e => e.Kind is FishingEventKind.Caught or FishingEventKind.LineSnapped or FishingEventKind.GotAway);
            });
            Step(.5);
        }

        /// <summary>Neither the angler nor anyone watching learns the species before it is caught.</summary>
        public void AssertSpeciesHiddenUntilCaught()
        {
            foreach (var log in new[] { Own, Seen })
                Assert.All(log.Where(e => e.Kind != FishingEventKind.Caught), e => Assert.Null(e.Fish));
            Assert.NotEmpty(Clues);
        }
    }

    private static FishDefinition Fixture(string profile)
    {
        string json = $$"""
        {
          "formatVersion": 1, "id": "test_fish", "name": "Test Fish", "profile": {{profile}},
          "baseWeight": 30, "waters": ["lake"], "seasons": ["spring", "summer", "autumn", "winter"],
          "mainFactors": [{"kind":"bait","is":"worm","multiplier":2.5}],
          "sizeCm": {"min":12,"max":30}, "sellValue": 5
        }
        """;
        var result = FishLoader.Load(json, "hookset fixture");
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        return result.Fish!;
    }
}
