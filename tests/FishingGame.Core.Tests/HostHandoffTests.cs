using FishingGame.Core.Fish;
using FishingGame.Core.Game;
using FishingGame.Core.Net;
using FishingGame.Core.World;

namespace FishingGame.Core.Tests;

/// <summary>
/// Host handoff (#16): the lobby owner leaves, another member becomes host from what it mirrored, and everyone else
/// switches to it. The world, the players and the bans come back; lines do not (every cast in flight is cancelled
/// once); catches already recorded stay recorded; nothing the old host still has in flight lands on the new session.
/// </summary>
public class HostHandoffTests
{
    private const double Step = 0.025;
    private const ulong OldHostId = 1, NewHostId = 100, BannedId = 66;
    private static readonly LakeBank Bank = new();

    /// <summary>A client plus what the test counted from it.</summary>
    private sealed class Angler
    {
        public required GameClient Client { get; init; }
        public int Cancelled, Caught, ChumThrown, Kicks;
        public readonly List<FishingEvent> Catches = [];

        public void Drive(int step)
        {
            var c = Client;
            if (c.Line.State == FishingState.Idle && step % 60 == 0) c.Cast(0, .5, "worm");
            if (c.Line.State == FishingState.Biting && step % 10 == 0) c.Hook();
            c.SetReeling(c.Line.State == FishingState.Reeling && !c.Line.Thrashing && !c.Line.WindingUp && c.Line.Tension < .7);
        }
    }

    /// <summary>The old host on a loopback hub with its guests, and, after the handoff, the new host that replaces it.</summary>
    private sealed class Room
    {
        public LoopbackHub Hub { get; } = new();
        public ITransport OldNet { get; }
        public GameHost? Old { get; private set; }
        public GameHost? New { get; private set; }
        public Dictionary<ulong, Angler> Anglers { get; } = [];
        private int _steps;

        public Room(double delay)
        {
            Hub.OneWayDelaySeconds = delay;
            OldNet = Hub.Connect(OldHostId);
            Old = Make(OldNet);
        }

        public int Steps => _steps;

        private static GameHost Make(ITransport net) =>
            new(net, Lobby.Roster, new Random(7)) { Bank = Bank, RandomSpotEvents = false, UtcNow = () => Lobby.Summer };

        public Angler Join(ulong id, ulong hostId = OldHostId, GameHost? host = null)
        {
            var client = new GameClient(Hub.Connect(id), hostId, Lobby.Roster);
            (host ?? Old ?? New)!.AddMember(id);
            client.Connect();
            var a = new Angler { Client = client };
            client.OwnNews += e =>
            {
                if (e.Kind == FishingEventKind.Cancelled) a.Cancelled++;
                if (e.Kind == FishingEventKind.Caught) { a.Caught++; a.Catches.Add(e); }
            };
            client.OwnChumThrown += _ => a.ChumThrown++;
            client.KickedReceived += _ => a.Kicks++;
            Anglers[id] = a;
            return a;
        }

        public void Run(double seconds, Func<bool>? until = null)
        {
            for (double t = 0; t < seconds; t += Step)
            {
                _steps++;
                Hub.Advance(Step);
                Old?.Tick(Step);
                New?.Tick(Step);
                foreach (var a in Anglers.Values) a.Client.Tick(Step);
                if (until?.Invoke() == true) return;
            }
        }

        /// <summary>The old host is gone; the new one is built from the snapshot of one client.</summary>
        public GameHost HandOff(ulong snapshotFrom, IEnumerable<ulong> members, IEnumerable<ulong> switching,
            IEnumerable<ulong> bans, IEnumerable<ulong>? silent = null)
        {
            var snapshot = Anglers[snapshotFrom].Client.TakeSnapshot(Bank);
            Old = null;
            Hub.Disconnect(OldHostId);
            New = Make(Hub.Connect(NewHostId));
            New.Restore(snapshot, bans);
            foreach (var id in members) New.AddMember(id);
            var quiet = silent?.ToHashSet() ?? [];
            foreach (var id in switching)
            {
                Anglers[id].Client.SetHost(NewHostId);
                if (!quiet.Contains(id)) Anglers[id].Client.Connect();
            }
            return New;
        }

        public void RunUntilWelcomed(params ulong[] ids) =>
            Run(10, () => ids.All(id => Anglers[id].Client.Welcomed));

        public void FishUntil(Func<bool> done, ulong[] who, double seconds = 300)
        {
            int step = 0;
            Run(seconds, () =>
            {
                foreach (var id in who) if (Anglers[id].Client.Welcomed) Anglers[id].Drive(step);
                step++;
                return done();
            });
            Assert.True(done());
        }
    }

    private static float LaneX(int seat) => LakeBank.MinX(seat) + 0.3f;

