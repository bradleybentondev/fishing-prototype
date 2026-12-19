using System.Security.Cryptography;
using FishingGame.Core.Fish;
using FishingGame.Core.Net;
using FishingGame.Core.Social;
using FishingGame.Core.World;

namespace FishingGame.Core.Game;

/// <summary>What a client knows about one line, from the host's LineUpdates.</summary>
public sealed record LineView(FishingState State, float LandX, float LandZ, float Tension, float Progress, bool Thrashing, bool WindingUp)
{
    public static readonly LineView Idle = new(FishingState.Idle, 0, 0, 0, 0, false, false);
}

public sealed class RemotePlayer(ulong id)
{
    public ulong Id { get; } = id;
    public float X, Y, Z, Yaw;
    public LineView Line = LineView.Idle;
}

/// <summary>
/// One player's side of the lobby. It sends intents and mirrors what the host decides; it never decides
/// a catch itself. Packets from anyone but the host are ignored.
/// </summary>
public sealed class GameClient
{
    /// <summary>How often a held or released reel is re-sent while fighting a fish.</summary>
    public const double ReelSendHz = 12;
    public const double MoveSendHz = 15;

    private readonly ITransport _net;
    private readonly Dictionary<string, FishDefinition> _fish;
    private readonly List<ReceivedPacket> _inbox = [];
    private readonly Dictionary<ulong, RemotePlayer> _others = [];
    // Newest LineUpdate Seq applied per player. Kept after a player leaves: the host's counter keeps rising across
    // a rejoin, so a straggler from before they left is still older than anything that follows.
    private readonly Dictionary<ulong, uint> _lastSeq = [];
    // Players the host said left. Their moves and lines are late packets until the host sends PlayerJoined for them.
    private readonly HashSet<ulong> _departed = [];
    private uint _nonce = NewNonce();
    private uint _castCounter, _hostCast;
    private double _now;
    private bool _reeling;
    private double _nextReelSend;
    private double _lastMoveSend = double.NegativeInfinity;
    private (float X, float Y, float Z, float Yaw)? _pendingMove;
    // Where this player last put themselves (or the host put them back), for a handoff snapshot.
    private (float X, float Y, float Z, float Yaw)? _ownPosition;
    private ulong[]? _playerIds;
    private bool _removed;

    public GameClient(ITransport net, ulong hostId, IReadOnlyList<FishDefinition> roster, string buildId = "dev")
    {
        _net = net;
        HostId = hostId;
        _fish = roster.ToDictionary(f => f.Id);
        BuildId = buildId;
        Hash = ContentHash.Of(roster);
    }

    private static uint NewNonce() => (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);

    public ulong Id => _net.LocalId;
    public ulong HostId { get; private set; }
    public string BuildId { get; }
    public ulong Hash { get; }

    public WorldState World { get; } = new(new Random(0)) { IsMirror = true };
    public bool Welcomed { get; private set; }

    /// <summary>The bank lane the host assigned in Welcome (0 to MaxPlayers - 1). Zero until welcomed.</summary>
    public int Seat { get; private set; }

    /// <summary>The host's session id for this join, from Welcome. Zero until welcomed.</summary>
    public uint SessionId { get; private set; }

    /// <summary>The nonce of the current join attempt. Hello retries reuse it.</summary>
    public uint ClientNonce => _nonce;

    /// <summary>
    /// The cast that hook, reel and cancel apply to. While the host reports a line out, that is the cast the host
    /// named (so a refused double-cast can't redirect them); otherwise the last cast this client sent, so a cancel
    /// right behind a cast still names it. Zero before the first cast of a session.
    /// </summary>
    public uint CastId => Line.State != FishingState.Idle && _hostCast != 0 ? _hostCast : _castCounter;
    public string? RejectedReason { get; private set; }

    /// <summary>
    /// Set when the host removed this player: "Removed by host: reason" or "Banned by host: reason". The client then
    /// ignores the host and sends nothing, until NewJoin starts a fresh attempt.
    /// </summary>
    public string? RemovedReason { get; private set; }

    /// <summary>The host removed this player. Show RemovedReason and leave the lobby.</summary>
    public event Action<Kicked>? KickedReceived;

    /// <summary>This player's own word filter for incoming chat. The host filters too; this one is the receiver's.</summary>
    public ChatFilter? ChatFilter { get; set; }

    /// <summary>This player's blocks and mutes. Chat from a hidden player never reaches ChatReceived.</summary>
    public SocialFilter? Social { get; set; }

