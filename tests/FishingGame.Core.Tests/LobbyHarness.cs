using FishingGame.Core.Fish;
using FishingGame.Core.Game;
using FishingGame.Core.Net;

namespace FishingGame.Core.Tests;

/// <summary>A host and its clients on one loopback hub, stepped together in fixed time steps.</summary>
public sealed class Lobby
{
    public const ulong HostId = 1;
    public const double Dt = 1.0 / 60;

    /// <summary>
    /// The shipped fish with every profile reset to the default timed hook and manual fight. These tests check
    /// networking, identity and handoff mechanics; profiles through the host are covered by FishingProfileTests.
    /// </summary>
    public static readonly IReadOnlyList<FishDefinition> Roster =
        Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "data", "fish"), "*.json")
            .Select(f => FishLoader.Load(File.ReadAllText(f), f).Fish!)
            .Select(f => f with { Profile = new() })
            .ToList();

    /// <summary>Midsummer at noon UTC, so lake fish are in season.</summary>
    public static readonly DateTime Summer = new(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);

    public LoopbackHub Hub { get; } = new();
    public GameHost Host { get; }
    public List<GameClient> Clients { get; } = [];
    public List<BotPlayer> Bots { get; } = [];

    public Lobby(int seed = 1, double oneWayDelay = 0, double biteSlack = 0.25, ChatFilter? chatFilter = null,
        ulong? localPlayerId = null)
    {
        Hub.OneWayDelaySeconds = oneWayDelay;
        Host = new GameHost(Hub.Connect(HostId), Roster, new Random(seed),
            new FishingTuning { Windows = new BiteWindows { GuestExtraSeconds = biteSlack } })
        {
            RandomSpotEvents = false,
            UtcNow = () => Summer,
            ChatFilter = chatFilter,
            LocalPlayerId = localPlayerId,
        };
    }

    public GameClient Join(ulong id, IReadOnlyList<FishDefinition>? roster = null, bool hello = true)
    {
        var c = new GameClient(Hub.Connect(id), HostId, roster ?? Roster);
        Host.AddMember(id);
        if (hello) c.Connect();
        Clients.Add(c);
        return c;
    }

    public BotPlayer AddBot(ulong id, float x, float z, float yaw, double reaction = 0.2)
    {
        var c = new GameClient(Hub.Connect(id), HostId, Roster);
        Host.AddMember(id);
        var bot = new BotPlayer(c, x, z, yaw) { ReactionSeconds = reaction };
        bot.Start();
        Bots.Add(bot);
        return bot;
    }

    public void Run(double seconds, Func<bool>? until = null)
    {
        for (double t = 0; t < seconds; t += Dt)
        {
            Hub.Advance(Dt);
            Host.Tick(Dt);
            foreach (var c in Clients) c.Tick(Dt);
            foreach (var b in Bots) b.Tick(Dt);
            if (until?.Invoke() == true) return;
        }
    }
}
