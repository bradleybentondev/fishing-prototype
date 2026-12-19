using FishingGame.Core.Fish;
using FishingGame.Core.Game;
using FishingGame.Core.Net;

namespace FishingGame.Core.Tests;

public class FishingProfileTests
{
    [Theory]
    [InlineData(false, false, .9)]
    [InlineData(false, true, 1.15)]
    [InlineData(true, false, 1.5)]
    [InlineData(true, true, 1.75)]
    public void Bite_expires_at_the_configured_deadline(bool choice, bool guest, double expected)
    {
        AssertWindow(new BiteWindows(), choice, guest, expected);
        var custom = BiteWindows.Parse("""{"timedSeconds":1.2,"choiceSeconds":2,"guestExtraSeconds":0.4}""");
        AssertWindow(custom, choice, guest, (choice ? 2 : 1.2) + (guest ? .4 : 0));
    }

    private static void AssertWindow(BiteWindows windows, bool choice, bool guest, double expected)
    {
        var fish = Fixture(choice ? """{"tug":"strong","hookset":"firm"}""" : "{}").Fish!;
        var hub = new LoopbackHub();
        var host = new GameHost(hub.Connect(1), [fish], new Random(2), new FishingTuning { Windows = windows })
        {
            LocalPlayerId = 2
        };
        ulong id = guest ? 3UL : 2UL;
        var client = new GameClient(hub.Connect(id), 1, [fish]);
        host.AddMember(id);
        client.Connect();
        host.Tick(0);
        client.Tick(0);
        Assert.True(client.Welcomed);
        client.Cast(0, .5, "worm");
        for (int i = 0; i < 500 && host.LineState(id) != FishingState.Biting; i++) host.Tick(.025);
        Assert.Equal(FishingState.Biting, host.LineState(id));
        host.Tick(expected - .001);
        Assert.Equal(FishingState.Biting, host.LineState(id));
        host.Tick(.002);
        Assert.Equal(FishingState.Idle, host.LineState(id));
    }

    [Theory]
    [InlineData("""{"choiceSeconds":0}""")]
    [InlineData("""{"timedSeconds":-1}""")]
    [InlineData("""{"guestExtraSeconds":-0.1}""")]
    [InlineData("""{"choiceSecond":2}""")]
    public void Invalid_timing_edits_do_not_silently_change_play(string json) =>
        Assert.Throws<System.Text.Json.JsonException>(() => BiteWindows.Parse(json));

    private static FishLoadResult Fixture(string profile)
    {
        const string template = """
        {
          "formatVersion": 1, "id": "test_perch", "name": "Test Perch",
          "baseWeight": 30, "waters": ["lake"],
          "seasons": ["spring", "summer", "autumn", "winter"],
          "mainFactors": [
            {"kind":"bait","is":"worm","multiplier":2.5},
            {"kind":"time","is":"day","multiplier":2.5}
          ],
          "sizeCm": {"min":12,"max":30}, "sellValue":5
        }
        """;
        string json = profile == "" ? template : template.Insert(1, "\"profile\":" + profile + ",");
        return FishLoader.Load(json, "profile fixture");
    }

    [Theory]
    [InlineData("""{"tension":false}""", HookChoice.Timed, false)]
    [InlineData("""{"tug":"light","hookset":"gentle","tension":false}""", HookChoice.Gentle, false)]
    [InlineData("{}", HookChoice.Timed, true)]
    [InlineData("""{"tug":"strong","hookset":"firm","tension":true}""", HookChoice.Firm, true)]
    public void Four_profiles_play_through_the_host_at_200ms_RTT(string json, HookChoice choice, bool fight)
    {
        var fish = Fixture(json).Fish!;
        var hub = new LoopbackHub { OneWayDelaySeconds = .1 };
        var host = new GameHost(hub.Connect(1), [fish], new Random(1), new FishingTuning { BiteClues = true });
        var c = new GameClient(hub.Connect(2), 1, [fish]);
        var log = new List<FishingEvent>();
        c.OwnNews += log.Add;
        host.AddMember(c.Id);
        c.Connect();
        void Step()
        {
            hub.Advance(.025);
            host.Tick(.025);
            c.Tick(.025);
        }
        for (int i = 0; i < 15; i++) Step();
        Assert.True(c.Welcomed);
        c.Cast(0, .5, "worm");
        for (int i = 0; i < 500 && c.Line.State != FishingState.Biting; i++) Step();
        Assert.Equal(FishingState.Biting, c.Line.State);
        Assert.Null(log.Single(e => e.Kind == FishingEventKind.Bite).Fish);
        Assert.Equal(choice != HookChoice.Timed, c.CurrentBite!.RequiresChoice);
        Assert.Equal(fight, c.CurrentBite.Tension);
        Assert.Equal(choice == HookChoice.Firm ? "Strong" : "Light", c.CurrentBite.Tug);

        c.Hook(choice);
        c.Hook(choice);
        for (int i = 0; i < 12; i++) Step();
        Assert.Equal(fight ? FishingState.Reeling : FishingState.AutoReeling, c.Line.State);
        for (int i = 0; i < 1000 && c.Line.State != FishingState.Idle; i++)
        {
            if (fight) c.SetReeling(!c.Line.Thrashing && !c.Line.WindingUp && c.Line.Tension < .7);
            Step();
        }
        Assert.Equal(FishingState.Idle, c.Line.State);
        Assert.Single(log, e => e.Kind == FishingEventKind.Hooked);
        Assert.Equal(fish.Id, Assert.Single(log, e => e.Kind == FishingEventKind.Caught).Fish!.Id);
    }