    /// <summary>Whether this player has blocked or muted that one. Presentation can hide or grey them.</summary>
    public bool IsHidden(ulong id) => Social?.IsHidden(id) ?? false;

    /// <summary>
    /// Everyone in the lobby that this client knows of, itself first (once welcomed), then the others in ID order.
    /// Names are not on the wire: look them up in Steam by ID. Changes are announced by RosterChanged.
    /// </summary>
    public IReadOnlyCollection<ulong> PlayerIds => _playerIds ??= BuildPlayerIds();

    /// <summary>The set of players changed: someone appeared or left, or this client was welcomed or removed.</summary>
    public event Action? RosterChanged;
    public LineView Line { get; private set; } = LineView.Idle;
    public IReadOnlyDictionary<ulong, RemotePlayer> Others => _others;

    /// <summary>Something happened on this player's own line.</summary>
    public event Action<ChatLine>? ChatReceived;
    public event Action<BiteSignal>? BiteReceived;
    public double SilenceSeconds { get; private set; }
    public void Chat(string text) => Send(new ChatMessage(text), Delivery.Reliable);

    /// <summary>Votes to remove another player. The host decides; nothing is shown unless it acts (PlayerLeft, or ActionRejected).</summary>
    public void VoteKick(ulong target) { if (target != 0 && target != Id) Send(new VoteKick(target), Delivery.Reliable); }
    public event Action<FishingEvent>? OwnNews;
    /// <summary>Something happened on another player's line.</summary>
    public event Action<ulong, FishingEvent>? OtherNews;
    public event Action<ActionRejected>? Refused;
    /// <summary>The host put this player back after an illegal move.</summary>
    public event Action<float, float, float>? Corrected;
    /// <summary>The host accepted this player's chum: take it out of the bucket now.</summary>
    public event Action<Rarity>? OwnChumThrown;
    public event Action<ulong>? PlayerLeft;

    /// <summary>
    /// Host handoff: the lobby has a new owner. From this call on, every packet from the old host is ignored, and
    /// everything this client held for that host is dropped: the session, the join nonce, line sequence numbers,
    /// cast ids and the other players' lines. This client's own line, if one was out, is cancelled once with an
    /// OwnNews(Cancelled); the new host starts every line Idle and never repeats it. Catches already recorded stay
    /// recorded (progression is local). The roster is rebuilt from the new host's snapshot, so call TakeSnapshot
    /// first if this client is the one becoming host. The client is not welcomed again until the new host answers
    /// the Hello that Connect sends.
    /// </summary>
    public void SetHost(ulong hostId)
    {
        if (hostId == HostId) return;
        bool hadLine = Line.State != FishingState.Idle;
        HostId = hostId;
        _lastSeq.Clear(); // a new host counts from the start
        _others.Clear();
        _departed.Clear(); // the new host greets everyone afresh
        _pendingMove = null;
        _reeling = false;
        SilenceSeconds = 0;
        RejectedReason = null;
        NewJoin(); // fresh nonce, no session, line Idle, roster rebuilt as the new host greets everyone
        if (hadLine) OwnNews?.Invoke(new FishingEvent(FishingEventKind.Cancelled));
    }

    /// <summary>
    /// Everything this client has mirrored that a new host needs: the world, and every known player with the lane they
    /// stand in. Pass the lake's bank so other players' seats can be read from their positions (the host sends seats
    /// only to their owner). Take it before SetHost, which empties the roster.
    /// </summary>
    public HostSnapshot TakeSnapshot(LakeBank? bank = null)
    {
        var players = new List<PlayerSnapshot>(_others.Count + 1);
        if (Welcomed)
        {
            var (x, y, z, yaw) = _ownPosition ?? (bank != null
                ? (LakeBank.StartX(Seat), 0f, LakeBank.Z, 0f)
                : (WorldMap.SpawnX, 0f, WorldMap.SpawnZ, 0f));
            players.Add(new PlayerSnapshot(Id, x, y, z, yaw, Seat));
        }
        foreach (var o in _others.Values.OrderBy(o => o.Id))
            players.Add(new PlayerSnapshot(o.Id, o.X, o.Y, o.Z, o.Yaw, bank?.SeatAt(o.X) ?? -1));
        return new HostSnapshot(World.TotalHours, World.TimeOfDayHours, World.Weather, World.AfterRainEndsAtHour,
            World.SeasonOverride, World.TideOverride, World.MoonOverride, [.. World.SpotEvents], players);
    }