    // ---- The whole handoff ----

    [Theory]
    [InlineData(0)]
    [InlineData(0.1)]
    public void The_new_host_restores_world_players_seats_and_bans_and_every_line_is_cancelled_once(double delay)
    {
        var room = new Room(delay);
        // 8 sits in seat 0 first and then leaves, so the seats that remain have a gap below them.
        foreach (ulong id in new ulong[] { 8, 2, 3, 4, 5 }) room.Join(id);
        room.RunUntilWelcomed(8, 2, 3, 4, 5);
        room.Old!.RemoveMember(8);
        room.Anglers.Remove(8);
        room.Run(0.5);
        var seats = new Dictionary<ulong, int>();
        foreach (ulong id in new ulong[] { 2, 3, 4, 5 })
        {
            seats[id] = room.Anglers[id].Client.Seat;
            Assert.Equal(seats[id], room.Old.SeatOf(id));
        }
        Assert.Equal(4, seats.Values.Distinct().Count());
        Assert.DoesNotContain(0, seats.Values);

        // Everyone stands somewhere in their own lane.
        var spots = new Dictionary<ulong, float>();
        foreach (var (id, seat) in seats)
        {
            spots[id] = LaneX(seat);
            room.Anglers[id].Client.Move(spots[id], 0, LakeBank.Z, 0);
        }
        room.Run(1);

        // A ban the old host handed out, a world with rain, a tide override, a later time of day and a chum slick.
        room.Old.AddMember(BannedId);
        Assert.True(room.Old.Kick(BannedId, "spam", ban: true));
        room.Old.World.AdvanceHours(5);
        room.Old.World.SetWeather(Weather.Rain);
        room.Old.World.TideOverride = Tide.High;
        room.Old.World.ThrowChum(Rarity.Uncommon, WaterType.Lake, 14, -3, byPlayer: 3);
        room.Old.SyncWorldNow();
        room.Run(1);
        Assert.Equal(1, room.Anglers[3].ChumThrown);

        // 2 is reeling, 3 is waiting, 4 and 5 are idle.
        var a2 = room.Anglers[2].Client;
        a2.Cast(0, .5, "worm");
        room.Run(60, () =>
        {
            if (a2.Line.State == FishingState.Biting) a2.Hook();
            return a2.Line.State == FishingState.Reeling;
        });
        Assert.Equal(FishingState.Reeling, a2.Line.State);
        var a3 = room.Anglers[3].Client;
        a3.Cast(0, .5, "worm");
        room.Run(10, () => a3.Line.State == FishingState.Waiting);
        Assert.Equal(FishingState.Waiting, a3.Line.State);
        room.Run(1); // the host's line counters for 3 are well past a handful by now
        Assert.Equal(FishingState.Waiting, a3.Line.State);
        Assert.Equal(FishingState.Reeling, room.Old.LineState(2));
        Assert.Equal(FishingState.Waiting, room.Old.LineState(3));
        var oldWorld = room.Old.World;
        double hoursAtHandoff = oldWorld.TotalHours, timeAtHandoff = oldWorld.TimeOfDayHours;
        var oldChum = Assert.Single(oldWorld.SpotEvents);
        var bans = room.Old.Bans.ToList();
        Assert.Equal([BannedId], bans);

        // Player 2 takes over (its mirror is the source); 5 is slow: in the lobby but silent.
        var host = room.HandOff(2, [2, 3, 4, 5], [4, 3, 2, 5], bans, silent: [5]);

        // The world came across.
        Assert.Equal(Weather.Rain, host.World.Weather);
        Assert.True(host.World.AfterRain);
        Assert.Equal(Tide.High, host.World.TideOverride);
        Assert.Equal(hoursAtHandoff, host.World.TotalHours, 0.05);
        Assert.Equal(timeAtHandoff, host.World.TimeOfDayHours, 0.05);
        var chum = Assert.Single(host.World.SpotEvents);
        Assert.Equal(oldChum, chum);
        Assert.Contains(BannedId, host.Bans);

        // Each line was cancelled once, on the clients that had one.
        Assert.Equal(1, room.Anglers[2].Cancelled);
        Assert.Equal(1, room.Anglers[3].Cancelled);
        Assert.Equal(0, room.Anglers[4].Cancelled);
        Assert.Equal(0, room.Anglers[5].Cancelled);
        Assert.All(room.Anglers.Values, a => Assert.Equal(FishingState.Idle, a.Client.Line.State));

        // Everything the old host still had in flight reaches the clients now, and none of it counts.
        var fish = Lobby.Roster[0].Id;
        foreach (var (id, a) in room.Anglers)
        {
            foreach (var packet in new IServerMessage[]
            {
                new Kicked("old host says bye", true),
                new LineUpdate(id, FishingState.Reeling, 1, 1, .5f, .5f, false, false, 9, 1_000_000),
                new LineUpdate(id == 2 ? 3ul : 2ul, FishingState.Reeling, 1, 1, .5f, .5f, false, false, 9, 1_000_000),
                new FishingNews(id, FishingEventKind.Caught, fish, 99, 99),
                new FishingNews(id, FishingEventKind.Cancelled, "", 0, 99),
                new WorldSync(5000, 3, Weather.Clear, 0, null, null, null),
                new PlayerLeft(id == 2 ? 3ul : 2ul),
                new Welcome(ProtocolLimits.ProtocolVersion, 12345, a.Client.ClientNonce, 7),
            })
            {
                room.OldNet.Send(id, ServerCodec.Encode(packet), Delivery.Reliable);
            }
        }
        room.Run(0.5);
        Assert.All(room.Anglers.Values, a =>
        {
            Assert.Null(a.Client.RemovedReason);
            Assert.Equal(0, a.Kicks);
            Assert.Equal(0, a.Caught);
            Assert.Equal(FishingState.Idle, a.Client.Line.State);
            Assert.NotEqual(12345u, a.Client.SessionId);
        });
        Assert.Equal(1, room.Anglers[2].Cancelled);
        Assert.Equal(1, room.Anglers[3].Cancelled);

        // 2, 3 and 4 were greeted by the new host with their old seats and positions; 5 is still held for.
        room.Run(2);
        foreach (ulong id in new ulong[] { 2, 3, 4 })
        {
            var c = room.Anglers[id].Client;
            Assert.True(c.Welcomed, $"{id} welcomed");
            Assert.Equal(seats[id], c.Seat);
            Assert.Equal(seats[id], host.SeatOf(id));
            Assert.Equal((spots[id], LakeBank.Z), host.PositionOf(id));
            Assert.Equal(FishingState.Idle, host.LineState(id));
            foreach (ulong other in new ulong[] { 2, 3, 4 }.Where(o => o != id))
                Assert.Equal(spots[other], c.Others[other].X);
        }
        Assert.False(room.Anglers[5].Client.Welcomed);
        Assert.Equal([5ul], host.ReservedPlayers);
        Assert.DoesNotContain(5ul, host.Players);
        Assert.Equal(1, room.Anglers[3].ChumThrown); // the replayed slick is not a new throw
        Assert.All(new ulong[] { 2, 3, 4 }, id => Assert.Single(room.Anglers[id].Client.World.SpotEvents));
        Assert.All(new ulong[] { 2, 3, 4 }, id => Assert.Equal(Weather.Rain, room.Anglers[id].Client.World.Weather));
        Assert.All(new ulong[] { 2, 3, 4 }, id => Assert.True(room.Anglers[id].Client.World.AfterRain));

        // The banned Steam ID is refused by the new host.
        var banned = room.Join(BannedId, NewHostId, host);
        room.Run(1);
        Assert.False(banned.Client.Welcomed);
        Assert.Contains("Banned", banned.Client.RemovedReason);
        Assert.DoesNotContain(BannedId, host.Players);

        // The silent player's seat is held, then freed.
        int silentSeat = seats[5];
        var early = room.Join(6, NewHostId, host);
        room.Run(2, () => early.Client.Welcomed);
        Assert.True(early.Client.Welcomed);
        Assert.NotEqual(silentSeat, early.Client.Seat);
        room.Run(GameHost.ReservationSeconds + 1);
        Assert.Empty(host.ReservedPlayers);
        var late = room.Join(7, NewHostId, host);
        room.Run(2, () => late.Client.Welcomed);
        Assert.Equal(silentSeat, late.Client.Seat);

        // Line sequence numbers start over with the new host, and fishing works at once: 3 and 4 each land a fish,
        // and the other players watch the lines.
        room.Anglers.Remove(5);
        room.Anglers.Remove(BannedId);
        bool seenCasting = false;
        room.Anglers[3].Client.Cast(0, .5, "worm");
        room.Run(0.6, () => seenCasting = room.Anglers[4].Client.Others[3].Line.State != FishingState.Idle);
        Assert.True(seenCasting);
        room.FishUntil(() => room.Anglers[3].Caught >= 1 && room.Anglers[4].Caught >= 1, [3, 4]);
        Assert.Equal(1, room.Anglers[2].Cancelled);
        Assert.Equal(1, room.Anglers[3].Cancelled);
        Assert.Equal(0, room.Anglers[4].Cancelled);
    }

