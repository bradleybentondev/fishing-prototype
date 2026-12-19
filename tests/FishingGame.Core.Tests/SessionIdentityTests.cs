using FishingGame.Core.Fish;
using FishingGame.Core.Game;
using FishingGame.Core.Net;
using FishingGame.Core.World;

namespace FishingGame.Core.Tests;

/// <summary>
/// Session and cast identities: a packet is applied only to the session and the cast it was made for.
/// The Steam channel is per lobby, so it proves who sent a packet, not when. These tests replay, delay,
/// reorder and replace to check nothing old ever lands on something new.
/// </summary>
public class SessionIdentityTests
{
    private const float SpawnX = WorldMap.SpawnX, SpawnZ = WorldMap.SpawnZ;
    private const ulong HostId = Lobby.HostId;

    /// <summary>A client plus its raw transport, so a test can also inject packets as that player.</summary>
    private static (GameClient Client, ITransport Net) Seat(Lobby lobby, ulong id)
    {
        var net = lobby.Hub.Connect(id);
        var client = new GameClient(net, HostId, Lobby.Roster);
        lobby.Host.AddMember(id);
        client.Connect();
        lobby.Clients.Add(client);
        return (client, net);
    }

    private static void SendRaw(ITransport net, IClientMessage m, uint session, Delivery d = Delivery.Reliable) =>
        net.Send(HostId, MessageCodec.Encode(m, session), d);

    private static void RunUntilLine(Lobby lobby, ulong id, FishingState state, double seconds = 120)
    {
        lobby.Run(seconds, () => lobby.Host.LineState(id) == state);
        Assert.Equal(state, lobby.Host.LineState(id));
    }

    // ---- Codecs ----

    [Fact]
    public void Client_messages_carry_their_cast_ids_and_the_session_envelope()
    {
        var hook = MessageCodec.Encode(new HookSet(9), 0x11223344);
        Assert.Equal(new byte[] { 7, 0x44, 0x33, 0x22, 0x11, 9, 0, 0, 0, 0 }, hook);
        Assert.True(MessageCodec.TryDecode(hook, out var m, out var session, out _));
        Assert.Equal(new HookSet(9), m);
        Assert.Equal(0x11223344u, session);

        Assert.True(MessageCodec.TryDecode(MessageCodec.Encode(new ReelInput(4, 0.75f), 5), out m, out session, out _));
        Assert.Equal(new ReelInput(4, 0.75f), m);
        Assert.Equal(5u, session);
        Assert.True(MessageCodec.TryDecode(MessageCodec.Encode(new CastRequest(0.1f, 0.5f, "worm", 3), 6), out m, out _, out _));
        Assert.Equal(new CastRequest(0.1f, 0.5f, "worm", 3), m);
        Assert.True(MessageCodec.TryDecode(MessageCodec.Encode(new CancelCast(2), 6), out m, out _, out _));
        Assert.Equal(new CancelCast(2), m);
    }

    [Fact]
    public void Hello_has_a_nonce_and_no_session_and_zero_nonce_is_refused()
    {
        var bytes = MessageCodec.Encode(new Hello(ProtocolLimits.ProtocolVersion, "dev", 3, 0xABCD), session: 77);
        Assert.True(MessageCodec.TryDecode(bytes, out var m, out var session, out _));
        Assert.Equal(new Hello(ProtocolLimits.ProtocolVersion, "dev", 3, 0xABCD), m);
        Assert.Equal(0u, session);

        Assert.False(MessageCodec.TryDecode(MessageCodec.Encode(new Hello(ProtocolLimits.ProtocolVersion, "dev", 3, 0)), out _, out _));
    }

    [Fact]
    public void Cast_id_zero_is_refused_on_a_cast_request() =>
        Assert.False(MessageCodec.TryDecode(MessageCodec.Encode(new CastRequest(0, 0.5f, "worm", 0), 1), out _, out _));

