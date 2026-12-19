using FishingGame.Core.Fish;
using FishingGame.Core.Game;
using FishingGame.Core.Net;
using Xunit.Abstractions;

namespace FishingGame.Core.Tests;

/// <summary>
/// A full lake: the host and eleven guests on one loopback network with simulated latency. Every client casts and
/// chats; the tests check seats, lanes, what each client sees, and record how much the host sends and how fast
/// it answers. Live Steam numbers are collected by hand (see docs/steam-spike.md).
/// </summary>
public class TwelvePlayerTests(ITestOutputHelper output)
{
    private const double Step = 0.025;
    private const ulong HostId = 1;

    /// <summary>Counts what a transport sends. Wraps the host's Steam-side transport and every guest's.</summary>
    private sealed class CountingTransport(ITransport inner) : ITransport
    {
        public long Bytes, Packets;
        public int LargestPacket;
        public ulong LocalId => inner.LocalId;

        public bool Send(ulong to, ReadOnlySpan<byte> data, Delivery delivery)
        {
            Bytes += data.Length;
            Packets++;
            LargestPacket = Math.Max(LargestPacket, data.Length);
            return inner.Send(to, data, delivery);
        }

        public int Receive(List<ReceivedPacket> into, int max = 64) => inner.Receive(into, max);
    }

    /// <summary>One player's session plus what the test records about it.</summary>
    private sealed class Angler
    {
        public required LakeSession Session { get; init; }
        public required CountingTransport Net { get; init; }
        public GameClient Client => Session.Client;
        public ulong Id => Client.Id;
        public int Offset;
        public bool Casting = true;
        public int Caught, Clues;
        public double? HookSentAt;
        public readonly List<double> HookToReel = [];
        public readonly List<(ulong Player, string Fish, double Size)> Seen = [];
        public readonly List<ChatLine> Chat = [];
        public readonly List<double> ChatDelays = [];
        public int Corrections;
    }

    private sealed class Room
    {
        public LoopbackHub Hub { get; } = new();
        public List<Angler> Anglers { get; } = [];
        public Dictionary<ulong, double> ChatSentAt { get; } = [];
        private int _steps;

        public Room(double oneWayDelay)
        {
            Hub.OneWayDelaySeconds = oneWayDelay;
            Add(HostId);
        }

        public Angler Host => Anglers[0];

        public Angler Add(ulong id)
        {
            var net = new CountingTransport(Hub.Connect(id));
            var session = new LakeSession(net, HostId, Lobby.Roster, new Random((int)id * 17 + 3));
            var angler = new Angler { Session = session, Net = net, Offset = (int)(id * 7 % 40) };
            Anglers.Add(angler);
            var c = angler.Client;
            void Record(ulong player, FishingEvent e)
            {
                if (e.Kind == FishingEventKind.Caught && e.Fish != null) angler.Seen.Add((player, e.Fish.Id, e.SizeCm));
            }
            c.OwnNews += e => { Record(c.Id, e); if (e.Kind == FishingEventKind.Caught) angler.Caught++; };
            c.OtherNews += Record;
            c.BiteReceived += _ => angler.Clues++;
            c.ChatReceived += line =>
            {
                angler.Chat.Add(line);
                if (line.PlayerId != c.Id && ChatSentAt.TryGetValue(line.PlayerId, out var sent)) angler.ChatDelays.Add(Hub.Now - sent);
            };
            c.Corrected += (_, _, _) => angler.Corrections++;
            if (id != HostId) Host.Session.AddMember(id);
            return angler;
        }

        /// <summary>Drops a guest the way a lobby does: the host forgets them and their client goes silent.</summary>
        public void Remove(Angler a)
        {
            Host.Session.RemoveMember(a.Id);
            Hub.Disconnect(a.Id);
            Anglers.Remove(a);
        }

        public void Tick(bool fish = false)
        {
            Hub.Advance(Step);
            for (int i = 1; i < Anglers.Count; i++) Anglers[i].Session.Tick(Step);
            Anglers[0].Session.Tick(Step);
            _steps++;
            if (fish) foreach (var a in Anglers) Drive(a);
        }

