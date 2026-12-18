namespace FishingGame.Core.Net;

/// <summary>Token bucket per sender and message type. Time is passed in, so tests control it.</summary>
public sealed class RateLimiter
{
    private readonly Dictionary<(ulong Sender, MessageType Type), (double Tokens, double LastSeconds)> _buckets = new();

    public bool TryConsume(ulong sender, MessageType type, double nowSeconds)
    {
        var (perSecond, burst) = ProtocolLimits.RateFor(type);
        if (burst <= 0) return false;

        var key = (sender, type);
        var (tokens, last) = _buckets.TryGetValue(key, out var b) ? b : (burst, nowSeconds);
        tokens = Math.Min(burst, tokens + Math.Max(0, nowSeconds - last) * perSecond);

        bool ok = tokens >= 1;
        if (ok) tokens -= 1;
        _buckets[key] = (tokens, nowSeconds);
        return ok;
    }

    public void Forget(ulong sender)
    {
        foreach (var key in _buckets.Keys.Where(k => k.Sender == sender).ToList()) _buckets.Remove(key);
    }
}