    [Fact]
    public void Short_or_missing_envelopes_are_refused_without_throwing()
    {
        // A non-Hello message needs the type byte and four session bytes before anything else.
        for (int len = 0; len < 5; len++)
            foreach (var type in Enum.GetValues<MessageType>().Where(t => t != MessageType.Hello))
            {
                var packet = new byte[len];
                if (len > 0) packet[0] = (byte)type;
                Assert.False(MessageCodec.TryDecode(packet, out var msg, out var session, out _));
                Assert.Null(msg);
                Assert.Equal(0u, session);
            }

        var rng = new Random(11);
        for (int i = 0; i < 50_000; i++)
        {
            var packet = new byte[rng.Next(0, 24)];
            rng.NextBytes(packet);
            if (packet.Length > 0) packet[0] = (byte)rng.Next(0, 17);
            MessageCodec.TryDecode(packet, out _, out _, out _);
        }
    }

    [Fact]
    public void Server_messages_carry_session_cast_and_seq_and_still_fit_the_cap()
    {
        var welcome = new Welcome(2, uint.MaxValue, uint.MaxValue);
        var line = new LineUpdate(ulong.MaxValue, FishingState.Reeling, 1, 2, 0.5f, 0.5f, true, true, uint.MaxValue, uint.MaxValue);
        var news = new FishingNews(1, FishingEventKind.Caught, new string('a', ProtocolLimits.MaxIdBytes), 10, uint.MaxValue);
        var bite = new BiteSignal(1, "Heavy", 3, uint.MaxValue);
        foreach (IServerMessage m in new IServerMessage[] { welcome, line, news, bite })
        {
            var bytes = ServerCodec.Encode(m);
            Assert.True(bytes.Length <= ProtocolLimits.MaxMessageBytes);
            Assert.True(ServerCodec.TryDecode(bytes, out var back, out var error), error);
            Assert.Equal(m, back);
        }
    }

    [Fact]
    public void A_welcome_without_a_session_or_nonce_is_refused()
    {
        Assert.False(ServerCodec.TryDecode(ServerCodec.Encode(new Welcome(2, 0, 5)), out _, out _));
        Assert.False(ServerCodec.TryDecode(ServerCodec.Encode(new Welcome(2, 5, 0)), out _, out _));
        Assert.False(ServerCodec.TryDecode([(byte)ServerMessageType.Welcome, 2, 0], out _, out _));
    }

    // ---- The gate ----

    [Fact]
    public void Stale_session_packets_are_dropped_without_a_strike()
    {
        var gate = new HostMessageGate();
        gate.AddMember(5);
        gate.MarkGreeted(5, 100);
        var old = MessageCodec.Encode(new ChatMessage("old"), 99);
        for (int i = 0; i < 100; i++)
        {
            var r = gate.Accept(5, old, i * 0.01);
            Assert.Equal(GateVerdict.Dropped, r.Verdict);
            Assert.Equal(DropReason.StaleSession, r.Reason);
        }
        Assert.Equal(GateVerdict.Accepted, gate.Accept(5, MessageCodec.Encode(new ChatMessage("new"), 100), 5).Verdict);
    }

    [Fact]
    public void A_new_greeting_replaces_the_binding_and_removal_clears_it()
    {
        var gate = new HostMessageGate();
        gate.AddMember(5);
        gate.MarkGreeted(5, 100);
        gate.MarkGreeted(5, 200); // the player restarted their join
        Assert.Equal(DropReason.StaleSession, gate.Accept(5, MessageCodec.Encode(new Emote(1), 100), 0).Reason);
        Assert.Equal(GateVerdict.Accepted, gate.Accept(5, MessageCodec.Encode(new Emote(1), 200), 0).Verdict);

        gate.RemoveMember(5);
        gate.AddMember(5);
        // Seated again but not greeted: the old session's packets are not even considered.
        Assert.Equal(DropReason.NotHelloFirst, gate.Accept(5, MessageCodec.Encode(new Emote(1), 200), 0).Reason);
        gate.MarkGreeted(5, 300);
        Assert.Equal(DropReason.StaleSession, gate.Accept(5, MessageCodec.Encode(new Emote(1), 200), 1).Reason);
    }

    [Fact]
    public void Hello_always_passes_the_session_check()
    {
        var gate = new HostMessageGate();
        gate.AddMember(5);
        gate.MarkGreeted(5, 100);
        var hello = MessageCodec.Encode(new Hello(ProtocolLimits.ProtocolVersion, "dev", 0, 9));
        Assert.Equal(GateVerdict.Accepted, gate.Accept(5, hello, 0).Verdict);
    }

