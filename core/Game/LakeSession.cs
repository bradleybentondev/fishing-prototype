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

// The client keeps its transport for its whole life, so a guest that becomes host (host handoff) keeps the same
// GameClient, its events and its subscribers: only what is underneath changes, from Steam to the loopback hub.
internal sealed class SwitchTransport(ITransport inner) : ITransport
{
    public ITransport Inner { get; set; } = inner;
    public ulong LocalId => Inner.LocalId;
    public bool Send(ulong to, ReadOnlySpan<byte> data, Delivery delivery) => Inner.Send(to, data, delivery);
    public int Receive(List<ReceivedPacket> into, int max = 64) => Inner.Receive(into, max);
}

public sealed class LakeSession
{
    // Bumped to lake-3: Welcome carries a seat and rooms hold up to 12, so a lake-2 build can't talk to this one.
    public const string Build = "lake-3";
    private GameHost? host;
    private readonly ITransport net;
    private readonly IReadOnlyList<FishDefinition> fish;
    private readonly Random rng;
    private readonly ChatFilter? chatFilter;
    private readonly SwitchTransport clientNet;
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

    private readonly BiteWindows windows;

    /// <summary>
    /// The host seats up to maxPlayers (the host's own seat included) and refuses the next join with "Lake is full".
    /// A guest ignores maxPlayers: the lanes are the same size whatever the room holds.
    /// </summary>
    public LakeSession(ITransport net, ulong owner, IReadOnlyList<FishDefinition> fish, Random rng,
        int maxPlayers = ProtocolLimits.MaxPlayers, ChatFilter? chatFilter = null, BiteWindows? windows = null)
    {
        maxPlayers = Math.Clamp(maxPlayers, 1, ProtocolLimits.MaxPlayers);
        this.net = net;
        this.fish = fish;
        this.rng = rng;
        this.windows = windows ?? new();
        this.chatFilter = chatFilter;
        Bank = new(maxPlayers);
        X = LakeBank.StartX(0);
        ulong hostId = owner;
        var clientEnd = net;
        if (owner == net.LocalId)
        {
            clientEnd = StartHost(owner);
            hostId = 0;
        }
        clientNet = new SwitchTransport(clientEnd);
        Client = new GameClient(clientNet, hostId, fish, Build);
        Client.ChatFilter = chatFilter;
        Client.Corrected += (x, _, _) => X = x;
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

    /// <summary>
    /// Builds the host over the Steam transport and the in-process loopback its own client talks through, and returns
    /// the client's end of that loopback. The owner is the first member.
    /// </summary>
    private ITransport StartHost(ulong owner)
    {
        var hub = new LoopbackHub();
        var server = new ListenTransport(hub.Connect(0), net);
        host = new GameHost(server, fish, rng, new FishingTuning { BiteClues = true, Windows = windows }, Build)
        {
            Bank = Bank,
            LocalPlayerId = owner,
            RandomSpotEvents = false,
            MaxPlayers = Bank.Seats,
            ChatFilter = chatFilter,
        };
        // Subscribed wherever the host is built, so a guest promoted by a handoff forwards bans too.
        host.BansChanged += bans => BansChanged?.Invoke(bans);
        host.AddMember(owner);
        members.Add(owner);
        return hub.Connect(owner);
    }

    /// <summary>
    /// The lobby owner changed (the old host left). If newOwner is this player, this session becomes the host: it builds
    /// a GameHost from what its client mirrored (world, players and seats; no lines), loads the bans, adds the lobby
    /// members and says Hello to itself over the loopback. Otherwise the client switches to the new host and says Hello
    /// to it. Either way every line in flight is cancelled once, the session id changes, and the old host's packets are
    /// ignored. The same Client keeps serving the UI; Hosting turns true for the new owner.
    /// </summary>
    /// <param name="newOwner">The Steam ID of the new lobby owner.</param>
    /// <param name="bans">The ban list read from lobby metadata (LobbyMetadata.DecodeBans on the fg_bans value).</param>
    /// <param name="lobbyMembers">
    /// Every current lobby member, for the new host to accept Hellos from. Players the client knew who are not in it
    /// get no reservation. Null keeps everyone the client knew except the old host; AddMember can add the rest.
    /// </param>
    public void HandOff(ulong newOwner, IEnumerable<ulong> bans, IEnumerable<ulong>? lobbyMembers = null)
    {
        if (newOwner == 0 || newOwner == Client.HostId || host != null) return;
        elapsed = 0; // the join timeout starts over with the new host
        retryAt = 0;
        if (newOwner != Client.Id)
        {
            Client.SetHost(newOwner);
            Client.Connect();
            return;
        }

        var live = lobbyMembers?.ToHashSet();
        var snapshot = Client.TakeSnapshot(Bank);
        var oldHost = Client.HostId;
        var known = snapshot.Players
            .Where(p => p.Id == newOwner || (live?.Contains(p.Id) ?? p.Id != oldHost))
            .ToList();
        var clientEnd = StartHost(newOwner);
        host!.Restore(snapshot with { Players = known }, bans);
        foreach (var id in live ?? known.Select(p => p.Id)) AddMember(id);
        clientNet.Inner = clientEnd;
        Client.SetHost(0);
        Client.Connect();
    }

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

    /// <summary>
    /// Debug: the host steps the season both seats fish in (real calendar, spring … winter, real calendar).
    /// The guest gets it with the next world sync. Returns false for the guest, who cannot change the world.
    /// </summary>
    public bool CycleSeason()
    {
        if (host == null) return false;
        host.World.CycleSeasonOverride();
        host.SyncWorldNow();
        return true;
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