    [Fact]
    public void Catches_made_before_the_handoff_stay_and_are_not_repeated()
    {
        var room = new Room(0.05);
        room.Join(2);
        room.Join(3);
        room.RunUntilWelcomed(2, 3);

        var first = room.Anglers[2];
        var driven = room.Anglers[2].Client;
        room.FishUntil(() => first.Caught >= 1, [2]);
        // Stop fishing and let the line settle before the old host goes.
        room.Run(2, () => driven.Line.State == FishingState.Idle);
        Assert.Equal(FishingState.Idle, driven.Line.State);
        var caught = first.Catches.ToList();
        Assert.Single(caught);

        room.HandOff(3, [2, 3], [2, 3], []);
        room.Run(10);
        Assert.True(driven.Welcomed);
        Assert.Equal(caught, first.Catches); // recorded once, neither revoked nor repeated
        Assert.Equal(0, first.Cancelled);
        Assert.Equal(0, room.Anglers[3].Caught);

        // The same player lands another on the new host: that one is a second catch, not the first again.
        room.FishUntil(() => first.Caught >= 2, [2]);
        Assert.Equal(2, first.Catches.Count);
        Assert.Equal(caught[0], first.Catches[0]);
        Assert.Equal(0, first.Cancelled);
    }

    [Fact]
    public void A_remote_players_catch_count_survives_the_handoff_and_goes_when_they_leave()
    {
        var room = new Room(0.05);
        var local = room.Join(2);
        room.Join(3);
        room.RunUntilWelcomed(2, 3);
        var tally = new CatchTally();
        tally.Watch(local.Client);
        int lefts = 0;
        local.Client.PlayerLeft += _ => lefts++;

        var remote = room.Anglers[3];
        room.FishUntil(() => remote.Caught >= 3, [3], seconds: 900);
        room.Run(2, () => remote.Client.Line.State == FishingState.Idle);
        room.Run(0.5);
        Assert.Equal(3, tally[3]);

        // 2 takes over and is welcomed before 3 has greeted the new host: 3 is missing from 2's roster for a while.
        room.HandOff(2, [2, 3], [2, 3], [], silent: [3]);
        room.RunUntilWelcomed(2);
        Assert.False(local.Client.Others.ContainsKey(3));
        Assert.Equal(0, lefts);
        Assert.Equal(3, tally[3]);

        // When 3 greets, their row returns with the same count.
        remote.Client.Connect();
        room.Run(5, () => remote.Client.Welcomed && local.Client.Others.ContainsKey(3));
        Assert.True(local.Client.Others.ContainsKey(3));
        Assert.Equal(3, tally[3]);

        // 3 leaves the lobby for real: the host says so and the count goes.
        room.New!.RemoveMember(3);
        room.Run(1);
        Assert.Equal(1, lefts);
        Assert.Equal(0, tally[3]);
    }