        public void Run(double seconds, bool fish = false)
        {
            for (double t = 0; t < seconds; t += Step) Tick(fish);
        }

        public bool RunUntil(double seconds, Func<bool> done, bool fish = false)
        {
            for (double t = 0; t < seconds && !done(); t += Step) Tick(fish);
            return done();
        }

        /// <summary>The same inputs a person gives: cast when idle, hook at once on the tug, reel while the fish rests.</summary>
        private void Drive(Angler a)
        {
            var c = a.Client;
            if (!c.Welcomed) return;
            var line = c.Line;
            if (a.Casting && line.State == FishingState.Idle && _steps % 40 == a.Offset) c.Cast(0, .5, "worm");
            if (line.State == FishingState.Biting && a.HookSentAt is null)
            {
                c.Hook();
                a.HookSentAt = Hub.Now;
            }
            else if (line.State == FishingState.Reeling && a.HookSentAt is { } sent)
            {
                a.HookToReel.Add(Hub.Now - sent);
                a.HookSentAt = null;
            }
            else if (line.State is FishingState.Idle or FishingState.Waiting or FishingState.Casting) a.HookSentAt = null;
            c.SetReeling(line.State == FishingState.Reeling && !line.Thrashing && !line.WindingUp && line.Tension < .7);
        }

        public bool AllWelcomed => Anglers.All(a => a.Client.Welcomed);
    }

    private static Room FullRoom(double delay)
    {
        var room = new Room(delay);
        for (ulong id = 2; id <= 12; id++) room.Add(id);
        Assert.True(room.RunUntil(30, () => room.AllWelcomed && room.Anglers.All(a => a.Client.Others.Count == 11)));
        return room;
    }

