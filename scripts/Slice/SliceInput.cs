using Godot;

namespace FishingGame.Slice;

/// <summary>Registers the slice's input actions at startup, so project.godot stays untouched until controls settle.</summary>
public static class SliceInput
{
    public const string Forward = "move_forward", Back = "move_back", Left = "move_left", Right = "move_right";
    public const string CamLeft = "cam_left", CamRight = "cam_right";
    public const string Fish = "fish", Cancel = "cancel";
    public const string DebugWeather = "debug_weather", DebugTime = "debug_time", DebugSeason = "debug_season", DebugTide = "debug_tide";
    public static readonly string[] Baits = ["bait_1", "bait_2", "bait_3", "bait_4"];

    public static void Register()
    {
        Keys(Forward, Key.W, Key.Up);
        Keys(Back, Key.S, Key.Down);
        Keys(Left, Key.A, Key.Left);
        Keys(Right, Key.D, Key.Right);
        Keys(CamLeft, Key.Q);
        Keys(CamRight, Key.E);
        Keys(Fish, Key.Space);
        Mouse(Fish, MouseButton.Left);
        Keys(Cancel, Key.Escape);
        Mouse(Cancel, MouseButton.Right);
        Keys(Baits[0], Key.Key1);
        Keys(Baits[1], Key.Key2);
        Keys(Baits[2], Key.Key3);
        Keys(Baits[3], Key.Key4);
        Keys(DebugWeather, Key.F1);
        Keys(DebugTime, Key.F2);
        Keys(DebugSeason, Key.F3);
        Keys(DebugTide, Key.F4);
    }

    private static void Ensure(string action)
    {
        if (!InputMap.HasAction(action)) InputMap.AddAction(action);
    }

    private static void Keys(string action, params Key[] keys)
    {
        Ensure(action);
        foreach (var k in keys) InputMap.ActionAddEvent(action, new InputEventKey { PhysicalKeycode = k });
    }

    private static void Mouse(string action, MouseButton button)
    {
        Ensure(action);
        InputMap.ActionAddEvent(action, new InputEventMouseButton { ButtonIndex = button });
    }
}
