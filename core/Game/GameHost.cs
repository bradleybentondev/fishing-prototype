using System.Security.Cryptography;
using FishingGame.Core.Fish;
using FishingGame.Core.Net;
using FishingGame.Core.World;

namespace FishingGame.Core.Game;

/// <summary>
/// The lobby's authority. Clients send intents; the host checks them against its own copy of the world
/// (positions, lines, the map), runs every player's FishingSession, and sends the results to everyone.
/// Progression is not here: saves are local, so each client records its own catches from the host's news.
/// </summary>
public sealed partial class GameHost
{
    private sealed class Player(ulong id, FishingSession session)
    {
        public ulong Id { get; } = id;
        public FishingSession Session { get; } = session;
        public float X = WorldMap.SpawnX, Y, Z = WorldMap.SpawnZ, Yaw;
        public ushort Animation;
        /// <summary>The bank lane this player holds until they leave (0 to MaxPlayers - 1).</summary>
        public int Seat;
        public double LastMoveAt;
        public double WaitSeconds;
        public bool MoveDirty = true;
        public bool Reeling;
        public double LastReelAt = double.NegativeInfinity;
        public float LandX, LandZ;
        public FishingState LastSentState = FishingState.Idle;
        public double LineSentAt = double.NegativeInfinity;

        /// <summary>Issued in Welcome; every later message from this player must carry it.</summary>
        public uint SessionId;
        /// <summary>The Hello nonce this session answers. The same nonce again is a retry, a new one a restarted join.</summary>
        public uint Nonce;
        /// <summary>Highest CastRequest id seen this session, accepted or refused. Anything not above it is a replay.</summary>
        public uint LastCastId;
        /// <summary>The cast the line belongs to. Hook, reel and cancel only count when they name it and the line is out.</summary>
        public uint CastId;
        /// <summary>True when the current cast ended because its bite expired, so a hook still naming it arrived too late.</summary>
        public bool BiteExpired;
    }

    /// <summary>How long a ReelInput stays valid. A client that stops sending stops reeling.</summary>
    public const double ReelHoldSeconds = 0.5;
    /// <summary>Moves may cover this much more than walking speed allows, plus a fixed slack in meters.</summary>
    public const float MoveSpeedSlack = 1.5f, MoveDistanceSlack = 1f;

    public const double LineUpdateHz = 15, PositionHz = 10, WorldSyncSeconds = 5;

    private readonly ITransport _net;
    private readonly IReadOnlyList<FishDefinition> _roster;
    private readonly Random _rng;
    private readonly FishingTuning _tuning;
    private readonly HostMessageGate _gate = new();
    private readonly Dictionary<ulong, Player> _players = [];
    private readonly HashSet<ulong> _members = [];
    // Kept for the host's lifetime, not the player's: a player who leaves and returns must not restart at 1,
    // or other clients would drop their updates as old.
    private readonly Dictionary<ulong, uint> _lineSeq = [];
    private readonly List<ReceivedPacket> _inbox = [];
    private readonly List<FishingEvent> _events = [];
    private double _now;
    private double _nextWorldSync;
    private double _nextPositions;
    private double _nextEventRoll = 1;

    public GameHost(ITransport net, IReadOnlyList<FishDefinition> roster, Random rng, FishingTuning? tuning = null, string buildId = "dev")
    {
        _net = net;
        _roster = roster;
        _rng = rng;
        _tuning = tuning ?? new FishingTuning();
        BuildId = buildId;
        Hash = ContentHash.Of(roster);
        World = new WorldState(rng);
        World.WeatherChanged += _ => _nextWorldSync = 0;
        World.SpotEventStarted += e => Broadcast(ToMessage(e), Delivery.Reliable);
    }

    public string BuildId { get; }
    public ulong Hash { get; }
    public WorldState World { get; }

    /// <summary>Real UTC time for season, tide and moon. Tests can pin it.</summary>
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    /// <summary>The local seat uses the base window. Remote seats get extra reaction time.</summary>
    public ulong? LocalPlayerId { get; init; }
    public LakeBank? Bank { get; init; }

    /// <summary>Most players the host seats at once. The next Hello is refused with "Lake is full".</summary>
    public int MaxPlayers { get; init; } = ProtocolLimits.MaxPlayers;

    /// <summary>Spawns birds-diving and school events on salt water by itself. Tests turn it off.</summary>
    public bool RandomSpotEvents { get; init; } = true;

    public IReadOnlyCollection<ulong> Players => _players.Keys;

