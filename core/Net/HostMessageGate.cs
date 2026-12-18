namespace FishingGame.Core.Net;

public enum GateVerdict { Accepted, Dropped, Kick }

public enum DropReason { None, NotAMember, Banned, Malformed, RateLimited, NotHelloFirst }

public readonly record struct GateResult(GateVerdict Verdict, IClientMessage? Message, DropReason Reason, string Detail)
{
    public static GateResult Accept(IClientMessage m) => new(GateVerdict.Accepted, m, DropReason.None, "");
    public static GateResult Drop(DropReason r, string detail = "") => new(GateVerdict.Dropped, null, r, detail);
    public static GateResult KickFor(string detail) => new(GateVerdict.Kick, null, DropReason.Malformed, detail);
}

/// <summary>
/// The host's front door. Every incoming packet passes through Accept before game code sees it.
/// It runs the checks from docs/network-messages.md that need no game state:
/// membership, bans, size, type, parse, rate and strikes. Malformed packets earn strikes;
/// enough strikes in the window tells the host to kick.
/// </summary>
public sealed class HostMessageGate
{
    private readonly HashSet<ulong> _members = [];
    private readonly HashSet<ulong> _greeted = [];
    private readonly HashSet<ulong> _banned = [];
    private readonly Dictionary<ulong, Queue<double>> _strikes = new();
    private readonly RateLimiter _rates = new();

    public IReadOnlySet<ulong> Banned => _banned;

    public void AddMember(ulong steamId) => _members.Add(steamId);

    public void RemoveMember(ulong steamId)
    {
        _members.Remove(steamId);
        _greeted.Remove(steamId);
        _strikes.Remove(steamId);
        _rates.Forget(steamId);
    }

    public void Ban(ulong steamId) { _banned.Add(steamId); RemoveMember(steamId); }
    public void Unban(ulong steamId) => _banned.Remove(steamId);

    /// <summary>Restores the ban list after a host handoff, from lobby metadata.</summary>
    public void LoadBans(IEnumerable<ulong> steamIds) { foreach (var id in steamIds) Ban(id); }

    /// <summary>Marks a member as having sent a Hello that the host's game code accepted.</summary>
    public void MarkGreeted(ulong steamId) { if (_members.Contains(steamId)) _greeted.Add(steamId); }

    public GateResult Accept(ulong sender, ReadOnlySpan<byte> packet, double nowSeconds)
    {
        if (_banned.Contains(sender)) return GateResult.Drop(DropReason.Banned);
        if (!_members.Contains(sender)) return GateResult.Drop(DropReason.NotAMember);

        if (!MessageCodec.TryDecode(packet, out var message, out var error))
            return Strike(sender, nowSeconds, error);

        if (message!.Type != MessageType.Hello && !_greeted.Contains(sender))
            return GateResult.Drop(DropReason.NotHelloFirst);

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