    // ---- Casts ----

    [Fact]
    public void A_replayed_cast_request_is_a_duplicate_and_changes_nothing()
    {
        var lobby = new Lobby(seed: 4);
        var (c, net) = Seat(lobby, 10);
        var refused = new List<ActionRejected>();
        int casts = 0;
        c.Refused += refused.Add;
        c.OwnNews += e => { if (e.Kind == FishingEventKind.Cast) casts++; };
        lobby.Run(0.2);

        c.Cast(0, 0.5, "worm"); // cast id 1
        lobby.Run(1.2);
        Assert.NotEqual(FishingState.Idle, lobby.Host.LineState(10));
        Assert.Equal(1, casts);

        // The same request again, while the line is out: a duplicate, not "busy".
        SendRaw(net, new CastRequest(0, 0.5f, "worm", 1), c.SessionId);
        lobby.Run(0.2);
        Assert.Equal(new ActionRejected(MessageType.CastRequest, RejectCode.Duplicate), Assert.Single(refused));

        // And after the line ends it must not cast again.
        c.Cancel();
        lobby.Run(1.2);
        Assert.Equal(FishingState.Idle, lobby.Host.LineState(10));
        SendRaw(net, new CastRequest(0, 0.5f, "worm", 1), c.SessionId);
        lobby.Run(0.3);
        Assert.Equal(FishingState.Idle, lobby.Host.LineState(10));
        Assert.Equal(2, refused.Count);
        Assert.All(refused, r => Assert.Equal(RejectCode.Duplicate, r.Code));
        Assert.Equal(1, casts);

        // An older id is no better than the same one.
        c.Cast(0, 0.5, "worm"); // id 2
        lobby.Run(1.2);
        c.Cancel();
        lobby.Run(1.2);
        SendRaw(net, new CastRequest(0, 0.5f, "worm", 1), c.SessionId);
        lobby.Run(0.3);
        Assert.Equal(FishingState.Idle, lobby.Host.LineState(10));
        Assert.Equal(RejectCode.Duplicate, refused[^1].Code);
    }

    [Fact]
    public void A_refused_cast_uses_up_its_id_but_the_next_cast_works()
    {
        var lobby = new Lobby(seed: 4);
        var (c, _) = Seat(lobby, 10);
        var refused = new List<RejectCode>();
        c.Refused += r => refused.Add(r.Code);
        lobby.Run(0.2);
        c.Cast(0, 0.5, "dynamite"); // id 1, unknown bait
        lobby.Run(1.2);
        c.Cast(0, 0.5, "worm"); // id 2
        lobby.Run(1.2);
        Assert.Equal([RejectCode.UnknownBait], refused);
        Assert.NotEqual(FishingState.Idle, lobby.Host.LineState(10));
        Assert.Equal(2u, c.CastId);
    }

    [Fact]
    public void A_hookset_for_an_old_cast_never_touches_the_new_line()
    {
        var lobby = new Lobby(seed: 4);
        var (c, net) = Seat(lobby, 10);
        var refused = new List<ActionRejected>();
        var news = new List<FishingEventKind>();
        c.Refused += refused.Add;
        c.OwnNews += e => news.Add(e.Kind);
        lobby.Run(0.2);

        c.Cast(0, 0.5, "worm"); // 1
        lobby.Run(1.2);
        c.Cancel();
        lobby.Run(1.2);
        c.Cast(0, 0.5, "worm"); // 2
        RunUntilLine(lobby, 10, FishingState.Waiting);
        news.Clear();

        // The old cast's hook would spook the fish (TooEarly) if it reached this line.
        SendRaw(net, new HookSet(1), c.SessionId);
        SendRaw(net, new CancelCast(1), c.SessionId);
        lobby.Run(0.3);

        Assert.Equal(FishingState.Waiting, lobby.Host.LineState(10));
        Assert.Empty(news);
        Assert.Equal([MessageType.HookSet, MessageType.CancelCast], refused.Select(r => r.For));
        Assert.All(refused, r => Assert.Equal(RejectCode.Stale, r.Code));

        // The right id still works.
        c.Cancel();
        lobby.Run(0.3);
        Assert.Equal(FishingState.Idle, lobby.Host.LineState(10));
    }