    [Theory]
    [InlineData("""{"hookset":"gentle"}""")]
    [InlineData("""{"tug":"light","hookset":"firm"}""")]
    [InlineData("""{"tug":"strong","hookset":"gentle"}""")]
    [InlineData("""{"tug":"unknown"}""")]
    [InlineData("""{"hookset":"unknown"}""")]
    [InlineData("""{"hookset":1}""")]
    [InlineData("null")]
    public void Invalid_profiles_are_rejected(string json) => Assert.False(Fixture(json).Ok);

    [Fact]
    public void Profile_tug_sets_the_cue_and_its_wait_band_unless_a_wait_is_authored()
    {
        var fish = Fixture("""{"tug":"strong","hookset":"firm"}""").Fish!;
        var tuning = new FishingTuning { BiteClues = true };
        var wait = new WaitRange(3, 6);
        var authored = fish with { Profile = fish.Profile with { WaitSeconds = wait } };
        Assert.Equal("Strong", FishingSession.TugFor(authored));
        Assert.Equal(wait, FishingSession.WaitRangeFor(authored, tuning));
        Assert.Equal(tuning.MinWaitSeconds + .2 * (tuning.MaxWaitSeconds - tuning.MinWaitSeconds),
            FishingSession.WaitRangeFor(fish, tuning).Min, 6);
    }

    [Fact]
    public void Omitted_profile_preserves_timed_hook_and_manual_tension()
    {
        var legacy = Fixture("").Fish!;
        Assert.Equal(HookChoice.Timed, legacy.Profile.Hookset);
        Assert.True(legacy.Profile.Tension);
        Assert.Null(legacy.Profile.Tug);
        Assert.Equal(ContentHash.Of([legacy]), ContentHash.Of([Fixture("{}").Fish!]));
    }

    [Fact]
    public void Each_profile_setting_changes_content_matching()
    {
        var f = Fixture("""{"tug":"heavy","hookset":"gentle"}""").Fish!;
        foreach (var profile in new[] { f.Profile with { Tug = TugClass.Light },
            f.Profile with { Hookset = HookChoice.Firm }, f.Profile with { Tension = false } })
            Assert.NotEqual(ContentHash.Of([f]), ContentHash.Of([f with { Profile = profile }]));
        Assert.False(MessageCodec.TryDecode([(byte)MessageType.HookSet, 255], out _, out _));
    }

    [Theory]
    [InlineData(HookChoice.Timed)]
    [InlineData(HookChoice.Firm)]
    [InlineData(HookChoice.Gentle)]
    public void Wrong_or_missing_choice_misses_and_cancel_stops_auto_landing(HookChoice choice)
    {
        var fish = Fixture("""{"tug":"heavy","hookset":"gentle","tension":false}""").Fish!;
        var s = new FishingSession([fish], new FishingTuning(), new Random(4));
        List<FishingEvent> events = [];
        s.Cast(.5, new(Season.Summer, Tide.High, 12, Weather.Clear, WaterType.Lake, "worm"), events);
        s.Tick(1, false, events);
        s.Tick(10, false, events);
        Assert.Equal(FishingState.Biting, s.State);
        s.PressHook(events, choice);
        if (choice == HookChoice.Gentle)
        {
            s.Tick(.3, true, events);
            Assert.InRange(s.Progress, .1, .9);
            Assert.Equal(0, s.Tension);
            s.Cancel(events);
        }
        else
        {
            var miss = events.Last();
            Assert.Equal(FishingEventKind.WrongHookset, miss.Kind);
            Assert.Null(miss.Fish); // a wrong answer never names the species
        }
        s.Tick(2, true, events);
        Assert.Equal(FishingState.Idle, s.State);
        Assert.DoesNotContain(events, e => e.Kind == FishingEventKind.Caught);
    }
}