    [Fact]
    public void The_after_rain_window_keeps_its_original_end_through_the_handoff()
    {
        var room = new Room(0);
        room.Join(2);
        room.RunUntilWelcomed(2);
        var old = room.Old!.World;
        old.SetWeather(Weather.Rain);
        old.SetWeather(Weather.Clear);
        // Run until five in-game minutes of the window are left, then let the mirror catch up.
        double fiveMinutes = 5.0 / 60;
        room.Run(old.SecondsPerHour * (old.AfterRainHours - fiveMinutes) - 1);
        room.Run(1.0);
        double endsAt = old.AfterRainEndsAtHour;
        Assert.True(old.AfterRain);
        Assert.Equal(endsAt, room.Anglers[2].Client.World.AfterRainEndsAtHour, 1e-6);

        var host = room.HandOff(2, [2], [2], []);
        var world = host.World;
        Assert.True(world.AfterRain);
        Assert.Equal(endsAt, world.AfterRainEndsAtHour, 1e-6);

        // A controlled clock: just before the original end it is still after rain; at the end it clears.
        double hoursLeft = endsAt - world.TotalHours;
        Assert.InRange(hoursLeft, fiveMinutes * 0.5, fiveMinutes * 1.5);
        world.Tick(world.SecondsPerHour * (hoursLeft - 0.001));
        Assert.True(world.AfterRain);
        world.Tick(world.SecondsPerHour * 0.001 + 1e-9);
        Assert.False(world.AfterRain);
    }

    [Fact]
    public void A_player_who_returns_before_the_handoff_has_finished_keeps_the_seat_not_a_new_one()
    {
        var room = new Room(0);
        foreach (ulong id in new ulong[] { 2, 3 }) room.Join(id);
        room.RunUntilWelcomed(2, 3);
        int seat3 = room.Anglers[3].Client.Seat;

        // Only 3 sees the new host first: its Hello waits while seat 0 and 1 are held for 2 and the old host's player.
        var host = room.HandOff(2, [2, 3], [3], []);
        room.Run(1);
        Assert.Equal(seat3, room.Anglers[3].Client.Seat);
        Assert.Contains(2ul, host.ReservedPlayers);
        int seat2 = room.Anglers[2].Client.Seat;

        // 2 arrives late and still gets its own seat.
        room.Anglers[2].Client.SetHost(NewHostId);
        room.Anglers[2].Client.Connect();
        room.Run(1);
        Assert.Equal(seat2, room.Anglers[2].Client.Seat);
        Assert.Empty(host.ReservedPlayers);
    }

