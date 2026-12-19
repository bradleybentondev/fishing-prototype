using FishingGame.Core.Fish;
using FishingGame.Core.Game;
using FishingGame.Core.Net;
using FishingGame.Core.World;

namespace FishingGame.Core.Tests;

public class GameHostTests
{
    private const float SpawnX = WorldMap.SpawnX, SpawnZ = WorldMap.SpawnZ;

    [Fact]
    public void Spot_event_rolls_always_select_a_real_saltwater_zone()
    {
        var host = new GameHost(new LoopbackHub().Connect(1), Lobby.Roster, new Random(42));
        var seen = new HashSet<WaterType>();
        host.World.SpotEventStarted += e => seen.Add(e.Water);
        for (int i = 0; i < 200; i++) host.Tick(host.World.SecondsPerHour);
        Assert.Contains(WaterType.Coast, seen);
        Assert.Contains(WaterType.Offshore, seen);
    }

    [Fact]
    public void A_matching_client_is_welcomed_and_gets_the_world()
    {
        var lobby = new Lobby();
        lobby.Host.World.SetWeather(Weather.Fog);
        var c = lobby.Join(10);
        lobby.Run(0.1);

        Assert.True(c.Welcomed);
        Assert.Contains(10ul, lobby.Host.Players);
        Assert.Equal(Weather.Fog, c.World.Weather);
        Assert.Equal(lobby.Host.World.TimeOfDayHours, c.World.TimeOfDayHours, 2);
    }

    [Fact]
    public void Different_fish_data_is_turned_away()
    {
        var lobby = new Lobby();
        var c = lobby.Join(10, roster: Lobby.Roster.Skip(1).ToList());
        lobby.Run(0.1);

        Assert.False(c.Welcomed);
        Assert.Equal("Your fish data differs from the host's", c.RejectedReason);
        Assert.DoesNotContain(10ul, lobby.Host.Players);
    }

    [Fact]
    public void Nothing_counts_before_hello()
    {
        var lobby = new Lobby();
        var c = lobby.Join(10, hello: false);
        var refused = new List<ActionRejected>();
        c.Refused += refused.Add;
        c.Cast(0, 0.5, "worm");
        lobby.Run(0.1);

        Assert.Equal(FishingState.Idle, lobby.Host.LineState(10));
        Assert.Equal(RejectCode.NotHelloFirst, Assert.Single(refused).Code);
    }

    [Fact]
    public void A_bot_lands_fish_through_the_host()
    {
        var lobby = new Lobby();
        var bot = lobby.AddBot(10, SpawnX, SpawnZ, 0);
        var caught = new List<FishingEvent>();
        bot.Client.OwnNews += e => { if (e.Kind == FishingEventKind.Caught) caught.Add(e); };
        lobby.Run(120, () => caught.Count >= 3);

        Assert.True(caught.Count >= 3, $"caught {caught.Count}, snapped {bot.Snapped}, escaped {bot.Escaped}");
        Assert.All(caught, e => Assert.Contains(WaterType.Lake, e.Fish!.Waters));
    }

    [Theory]
    [InlineData(3.14159f, RejectCode.LandsOnLand)] // facing away from the lake
    public void Casting_onto_land_is_refused(float yaw, RejectCode code)
    {
        var lobby = new Lobby();
        var c = lobby.Join(10);
        var refused = new List<ActionRejected>();
        c.Refused += refused.Add;
        lobby.Run(0.1);
        c.Cast(yaw, 0.5, "worm");
        lobby.Run(0.1);

        Assert.Equal(code, Assert.Single(refused).Code);
        Assert.Equal(FishingState.Idle, lobby.Host.LineState(10));
    }

    [Fact]
    public void Unknown_bait_and_double_casts_are_refused()
    {
        var lobby = new Lobby();
        var c = lobby.Join(10);
        var refused = new List<RejectCode>();
        c.Refused += r => refused.Add(r.Code);
        lobby.Run(0.1);

        c.Cast(0, 0.5, "dynamite");
        lobby.Run(1.1);
        c.Cast(0, 0.5, "worm");
        lobby.Run(1.1);
        c.Cast(0, 0.5, "worm"); // line already out
        lobby.Run(0.1);

        Assert.Equal([RejectCode.UnknownBait, RejectCode.Busy], refused);
        Assert.NotEqual(FishingState.Idle, lobby.Host.LineState(10));
    }