    /// <summary>Sends Hello. Calling it again retries the same join attempt (same nonce); the host answers a retry idempotently.</summary>
    public void Connect() => Send(new Hello(ProtocolLimits.ProtocolVersion, BuildId, Hash, _nonce), Delivery.Reliable);

    /// <summary>
    /// Starts a new join attempt with a fresh nonce. Until the host's Welcome for it arrives, the old session id is
    /// dropped and this client sends nothing but Hello. Call Connect afterwards.
    /// </summary>
    public void NewJoin()
    {
        _nonce = NewNonce();
        Welcomed = false;
        SessionId = 0;
        _removed = false;
        RemovedReason = null;
        ResetCasts();
        NotifyRoster();
    }

    private void ResetCasts()
    {
        _castCounter = 0;
        _hostCast = 0;
        CurrentBite = null;
        Line = LineView.Idle;
    }

    /// <summary>Queues a position; it goes out at most MoveSendHz times a second, always the latest.</summary>
    public void Move(float x, float y, float z, float yaw) => _pendingMove = _ownPosition = (x, y, z, yaw);

    public void Cast(float yaw, double power, string baitId)
    {
        FlushMove();
        Send(new CastRequest(yaw, (float)Math.Clamp(power, 0, 1), baitId, ++_castCounter), Delivery.Reliable);
    }

    public BiteSignal? CurrentBite { get; private set; }
    public void Hook(HookChoice choice = HookChoice.Timed) => Send(new HookSet(CastId, choice), Delivery.Reliable);
    public void Cancel() => Send(new CancelCast(CastId), Delivery.Reliable);
    public void ThrowChum(float yaw, Rarity tier)
    {
        FlushMove();
        Send(new ChumThrow(yaw, tier), Delivery.Reliable);
    }

    /// <summary>
    /// The host measures a cast from where it last saw the player, so a queued position goes out first, reliably,
    /// in the same order as the cast.
    /// </summary>
    private void FlushMove()
    {
        if (_pendingMove is not { } m) return;
        Send(new MoveState(m.X, m.Y, m.Z, m.Yaw, 0), Delivery.Reliable);
        _pendingMove = null;
        _lastMoveSend = _now;
    }

    /// <summary>Whether the reel button is held. Changes go out at once; the state is repeated while fighting.</summary>
    public void SetReeling(bool reeling)
    {
        if (reeling == _reeling) return;
        _reeling = reeling;
        if (Line.State == FishingState.Reeling) SendReel();
    }

    public void Tick(double dt)
    {
        _now += Math.Max(0, dt);
        SilenceSeconds += Math.Max(0, dt);
        _inbox.Clear();
        while (_net.Receive(_inbox, 256) > 0)
        {
            foreach (var p in _inbox) if (p.From == HostId && !_removed) Handle(p.Data);
            _inbox.Clear();
        }
        World.Tick(dt);

        if (Line.State == FishingState.Reeling && _now >= _nextReelSend) SendReel();
        if (_pendingMove is { } m && _now - _lastMoveSend >= 1 / MoveSendHz)
        {
            Send(new MoveState(m.X, m.Y, m.Z, m.Yaw, 0), Delivery.Unreliable);
            _pendingMove = null;
            _lastMoveSend = _now;
        }
    }

    private void SendReel()
    {
        Send(new ReelInput(CastId, _reeling ? 1 : 0), Delivery.Unreliable);
        _nextReelSend = _now + 1 / ReelSendHz;
    }

