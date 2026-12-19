namespace FishingGame.Core.Fish;

/// <summary>Every feel number for the cast, bite and fight, in one place for tuning.</summary>
public sealed record FishingTuning
{
    public bool BiteClues { get; init; }
    public double MinCastMeters { get; init; } = 4;
    public double MaxCastMeters { get; init; } = 18;
    public double FlightSeconds { get; init; } = 0.8;

    public double MinWaitSeconds { get; init; } = 2.5;
    public double MaxWaitSeconds { get; init; } = 9;

    /// <summary>Bite waits are multiplied by this inside chum.</summary>
    public double ChumWaitFactor { get; init; } = 0.5;

    /// <summary>With nothing able to bite, the line comes back empty after this long.</summary>
    public double NothingBitesSeconds { get; init; } = 12;

    /// <summary>Time to react to a bite before the fish lets go.</summary>
    public BiteWindows Windows { get; init; } = new();
    public bool RemoteSeat { get; init; }

    /// <summary>Hooking during the wait spooks the fish and restarts the wait at this fraction of the minimum or more.</summary>
    public double SpookExtraSeconds { get; init; } = 2;

    public double StartProgress { get; init; } = 0.3;

    /// <summary>Progress per second while reeling a resting fish.</summary>
    public double ReelProgressPerSecond { get; init; } = 0.22;

    /// <summary>Reeling progress is multiplied by this while the fish thrashes.</summary>
    public double ThrashProgressFactor { get; init; } = 0.25;

    /// <summary>Tension per second while reeling, times fish strength. Thrashing applies the first, resting the second.</summary>
    public double ThrashTensionPerSecond { get; init; } = 1.6;
    public double RestTensionPerSecond { get; init; } = 0.12;

    /// <summary>Tension released per second when not reeling.</summary>
    public double TensionReleasePerSecond { get; init; } = 0.8;

    /// <summary>Progress lost per second when not reeling, times fish strength.</summary>
    public double SlackLossPerSecond { get; init; } = 0.05;

    public double MinThrashSeconds { get; init; } = 0.6;
    public double MaxThrashSeconds { get; init; } = 1.4;
    /// <summary>Warning before each thrash: the fish tugs (bobber twitch, rod shake) but tension doesn't spike yet.</summary>
    public double WindupSeconds { get; init; } = 0.45;

    public double MinRestSeconds { get; init; } = 0.8;
    public double MaxRestSeconds { get; init; } = 2.0;
}