    [Fact]
    public void Cast_spam_is_rate_limited()
    {
        var lobby = new Lobby();
        var c = lobby.Join(10);
        lobby.Run(0.1);
        int casts = 0;
        c.OwnNews += e => { if (e.Kind == FishingEventKind.Cast) casts++; };
        for (int i = 0; i < 20; i++) { c.Cast(0, 0.5, "worm"); c.Cancel(); }
        lobby.Run(0.2);
        Assert.Equal(1, casts);
    }

    [Fact]
    public void Teleports_and_walking_on_water_are_put_back()
    {
        var lobby = new Lobby();
        var c = lobby.Join(10);
        var corrections = new List<(float X, float Z)>();
        c.Corrected += (x, _, z) => corrections.Add((x, z));
        lobby.Run(0.1);

        c.Move(SpawnX + 30, 0, SpawnZ, 0); // 30 m in a tick
        lobby.Run(0.2);
        c.Move(SpawnX, 0, -20, 0); // into the lake
        lobby.Run(0.2);

        Assert.Equal(2, corrections.Count);
        Assert.Equal((SpawnX, SpawnZ), lobby.Host.PositionOf(10));
    }

    [Fact]
    public void Walking_is_accepted_and_others_see_it()
    {
        var lobby = new Lobby();
        var a = lobby.Join(10);
        var b = lobby.Join(11);
        lobby.Run(0.1);

        for (int i = 1; i <= 30; i++)
        {
            a.Move(SpawnX + i * 0.08f, 0, SpawnZ + 2, 0.5f);
            lobby.Run(1.0 / 15);
        }
        lobby.Run(0.3);

        var (x, _) = lobby.Host.PositionOf(10);
        Assert.Equal(SpawnX + 2.4f, x, 1);
        Assert.Equal(SpawnX + 2.4f, b.Others[10].X, 1);
        Assert.Equal(0.5f, b.Others[10].Yaw, 2);
    }

    [Fact]
    public void Players_cannot_walk_off_with_a_line_out()
    {
        var lobby = new Lobby();
        var c = lobby.Join(10);
        int corrections = 0;
        c.Corrected += (_, _, _) => corrections++;
        lobby.Run(0.1);
        c.Cast(0, 0.5, "worm");
        lobby.Run(1);
        c.Move(SpawnX + 1, 0, SpawnZ, 0);
        lobby.Run(0.2);
        Assert.Equal(1, corrections);
    }

    [Fact]
    public void Everyone_sees_each_others_lines_and_catches()
    {
        var lobby = new Lobby();
        var bot = lobby.AddBot(10, SpawnX, SpawnZ, 0);
        var watcher = lobby.Join(11);
        var news = new List<FishingEvent>();
        bool sawLine = false;
        watcher.OtherNews += (id, e) => { if (id == 10) news.Add(e); };
        lobby.Run(90, () =>
        {
            if (watcher.Others.TryGetValue(10, out var p) && p.Line.State == FishingState.Reeling) sawLine = true;
            return news.Any(e => e.Kind == FishingEventKind.Caught);
        });

        Assert.True(sawLine);
        Assert.Contains(news, e => e.Kind == FishingEventKind.Caught && e.Fish is not null);
    }

    [Fact]
    public void A_bite_does_not_say_which_fish()
    {
        var lobby = new Lobby();
        var bot = lobby.AddBot(10, SpawnX, SpawnZ, 0);
        var bites = new List<FishingEvent>();
        bot.Client.OwnNews += e => { if (e.Kind == FishingEventKind.Bite) bites.Add(e); };
        lobby.Run(30, () => bites.Count > 0);
        Assert.Null(Assert.Single(bites).Fish);
    }

