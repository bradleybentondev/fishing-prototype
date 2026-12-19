using FishingGame.Core.Fish;
using FishingGame.Core.World;

namespace FishingGame.Core.Game;

/// <summary>
/// One player as a client knows them. Seat is the bank lane (0 to MaxPlayers - 1), or -1 when the client could not
/// tell: the host then gives that player the lowest free seat when they greet.
/// </summary>
public sealed record PlayerSnapshot(ulong Id, float X, float Y, float Z, float Yaw, int Seat);

/// <summary>
/// What a client has mirrored of the lobby: enough for it to become the host when the lobby owner leaves.
/// Lines are not part of it. Every cast in flight is cancelled by the handoff.
/// </summary>
public sealed record HostSnapshot(
    double TotalHours,
    double TimeOfDayHours,
    Weather Weather,
    double AfterRainEndsAtHour,
    Season? SeasonOverride,
    Tide? TideOverride,
    MoonPhase? MoonOverride,
    IReadOnlyList<SpotEvent> SpotEvents,
    IReadOnlyList<PlayerSnapshot> Players);
