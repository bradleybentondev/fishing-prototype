using FishingGame.Core.Fish;
using FishingGame.Core.Net;
using Godot;

namespace FishingGame.Slice;

internal static class HookInput
{
    public static HookChoice Read(BiteSignal? signal) =>
        signal is not { RequiresChoice: true } ? HookChoice.Timed :
        Input.IsKeyPressed(Key.Shift) ? HookChoice.Firm : HookChoice.Gentle;

    public static string Prompt(BiteSignal? signal) => signal switch
    {
        null => "!",
        { RequiresChoice: true } => $"{signal.Tug} tug! Space: Gentle | Shift+Space: Firm",
        _ => $"{signal.Tug} tug! Press Space"
    };
}
