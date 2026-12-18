namespace FishingGame.Core.Net;

public enum Delivery { Unreliable, Reliable }

public readonly record struct ReceivedPacket(ulong From, byte[] Data);

/// <summary>
/// The only thing game code knows about the network. Steam P2P, the loopback used in tests,
/// or any later transport implements this.
/// </summary>
public interface ITransport
{
    ulong LocalId { get; }
    bool Send(ulong to, ReadOnlySpan<byte> data, Delivery delivery);

    /// <summary>Moves up to max waiting packets into the list and returns how many it added.</summary>
    int Receive(List<ReceivedPacket> into, int max = 64);
}

/// <summary>In-memory network for tests and local runs: every transport made from one hub can reach the others.</summary>
public sealed class LoopbackHub
{
    private readonly Dictionary<ulong, Queue<ReceivedPacket>> _inboxes = new();

    public ITransport Connect(ulong id)
    {
        _inboxes[id] = new Queue<ReceivedPacket>();
        return new Endpoint(this, id);
    }

    public void Disconnect(ulong id) => _inboxes.Remove(id);

    private sealed class Endpoint(LoopbackHub hub, ulong id) : ITransport
    {
        public ulong LocalId => id;

        public bool Send(ulong to, ReadOnlySpan<byte> data, Delivery delivery)
        {
            if (!hub._inboxes.TryGetValue(to, out var inbox)) return false;
            inbox.Enqueue(new ReceivedPacket(id, data.ToArray()));
            return true;
        }

        public int Receive(List<ReceivedPacket> into, int max = 64)
        {
            if (!hub._inboxes.TryGetValue(id, out var inbox)) return 0;
            int n = 0;
            while (n < max && inbox.TryDequeue(out var p)) { into.Add(p); n++; }
            return n;
        }
    }
}
