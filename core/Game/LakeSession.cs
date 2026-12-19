using FishingGame.Core.Fish;
using FishingGame.Core.Net;

namespace FishingGame.Core.Game;

// Lake render coordinates are relative to this point on WorldMap's north-facing bank.
public sealed record LakeBank(ulong Owner)
{
    public const float Center = 16, Z = -9;
    public float StartX(ulong id) => Center + (id == Owner ? -2 : 2);
    public float ClampX(ulong id, float x) => id == Owner
        ? Math.Clamp(x, Center - 5, Center - .6f) : Math.Clamp(x, Center + .6f, Center + 5);
    public bool Allows(ulong id, float x, float y, float z) => z == Z && y == 0 && x == ClampX(id, x);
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
    public const string Build = "lake-2";
    private readonly GameHost? host;
    private double elapsed, retryAt;
    public GameClient Client { get; }
    public LakeBank Bank { get; }
    public ulong Peer { get; private set; }
    public float X { get; private set; }
    public bool Hosting => host != null;
    public string? Failure => Client.RejectedReason ??
        ((!Client.Welcomed && elapsed >= 20) || (Client.Welcomed && Client.SilenceSeconds >= 12) ? "Host timed out" : null);

    public LakeSession(ITransport net, ulong owner, IReadOnlyList<FishDefinition> fish, Random rng, BiteWindows? windows = null)
    {
        Bank = new(owner);
        X = Bank.StartX(net.LocalId);
        if (owner == net.LocalId)
        {
            var hub = new LoopbackHub();
            var server = new ListenTransport(hub.Connect(0), net);
            host = new GameHost(server, fish, rng, new FishingTuning { BiteClues = true, Windows = windows ?? new() }, Build)
            {
                Bank = Bank, LocalPlayerId = owner, RandomSpotEvents = false
            };
            host.AddMember(owner);
            Client = new GameClient(hub.Connect(owner), 0, fish, Build);
        }
        else
        {
            Peer = owner;
            Client = new GameClient(net, owner, fish, Build);
        }
        Client.Corrected += (x, _, _) => X = x;
    }

    public void SetGuest(ulong id)
    {
        if (host == null || Peer == id) return;
        if (Peer != 0) host.RemoveMember(Peer);
        Peer = id;
        if (id != 0) host.AddMember(id);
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
        X = Bank.ClampX(Client.Id, X + Math.Clamp(direction, -1, 1) * 4 * (float)dt);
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
    }
}