    [Fact]
    public void Chum_is_shared_and_only_the_thrower_pays()
    {
        var lobby = new Lobby();
        var a = lobby.Join(10);
        var b = lobby.Join(11);
        var paidA = new List<Rarity>();
        var paidB = new List<Rarity>();
        a.OwnChumThrown += paidA.Add;
        b.OwnChumThrown += paidB.Add;
        lobby.Run(0.1);

        a.ThrowChum(0, Rarity.Common);
        lobby.Run(0.1);
        a.ThrowChum(0, Rarity.Common); // inside the 30 s rate limit
        lobby.Run(0.1);

        Assert.Equal([Rarity.Common], paidA);
        Assert.Empty(paidB);
        var slick = Assert.Single(b.World.SpotEvents);
        Assert.Equal(WorldEvent.Chum, slick.Kind);
        Assert.Equal(10ul, slick.ByPlayer);
        Assert.Single(lobby.Host.World.SpotEvents);
    }

    [Fact]
    public void Chum_on_land_is_refused()
    {
        var lobby = new Lobby();
        var a = lobby.Join(10);
        var refused = new List<ActionRejected>();
        a.Refused += refused.Add;
        lobby.Run(0.1);
        a.ThrowChum(3.14159f, Rarity.Common);
        lobby.Run(0.1);
        Assert.Equal(new ActionRejected(MessageType.ChumThrow, RejectCode.LandsOnLand), Assert.Single(refused));
        Assert.Empty(lobby.Host.World.SpotEvents);
    }

    [Fact]
    public void A_late_joiner_gets_the_active_slicks()
    {
        var lobby = new Lobby();
        var a = lobby.Join(10);
        lobby.Run(0.1);
        a.ThrowChum(0, Rarity.Uncommon);
        lobby.Run(0.1);
        var late = lobby.Join(11);
        lobby.Run(0.1);
        Assert.Equal(Rarity.Uncommon, Assert.Single(late.World.SpotEvents).ChumTier);
    }

    [Fact]
    public void Garbage_gets_a_player_kicked_and_the_others_told()
    {
        var lobby = new Lobby();
        var watcher = lobby.Join(10);
        var spammerNet = lobby.Hub.Connect(66);
        lobby.Host.AddMember(66);
        spammerNet.Send(Lobby.HostId, MessageCodec.Encode(new Hello(ProtocolLimits.ProtocolVersion, "dev", lobby.Host.Hash, 5)), Delivery.Reliable);
        lobby.Run(0.1);
        Assert.Contains(66ul, lobby.Host.Players);

        var left = new List<ulong>();
        watcher.PlayerLeft += left.Add;
        watcher.Others.ContainsKey(66).ToString(); // seen via the join broadcast
        for (int i = 0; i < ProtocolLimits.StrikesBeforeKick; i++) spammerNet.Send(Lobby.HostId, [0xFF, 1, 2], Delivery.Unreliable);
        lobby.Run(0.1);

        Assert.DoesNotContain(66ul, lobby.Host.Players);
        Assert.Equal([66ul], left);
    }

    [Fact]
    public void Clients_ignore_packets_that_are_not_from_the_host()
    {
        var lobby = new Lobby();
        var victim = lobby.Join(10);
        var liar = lobby.Hub.Connect(77);
        lobby.Run(0.1);
        int corrections = 0;
        victim.Corrected += (_, _, _) => corrections++;
        liar.Send(10, ServerCodec.Encode(new PlayerCorrection(-50, 0, 50)), Delivery.Reliable);
        liar.Send(10, ServerCodec.Encode(new FishingNews(10, FishingEventKind.Caught, "muskellunge", 140, 1)), Delivery.Reliable);
        var own = new List<FishingEvent>();
        victim.OwnNews += own.Add;
        lobby.Run(0.1);
        Assert.Equal(0, corrections);
        Assert.Empty(own);
    }