    [Fact]
    public void A_hook_or_cancel_after_the_cast_ended_is_stale()
    {
        var lobby = new Lobby(seed: 4);
        var (c, net) = Seat(lobby, 10);
        var refused = new List<ActionRejected>();
        c.Refused += refused.Add;
        lobby.Run(0.2);
        c.Cast(0, 0.5, "worm");
        lobby.Run(1.2);
        c.Cancel();
        lobby.Run(0.3);
        Assert.Equal(FishingState.Idle, lobby.Host.LineState(10));

        SendRaw(net, new HookSet(1), c.SessionId);
        SendRaw(net, new CancelCast(1), c.SessionId);
        lobby.Run(0.3);
        Assert.Equal(2, refused.Count);
        Assert.All(refused, r => Assert.Equal(RejectCode.Stale, r.Code));
    }

    [Fact]
    public void Stale_reel_input_is_ignored_and_a_valid_one_is_not()
    {
        // Three identical runs to the same fight; only what is sent while reeling differs.
        (float Tension, float Progress) Fight(Func<ITransport, uint, IClientMessage?> inject)
        {
            var lobby = new Lobby(seed: 9);
            var (c, net) = Seat(lobby, 10);
            lobby.Run(0.2);
            c.Cast(0, 0.5, "worm");
            lobby.Run(120, () => c.Line.State == FishingState.Biting);
            c.Hook();
            lobby.Run(5, () => c.Line.State == FishingState.Reeling);
            Assert.Equal(FishingState.Reeling, lobby.Host.LineState(10));
            for (int i = 0; i < 20 && lobby.Host.LineState(10) == FishingState.Reeling; i++)
            {
                if (inject(net, c.SessionId) is { } m) SendRaw(net, m, c.SessionId, Delivery.Unreliable);
                lobby.Run(0.05);
            }
            return (c.Line.Tension, c.Line.Progress);
        }

        var idle = Fight((_, _) => null);
        var stale = Fight((_, _) => new ReelInput(777, 1)); // not the current cast
        var held = Fight((_, _) => new ReelInput(1, 1));
        Assert.Equal(idle, stale);
        Assert.NotEqual(idle, held);
    }

    [Fact]
    public void Casts_are_numbered_from_one_and_hook_reel_cancel_name_the_hosts_cast()
    {
        var lobby = new Lobby(seed: 4);
        var (c, _) = Seat(lobby, 10);
        lobby.Run(0.2);
        Assert.Equal(0u, c.CastId);
        c.Cast(0, 0.5, "worm");
        Assert.Equal(1u, c.CastId);
        lobby.Run(1.2);
        // A second request while the line is out is refused as busy and must not redirect hook, reel or cancel.
        c.Cast(0, 0.5, "worm");
        lobby.Run(1.2);
        Assert.Equal(1u, c.CastId);
        c.Cancel();
        lobby.Run(0.3);
        Assert.Equal(FishingState.Idle, lobby.Host.LineState(10));
    }

    // ---- Updates out of order ----

    /// <summary>A client wired to a raw "host" endpoint, so a test decides exactly what arrives and in what order.</summary>
    private sealed class FakeHost
    {
        public LoopbackHub Hub { get; } = new();
        public ITransport Net { get; }
        public GameClient Client { get; }

        public FakeHost(ulong clientId = 10)
        {
            Net = Hub.Connect(HostId);
            Client = new GameClient(Hub.Connect(clientId), HostId, Lobby.Roster);
            Client.Connect();
            Welcome(session: 4242);
        }

        public ulong ClientId => Client.Id;

        public void Welcome(uint session)
        {
            Send(new Welcome(ProtocolLimits.ProtocolVersion, session, Client.ClientNonce));
            Client.Tick(0.01);
        }

        public void Send(IServerMessage m, Delivery d = Delivery.Reliable) => Net.Send(Client.Id, ServerCodec.Encode(m), d);