    [Fact]
    public void A_snapshot_without_a_bank_keeps_the_world_and_lets_the_host_choose_seats()
    {
        var lobby = new Lobby(seed: 3);
        var a = lobby.Join(2);
        var b = lobby.Join(3);
        lobby.Run(1, () => a.Welcomed && b.Welcomed);
        lobby.Host.World.SetWeather(Weather.Storm);
        lobby.Host.SyncWorldNow();
        a.Move(12, 0, -3, 1);
        lobby.Run(1);

        var snapshot = b.TakeSnapshot();
        Assert.Equal(Weather.Storm, snapshot.Weather);
        Assert.Contains(snapshot.Players, p => p.Id == 2 && p.X == 12 && p.Z == -3 && p.Seat == -1);
        Assert.Contains(snapshot.Players, p => p.Id == 3 && p.Seat == b.Seat);

        var host = new GameHost(lobby.Hub.Connect(100), Lobby.Roster, new Random(1)) { RandomSpotEvents = false };
        host.Restore(snapshot, []);
        Assert.Equal(Weather.Storm, host.World.Weather);
        host.AddMember(2);
        a.SetHost(100);
        a.Connect();
        for (int i = 0; i < 80; i++)
        {
            lobby.Hub.Advance(Lobby.Dt);
            host.Tick(Lobby.Dt);
            a.Tick(Lobby.Dt);
        }
        Assert.True(a.Welcomed);
        Assert.Equal((12f, -3f), host.PositionOf(2));
    }

    // ---- The client alone ----

    [Fact]
    public void A_client_forgets_the_old_host_and_everything_it_held_for_it()
    {
        var room = new Room(0);
        var a = room.Join(2);
        room.Join(3);
        room.RunUntilWelcomed(2, 3);
        var c = a.Client;
        uint oldNonce = c.ClientNonce, oldSession = c.SessionId;
        c.Cast(0, .5, "worm");
        room.Run(3, () => c.Line.State == FishingState.Waiting);
        Assert.Equal(FishingState.Waiting, c.Line.State);
        var rosterChanges = 0;
        c.RosterChanged += () => rosterChanges++;

        c.SetHost(NewHostId);

        Assert.Equal(NewHostId, c.HostId);
        Assert.False(c.Welcomed);
        Assert.Equal(0u, c.SessionId);
        Assert.NotEqual(oldNonce, c.ClientNonce);
        Assert.NotEqual(oldSession, c.SessionId);
        Assert.Equal(FishingState.Idle, c.Line.State);
        Assert.Empty(c.Others);
        Assert.Equal(1, a.Cancelled);
        Assert.True(rosterChanges >= 1);

        // Setting the same host again changes nothing and cancels nothing.
        c.SetHost(NewHostId);
        Assert.Equal(1, a.Cancelled);
        Assert.Equal(0u, c.CastId);
    }

    [Fact]
    public void Line_sequence_numbers_start_over_with_the_new_host_and_the_old_host_stays_ignored()
    {
        var hub = new LoopbackHub();
        var oldHost = hub.Connect(OldHostId);
        var newHost = hub.Connect(NewHostId);
        var client = new GameClient(hub.Connect(2), OldHostId, Lobby.Roster);
        void Deliver(ITransport from, FishingState state, uint seq)
        {
            from.Send(2, ServerCodec.Encode(new LineUpdate(3, state, 1, 1, .5f, .5f, false, false, 1, seq)), Delivery.Reliable);
            client.Tick(Step);
        }

        Deliver(oldHost, FishingState.Reeling, 500);
        Assert.Equal(FishingState.Reeling, client.Others[3].Line.State);
        Deliver(oldHost, FishingState.Waiting, 499); // older: dropped even from the host it came from
        Assert.Equal(FishingState.Reeling, client.Others[3].Line.State);

        client.SetHost(NewHostId);
        Assert.Empty(client.Others);
        Deliver(newHost, FishingState.Casting, 1);
        Assert.Equal(FishingState.Casting, client.Others[3].Line.State);
        Deliver(oldHost, FishingState.Reeling, 501);
        Assert.Equal(FishingState.Casting, client.Others[3].Line.State);
        Deliver(newHost, FishingState.Waiting, 2);
        Assert.Equal(FishingState.Waiting, client.Others[3].Line.State);
    }

