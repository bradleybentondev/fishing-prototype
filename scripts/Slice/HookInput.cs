using FishingGame.Core.Fish;
using FishingGame.Core.Game;
using FishingGame.Core.Net;
using Godot;

namespace FishingGame.Slice;

internal static class HookInput
{
    public static HookChoice Read(BiteSignal? signal) =>
        signal is not { RequiresChoice: true } ? HookChoice.Timed :
        Input.IsKeyPressed(Key.Shift) ? HookChoice.Firm : HookChoice.Gentle;

    /// <summary>Heavy arrives on the wire and shows as Ferocious. See HookFeedback.</summary>
    public static string Prompt(BiteSignal? signal) => HookFeedback.Prompt(signal);
}