    [Theory]
    [InlineData(0.05)]
    [InlineData(0.1)]
    public void Twelve_clients_get_their_own_lane_cast_chat_and_land_fish(double delay)
    {
        var room = FullRoom(delay);
        var everyone = room.Anglers.Select(a => a.Id).Order().ToArray();

        // Distinct seats, the host in the first lane, everyone standing in the middle of their own lane.
        var seats = room.Anglers.Select(a => a.Session.Seat).ToArray();
        Assert.Equal(Enumerable.Range(0, 12), seats.Order());
        Assert.Equal(0, room.Host.Session.Seat);
        foreach (var a in room.Anglers)
        {
            Assert.Equal(LakeBank.StartX(a.Session.Seat), a.Session.X);
            Assert.Equal(a.Session.Seat, a.Session.Bank.SeatAt(a.Session.X));
        }

        // Everybody sees the same eleven others, standing in the lanes the host gave them.
        foreach (var a in room.Anglers)
        {
            Assert.Equal(everyone.Where(id => id != a.Id).Order(), a.Client.Others.Keys.Order());
            foreach (var (id, other) in a.Client.Others)
                Assert.Equal(room.Anglers.Single(o => o.Id == id).Session.Seat, a.Session.Bank.SeatAt(other.X));
        }

        // Walking right as far as possible stops at the lane edge, and the host never has to correct it.
        for (int i = 0; i < 160; i++)
        {
            foreach (var a in room.Anglers) a.Session.Walk(1, Step);
            room.Tick();
        }
        room.Run(1);
        foreach (var a in room.Anglers)
        {
            Assert.Equal(LakeBank.MaxX(a.Session.Seat), a.Session.X);
            Assert.Equal(0, a.Corrections);
            if (a.Id != HostId) Assert.Equal(LakeBank.MaxX(a.Session.Seat), room.Host.Client.Others[a.Id].X, 3);
        }

        // A move into a neighbour's lane, or off the bank, is refused and the player is put back.
        foreach (var a in room.Anglers.Where(a => a.Id != HostId))
        {
            int seat = a.Session.Seat;
            a.Client.Move(seat < 11 ? LakeBank.StartX(seat + 1) : 80, 0, LakeBank.Z, 0);
            room.Run(.5);
            Assert.True(a.Corrections >= 1, $"seat {seat} was not corrected");
            Assert.InRange(a.Session.X, LakeBank.MinX(seat), LakeBank.MaxX(seat));
        }

        // Everyone chats once.
        foreach (var a in room.Anglers)
        {
            room.ChatSentAt[a.Id] = room.Hub.Now;
            a.Client.Chat($"hello from {a.Id}");
            room.Run(0.05);
        }
        room.Run(1);
        var expected = room.Host.Chat;
        Assert.Equal(12, expected.Count);
        foreach (var a in room.Anglers) Assert.Equal(expected, a.Chat);

        // Everyone fishes at once until each has landed two fish.
        long bytes0 = room.Host.Net.Bytes, packets0 = room.Host.Net.Packets;
        double t0 = room.Hub.Now;
        bool landed = room.RunUntil(25 * 60, () => room.Anglers.All(a => a.Caught >= 2), fish: true);
        Assert.True(landed, "caught: " + string.Join(",", room.Anglers.Select(a => a.Caught)));
        double seconds = room.Hub.Now - t0;
        long hostBytes = room.Host.Net.Bytes - bytes0, hostPackets = room.Host.Net.Packets - packets0;

        // Let the fights in progress finish and every packet arrive, then compare what each client saw.
        foreach (var a in room.Anglers) a.Casting = false;
        room.RunUntil(60, () => room.Anglers.All(a => a.Client.Line.State == FishingState.Idle), fish: true);
        room.Run(2);
        foreach (var a in room.Anglers)
        {
            Assert.Equal(room.Host.Seen, a.Seen);
            Assert.Equal(room.Host.Clues, a.Clues);
            Assert.Equal(11, a.Client.Others.Count);
        }
        Assert.All(room.Anglers, a => Assert.True(a.Caught >= 2));
        Assert.Equal(room.Anglers.Sum(a => a.Caught), room.Host.Seen.Count);

        // Throughput and responsiveness, recorded for the log.
        var remote = room.Anglers.Skip(1).ToArray();
        var hook = remote.SelectMany(a => a.HookToReel).ToList();
        var chat = remote.SelectMany(a => a.ChatDelays).ToList();
        double bytesPerSecond = hostBytes / seconds, packetsPerSecond = hostPackets / seconds;
        int hostLargest = room.Host.Net.LargestPacket, guestLargest = remote.Max(a => a.Net.LargestPacket);
        output.WriteLine($"[12 players, one-way delay {delay * 1000:0} ms, simulated {seconds:0} s of everyone fishing]");
        output.WriteLine($"host outbound: {bytesPerSecond / 1024:0.0} KiB/s ({bytesPerSecond * 8 / 1000:0} kbit/s), "
            + $"{packetsPerSecond:0} packets/s, {hostBytes / (double)hostPackets:0.0} bytes per packet; "
            + $"about {bytesPerSecond / 11 / 1024:0.0} KiB/s to each guest");
        output.WriteLine($"largest packet: host {hostLargest} B, guest {guestLargest} B (cap {ProtocolLimits.MaxMessageBytes} B)");
        output.WriteLine($"hook sent to reeling seen ({hook.Count} hooks, remote guests): average {hook.Average() * 1000:0} ms, "
            + $"max {hook.Max() * 1000:0} ms (a round trip is {2 * delay * 1000:0} ms)");
        output.WriteLine($"chat to every other client ({chat.Count} deliveries): average {chat.Average() * 1000:0} ms, max {chat.Max() * 1000:0} ms");
        output.WriteLine("catches per player: " + string.Join(", ", room.Anglers.Select(a => a.Caught)));

        // Budget: 12 lines out cost 12 x 15 LineUpdates/s x 11 recipients x ~40 B, about 80 KiB/s at the worst, plus
        // positions, news and clues. 120 KiB/s (about 1 Mbit/s) is well inside a home connection's upload.
        Assert.True(bytesPerSecond < 120 * 1024, $"{bytesPerSecond / 1024:0.0} KiB/s");
        Assert.True(hostLargest <= ProtocolLimits.MaxMessageBytes);
        Assert.True(guestLargest <= ProtocolLimits.MaxMessageBytes);
        // The host answers a hook in the same tick it arrives, so the wait is one round trip plus a tick or two.
        Assert.True(hook.Max() <= 2 * delay + 4 * Step, $"max {hook.Max() * 1000:0} ms");
        Assert.True(chat.Max() <= 2 * delay + 4 * Step, $"chat max {chat.Max() * 1000:0} ms");
    }