    [Fact]
    public void A_restored_world_does_not_fire_events_and_a_mirror_drops_repeated_spot_events()
    {
        var w = new WorldState(new Random(1)) { IsMirror = true };
        var events = 0;
        w.WeatherChanged += _ => events++;
        w.SpotEventStarted += _ => events++;
        var chum = new SpotEvent(WorldEvent.Chum, WaterType.Lake, 3, 3, 6, 40, Rarity.Rare, 9);
        w.Restore(30, 6, Weather.Clear, afterRainEndsAtHour: 33, Season.Autumn, null, null, [chum, chum with { EndsAtHour = 10 }]);

        Assert.Equal(0, events);
        Assert.Equal(30, w.TotalHours);
        Assert.Equal(6, w.TimeOfDayHours);
        Assert.True(w.AfterRain);
        Assert.Equal(Season.Autumn, w.SeasonOverride);
        Assert.Equal([chum], w.SpotEvents); // the one that had already ended is gone

        Assert.False(w.ApplySpotEvent(chum));
        Assert.True(w.ApplySpotEvent(chum with { X = 4 }));
        Assert.Equal(2, w.SpotEvents.Count);

        var host = new WorldState(new Random(1));
        host.Restore(50, 25, Weather.Clear, afterRainEndsAtHour: 0, null, null, null, []);
        Assert.Equal(1, host.TimeOfDayHours);
        Assert.False(host.AfterRain);
        host.Restore(50, 1, Weather.Clear, afterRainEndsAtHour: 50 + host.AfterRainHours, null, null, null, []);
        Assert.True(host.AfterRain);
        host.Tick(host.SecondsPerHour * (host.AfterRainHours + 0.1));
        Assert.False(host.AfterRain);
    }
}

/// <summary>The same handoff through LakeSession: the guest that becomes owner turns into the host.</summary>
public class LakeSessionHandoffTests
{
    private const double Step = .025;
    private readonly LoopbackHub hub = new();
    private LakeSession? host;
    private readonly LakeSession guest2, guest3;
    private readonly List<FishingEventKind> news2 = [], news3 = [];
    private int chum3;

    public LakeSessionHandoffTests()
    {
        host = new LakeSession(hub.Connect(1), 1, Lobby.Roster, new Random(31));
        guest2 = new LakeSession(hub.Connect(2), 1, Lobby.Roster, new Random(32));
        guest3 = new LakeSession(hub.Connect(3), 1, Lobby.Roster, new Random(33));
        guest2.Client.OwnNews += e => news2.Add(e.Kind);
        guest3.Client.OwnNews += e => news3.Add(e.Kind);
        guest3.Client.OwnChumThrown += _ => chum3++;
        host.AddMember(2);
        host.AddMember(3);
    }

    private void Tick(int steps = 1)
    {
        for (int i = 0; i < steps; i++)
        {
            hub.Advance(Step);
            host?.Tick(Step);
            guest2.Tick(Step);
            guest3.Tick(Step);
        }
    }