    /// <summary>Kicks, rejections and dropped intents, for the host's log.</summary>
    public event Action<string>? Log;

    /// <summary>Sends the world clock, weather and debug overrides on the next tick (after a debug change).</summary>
    public void SyncWorldNow() => _nextWorldSync = 0;

    public FishingState LineState(ulong player) => _players.TryGetValue(player, out var p) ? p.Session.State : FishingState.Idle;
    public int SeatOf(ulong player) => _players.TryGetValue(player, out var p) ? p.Seat : -1;
    public (float X, float Z) PositionOf(ulong player) => _players.TryGetValue(player, out var p) ? (p.X, p.Z) : (float.NaN, float.NaN);

    /// <summary>A player joined the lobby (Steam callback, or the loopback test). They still have to say Hello.</summary>
    public void AddMember(ulong id)
    {
        _members.Add(id);
        _gate.AddMember(id);
    }

    public void RemoveMember(ulong id)
    {
        _members.Remove(id);
        _gate.RemoveMember(id);
        _reserved.Remove(id);
        ForgetVotes(id);
        if (_players.Remove(id)) Broadcast(new PlayerLeft(id), Delivery.Reliable);
    }

    public void Tick(double dt)
    {
        if (dt < 0) return;
        _now += dt;

        _inbox.Clear();
        while (_net.Receive(_inbox, 256) > 0)
        {
            foreach (var packet in _inbox) Handle(packet);
            _inbox.Clear();
        }

        World.Tick(dt);
        ExpireReservations();
        if (RandomSpotEvents) RollSpotEvents();

        foreach (var p in _players.Values)
        {
            _events.Clear();
            bool reeling = p.Reeling && _now - p.LastReelAt <= ReelHoldSeconds;
            if (p.Session.State == FishingState.Waiting) p.WaitSeconds += dt;
            p.Session.Tick(dt, reeling, _events);
            Announce(p, _events);
            SendLine(p, force: false);
        }

        if (_now >= _nextWorldSync)
        {
            _nextWorldSync = _now + WorldSyncSeconds;
            Broadcast(Sync(), Delivery.Reliable);
        }
        if (_now >= _nextPositions)
        {
            _nextPositions = _now + 1 / PositionHz;
            foreach (var p in _players.Values.Where(p => p.MoveDirty))
            {
                p.MoveDirty = false;
                Broadcast(new PlayerMoved(p.Id, p.X, p.Y, p.Z, p.Yaw, p.Animation), Delivery.Unreliable, except: p.Id);
            }
        }
    }

    private void Handle(ReceivedPacket packet)
    {
        var result = _gate.Accept(packet.From, packet.Data, _now);
        if (result.Verdict == GateVerdict.Kick)
        {
            Log?.Invoke($"Kicked {packet.From}: {result.Detail}");
            RemoveMember(packet.From);
            return;
        }
        if (result.Reason == DropReason.Banned) { RefuseBanned(packet.From); return; }
        if (result.Verdict != GateVerdict.Accepted)
        {
            if (result.Reason == DropReason.StaleSession) Log?.Invoke($"{packet.From}: stale session, dropped {result.Detail}");
            if (result.Reason == DropReason.NotHelloFirst) Send(packet.From, new ActionRejected(MessageType.Hello, RejectCode.NotHelloFirst), Delivery.Reliable);
            return;
        }

        var message = result.Message!;
        if (message is Hello hello) { Greet(packet.From, hello); return; }
        if (!_players.TryGetValue(packet.From, out var p)) return;

        switch (message)
        {
            case ChatMessage m: Broadcast(new ChatLine(p.Id, FilterChat(m.Text)), Delivery.Reliable); break;
            case VoteKick m: Vote(p, m.Target); break;
            case MoveState m: Move(p, m); break;
            case CastRequest m: Cast(p, m); break;
            case HookSet m:
                if (!IsActiveCast(p, m.CastId))
                {
                    // Only the first hook after an expired bite is "too late"; repeats and anything else are stale.
                    bool late = m.CastId != 0 && m.CastId == p.CastId && p.BiteExpired;
                    p.BiteExpired = false;
                    Reject(p, MessageType.HookSet, late ? RejectCode.TooLate : RejectCode.Stale);
                    break;
                }
                _events.Clear();
                p.Session.PressHook(_events, m.Choice);
                Announce(p, _events);
                SendLine(p, force: false);
                break;
            case ReelInput m:
                // Streams at 12/s, so a stale one is dropped without an answer.
                if (!IsActiveCast(p, m.CastId) || p.Session.State != FishingState.Reeling) break;
                p.Reeling = m.Strength >= 0.5f;
                p.LastReelAt = _now;
                break;
            case CancelCast m:
                if (!IsActiveCast(p, m.CastId)) { Reject(p, MessageType.CancelCast, RejectCode.Stale); break; }
                _events.Clear();
                p.Session.Cancel(_events);
                Announce(p, _events);
                SendLine(p, force: false);
                break;
            case ChumThrow m: Chum(p, m); break;
            // Chat, emotes, cosmetics, scouting, journal sharing, music and props come later.
        }
    }