    [Fact]
    public void A_twelfth_player_who_joins_mid_fishing_gets_everyone_s_lines()
    {
        var room = new Room(0);
        for (ulong id = 2; id <= 11; id++) room.Add(id);
        Assert.True(room.RunUntil(30, () => room.AllWelcomed));
        // Run until several lines are out, so the snapshot has something to show.
        room.RunUntil(300, () => room.Anglers.Count(a => a.Client.Line.State != FishingState.Idle) >= 4, fish: true);
        Assert.True(room.Anglers.Count(a => a.Client.Line.State != FishingState.Idle) >= 4);

        var twelfth = room.Add(12);
        Angler[] others = [.. room.Anglers.Where(a => a != twelfth)];
        Angler[] guests = [.. others.Where(a => a.Id != HostId)];
        room.RunUntil(10, () => twelfth.Client.Welcomed && twelfth.Client.Others.Count == 11);

        Assert.True(twelfth.Client.Welcomed);
        Assert.Equal(11, twelfth.Client.Others.Count);
        Assert.Equal(11, twelfth.Session.Seat); // the first free lane
        foreach (var a in others)
        {
            var seen = twelfth.Client.Others[a.Id];
            Assert.Equal(a.Session.Seat, twelfth.Session.Bank.SeatAt(seen.X));
        }
        // The host's own client reads a tick ahead of the guests, so lines are compared among guests.
        foreach (var a in guests)
        {
            var seen = twelfth.Client.Others[a.Id].Line;
            Assert.Equal(a.Client.Line.State, seen.State);
            if (a.Client.Line.State != FishingState.Idle)
            {
                Assert.Equal(a.Client.Line.LandX, seen.LandX);
                Assert.Equal(a.Client.Line.LandZ, seen.LandZ);
            }
        }
        Assert.Contains(guests, a => a.Client.Line.State != FishingState.Idle);
        // Everyone else sees the newcomer too.
        foreach (var a in others) Assert.Equal(11, a.Client.Others.Count);
        Assert.All(others, a => Assert.Equal(11, a.Session.Bank.SeatAt(a.Client.Others[12].X)));

        // And the newcomer can fish like anyone.
        room.RunUntil(600, () => twelfth.Caught >= 1, fish: true);
        Assert.True(twelfth.Caught >= 1);
    }

    [Fact]
    public void A_leaver_frees_their_lane_for_the_next_player_and_a_thirteenth_is_refused()
    {
        var room = FullRoom(0.05);
        var five = room.Anglers.Single(a => a.Id == 5);
        var nine = room.Anglers.Single(a => a.Id == 9);
        int seatFive = five.Session.Seat, seatNine = nine.Session.Seat;

        // 5 has a line out when they drop, which must not disturb anyone else.
        five.Client.Cast(0, .5, "worm");
        room.Run(0.5);
        room.Remove(five);
        room.Remove(nine);
        room.Run(1);
        foreach (var a in room.Anglers)
        {
            Assert.False(a.Client.Others.ContainsKey(5));
            Assert.False(a.Client.Others.ContainsKey(9));
            Assert.Equal(9, a.Client.Others.Count);
        }

        // The next two take the lowest free lanes, whatever order Steam lists them in.
        var first = room.Add(40);
        var second = room.Add(41);
        Assert.True(room.RunUntil(10, () => first.Client.Welcomed && second.Client.Welcomed));
        Assert.Equal(Math.Min(seatFive, seatNine), first.Session.Seat);
        Assert.Equal(Math.Max(seatFive, seatNine), second.Session.Seat);
        room.Run(1);
        Assert.Equal(Enumerable.Range(0, 12), room.Anglers.Select(a => a.Session.Seat).Order());

        // The room is full again: a thirteenth is told so and never gets a seat.
        var late = room.Add(50);
        room.RunUntil(10, () => late.Session.Failure != null);
        Assert.Equal("Lake is full", late.Session.Failure);
        Assert.False(late.Client.Welcomed);
        Assert.All(room.Anglers.Where(a => a != late), a => Assert.False(a.Client.Others.ContainsKey(50)));

        // When someone leaves, the same player can try again and gets the freed lane.
        var seat = first.Session.Seat;
        room.Remove(first);
        room.Remove(late);
        room.Run(0.5);
        var retry = room.Add(50);
        Assert.True(room.RunUntil(10, () => retry.Client.Welcomed));
        Assert.Equal(seat, retry.Session.Seat);
    }

