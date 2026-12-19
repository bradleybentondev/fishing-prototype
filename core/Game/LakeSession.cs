using FishingGame.Core.Fish;
using FishingGame.Core.Net;

namespace FishingGame.Core.Game;

/// <summary>
/// The north bank of the lake cut into one lane per seat, side by side along X. A player may only stand in their own
/// lane, so up to MaxSeats anglers fit without overlapping. The lanes span the lake's fishable shore
/// (x 4 to 32 at Z -9), so every lane can cast into water. Lake render coordinates are relative to Center.
/// </summary>
public sealed record LakeBank(int Seats = LakeBank.MaxSeats)
{
    public const int MaxSeats = ProtocolLimits.MaxPlayers;
    public const float Center = 18, Z = -9;

    /// <summary>Total width of all lanes.</summary>
    public const float Span = 28;

    public const float LaneWidth = Span / MaxSeats;

    /// <summary>Empty space left between neighbours, so two players never stand on the same spot.</summary>
    public const float LaneGap = .3f;

    public static float LaneStart(int seat) => Center - Span / 2 + seat * LaneWidth;
    public static float MinX(int seat) => LaneStart(seat) + LaneGap / 2;
    public static float MaxX(int seat) => LaneStart(seat) + LaneWidth - LaneGap / 2;

    /// <summary>Where a player spawns: the middle of their lane.</summary>
    public static float StartX(int seat) => LaneStart(seat) + LaneWidth / 2;

    public static float ClampX(int seat, float x) => Math.Clamp(x, MinX(seat), MaxX(seat));

    /// <summary>The lane an X lies in, or -1 when it is in a gap or off the bank. Lanes never overlap.</summary>
    public int SeatAt(float x)
    {
        for (int seat = 0; seat < Math.Min(Seats, MaxSeats); seat++)
            if (x >= MinX(seat) && x <= MaxX(seat)) return seat;
        return -1;
    }

    public bool Allows(int seat, float x, float y, float z) =>
        seat >= 0 && seat < Seats && z == Z && y == 0 && x == ClampX(seat, x);
}

// The host's seat uses the same codecs as a guest, without sending Steam packets to itself.
internal sealed class ListenTransport(ITransport local, ITransport remote) : ITransport
{
    public ulong LocalId => remote.LocalId;
    public bool Send(ulong to, ReadOnlySpan<byte> data, Delivery delivery) =>
        (to == LocalId ? local : remote).Send(to, data, delivery);
    public int Receive(List<ReceivedPacket> into, int max = 64)
    {
        int count = local.Receive(into, max);
        return count == max ? count : count + remote.Receive(into, max - count);
    }
}

public sealed class LakeSession
{
    // Bumped to lake-3: Welcome carries a seat and rooms hold up to 12, so a lake-2 build can't talk to this one.
    public const string Build = "lake-3";
    private readonly GameHost? host;
    private readonly HashSet<ulong> members = [];
    private double elapsed, retryAt;
    private int seated = -1;
    public GameClient Client { get; }
    public LakeBank Bank { get; }
    public float X { get; private set; }
    public bool Hosting => host != null;

    /// <summary>The lane the host gave this player. Only meaningful once the client is welcomed.</summary>
    public int Seat => Client.Seat;

    /// <summary>Every lobby member the host is accepting Hellos from. Empty for a guest.</summary>
    public IReadOnlyCollection<ulong> Members => members;
    public string? Failure => Client.RejectedReason ?? Client.RemovedReason ??
        ((!Client.Welcomed && elapsed >= 20) || (Client.Welcomed && Client.SilenceSeconds >= 12) ? "Host timed out" : null);

    /// <summary>
    /// The host seats up to maxPlayers (the host's own seat included) and refuses the next join with "Lake is full".
    /// A guest ignores maxPlayers: the lanes are the same size whatever the room holds.
    /// </summary>
    public LakeSession(ITransport net, ulong owner, IReadOnlyList<FishDefinition> fish, Random rng,
        int maxPlayers = ProtocolLimits.MaxPlayers, ChatFilter? chatFilter = null)
    {
        maxPlayers = Math.Clamp(maxPlayers, 1, ProtocolLimits.MaxPlayers);
        Bank = new(maxPlayers);
        X = LakeBank.StartX(0);
        if (owner == net.LocalId)
        {
            var hub = new LoopbackHub();
            var server = new ListenTransport(hub.Connect(0), net);
            host = new GameHost(server, fish, rng, new FishingTuning { BiteClues = true }, Build)
            {
                Bank = Bank,
                LocalPlayerId = owner,
                RandomSpotEvents = false,
                MaxPlayers = maxPlayers,
                ChatFilter = chatFilter,
            };
            host.AddMember(owner);
            members.Add(owner);
            Client = new GameClient(hub.Connect(owner), 0, fish, Build);
        }
        else
        {
            Client = new GameClient(net, owner, fish, Build);
        }
        Client.ChatFilter = chatFilter;
        Client.Corrected += (x, _, _) => X = x;
        if (host != null) host.BansChanged += bans => BansChanged?.Invoke(bans);
    }

    // ---- Moderation (host only; a guest's calls do nothing) ----

    /// <summary>Every banned Steam ID. Empty for a guest.</summary>
    public IReadOnlyCollection<ulong> Bans => host?.Bans ?? [];

    /// <summary>Raised with the whole ban list after a ban or unban, so the lobby owner can store it in lobby metadata.</summary>
    public event Action<IReadOnlyCollection<ulong>>? BansChanged;

    /// <summary>Removes a player (they are told why), optionally banning their Steam ID. False when nothing was done.</summary>
    public bool Kick(ulong id, string reason, bool ban)
    {
        if (host == null || !host.Kick(id, reason, ban)) return false;
        members.Remove(id);
        return true;
    }

    public bool Unban(ulong id) => host?.Unban(id) ?? false;

    /// <summary>Restores the ban list from lobby metadata. Call it before adding the lobby's members.</summary>
    public void LoadBans(IEnumerable<ulong> steamIds) => host?.LoadBans(steamIds);

    /// <summary>Lets a lobby member say Hello. Host only; the local player is already a member.</summary>
    public void AddMember(ulong id)
    {
        if (host == null || id == 0 || !members.Add(id)) return;
        host.AddMember(id);
    }

    /// <summary>Drops a member and frees their seat for the next player. Host only.</summary>
    public void RemoveMember(ulong id)
    {
        if (host == null || !members.Remove(id)) return;
        host.RemoveMember(id);
    }

    public void Walk(float direction, double dt)
    {
        if (!Client.Welcomed || Client.Line.State != FishingState.Idle) return;
        X = LakeBank.ClampX(Client.Seat, X + Math.Clamp(direction, -1, 1) * 4 * (float)dt);
        Client.Move(X, 0, LakeBank.Z, 0);
    }

    public void Tick(double dt)
    {
        elapsed += dt;
        // Steam can deliver the first Hello before membership is visible to the host.
        if (!Client.Welcomed && Failure == null && elapsed >= retryAt)
        {
            Client.Connect();
            retryAt = elapsed + 1;
        }
        host?.Tick(dt);
        Client.Tick(dt);
        // The host's Welcome names the lane. Start in its middle; a rejoin into the same lane keeps its place.
        if (Client.Welcomed && seated != Client.Seat)
        {
            seated = Client.Seat;
            X = LakeBank.StartX(seated);
        }
    }
}
