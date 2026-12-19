namespace FishingGame.Core.Net;

public enum GateVerdict { Accepted, Dropped, Kick }

/// <summary>
/// StaleSession: the packet carries a session id from before the sender's latest greeting (they left and rejoined,
/// or restarted their join). That is normal after a rejoin, so it costs no strike.
/// </summary>
public enum DropReason { None, NotAMember, Banned, Malformed, RateLimited, NotHelloFirst, StaleSession }

public readonly record struct GateResult(GateVerdict Verdict, IClientMessage? Message, DropReason Reason, string Detail)
{
    public static GateResult Accept(IClientMessage m) => new(GateVerdict.Accepted, m, DropReason.None, "");
    public static GateResult Drop(DropReason r, string detail = "") => new(GateVerdict.Dropped, null, r, detail);
    public static GateResult KickFor(string detail) => new(GateVerdict.Kick, null, DropReason.Malformed, detail);
}

/// <summary>
/// The host's front door. Every incoming packet passes through Accept before game code sees it.
/// It runs the checks from docs/network-messages.md that need no game state:
/// membership, bans, size, type, parse, session, rate and strikes. Malformed packets earn strikes;
/// enough strikes in the window tells the host to kick.
/// </summary>
public sealed class HostMessageGate
{
    private readonly HashSet<ulong> _members = [];
    private readonly Dictionary<ulong, uint> _sessions = [];
    private readonly HashSet<ulong> _banned = [];
    private readonly Dictionary<ulong, Queue<double>> _strikes = new();
    private readonly RateLimiter _rates = new();

    public IReadOnlySet<ulong> Banned => _banned;

    public void AddMember(ulong steamId) => _members.Add(steamId);

    public void RemoveMember(ulong steamId)
    {
        _members.Remove(steamId);
        _sessions.Remove(steamId);
        _strikes.Remove(steamId);
        _rates.Forget(steamId);
    }

    public void Ban(ulong steamId) { _banned.Add(steamId); RemoveMember(steamId); }
    public void Unban(ulong steamId) => _banned.Remove(steamId);

    /// <summary>Restores the ban list after a host handoff, from lobby metadata.</summary>
    public void LoadBans(IEnumerable<ulong> steamIds) { foreach (var id in steamIds) Ban(id); }

    /// <summary>
    /// Marks a member as having sent a Hello that the host's game code accepted, and binds the session id the host
    /// issued in Welcome. Calling it again (the player restarted their join) replaces the binding, so packets from
    /// the earlier session stop passing.
    /// </summary>
    public void MarkGreeted(ulong steamId, uint session) { if (_members.Contains(steamId)) _sessions[steamId] = session; }

    public bool IsGreeted(ulong steamId) => _sessions.ContainsKey(steamId);

    public GateResult Accept(ulong sender, ReadOnlySpan<byte> packet, double nowSeconds)
    {
        if (_banned.Contains(sender)) return GateResult.Drop(DropReason.Banned);
        if (!_members.Contains(sender)) return GateResult.Drop(DropReason.NotAMember);

        if (!MessageCodec.TryDecode(packet, out var message, out var session, out var error))
            return Strike(sender, nowSeconds, error);

        if (message!.Type != MessageType.Hello)
        {
            if (!_sessions.TryGetValue(sender, out var bound)) return GateResult.Drop(DropReason.NotHelloFirst);
            if (session != bound) return GateResult.Drop(DropReason.StaleSession, message.Type.ToString());
        }

        if (!_rates.TryConsume(sender, message.Type, nowSeconds))
            return GateResult.Drop(DropReason.RateLimited, message.Type.ToString());

        return GateResult.Accept(message);
    }

    private GateResult Strike(ulong sender, double now, string detail)
    {
        if (!_strikes.TryGetValue(sender, out var times)) _strikes[sender] = times = new Queue<double>();
        times.Enqueue(now);
        while (times.Count > 0 && now - times.Peek() > ProtocolLimits.StrikeWindowSeconds) times.Dequeue();

        return times.Count >= ProtocolLimits.StrikesBeforeKick
            ? GateResult.KickFor($"{times.Count} malformed messages in {ProtocolLimits.StrikeWindowSeconds:0}s; last: {detail}")
            : GateResult.Drop(DropReason.Malformed, detail);
    }
}