    [Fact]
    public void A_guest_becomes_the_host_and_everyone_keeps_their_seat_position_and_slick()
    {
        Tick(80);
        Assert.True(guest2.Client.Welcomed && guest3.Client.Welcomed);
        int seat2 = guest2.Seat, seat3 = guest3.Seat;
        Assert.Equal([1, 2], new[] { seat2, seat3 });

        guest2.Walk(1, .1);
        guest3.Walk(-1, .1);
        float x2 = guest2.X, x3 = guest3.X;
        Tick(1200); // the session is old: a join timeout counted from its start would already have run out
        guest3.Client.ThrowChum(0, Rarity.Common);
        Tick(40);
        guest2.Client.Cast(0, .5, "worm");
        for (int i = 0; i < 100 && guest2.Client.Line.State != FishingState.Waiting; i++) Tick();
        Assert.Equal(FishingState.Waiting, guest2.Client.Line.State);
        Assert.Single(guest2.Client.World.SpotEvents);
        Assert.Equal(1, chum3);

        // The old host quits. Steam makes guest 2 the owner; both guests are told.
        hub.Disconnect(1);
        host = null;
        guest2.HandOff(2, [], [2, 3]);
        guest3.HandOff(2, [], [2, 3]);
        Assert.True(guest2.Hosting);
        Assert.False(guest3.Hosting);
        Assert.Null(guest2.Failure);
        Assert.Null(guest3.Failure);
        Assert.Equal(1, news2.Count(k => k == FishingEventKind.Cancelled));
        Assert.DoesNotContain(FishingEventKind.Cancelled, news3);

        Tick(120);
        Assert.True(guest2.Client.Welcomed);
        Assert.True(guest3.Client.Welcomed);
        Assert.Equal(seat2, guest2.Seat);
        Assert.Equal(seat3, guest3.Seat);
        Assert.Equal(x2, guest2.X);
        Assert.Equal(x3, guest3.X);
        Assert.Equal(guest2.X, guest3.Client.Others[2].X);
        Assert.Equal(guest3.X, guest2.Client.Others[3].X);
        Assert.DoesNotContain(1ul, guest2.Members);
        Assert.Equal([2ul, 3ul], guest2.Members.Order());
        Assert.Equal(FishingState.Idle, guest2.Client.Line.State);
        Assert.Single(guest2.Client.World.SpotEvents);
        Assert.Single(guest3.Client.World.SpotEvents);
        Assert.Equal(1, chum3);
        Assert.Null(guest2.Failure);
        Assert.Null(guest3.Failure);

        // A third angler who joins the new host gets the seat the old host left.
        var late = new LakeSession(hub.Connect(4), 2, Lobby.Roster, new Random(34));
        guest2.AddMember(4);
        for (int i = 0; i < 120; i++) { Tick(); late.Tick(Step); }
        Assert.True(late.Client.Welcomed);
        Assert.Equal(0, late.Seat);

        // The new host serves fishing: 3 lands a fish and 2, the host's own seat, does too.
        int caught3 = 0, caught2 = 0;
        guest3.Client.OwnNews += e => { if (e.Kind == FishingEventKind.Caught) caught3++; };
        guest2.Client.OwnNews += e => { if (e.Kind == FishingEventKind.Caught) caught2++; };
        for (int step = 0; step < 12000 && (caught3 < 1 || caught2 < 1); step++)
        {
            Tick();
            late.Tick(Step);
            foreach (var c in new[] { guest2.Client, guest3.Client })
            {
                if (c.Line.State == FishingState.Idle && step % 60 == 0) c.Cast(0, .5, "worm");
                if (c.Line.State == FishingState.Biting && step % 10 == 0) c.Hook();
                c.SetReeling(c.Line.State == FishingState.Reeling && !c.Line.Thrashing && !c.Line.WindingUp && c.Line.Tension < .7);
            }
        }
        Assert.True(caught3 >= 1 && caught2 >= 1);
        Assert.Equal(1, news2.Count(k => k == FishingEventKind.Cancelled));
        Assert.Equal(seat3, guest3.Seat);
    }

    [Fact]
    public void Handoff_to_the_current_host_or_to_nobody_does_nothing()
    {
        Tick(80);
        host!.HandOff(1, []);
        host.HandOff(0, []);
        host.HandOff(2, []);
        guest2.HandOff(1, []);
        guest2.HandOff(0, []);
        Tick(40);
        Assert.True(host.Hosting);
        Assert.False(guest2.Hosting);
        Assert.True(guest2.Client.Welcomed);
        Assert.Equal(1ul, guest2.Client.HostId);
        Assert.DoesNotContain(FishingEventKind.Cancelled, news2);
    }

    [Fact]
    public void Bans_are_loaded_by_the_new_host_and_players_outside_the_lobby_get_no_seat()
    {
        Tick(80);
        hub.Disconnect(1);
        host = null;
        guest2.HandOff(2, [3], [2]);
        Tick(160);
        Assert.Equal([2ul], guest2.Members);
        Assert.True(guest2.Client.Welcomed);
        Assert.Equal(1, guest2.Seat);
        Assert.Empty(guest2.Client.Others);
    }
}

/// <summary>A lobby can hand its owner role to another member without ending the lobby.</summary>
public class HostMigrationLobbyTests
{
    private const ulong Host = 7, Friend = 8;
    private const string Game = "lake-3";
    private static readonly ulong Lobby = FakeLobbyPlatform.LobbyB;

    private readonly FakeLobbyPlatform _platform = new();
    private readonly LobbyLifecycle _lobby;
    private readonly List<ulong> _owners = [];
    private readonly List<string> _hostLeft = [];
    private readonly List<(ulong Id, MemberChange How)> _left = [];

    public HostMigrationLobbyTests()
    {
        _lobby = new LobbyLifecycle(_platform, Game) { MigrateHost = true };
        _lobby.OwnerChanged += _owners.Add;
        _lobby.HostLeft += _hostLeft.Add;
        _lobby.MemberLeft += (id, how) => _left.Add((id, how));
    }

    private void Joined(params ulong[] others)
    {
        _platform.Seed(Lobby, Game, [Host, .. others]);
        _platform.SetLimit(Lobby, 12);
        Assert.True(_lobby.Join(Lobby));
        _platform.AnswerEnter(Lobby, LobbyEnterResponse.Success);
    }

