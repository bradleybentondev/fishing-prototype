using FishingGame.Core.Fish;
using FishingGame.Core.World;
using FishingGame.Core.Net;

namespace FishingGame.Core.Game;

/// <summary>
/// A player that fishes by itself through a GameClient, the same way a person would: cast, hook on the bite,
/// reel while the fish rests. It reacts to what it saw ReactionSeconds ago, like a person does.
/// Used by tests and as a second player in the slice.
/// </summary>
public sealed class BotPlayer
{
    private readonly GameClient _client;
    private readonly Queue<(double At, bool Danger, float Tension)> _seen = new();
    private double _now;
    private double _idleSince;
    private double _hookAt = double.PositiveInfinity;
    private float _x = WorldMap.SpawnX, _z = WorldMap.SpawnZ;
    private bool _arrived;

    public BotPlayer(GameClient client, float x, float z, float yaw, double power = 0.5, string bait = "worm")
    {
        _client = client;
        X = x; Z = z; Yaw = yaw; Power = power; Bait = bait;
        client.OwnNews += OnNews;
        client.Corrected += (cx, _, cz) => { _x = cx; _z = cz; _arrived = false; };
    }

    public float X { get; }
    public float Z { get; }
    public float Yaw { get; }
    public double Power { get; }
    public string Bait { get; }
    public double ReactionSeconds { get; init; } = 0.2;

    public int Caught { get; private set; }
    public int Snapped { get; private set; }
    public int Escaped { get; private set; }
    public int Missed { get; private set; }

    public GameClient Client => _client;

    /// <summary>Where the bot is now, on its way to (X, Z).</summary>
    public (float X, float Z) Position => (_x, _z);
    public bool Arrived => _arrived;

    public void Start() => _client.Connect();

    public void Tick(double dt)
    {
        _now += dt;
        _client.Tick(dt);
        var line = _client.Line;
        if (!_arrived && _client.Welcomed) Walk(dt);

        switch (line.State)
        {
            case FishingState.Idle:
                if (_arrived && _now - _idleSince > 1)
                {
                    _client.Cast(Yaw, Power, Bait);
                    _idleSince = _now + 5; // don't re-cast while the host is still answering
                }
                break;
            case FishingState.Biting when _now >= _hookAt:
                _client.Hook(ChoiceFor(_client.CurrentBite));
                _hookAt = double.PositiveInfinity;
                break;
            case FishingState.Reeling:
                _seen.Enqueue((_now, line.Thrashing || line.WindingUp, line.Tension));
                while (_seen.Count > 1 && _seen.Peek().At < _now - ReactionSeconds) _seen.Dequeue();
                var (_, danger, tension) = _seen.Peek();
                _client.SetReeling(!danger && tension < 0.75f);
                break;
        }
        if (line.State != FishingState.Reeling) { _seen.Clear(); _client.SetReeling(false); }
    }

    private void Walk(double dt)
    {
        float dx = X - _x, dz = Z - _z;
        float distance = MathF.Sqrt(dx * dx + dz * dz);
        float step = WorldMap.MoveSpeed * 0.95f * (float)dt;
        if (distance <= step)
        {
            _x = X; _z = Z;
            _arrived = true;
            _client.Move(_x, 0, _z, Yaw);
            return;
        }
        _x += dx / distance * step;
        _z += dz / distance * step;
        _client.Move(_x, 0, _z, MathF.Atan2(-dx, -dz));
    }

    /// <summary>
    /// The hookset a bot answers with, from the public rule: Light takes Gentle, Strong takes Firm.
    /// Heavy (shown as Ferocious) hides its answer, so the bot guesses Gentle.
    /// </summary>
    public static HookChoice ChoiceFor(BiteSignal? bite) => bite is not { RequiresChoice: true } ? HookChoice.Timed
        : bite.Tug == nameof(TugClass.Strong) ? HookChoice.Firm : HookChoice.Gentle;

    private void OnNews(FishingEvent e)
    {
        switch (e.Kind)
        {
            case FishingEventKind.Bite: _hookAt = _now + ReactionSeconds; break;
            case FishingEventKind.Caught: Caught++; _idleSince = _now; break;
            case FishingEventKind.LineSnapped: Snapped++; _idleSince = _now; break;
            case FishingEventKind.GotAway: Escaped++; _idleSince = _now; break;
            case FishingEventKind.Missed or FishingEventKind.WrongHookset: Missed++; _idleSince = _now; break;
            case FishingEventKind.NothingBiting or FishingEventKind.Cancelled: _idleSince = _now; break;
        }
    }
}