    [Fact]
    public void The_two_seat_room_still_works_and_a_third_player_is_refused()
    {
        var hub = new LoopbackHub();
        var host = new LakeSession(hub.Connect(1), 1, Lobby.Roster, new Random(1), maxPlayers: 2);
        var guest = new LakeSession(hub.Connect(2), 1, Lobby.Roster, new Random(2));
        var extra = new LakeSession(hub.Connect(3), 1, Lobby.Roster, new Random(3));
        host.AddMember(2);
        host.AddMember(3);
        for (int i = 0; i < 80; i++)
        {
            hub.Advance(Step);
            guest.Tick(Step);
            extra.Tick(Step);
            host.Tick(Step);
        }
        Assert.Equal(0, host.Seat);
        Assert.Equal(1, guest.Seat);
        Assert.Equal("Lake is full", extra.Failure);
        Assert.Single(host.Client.Others);
    }

    [Fact]
    public void Lanes_do_not_overlap_and_every_lane_can_cast_into_the_lake()
    {
        var bank = new LakeBank();
        Assert.Equal(12, bank.Seats);
        for (int seat = 0; seat < LakeBank.MaxSeats; seat++)
        {
            Assert.True(LakeBank.MinX(seat) < LakeBank.StartX(seat) && LakeBank.StartX(seat) < LakeBank.MaxX(seat));
            if (seat > 0) Assert.True(LakeBank.MaxX(seat - 1) + LakeBank.LaneGap / 2 <= LakeBank.MinX(seat) + 1e-4);
            foreach (var x in new[] { LakeBank.MinX(seat), LakeBank.StartX(seat), LakeBank.MaxX(seat) })
            {
                Assert.Equal(seat, bank.SeatAt(x));
                Assert.True(bank.Allows(seat, x, 0, LakeBank.Z));
                Assert.True(World.WorldMap.Walkable(x, LakeBank.Z), $"seat {seat} stands on water");
                var (lx, lz) = World.WorldMap.LandingPoint(x, LakeBank.Z, 0, 8);
                Assert.Equal(WaterType.Lake, World.WorldMap.WaterAt(lx, lz)?.Type);
                if (seat < LakeBank.MaxSeats - 1) Assert.False(bank.Allows(seat, LakeBank.StartX(seat + 1), 0, LakeBank.Z));
            }
        }
        Assert.Equal(-1, bank.SeatAt(LakeBank.MaxX(0) + LakeBank.LaneGap / 2)); // the gap between lanes
        Assert.Equal(-1, new LakeBank(2).SeatAt(LakeBank.StartX(5)));            // a lane the room doesn't have
        Assert.False(new LakeBank(2).Allows(5, LakeBank.StartX(5), 0, LakeBank.Z));
        Assert.False(bank.Allows(0, LakeBank.StartX(0), 1, LakeBank.Z));          // off the ground
        Assert.False(bank.Allows(0, LakeBank.StartX(0), 0, LakeBank.Z + 1));      // off the bank
    }

    [Fact]
    public void A_plain_host_seats_twelve_and_refuses_the_thirteenth_without_a_bank()
    {
        var lobby = new Lobby();
        for (ulong id = 2; id <= 14; id++) lobby.Join(id);
        lobby.Run(1);
        var welcomed = lobby.Clients.Where(c => c.Welcomed).ToArray();
        Assert.Equal(12, welcomed.Length);
        Assert.Equal(Enumerable.Range(0, 12), welcomed.Select(c => c.Seat).Order());
        var refused = lobby.Clients.Single(c => !c.Welcomed);
        Assert.Equal("Lake is full", refused.RejectedReason);
        Assert.Equal(12, lobby.Host.Players.Count);
    }
}
