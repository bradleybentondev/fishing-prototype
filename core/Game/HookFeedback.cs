using FishingGame.Core.Fish;
using FishingGame.Core.Net;

namespace FishingGame.Core.Game;

/// <summary>
/// What a player reads around a bite: the prompt, and why a hook failed. Light and Strong teach the public rule
/// (Light takes Gentle, Strong takes Firm); Ferocious fish each keep their own answer, learned by catching them.
/// No text here names a species: the bite signal does not carry one, and a failed hook must not reveal it.
/// </summary>
public static class HookFeedback
{
    /// <summary>The prompt while a bite is on. Shows the tug and the controls, never the answer.</summary>
    public static string Prompt(BiteSignal? bite) => bite switch
    {
        null => "!",
        { RequiresChoice: true } => $"{FishingSession.DisplayName(bite.Tug)} tug! Space: Gentle | Shift+Space: Firm",
        _ => $"{FishingSession.DisplayName(bite.Tug)} tug! Press Space",
    };

    /// <summary>
    /// The line for an event that ends a bite without a hook, or null when the event isn't one. Bite is the
    /// clue for the cast that ended (null when the host sent none).
    /// </summary>
    public static string? Ended(FishingEventKind kind, BiteSignal? bite) => kind switch
    {
        FishingEventKind.WrongHookset => WrongHookset(bite),
        FishingEventKind.Missed => "Too slow. It let go before you set the hook.",
        FishingEventKind.TooEarly => "Too early. You spooked it.",
        FishingEventKind.Cancelled => "Reeled in.",
        _ => null,
    };

    /// <summary>The line for a refused hook, or null to show nothing (a stale repeat after the line already ended).</summary>
    public static string? Refused(ActionRejected m) => (m.For, m.Code) switch
    {
        (MessageType.HookSet, RejectCode.TooLate) => "Too late. The bite was over before your hook reached the host.",
        _ => null,
    };

    private static string WrongHookset(BiteSignal? bite) => bite?.Tug switch
    {
        nameof(TugClass.Light) => "Wrong hookset. It spat the hook. Light tugs want a Gentle set.",
        nameof(TugClass.Strong) => "Wrong hookset. It threw the hook. Strong tugs want a Firm set.",
        nameof(TugClass.Heavy) => "Wrong hookset. It shook free. Each ferocious fish wants its own set: your journal remembers the ones you've caught.",
        _ => "Wrong hookset. It got off.",
    };
}