    private void Greet(ulong id, Hello hello)
    {
        string? why = hello.ProtocolVersion != ProtocolLimits.ProtocolVersion ? $"Protocol {hello.ProtocolVersion}; the host runs {ProtocolLimits.ProtocolVersion}"
            : hello.BuildId != BuildId ? $"Game build {hello.BuildId}; the host runs {BuildId}"
            : hello.ContentPackHash != Hash ? "Your fish data differs from the host's"
            : null;
        if (why is not null)
        {
            Log?.Invoke($"Rejected {id}: {why}");
            Send(id, new Rejected(why), Delivery.Reliable);
            RemoveMember(id);
            return;
        }

        if (_players.TryGetValue(id, out var existing))
        {
            // The first Welcome may have been lost: the same nonce is a retry, so answer it the same way and change nothing.
            if (existing.Nonce == hello.ClientNonce)
            {
                Send(id, new Welcome(ProtocolLimits.ProtocolVersion, existing.SessionId, existing.Nonce, (byte)existing.Seat), Delivery.Reliable);
                return;
            }
            // A new nonce means the client restarted its join. Whatever it had out belongs to the old session.
            _events.Clear();
            existing.Session.Cancel(_events);
            Announce(existing, _events);
            SendLine(existing, force: false);
            existing.Reeling = false;
            existing.WaitSeconds = 0;
            existing.LastCastId = 0;
            existing.CastId = 0;
            existing.Nonce = hello.ClientNonce;
            existing.SessionId = NewSessionId(existing.SessionId);
            _gate.MarkGreeted(id, existing.SessionId);
            Log?.Invoke($"{id} restarted their join; session {existing.SessionId}");
            SendSnapshot(existing);
            return;
        }

        int seat = ReservedSeatFor(id);
        if (seat < 0) seat = FreeSeat(id);
        if (seat < 0)
        {
            Log?.Invoke($"Rejected {id}: lake is full");
            Send(id, new Rejected("Lake is full"), Delivery.Reliable);
            RemoveMember(id);
            return;
        }

        var tuning = _tuning with { RemoteSeat = id != LocalPlayerId };
        var player = new Player(id, new FishingSession(_roster, tuning, _rng)) { LastMoveAt = _now, Seat = seat };
        if (Bank != null) { player.X = LakeBank.StartX(seat); player.Z = LakeBank.Z; }
        ApplyReservedPosition(player);
        _reserved.Remove(id);
        player.Nonce = hello.ClientNonce;
        player.SessionId = NewSessionId(0);
        _gate.MarkGreeted(id, player.SessionId);
        _players[id] = player;
        SendSnapshot(player);
        Broadcast(new PlayerJoined(id), Delivery.Reliable, except: id);
        Broadcast(new PlayerMoved(id, player.X, player.Y, player.Z, player.Yaw, player.Animation), Delivery.Reliable, except: id);
    }

    /// <summary>Welcome, then everything a joiner needs to draw the lobby as it is now.</summary>
    private void SendSnapshot(Player player)
    {
        var id = player.Id;
        Send(id, new Welcome(ProtocolLimits.ProtocolVersion, player.SessionId, player.Nonce, (byte)player.Seat), Delivery.Reliable);
        Send(id, Sync(), Delivery.Reliable);
        foreach (var e in World.SpotEvents) Send(id, ToMessage(e), Delivery.Reliable);
        foreach (var other in _players.Values.Where(o => o.Id != id))
        {
            Send(id, new PlayerMoved(other.Id, other.X, other.Y, other.Z, other.Yaw, other.Animation), Delivery.Reliable);
            if (other.Session.State != FishingState.Idle) Send(id, LineOf(other), Delivery.Reliable);
        }
    }

