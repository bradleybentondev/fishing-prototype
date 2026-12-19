using FishingGame.Core.Net;
using FishingGame.Core.World;

namespace FishingGame.Core.Game;

/// <summary>
/// Host handoff: when the lobby owner leaves, Steam makes another member the owner and that client builds a
/// GameHost from what it mirrored (a HostSnapshot) plus the ban list from lobby metadata. Everything else starts
/// fresh: no line survives, and every player has to say Hello again to get a new session.
/// </summary>
public sealed partial class GameHost
{
    /// <summary>How long a restored player's seat and position are held for their Hello. After it the seat is free.</summary>
    public const double ReservationSeconds = 20;

    private sealed record Reservation(float X, float Y, float Z, float Yaw, int Seat, double ExpiresAt);

    private readonly Dictionary<ulong, Reservation> _reserved = [];

    /// <summary>Restored players who have not said Hello yet. Their seats are held until the reservation runs out.</summary>
    public IReadOnlyCollection<ulong> ReservedPlayers => _reserved.Keys;

    /// <summary>
    /// Seeds a freshly built host from a snapshot, before its first Tick. The world (clock, weather, rain memory,
    /// debug overrides, live spot events) is restored exactly. Every player in the snapshot gets a reservation:
    /// when they say Hello (they must, they have a new session), they are put back on their seat and position.
    /// A reservation nobody claims within ReservationSeconds is dropped and the seat is free again. Lines are not
    /// restored; a player with a cast out simply has none. Banned IDs are loaded first and never get a reservation.
    /// Players are not lobby members until AddMember says so.
    /// </summary>
    public void Restore(HostSnapshot snapshot, IEnumerable<ulong> bans)
    {
        LoadBans(bans);
        World.Restore(snapshot.TotalHours, snapshot.TimeOfDayHours, snapshot.Weather, snapshot.AfterRainEndsAtHour,
            snapshot.SeasonOverride, snapshot.TideOverride, snapshot.MoonOverride, snapshot.SpotEvents);
        _nextEventRoll = World.TotalHours + 1;
        _nextWorldSync = 0;

        int seats = Math.Min(MaxPlayers, Math.Min(Bank?.Seats ?? ProtocolLimits.MaxPlayers, ProtocolLimits.MaxPlayers));
        var taken = new HashSet<int>();
        foreach (var p in snapshot.Players)
        {
            if (p.Id == 0 || _gate.Banned.Contains(p.Id) || _players.ContainsKey(p.Id)) continue;
            int seat = p.Seat >= 0 && p.Seat < seats && taken.Add(p.Seat) ? p.Seat : -1;
            _reserved[p.Id] = new Reservation(p.X, p.Y, p.Z, p.Yaw, seat, _now + ReservationSeconds);
        }
    }

    /// <summary>Drops reservations that were not claimed in time.</summary>
    private void ExpireReservations()
    {
        if (_reserved.Count == 0) return;
        foreach (var (id, r) in _reserved)
        {
            if (_now < r.ExpiresAt) continue;
            _reserved.Remove(id);
            Log?.Invoke($"{id} did not return after the handoff; seat {r.Seat} is free");
        }
    }

    /// <summary>The seat a returning player held, if it is still theirs to take.</summary>
    private int ReservedSeatFor(ulong id) =>
        _reserved.TryGetValue(id, out var r) && r.Seat >= 0 && !SeatInUse(r.Seat) ? r.Seat : -1;

    private bool SeatInUse(int seat)
    {
        foreach (var p in _players.Values) if (p.Seat == seat) return true;
        return false;
    }

    /// <summary>Puts a returning player where they stood, when that spot is legal on this host.</summary>
    private void ApplyReservedPosition(Player player)
    {
        if (!_reserved.TryGetValue(player.Id, out var r)) return;
        if (!float.IsFinite(r.X) || !float.IsFinite(r.Y) || !float.IsFinite(r.Z) || !float.IsFinite(r.Yaw)) return;
        bool legal = Bank != null
            ? Bank.Allows(player.Seat, r.X, r.Y, r.Z)
            : WorldMap.Walkable(r.X, r.Z) && MathF.Abs(r.Y) < 5;
        if (!legal) return;
        player.X = r.X; player.Y = r.Y; player.Z = r.Z;
        player.Yaw = Bank == null ? r.Yaw : 0;
    }
}