        public void Line(FishingState state, uint cast, uint seq, ulong? player = null) =>
            Send(new LineUpdate(player ?? ClientId, state, 1, -8, 0.3f, 0.4f, false, false, cast, seq));

        public void Deliver() => Client.Tick(0.01);
    }

    [Fact]
    public void A_late_line_update_cannot_revive_a_finished_cast()
    {
        var host = new FakeHost();
        host.Line(FishingState.Reeling, cast: 1, seq: 5);
        host.Deliver();
        Assert.Equal(FishingState.Reeling, host.Client.Line.State);

        // The catch lands: reliable Idle (seq 7). A reeling update made before it (seq 6, unreliable) arrives after.
        host.Line(FishingState.Idle, cast: 1, seq: 7);
        host.Line(FishingState.Reeling, cast: 1, seq: 6);
        host.Deliver();
        Assert.Equal(FishingState.Idle, host.Client.Line.State);

        // A duplicate of the same update does nothing either.
        host.Line(FishingState.Idle, cast: 1, seq: 7);
        host.Line(FishingState.Waiting, cast: 1, seq: 7);
        host.Deliver();
        Assert.Equal(FishingState.Idle, host.Client.Line.State);

        // A newer one still applies.
        host.Line(FishingState.Casting, cast: 2, seq: 8);
        host.Deliver();
        Assert.Equal(FishingState.Casting, host.Client.Line.State);
    }

    [Fact]
    public void Line_updates_are_ordered_per_player()
    {
        var host = new FakeHost();
        host.Line(FishingState.Waiting, cast: 3, seq: 50, player: 20);
        host.Line(FishingState.Idle, cast: 3, seq: 5, player: 21); // another player's counter is separate
        host.Line(FishingState.Reeling, cast: 3, seq: 49, player: 20);
        host.Deliver();
        Assert.Equal(FishingState.Waiting, host.Client.Others[20].Line.State);
        Assert.Equal(FishingState.Idle, host.Client.Others[21].Line.State);
    }

    [Fact]
    public void A_player_who_left_cannot_be_revived_by_a_late_update()
    {
        var host = new FakeHost();
        host.Line(FishingState.Waiting, cast: 1, seq: 10, player: 20);
        host.Send(new PlayerLeft(20));
        host.Line(FishingState.Reeling, cast: 1, seq: 9, player: 20); // made before they left, arrives after
        host.Deliver();
        Assert.False(host.Client.Others.ContainsKey(20) && host.Client.Others[20].Line.State == FishingState.Reeling);

        // When they come back the host says so first, and its counter has kept rising, so their new line shows.
        host.Send(new PlayerJoined(20));
        host.Line(FishingState.Casting, cast: 1, seq: 11, player: 20);
        host.Deliver();
        Assert.Equal(FishingState.Casting, host.Client.Others[20].Line.State);
    }

    [Fact]
    public void A_newer_late_update_after_PlayerLeft_does_not_recreate_the_player()
    {
        var host = new FakeHost();
        host.Line(FishingState.Waiting, cast: 1, seq: 10, player: 20);
        host.Send(new PlayerLeft(20));
        host.Line(FishingState.Reeling, cast: 1, seq: 11, player: 20); // newer, but delayed past PlayerLeft
        host.Send(new PlayerMoved(20, 1, 0, 1, 0, 0)); // a late unreliable move must not bring them back either
        host.Deliver();
        Assert.False(host.Client.Others.ContainsKey(20));
        Assert.DoesNotContain(20ul, host.Client.PlayerIds);

        // A fresh roster entry from the host lets their updates through again.
        host.Send(new PlayerJoined(20));
        host.Line(FishingState.Casting, cast: 2, seq: 12, player: 20);
        host.Deliver();
        Assert.Contains(20ul, host.Client.PlayerIds);
        Assert.Equal(FishingState.Casting, host.Client.Others[20].Line.State);
    }