    [Fact]
    public void A_player_who_stops_sending_reel_stops_reeling()
    {
        // Lose every packet after the hook: the host must not keep reeling for a silent client.
        var lobby = new Lobby();
        var bot = lobby.AddBot(10, SpawnX, SpawnZ, 0);
        lobby.Run(60, () => lobby.Host.LineState(10) == FishingState.Reeling);
        Assert.Equal(FishingState.Reeling, lobby.Host.LineState(10));
        lobby.Bots.Clear(); // the bot goes silent mid-fight
        var outcome = FishingState.Reeling;
        lobby.Run(30, () => (outcome = lobby.Host.LineState(10)) == FishingState.Idle);
        Assert.Equal(FishingState.Idle, outcome);
        Assert.Equal(0, bot.Caught);
    }

    [Fact]
    public void Four_players_fish_at_once()
    {
        var lobby = new Lobby(seed: 7);
        var bots = new[]
        {
            lobby.AddBot(10, SpawnX, SpawnZ, 0),
            lobby.AddBot(11, SpawnX + 6, SpawnZ, 0),
            lobby.AddBot(12, SpawnX - 6, SpawnZ, 0),
            lobby.AddBot(13, SpawnX + 12, SpawnZ, 0),
        };
        lobby.Run(240, () => bots.All(b => b.Caught >= 3));
        Assert.All(bots, b => Assert.True(b.Caught >= 3, $"bot caught {b.Caught}, snapped {b.Snapped}, escaped {b.Escaped}, missed {b.Missed}"));
    }

    /// <summary>
    /// The fight is decided on the host, so a remote player reacts a round trip late. With 150 ms of round trip
    /// and a 0.2 s human reaction, a player who reads the fish must still land almost everything they hook.
    /// </summary>
    [Fact]
    public void Reading_the_fish_still_works_over_a_150ms_round_trip()
    {
        var lobby = new Lobby(seed: 3, oneWayDelay: 0.075);
        var bot = lobby.AddBot(10, SpawnX, SpawnZ, 0, reaction: 0.2);
        lobby.Run(1200, () => bot.Caught + bot.Snapped + bot.Escaped >= 40);
        int fights = bot.Caught + bot.Snapped + bot.Escaped;
        double rate = (double)bot.Caught / fights;
        Assert.True(fights >= 40, $"only {fights} fights");
        Assert.True(rate >= 0.85, $"landed {bot.Caught}/{fights} ({rate:P0}); snapped {bot.Snapped}, escaped {bot.Escaped}, missed bites {bot.Missed}");
        Assert.True(bot.Missed <= fights / 10, $"missed {bot.Missed} bites: the latency slack is too small");
    }

    [Fact]
    public void A_bot_walks_from_spawn_to_its_spot_without_being_corrected_then_fishes()
    {
        var lobby = new Lobby();
        var bot = lobby.AddBot(10, 20, -5, 0);
        int corrections = 0;
        bot.Client.Corrected += (_, _, _) => corrections++;
        lobby.Run(60, () => bot.Caught >= 1);

        Assert.True(bot.Arrived);
        Assert.Equal(0, corrections);
        var (x, z) = lobby.Host.PositionOf(10);
        Assert.Equal(20, x, 0.01);
        Assert.Equal(-5, z, 0.01);
        Assert.True(bot.Caught >= 1, $"caught {bot.Caught}, snapped {bot.Snapped}, escaped {bot.Escaped}, missed {bot.Missed}");
    }

    [Fact]
    public void A_cast_right_after_a_step_is_measured_from_the_new_spot()
    {
        var lobby = new Lobby();
        var c = lobby.Join(10);
        lobby.Run(1);

        // No client tick between the step and the cast: the queued position must still reach the host first.
        c.Move(SpawnX, 0, SpawnZ - 3, 0);
        c.Cast(0, 0.5, "worm");
        lobby.Run(0.5);

        var expected = WorldMap.LandingPoint(SpawnX, SpawnZ - 3, 0, FishingSession.DistanceForPower(new FishingTuning(), 0.5));
        Assert.NotEqual(FishingState.Idle, c.Line.State);
        Assert.Equal(expected.Z, c.Line.LandZ, 0.01);
    }
}