    /// <summary>
    /// The lowest free seat, or -1 when the room is full. While the host's own player hasn't greeted yet, seat 0 is
    /// held for them so the host always stands in the first lane.
    /// </summary>
    private int FreeSeat(ulong id)
    {
        int seats = Math.Min(MaxPlayers, Bank?.Seats ?? ProtocolLimits.MaxPlayers);
        seats = Math.Min(seats, ProtocolLimits.MaxPlayers);
        ulong taken = 0;
        foreach (var p in _players.Values) taken |= 1UL << p.Seat;
        foreach (var (reservedId, r) in _reserved) if (reservedId != id && r.Seat >= 0) taken |= 1UL << r.Seat;
        bool holdForHost = LocalPlayerId is { } local && local != id && !_players.ContainsKey(local)
            && !_reserved.ContainsKey(local);
        for (int seat = holdForHost ? 1 : 0; seat < seats; seat++)
            if ((taken & (1UL << seat)) == 0) return seat;
        return -1;
    }

    /// <summary>A fresh random non-zero id that differs from the one it replaces. Not drawn from the game's seeded RNG.</summary>
    private static uint NewSessionId(uint previous)
    {
        uint id;
        do id = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue); while (id == previous);
        return id;
    }

    private static bool IsActiveCast(Player p, uint castId) =>
        castId != 0 && castId == p.CastId && p.Session.State != FishingState.Idle;

    private void Move(Player p, MoveState m)
    {
        double elapsed = _now - p.LastMoveAt;
        float dx = m.X - p.X, dz = m.Z - p.Z;
        float distance = MathF.Sqrt(dx * dx + dz * dz);
        bool moved = distance > 0.01f;
        float allowed = (float)(WorldMap.MoveSpeed * MoveSpeedSlack * elapsed) + MoveDistanceSlack;

        // The yaw is always taken (players aim while charging); the position only when the move is legal.
        p.Yaw = Bank == null ? m.Yaw : 0;
        p.Animation = m.AnimationId;
        p.MoveDirty = true;
        if (!moved) return;

        bool legal = (Bank == null || Bank.Allows(p.Seat, m.X, m.Y, m.Z))
            && p.Session.State == FishingState.Idle && distance <= allowed && WorldMap.Walkable(m.X, m.Z) && MathF.Abs(m.Y) < 5;
        if (!legal)
        {
            Send(p.Id, new PlayerCorrection(p.X, p.Y, p.Z), Delivery.Reliable);
            return;
        }
        p.X = m.X; p.Y = m.Y; p.Z = m.Z;
        p.LastMoveAt = _now;
    }

    private void Cast(Player p, CastRequest m)
    {
        // Ids only go up. One already seen (a replay, a duplicate, a reordered old request) never touches the line.
        if (m.CastId <= p.LastCastId) { Reject(p, MessageType.CastRequest, RejectCode.Duplicate); return; }
        p.LastCastId = m.CastId;
        if (p.Session.State != FishingState.Idle) { Reject(p, MessageType.CastRequest, RejectCode.Busy); return; }
        if (!Baits.All.Contains(m.BaitId)) { Reject(p, MessageType.CastRequest, RejectCode.UnknownBait); return; }

        float yaw = Bank == null ? m.Yaw : 0;
        var (x, z) = WorldMap.LandingPoint(p.X, p.Z, yaw, FishingSession.DistanceForPower(_tuning, m.Power));
        var water = WorldMap.WaterAt(x, z);
        if (water is null) { Reject(p, MessageType.CastRequest, RejectCode.LandsOnLand); return; }

        p.Yaw = yaw;
        p.MoveDirty = true;
        p.LandX = x; p.LandZ = z;
        p.Reeling = false;
        p.CastId = m.CastId;
        p.BiteExpired = false;
        var conditions = World.ConditionsAt(UtcNow(), water.Type, m.BaitId, WorldMap.SpotsAt(x, z), x, z);
        _events.Clear();
        p.Session.Cast(m.Power, conditions, _events);
        Announce(p, _events);
        SendLine(p, force: true);
    }

    private void Chum(Player p, ChumThrow m)
    {
        if (p.Session.State != FishingState.Idle) { Reject(p, MessageType.ChumThrow, RejectCode.Busy); return; }
        var (x, z) = WorldMap.LandingPoint(p.X, p.Z, m.Yaw, FishingSession.DistanceForPower(_tuning, 0.5));
        var water = WorldMap.WaterAt(x, z);
        if (water is null) { Reject(p, MessageType.ChumThrow, RejectCode.LandsOnLand); return; }
        World.ThrowChum(m.Tier, water.Type, x, z, p.Id); // broadcast by SpotEventStarted
    }

    private void Reject(Player p, MessageType type, RejectCode code)
    {
        Log?.Invoke($"{p.Id}: {type} refused ({code})");
        Send(p.Id, new ActionRejected(type, code), Delivery.Reliable);
    }

    /// <summary>
    /// Tells everyone what happened on a line. A bite never names the fish: that's for the hook to reveal. Nor does
    /// anything that ends a line before a correct hook (an expired bite, a wrong hookset, a spooked wait).
    /// </summary>
    private void Announce(Player p, List<FishingEvent> events)
    {
        foreach (var e in events)
        {
            if (e.Kind is FishingEventKind.Landed or FishingEventKind.TooEarly) p.WaitSeconds = 0;
            if (e.Kind == FishingEventKind.Missed) p.BiteExpired = true;
            if (e.Kind == FishingEventKind.Bite && e.Fish is { } target)
            {
                var profile = target.Profile;
                if (_tuning.BiteClues || profile.RequiresChoice || !profile.Tension || profile.Tug != null)
                    Broadcast(new BiteSignal(p.Id, FishingSession.TugFor(target), (float)p.WaitSeconds,
                        p.CastId, profile.RequiresChoice, profile.Tension), Delivery.Reliable);
            }
            bool unhooked = e.Kind is FishingEventKind.Bite or FishingEventKind.Missed or FishingEventKind.WrongHookset
                or FishingEventKind.TooEarly;
            string fish = unhooked || (_tuning.BiteClues && e.Kind != FishingEventKind.Caught) ? "" : e.Fish?.Id ?? "";
            Broadcast(new FishingNews(p.Id, e.Kind, fish, (float)e.SizeCm, p.CastId), Delivery.Reliable);
        }
    }

    private void SendLine(Player p, bool force)
    {
        var state = p.Session.State;
        bool changed = state != p.LastSentState;
        if (!force && !changed && (state == FishingState.Idle || _now - p.LineSentAt < 1 / LineUpdateHz)) return;
        p.LastSentState = state;
        p.LineSentAt = _now;
        Broadcast(LineOf(p), force || changed ? Delivery.Reliable : Delivery.Unreliable);
    }

    private LineUpdate LineOf(Player p)
    {
        uint seq = _lineSeq.GetValueOrDefault(p.Id) + 1;
        _lineSeq[p.Id] = seq;
        return new LineUpdate(p.Id, p.Session.State, p.LandX, p.LandZ, (float)p.Session.Tension,
            (float)p.Session.Progress, p.Session.FishThrashing, p.Session.FishWindingUp, p.CastId, seq);
    }

    private WorldSync Sync() => new(World.TotalHours, (float)World.TimeOfDayHours, World.Weather, World.AfterRainEndsAtHour,
        World.SeasonOverride, World.TideOverride, World.MoonOverride);

    private static SpotEventStarted ToMessage(SpotEvent e) =>
        new(e.Kind, e.ChumTier, e.Water, e.X, e.Z, e.Radius, e.EndsAtHour, e.ByPlayer);

    /// <summary>About every other in-game hour, birds or a school show up somewhere on the coast or offshore.</summary>
    private void RollSpotEvents()
    {
        if (World.TotalHours < _nextEventRoll) return;
        _nextEventRoll = World.TotalHours + 1;
        if (World.SpotEvents.Count(e => e.Kind != WorldEvent.Chum) >= 3 || _rng.NextDouble() > 0.5) return;

        var kind = _rng.Next(2) == 0 ? WorldEvent.BirdsDiving : WorldEvent.School;
        var water = _rng.Next(2) == 0 ? WaterType.Coast : WaterType.Offshore;
        var zone = WorldMap.Waters.First(w => w.Type == water);
        const float radius = 5;
        float x = zone.Area.X + radius + (float)_rng.NextDouble() * Math.Max(0, zone.Area.Width - 2 * radius);
        float z = zone.Area.Z + radius + (float)_rng.NextDouble() * Math.Max(0, zone.Area.Depth - 2 * radius);
        World.StartSpotEvent(kind, zone.Type, x, z, radius, 1.5);
    }

    private void Send(ulong to, IServerMessage m, Delivery d) => _net.Send(to, ServerCodec.Encode(m), d);

    private void Broadcast(IServerMessage m, Delivery d, ulong except = 0)
    {
        var bytes = ServerCodec.Encode(m);
        foreach (var id in _players.Keys) if (id != except) _net.Send(id, bytes, d);
    }
}