    [Fact]
    public void News_and_clues_from_an_older_cast_are_dropped_on_the_own_line()
    {
        var host = new FakeHost();
        var news = new List<FishingEventKind>();
        var clues = new List<uint>();
        host.Client.OwnNews += e => news.Add(e.Kind);
        host.Client.BiteReceived += b => clues.Add(b.CastId);

        host.Send(new FishingNews(host.ClientId, FishingEventKind.Cast, "", 0, 2));
        host.Send(new BiteSignal(host.ClientId, "Light", 3, 2));
        host.Send(new FishingNews(host.ClientId, FishingEventKind.Bite, "", 0, 1)); // the previous cast, late
        host.Send(new BiteSignal(host.ClientId, "Heavy", 9, 1));
        host.Send(new FishingNews(host.ClientId, FishingEventKind.Landed, "", 0, 2));
        host.Deliver();

        Assert.Equal([FishingEventKind.Cast, FishingEventKind.Landed], news);
        Assert.Equal([2u], clues);
    }

    [Fact]
    public void Others_clues_are_not_filtered_by_the_own_cast_id()
    {
        var host = new FakeHost();
        var clues = new List<ulong>();
        host.Client.BiteReceived += b => clues.Add(b.PlayerId);
        host.Send(new FishingNews(host.ClientId, FishingEventKind.Cast, "", 0, 5));
        host.Send(new BiteSignal(20, "Light", 3, 1));
        host.Deliver();
        Assert.Equal([20ul], clues);
    }

    // ---- Hello, Welcome and rejoin ----

    [Fact]
    public void A_welcome_for_another_attempt_is_ignored()
    {
        var hub = new LoopbackHub();
        var hostNet = hub.Connect(HostId);
        var client = new GameClient(hub.Connect(10), HostId, Lobby.Roster);
        client.Connect();

        hostNet.Send(10, ServerCodec.Encode(new Welcome(2, 555, client.ClientNonce + 1)), Delivery.Reliable);
        client.Tick(0.01);
        Assert.False(client.Welcomed);
        Assert.Equal(0u, client.SessionId);

        hostNet.Send(10, ServerCodec.Encode(new Welcome(2, 556, client.ClientNonce)), Delivery.Reliable);
        client.Tick(0.01);
        Assert.True(client.Welcomed);
        Assert.Equal(556u, client.SessionId);
    }

    [Fact]
    public void Every_join_attempt_has_a_fresh_nonzero_nonce_and_retries_reuse_it()
    {
        var hub = new LoopbackHub();
        var hostNet = hub.Connect(HostId);
        var client = new GameClient(hub.Connect(10), HostId, Lobby.Roster);
        var first = client.ClientNonce;
        Assert.NotEqual(0u, first);
        client.Connect();
        client.Connect();
        var inbox = new List<ReceivedPacket>();
        hostNet.Receive(inbox);
        Assert.Equal(2, inbox.Count);
        Assert.All(inbox, p =>
        {
            Assert.True(MessageCodec.TryDecode(p.Data, out var m, out _));
            Assert.Equal(first, ((Hello)m!).ClientNonce);
        });

        client.NewJoin();
        Assert.NotEqual(0u, client.ClientNonce);
        Assert.NotEqual(first, client.ClientNonce);
    }

    [Fact]
    public void The_host_issues_a_fresh_session_per_player()
    {
        var lobby = new Lobby();
        var a = lobby.Join(10);
        var b = lobby.Join(11);
        lobby.Run(0.2);
        Assert.NotEqual(0u, a.SessionId);
        Assert.NotEqual(0u, b.SessionId);
        Assert.NotEqual(a.SessionId, b.SessionId);
    }

    [Fact]
    public void A_repeated_hello_with_the_same_nonce_changes_nothing()
    {
        var lobby = new Lobby(seed: 4);
        var (c, _) = Seat(lobby, 10);
        var news = new List<FishingEventKind>();
        c.OwnNews += e => news.Add(e.Kind);
        lobby.Run(0.2);
        uint session = c.SessionId;
        c.Cast(0, 0.5, "worm");
        RunUntilLine(lobby, 10, FishingState.Waiting);
        news.Clear();

        c.Connect(); // the first Welcome "might have been lost"
        c.Connect();
        lobby.Run(0.3);

        Assert.Equal(session, c.SessionId);
        Assert.Equal(FishingState.Waiting, lobby.Host.LineState(10));
        Assert.Empty(news);
        // Still the same session: the line answers to this client.
        c.Cancel();
        lobby.Run(0.3);
        Assert.Equal(FishingState.Idle, lobby.Host.LineState(10));
    }

