using System.Collections.Generic;
using Godot;

namespace FishingGame.Slice;

/// <summary>Screen-space UI for the slice: conditions, messages, cast power, fight bars, catch log.</summary>
public partial class SliceHud : CanvasLayer
{
    private Label _conditions = null!;
    private Label _message = null!;
    private Label _fishState = null!;
    private Label _log = null!;
    private Label _help = null!;
    private ProgressBar _power = null!;
    private ProgressBar _tension = null!;
    private ProgressBar _progress = null!;
    private Control _fightPanel = null!;
    private double _messageTimer;
    private readonly List<string> _catches = [];

    public override void _Ready()
    {
        _conditions = MakeLabel(18, new Vector2(16, 12));
        _log = MakeLabel(18, Vector2.Zero);
        _log.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopRight);
        _log.HorizontalAlignment = HorizontalAlignment.Right;
        _log.GrowHorizontal = Control.GrowDirection.Begin;
        _log.OffsetRight = -16;
        _log.OffsetTop = 12;

        _message = MakeLabel(34, Vector2.Zero);
        _message.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop);
        _message.HorizontalAlignment = HorizontalAlignment.Center;
        _message.GrowHorizontal = Control.GrowDirection.Both;
        _message.OffsetTop = 150;

        _help = MakeLabel(15, Vector2.Zero);
        _help.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomLeft);
        _help.GrowVertical = Control.GrowDirection.Begin;
        _help.OffsetLeft = 16;
        _help.OffsetBottom = -12;
        _help.Modulate = new Color(1, 1, 1, 0.75f);
        _help.Text = "WASD move   Q/E camera   Hold Space or left mouse to cast, release to throw\n"
                   + "Press when you see ! to hook   Hold to reel, let go when it tugs   Esc or right mouse: reel in\n"
                   + "R/F next/previous bait   Debug: F1 weather  F2 +1 hour  F3 season  F4 tide  F5 moon  F6 spot event ahead";

        var bottom = new VBoxContainer();
        AddChild(bottom);
        bottom.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterBottom);
        bottom.GrowHorizontal = Control.GrowDirection.Both;
        bottom.GrowVertical = Control.GrowDirection.Begin;
        bottom.OffsetBottom = -90;
        bottom.CustomMinimumSize = new Vector2(420, 0);
        bottom.AddThemeConstantOverride("separation", 6);

        _power = MakeBar(new Color(1f, 0.82f, 0.2f));
        bottom.AddChild(Labeled("Power", _power));

        _fightPanel = new VBoxContainer();
        bottom.AddChild(_fightPanel);
        _fishState = MakeLabel(24, Vector2.Zero, parent: _fightPanel);
        _fishState.HorizontalAlignment = HorizontalAlignment.Center;
        _tension = MakeBar(new Color(0.9f, 0.25f, 0.2f));
        _progress = MakeBar(new Color(0.3f, 0.85f, 0.4f));
        _fightPanel.AddChild(Labeled("Tension", _tension));
        _fightPanel.AddChild(Labeled("Line in", _progress));

        ShowPower(false, 0);
        ShowFight(false, 0, 0, "");
        UpdateLog(0);
    }

    public override void _Process(double delta)
    {
        if (_messageTimer > 0)
        {
            _messageTimer -= delta;
            if (_messageTimer <= 0) _message.Text = "";
        }
    }

    public void SetConditions(string text) => _conditions.Text = text;

    public void Say(string text, double seconds = 3, Color? color = null)
    {
        _message.Text = text;
        _message.Modulate = color ?? Colors.White;
        _messageTimer = seconds;
    }

    public void ShowPower(bool visible, double power)
    {
        ((Control)_power.GetParent()).Visible = visible;
        _power.Value = power;
    }

    public void ShowFight(bool visible, double tension, double progress, string state)
    {
        _fightPanel.Visible = visible;
        _tension.Value = tension;
        _progress.Value = progress;
        _fishState.Text = state;
    }

    public void AddCatch(string line, int coins)
    {
        _catches.Insert(0, line);
        if (_catches.Count > 8) _catches.RemoveAt(_catches.Count - 1);
        UpdateLog(coins);
    }

    private void UpdateLog(int coins) =>
        _log.Text = $"Coins: {coins}\n" + (_catches.Count == 0 ? "No catches yet" : string.Join("\n", _catches));

    private Label MakeLabel(int size, Vector2 position, Node? parent = null)
    {
        var label = new Label { Position = position };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        label.AddThemeConstantOverride("outline_size", 6);
        (parent ?? this).AddChild(label);
        return label;
    }

    private static ProgressBar MakeBar(Color fill)
    {
        var bar = new ProgressBar { MinValue = 0, MaxValue = 1, Step = 0.001, ShowPercentage = false, CustomMinimumSize = new Vector2(320, 22) };
        bar.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = fill });
        bar.AddThemeStyleboxOverride("background", new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.55f) });
        bar.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        return bar;
    }

    private static Control Labeled(string name, Control bar)
    {
        var row = new HBoxContainer();
        var label = new Label { Text = name, CustomMinimumSize = new Vector2(90, 0) };
        label.AddThemeFontSizeOverride("font_size", 18);
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        label.AddThemeConstantOverride("outline_size", 5);
        row.AddChild(label);
        row.AddChild(bar);
        return row;
    }
}
