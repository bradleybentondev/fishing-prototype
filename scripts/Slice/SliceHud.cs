using System;
using System.Collections.Generic;
using Godot;

namespace FishingGame.Slice;

/// <summary>One line in a shop menu. No action makes it a plain heading.</summary>
public sealed record MenuItem(string Text, bool Enabled = true, Action? OnPress = null);

/// <summary>Screen-space UI for the slice: conditions, messages, cast power, fight bars, catch log, shop menus, journal.</summary>
public partial class SliceHud : CanvasLayer
{
    private Label _prompt = null!;
    private PanelContainer _menu = null!;
    private Label _menuTitle = null!;
    private VBoxContainer _menuItems = null!;
    private ScrollContainer _menuScroll = null!;
    private Label _menuFooter = null!;
    private PanelContainer _journal = null!;
    private Label _journalText = null!;
    private int _coins;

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
                   + "R/F bait   C throw chum  X chum type   T use stall   J journal\n"
                   + "Debug: F1 weather  F2 +1 hour  F3 season  F4 tide  F5 moon  F6 spot event ahead  F7 bot";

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

        _prompt = MakeLabel(22, Vector2.Zero);
        _prompt.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterBottom);
        _prompt.HorizontalAlignment = HorizontalAlignment.Center;
        _prompt.GrowHorizontal = Control.GrowDirection.Both;
        _prompt.GrowVertical = Control.GrowDirection.Begin;
        _prompt.OffsetBottom = -200;

        (_menu, var menuBox) = MakePanel(new Vector2(560, 0));
        _menuTitle = MakeLabel(28, Vector2.Zero, parent: menuBox);
        _menuScroll = new ScrollContainer { FollowFocus = true, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        menuBox.AddChild(_menuScroll);
        _menuItems = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _menuItems.AddThemeConstantOverride("separation", 4);
        _menuScroll.AddChild(_menuItems);
        _menuFooter = MakeLabel(16, Vector2.Zero, parent: menuBox);
        _menuFooter.Modulate = new Color(1, 1, 1, 0.75f);

        (_journal, var journalBox) = MakePanel(new Vector2(680, 520));
        var scroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(660, 500) };
        journalBox.AddChild(scroll);
        _journalText = MakeLabel(17, Vector2.Zero, parent: scroll);
        _journalText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _journalText.CustomMinimumSize = new Vector2(630, 0);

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

    public void AddCatch(string line)
    {
        _catches.Insert(0, line);
        if (_catches.Count > 8) _catches.RemoveAt(_catches.Count - 1);
        UpdateLog(_coins);
    }

    public void SetCoins(int coins)
    {
        if (coins != _coins || _log.Text.Length == 0) UpdateLog(coins);
    }

    private void UpdateLog(int coins)
    {
        _coins = coins;
        _log.Text = $"Coins: {coins}\n" + (_catches.Count == 0 ? "No catches yet" : string.Join("\n", _catches));
    }

    /// <summary>A hint near the bottom of the screen, such as "T: Fish market". Empty hides it.</summary>
    public void SetPrompt(string text) => _prompt.Text = text;

    public bool MenuOpen => _menu.Visible;
    public bool JournalOpen => _journal.Visible;

    /// <summary>Shows (or refreshes) a menu of buttons. focus picks which button has keyboard focus.</summary>
    public void ShowMenu(string title, IReadOnlyList<MenuItem> items, string footer, int focus = 0)
    {
        _menuTitle.Text = title;
        _menuFooter.Text = footer;
        foreach (var child in _menuItems.GetChildren()) child.QueueFree();

        Button? focusButton = null;
        int buttonIndex = 0;
        foreach (var item in items)
        {
            if (item.OnPress is null)
            {
                var heading = MakeLabel(19, Vector2.Zero, parent: _menuItems);
                heading.Text = item.Text;
                heading.Modulate = new Color(1f, 0.9f, 0.6f);
                continue;
            }
            var button = new Button { Text = item.Text, Disabled = !item.Enabled, Alignment = HorizontalAlignment.Left };
            button.AddThemeFontSizeOverride("font_size", 18);
            var action = item.OnPress;
            button.Pressed += () => action();
            _menuItems.AddChild(button);
            if (item.Enabled && (focusButton is null || buttonIndex <= focus)) focusButton = button;
            buttonIndex++;
        }
        // Long menus scroll instead of running off the screen; the focused button stays in view.
        _menuScroll.CustomMinimumSize = new Vector2(540, Math.Min(items.Count * 38, 420));
        _menu.Visible = true;
        focusButton?.CallDeferred(Control.MethodName.GrabFocus);
    }

    public void CloseMenu() => _menu.Visible = false;

    public void ShowJournal(string text)
    {
        _journalText.Text = text;
        _journal.Visible = true;
    }

    public void CloseJournal() => _journal.Visible = false;

    private (PanelContainer Panel, VBoxContainer Box) MakePanel(Vector2 minSize)
    {
        var panel = new PanelContainer { Visible = false };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.08f, 0.12f, 0.92f),
            ContentMarginLeft = 18, ContentMarginRight = 18, ContentMarginTop = 14, ContentMarginBottom = 14,
            CornerRadiusTopLeft = 8, CornerRadiusTopRight = 8, CornerRadiusBottomLeft = 8, CornerRadiusBottomRight = 8,
        });
        AddChild(panel);
        panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.Center);
        panel.GrowHorizontal = Control.GrowDirection.Both;
        panel.GrowVertical = Control.GrowDirection.Both;
        panel.CustomMinimumSize = minSize;
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 8);
        panel.AddChild(box);
        return (panel, box);
    }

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