    [Fact]
    public void A_hello_with_a_new_nonce_restarts_the_session_and_cancels_the_line()
    {
        var lobby = new Lobby(seed: 4);
        var (c, net) = Seat(lobby, 10);
        var watcher = lobby.Join(11);
        var logs = new List<string>();
        lobby.Host.Log += logs.Add;
        var watched = new List<FishingEventKind>();
        watcher.OtherNews += (id, e) => { if (id == 10) watched.Add(e.Kind); };
        lobby.Run(0.2);
        uint oldSession = c.SessionId;
        c.Cast(0, 0.5, "worm");
        RunUntilLine(lobby, 10, FishingState.Waiting);

        c.NewJoin();
        Assert.False(c.Welcomed);
        c.Connect();
        lobby.Run(0.3);

        Assert.True(c.Welcomed);
        Assert.NotEqual(oldSession, c.SessionId);
        Assert.Equal(FishingState.Idle, lobby.Host.LineState(10));
        Assert.Contains(FishingEventKind.Cancelled, watched);
        Assert.Equal(FishingState.Idle, watcher.Others[10].Line.State);

        // A packet from the old session is dropped, even though it names a live cast id.
        c.Cast(0, 0.5, "worm"); // cast id 1 again, in the new session
        lobby.Run(1.2);
        logs.Clear();
        SendRaw(net, new CancelCast(1), oldSession);
        lobby.Run(0.3);
        Assert.NotEqual(FishingState.Idle, lobby.Host.LineState(10));
        Assert.Contains(logs, l => l.Contains("stale session"));
    }

    // ---- Departures, rejoins and replacements ----

    [Fact]
    public void Delayed_hook_and_reel_from_a_departed_guest_never_reach_the_rejoined_one()
    {
        var lobby = new Lobby(seed: 6);
        var (old, oldNet) = Seat(lobby, 10);
        lobby.Run(0.2);
        uint oldSession = old.SessionId;
        old.Cast(0, 0.5, "worm"); // id 1
        RunUntilLine(lobby, 10, FishingState.Waiting);

        // The guest leaves and comes straight back as a new join. Packets of theirs from before are still on the wire.
        lobby.Clients.Remove(old);
        lobby.Host.RemoveMember(10);
        lobby.Host.AddMember(10);
        var (fresh, freshNet) = Seat(lobby, 10);
        var refused = new List<ActionRejected>();
        var news = new List<FishingEventKind>();
        fresh.Refused += refused.Add;
        fresh.OwnNews += e => news.Add(e.Kind);
        var logs = new List<string>();
        lobby.Host.Log += logs.Add;
        lobby.Run(0.3);
        Assert.NotEqual(oldSession, fresh.SessionId);
        Assert.Equal(FishingState.Idle, lobby.Host.LineState(10));

        fresh.Cast(0, 0.5, "worm"); // id 1 again: the same number as the departed guest's cast
        RunUntilLine(lobby, 10, FishingState.Waiting);
        news.Clear();
        logs.Clear();

        // Late arrivals from the old session. The cast id matches, so only the session can tell them apart.
        SendRaw(freshNet, new HookSet(1), oldSession);
        SendRaw(freshNet, new ReelInput(1, 1), oldSession, Delivery.Unreliable);
        SendRaw(freshNet, new CancelCast(1), oldSession);
        SendRaw(freshNet, new CastRequest(0, 0.5f, "worm", 9), oldSession);
        lobby.Run(0.3);

        Assert.Equal(FishingState.Waiting, lobby.Host.LineState(10));
        Assert.Empty(news);
        Assert.Empty(refused);
        Assert.Equal(4, logs.Count(l => l.Contains("stale session")));
        _ = oldNet;
    }