    private void Handle(byte[] data)
    {
        if (!ServerCodec.TryDecode(data, out var message, out _)) return;
        SilenceSeconds = 0;
        switch (message)
        {
            case ChatLine m:
                if (IsHidden(m.PlayerId)) break;
                var text = ChatFilter?.Apply(m.Text) ?? m.Text;
                ChatReceived?.Invoke(text == m.Text ? m : m with { Text = text });
                break;
            case Kicked m:
                _removed = true;
                RemovedReason = m.Reason.Length > 0
                    ? $"{(m.Banned ? "Banned" : "Removed")} by host: {m.Reason}"
                    : $"{(m.Banned ? "Banned" : "Removed")} by host";
                _others.Clear();
                Line = LineView.Idle;
                NotifyRoster();
                KickedReceived?.Invoke(m);
                break;
            case BiteSignal m:
                // Own clue from a cast older than the current one is a late arrival: it must not show on this line.
                if (m.PlayerId == Id && m.CastId < _hostCast) break;
                if (m.PlayerId == Id) CurrentBite = m;
                BiteReceived?.Invoke(m);
                break;
            case Welcome m:
                // Only the answer to the current attempt counts. The same session again is a repeat of a Welcome we have.
                if (m.ClientNonce != _nonce || (Welcomed && m.SessionId == SessionId)) break;
                SessionId = m.SessionId;
                Seat = m.Seat;
                Welcomed = true;
                ResetCasts();
                NotifyRoster();
                break;
            case Rejected m: RejectedReason = m.Reason; break;
            case WorldSync m:
                World.ApplySync(m.TotalHours, m.TimeOfDay, m.Weather, m.AfterRainEndsAtHour, m.SeasonOverride, m.TideOverride, m.MoonOverride);
                break;
            case SpotEventStarted m:
                // A repeat of an event this client already has (a new host replays them) is not a new throw.
                bool added = World.ApplySpotEvent(new SpotEvent(m.Kind, m.Water, m.X, m.Z, m.Radius, m.EndsAtHour, m.ChumTier, m.ByPlayer));
                if (added && m.Kind == WorldEvent.Chum && m.ByPlayer == Id && m.ChumTier is { } tier) OwnChumThrown?.Invoke(tier);
                break;
            case PlayerMoved m:
                if (m.PlayerId == Id || _departed.Contains(m.PlayerId)) break;
                var other = Other(m.PlayerId);
                other.X = m.X; other.Y = m.Y; other.Z = m.Z; other.Yaw = m.Yaw;
                break;
            case Net.PlayerLeft m:
                if (m.PlayerId != Id) _departed.Add(m.PlayerId);
                if (_others.Remove(m.PlayerId))
                {
                    NotifyRoster();
                    PlayerLeft?.Invoke(m.PlayerId);
                }
                break;
            case PlayerJoined m:
                if (m.PlayerId == Id) break;
                _departed.Remove(m.PlayerId);
                Other(m.PlayerId);
                break;
            case LineUpdate m:
                // A player who left stays gone until the host says they joined again, however new the update.
                if (_departed.Contains(m.PlayerId)) break;
                // Reliable and unreliable updates can reorder: only a newer one than the last applied may change the line.
                if (m.Seq <= _lastSeq.GetValueOrDefault(m.PlayerId)) break;
                _lastSeq[m.PlayerId] = m.Seq;
                var view = new LineView(m.State, m.LandX, m.LandZ, m.Tension, m.Progress, m.Thrashing, m.WindingUp);
                if (m.PlayerId == Id)
                {
                    Line = view;
                    _hostCast = Math.Max(_hostCast, m.CastId);
                }
                else Other(m.PlayerId).Line = view;
                break;
            case FishingNews m:
                if (m.PlayerId == Id)
                {
                    if (m.CastId < _hostCast) break; // news from a cast that is already over
                    _hostCast = m.CastId;
                }
                var e = new FishingEvent(m.Kind, m.FishId.Length > 0 ? _fish.GetValueOrDefault(m.FishId) : null, m.SizeCm);
                if (m.PlayerId == Id)
                {
                    if (m.Kind == FishingEventKind.Cast) CurrentBite = null;
                    OwnNews?.Invoke(e);
                }
                else OtherNews?.Invoke(m.PlayerId, e);
                break;
            case ActionRejected m: Refused?.Invoke(m); break;
            case PlayerCorrection m:
                _ownPosition = (m.X, m.Y, m.Z, _ownPosition?.Yaw ?? 0);
                Corrected?.Invoke(m.X, m.Y, m.Z);
                break;
        }
    }

    private RemotePlayer Other(ulong id)
    {
        if (!_others.TryGetValue(id, out var p))
        {
            _others[id] = p = new RemotePlayer(id);
            NotifyRoster();
        }
        return p;
    }

    private void NotifyRoster()
    {
        _playerIds = null;
        RosterChanged?.Invoke();
    }

    private ulong[] BuildPlayerIds()
    {
        if (_removed) return [];
        var ids = new List<ulong>(_others.Count + 1);
        if (Welcomed) ids.Add(Id);
        ids.AddRange(_others.Keys.Order());
        return [.. ids];
    }

    private void Send(IClientMessage m, Delivery d)
    {
        if (!_removed) _net.Send(HostId, MessageCodec.Encode(m, SessionId), d);
    }
}