    [Fact]
    public void Another_member_taking_over_keeps_this_player_in_the_lobby()
    {
        Joined(Friend);

        _platform.Depart(Lobby, Host); // the platform hands the lobby to the next member, Friend

        Assert.Equal([Friend], _owners);
        Assert.Empty(_hostLeft);
        Assert.Equal(LobbyState.InLobby, _lobby.State);
        Assert.Equal(Friend, _lobby.OwnerId);
        Assert.False(_lobby.Hosting);
        Assert.Equal([(Host, MemberChange.Left)], _left);
        Assert.DoesNotContain(Host, _lobby.Members);
        Assert.Empty(_platform.Writes);
        Assert.DoesNotContain(Lobby, _platform.LeaveRequests);

        // It happens once, not on every poll.
        _lobby.Tick(.016);
        Assert.Equal([Friend], _owners);
    }

    [Fact]
    public void Becoming_the_owner_makes_this_player_the_host_and_rewrites_the_listing()
    {
        Joined(Friend);
        _platform.SetData(Lobby, LobbyMetadata.Visibility, "friends");
        _platform.SetData(Lobby, LobbyMetadata.NoSpoilers, "1");
        _platform.Writes.Clear();

        _platform.Depart(Lobby, Host, announce: false);
        _platform.TransferOwner(Lobby, FakeLobbyPlatform.Local);

        Assert.Equal([FakeLobbyPlatform.Local], _owners);
        Assert.True(_lobby.Hosting);
        Assert.True(_lobby.InLobby);
        Assert.Equal(FakeLobbyPlatform.Local, _lobby.OwnerId);
        Assert.Equal(LobbyVisibility.FriendsOnly, _lobby.Visibility);
        Assert.True(_lobby.NoSpoilers);
        Assert.Equal([(Lobby, LobbyMetadata.Occupancy, "2/12")], _platform.Writes);

        // From now on this player keeps the occupancy current and can change the room.
        _platform.Join(Lobby, 9);
        Assert.Equal((Lobby, LobbyMetadata.Occupancy, "3/12"), _platform.Writes[^1]);
        Assert.True(_lobby.SetVisibility(LobbyVisibility.Private));
        Assert.True(_lobby.SetNoSpoilers(false));
        _platform.Depart(Lobby, Friend);
        Assert.Equal((Lobby, LobbyMetadata.Occupancy, "2/12"), _platform.Writes.Last(w => w.Key == LobbyMetadata.Occupancy));
    }

    [Fact]
    public void The_size_falls_back_to_the_listing_when_the_platform_does_not_know_it()
    {
        _platform.Seed(Lobby, Game, Host, Friend);
        _platform.SetData(Lobby, LobbyMetadata.Occupancy, "3/8");
        Assert.True(_lobby.Join(Lobby));
        _platform.AnswerEnter(Lobby, LobbyEnterResponse.Success);
        _platform.Writes.Clear();

        _platform.Depart(Lobby, Host, announce: false);
        _platform.TransferOwner(Lobby, FakeLobbyPlatform.Local);

        Assert.Equal([(Lobby, LobbyMetadata.Occupancy, "2/8")], _platform.Writes);
    }

    [Fact]
    public void A_lobby_with_no_owner_left_still_ends()
    {
        Joined(Friend);
        _platform.Depart(Lobby, Host, announce: false);
        _platform.TransferOwner(Lobby, 0);

        Assert.Equal(["Host left"], _hostLeft);
        Assert.Empty(_owners);
        Assert.Equal(LobbyState.Idle, _lobby.State);
    }

    [Fact]
    public void An_owner_who_is_not_a_member_any_more_ends_the_lobby()
    {
        Joined(Friend);
        _platform.Depart(Lobby, Host, announce: false);
        _platform.TransferOwner(Lobby, 99); // not on the member list

        Assert.Equal(["Host left"], _hostLeft);
        Assert.Empty(_owners);
    }

    [Fact]
    public void Migration_is_off_unless_asked_for()
    {
        _lobby.MigrateHost = false;
        Joined(Friend);
        _platform.Depart(Lobby, Host);

        Assert.Equal(["Host left"], _hostLeft);
        Assert.Empty(_owners);
        Assert.Equal(LobbyState.Idle, _lobby.State);
    }

    [Fact]
    public void A_second_handoff_is_followed_too()
    {
        Joined(Friend, 9);
        _platform.Depart(Lobby, Host);
        _platform.Depart(Lobby, Friend);

        Assert.Equal([Friend, 9], _owners);
        Assert.Equal(LobbyState.InLobby, _lobby.State);
        Assert.Equal(9ul, _lobby.OwnerId);
    }

    [Fact]
    public void The_hosting_player_is_unaffected()
    {
        Assert.True(_lobby.Create(12));
        _platform.AnswerCreate(LobbyCreateResult.Success);
        _platform.Join(FakeLobbyPlatform.LobbyA, Friend);
        _platform.Update(FakeLobbyPlatform.LobbyA);

        Assert.Empty(_owners);
        Assert.True(_lobby.Hosting);
    }
}