    [Fact]
    public void A_departed_guests_hook_over_a_slow_link_is_dropped_after_a_rejoin()
    {
        // The hook is really in flight (150 ms each way) when the guest leaves and a new join takes the seat.
        var lobby = new Lobby(seed: 6, oneWayDelay: 0.15);
        var (old, _) = Seat(lobby, 10);
        lobby.Run(0.6);
        Assert.True(old.Welcomed);
        old.Cast(0, 0.5, "worm");
        lobby.Run(120, () => old.Line.State == FishingState.Biting);
        Assert.Equal(FishingState.Biting, old.Line.State);

        old.Hook(); // leaves now, arrives 150 ms later
        lobby.Clients.Remove(old);
        lobby.Host.RemoveMember(10);
        lobby.Host.AddMember(10);
        var (fresh, _) = Seat(lobby, 10);
        lobby.Run(1.5);

        // The hook arrived after the seat was cleared and before the new Hello, so it met a player who isn't greeted.
        Assert.True(fresh.Welcomed);
        Assert.Equal(FishingState.Idle, lobby.Host.LineState(10));
        Assert.Equal(FishingState.Idle, fresh.Line.State);
    }

    [Fact]
    public void A_replacement_guest_is_not_affected_by_the_old_guests_late_packets()
    {
        var lobby = new Lobby(seed: 6);
        var (two, twoNet) = Seat(lobby, 2);
        lobby.Run(0.2);
        uint twoSession = two.SessionId;
        two.Cast(0, 0.5, "worm");
        RunUntilLine(lobby, 2, FishingState.Waiting);

        // Guest 2 leaves; guest 3 takes the seat and casts.
        lobby.Clients.Remove(two);
        lobby.Host.RemoveMember(2);
        var (three, _) = Seat(lobby, 3);
        var logs = new List<string>();
        lobby.Host.Log += logs.Add;
        lobby.Run(0.3);
        three.Cast(0, 0.5, "worm"); // id 1, as 2's was
        RunUntilLine(lobby, 3, FishingState.Waiting);

        SendRaw(twoNet, new HookSet(1), twoSession);
        SendRaw(twoNet, new CancelCast(1), twoSession);
        lobby.Run(0.3);

        Assert.Equal(FishingState.Waiting, lobby.Host.LineState(3));
        Assert.Equal(FishingState.Idle, lobby.Host.LineState(2));
        Assert.DoesNotContain(2ul, lobby.Host.Players);

        // Even if the host re-admits 2 later as a new join, 2's old session stays dead.
        lobby.Host.AddMember(2);
        var (twoAgain, twoAgainNet) = Seat(lobby, 2);
        lobby.Run(0.3);
        Assert.NotEqual(twoSession, twoAgain.SessionId);
        SendRaw(twoAgainNet, new HookSet(1), twoSession);
        lobby.Run(0.3);
        Assert.Equal(FishingState.Idle, lobby.Host.LineState(2));
        Assert.Equal(FishingState.Waiting, lobby.Host.LineState(3));
    }

    [Fact]
    public void The_lake_seat_swap_drops_the_departed_guests_in_flight_hook()
    {
        var hub = new LoopbackHub { OneWayDelaySeconds = 0.3 };
        var host = new LakeSession(hub.Connect(1), 1, Lobby.Roster, new Random(31));
        var two = new LakeSession(hub.Connect(2), 1, Lobby.Roster, new Random(32));
        var three = new LakeSession(hub.Connect(3), 1, Lobby.Roster, new Random(33));
        const double Step = 0.025;
        void Tick(int steps)
        {
            for (int i = 0; i < steps; i++)
            {
                hub.Advance(Step);
                two.Tick(Step);
                three.Tick(Step);
                host.Tick(Step);
            }
        }

        host.AddMember(2);
        Tick(80);
        Assert.True(two.Client.Welcomed);
        two.Client.Cast(0, 0.5, "worm");
        for (int i = 0; i < 4000 && two.Client.Line.State != FishingState.Biting; i++) Tick(1);
        Assert.Equal(FishingState.Biting, two.Client.Line.State);

        two.Client.Hook(); // in flight for 300 ms
        host.RemoveMember(2);
        host.AddMember(3);
        Tick(120);

        Assert.True(three.Client.Welcomed);
        Assert.False(host.Client.Others.ContainsKey(2));
        Assert.Equal(FishingState.Idle, host.Client.Others[3].Line.State);
        Assert.Equal(FishingState.Idle, three.Client.Line.State);
    }
}
