using FishingGame.Core.Fish;

namespace FishingGame.Core.Game;

/// <summary>
/// Fish caught per player in this lake, for the roster. A count belongs to a player while they are in the lobby: it is
/// cleared when the host says they left (PlayerLeft) or the lobby says they left, never because they are missing from
/// the roster for a moment, as during a host handoff while players greet the new host.
/// </summary>
public sealed class CatchTally
{
    private readonly Dictionary<ulong, int> _counts = [];

    public int this[ulong id] => _counts.GetValueOrDefault(id);

    public void Caught(ulong id) => _counts[id] = this[id] + 1;

    /// <summary>The player left the lobby (or was removed by the host).</summary>
    public void Left(ulong id) => _counts.Remove(id);

    /// <summary>This player left the lobby: every count goes.</summary>
    public void Clear() => _counts.Clear();

    /// <summary>Counts the client's catches, its own and everyone else's, and forgets a player the host says left.</summary>
    public void Watch(GameClient client)
    {
        client.OwnNews += e => { if (e.Kind == FishingEventKind.Caught && e.Fish != null) Caught(client.Id); };
        client.OtherNews += (id, e) => { if (e.Kind == FishingEventKind.Caught && e.Fish != null) Caught(id); };
        client.PlayerLeft += Left;
    }
}
