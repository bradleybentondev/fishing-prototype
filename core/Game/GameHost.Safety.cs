using FishingGame.Core.Net;

namespace FishingGame.Core.Game;

/// <summary>
/// The host's moderation: kicks, bans, vote kicks and the chat filter. Everything here is the host's decision;
/// clients only ask (VoteKick) or are told (Kicked).
/// </summary>
public sealed partial class GameHost
{
    /// <summary>Votes older than this no longer count.</summary>
    public const double VoteLifetimeSeconds = 120;

    /// <summary>What the host says to a player removed by a successful vote.</summary>
    public const string VoteKickReason = "Removed by vote";

    // target -> (voter -> when the vote expires, on the host clock)
    private readonly Dictionary<ulong, Dictionary<ulong, double>> _votes = [];

    /// <summary>The host's word filter for chat. Null passes chat unchanged. Receivers apply their own as well.</summary>
    public ChatFilter? ChatFilter { get; init; }

    /// <summary>Every banned Steam ID. Write it to lobby metadata (LobbyMetadata.EncodeBans) when BansChanged fires.</summary>
    public IReadOnlyCollection<ulong> Bans => _gate.Banned;

    /// <summary>Raised after a ban or unban, with the full ban list, so the owner can store it in lobby metadata.</summary>
    public event Action<IReadOnlyCollection<ulong>>? BansChanged;

    /// <summary>
    /// Removes a player: they get Kicked (reliable), then everyone else gets PlayerLeft. With ban, the Steam ID is
    /// refused from then on, even if Steam lets them back into the lobby. The host can't remove its own seat.
    /// Returns false when nothing was done (own seat, or a player who isn't here and isn't being banned).
    /// </summary>
    public bool Kick(ulong id, string reason, bool ban)
    {
        if (id == 0 || IsOwnSeat(id)) return false;
        bool present = _members.Contains(id) || _players.ContainsKey(id);
        if (!present && !ban) return false;

        reason = CleanReason(reason);
        if (present) Send(id, new Kicked(reason, ban), Delivery.Reliable);
        RemoveMember(id);
        Log?.Invoke($"{(ban ? "Banned" : "Kicked")} {id}: {reason}");
        if (ban && !_gate.Banned.Contains(id))
        {
            _gate.Ban(id);
            BansChanged?.Invoke(_gate.Banned);
        }
        return true;
    }

    /// <summary>Lifts a ban. The player can join again; they aren't added to the lobby by this.</summary>
    public bool Unban(ulong id)
    {
        if (!_gate.Banned.Contains(id)) return false;
        _gate.Unban(id);
        BansChanged?.Invoke(_gate.Banned);
        return true;
    }

    /// <summary>
    /// Restores the ban list at startup or after a host handoff, from lobby metadata. A banned player who is in
    /// the lobby right now is kicked. Raises no BansChanged for IDs that were already banned.
    /// </summary>
    public void LoadBans(IEnumerable<ulong> steamIds)
    {
        foreach (var id in steamIds)
        {
            if (id == 0 || IsOwnSeat(id)) continue;
            if (_members.Contains(id) || _players.ContainsKey(id)) Kick(id, "Banned from this lobby", ban: true);
            else _gate.Ban(id);
        }
    }

    private bool IsOwnSeat(ulong id) => id == LocalPlayerId || id == _net.LocalId;

    private static string CleanReason(string reason)
    {
        reason = MessageCodec.SanitizeChat(reason ?? "");
        return reason.Length > ProtocolLimits.MaxKickReasonChars ? reason[..ProtocolLimits.MaxKickReasonChars] : reason;
    }

    /// <summary>
    /// A banned Steam ID that is in the lobby again says Hello (or anything): tell it once, then remove it.
    /// Until Steam lists it as a member again, the gate drops its packets without an answer.
    /// </summary>
    private void RefuseBanned(ulong id)
    {
        if (!_members.Contains(id)) return;
        Send(id, new Kicked("You are banned from this lobby", true), Delivery.Reliable);
        Log?.Invoke($"Refused banned {id}");
        RemoveMember(id);
    }

    private string FilterChat(string text) => ChatFilter?.Apply(text) ?? text;

    // ---- Vote kick ----

    /// <summary>
    /// Counts a vote from a greeted player. It is refused (NotAllowed) against yourself, against the host's own
    /// seat, or against anyone who is not a greeted player. When more than half of the other greeted players
    /// have a live vote against the target, the target is kicked, not banned.
    /// </summary>
    private void Vote(Player voter, ulong target)
    {
        if (target == voter.Id || IsOwnSeat(target) || !_players.ContainsKey(target))
        {
            Reject(voter, MessageType.VoteKick, RejectCode.NotAllowed);
            return;
        }

        if (!_votes.TryGetValue(target, out var voters)) _votes[target] = voters = [];
        voters[voter.Id] = _now + VoteLifetimeSeconds;

        int live = 0;
        foreach (var (id, expires) in voters.ToList())
        {
            if (expires < _now || !_players.ContainsKey(id)) voters.Remove(id);
            else live++;
        }
        int eligible = _players.Count - 1; // every greeted player but the target
        Log?.Invoke($"{voter.Id} voted to kick {target} ({live}/{eligible})");
        if (live * 2 > eligible) Kick(target, VoteKickReason, ban: false);
    }

    /// <summary>A player left, so the votes they cast and the votes against them are void.</summary>
    private void ForgetVotes(ulong id)
    {
        _votes.Remove(id);
        foreach (var (target, voters) in _votes.ToList())
        {
            voters.Remove(id);
            if (voters.Count == 0) _votes.Remove(target);
        }
    }
}
