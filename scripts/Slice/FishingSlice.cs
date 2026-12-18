using System;
using System.Collections.Generic;
using System.Linq;
using FishingGame.Core.Fish;
using FishingGame.Core.Progression;
using FishingGame.Core.World;
using FishingGame.Data;
using Godot;
using GodotEnvironment = Godot.Environment;

namespace FishingGame.Slice;

/// <summary>
/// Single-player fishing slice: walk, aim, cast, wait, hook and fight, using the same core rules the host will run.
/// Built in code so the scene file stays trivial while the design moves.
/// Run with "-- --autoplay" to play itself headless and exit 0 after three catches (used as a smoke test).
/// </summary>
public partial class FishingSlice : Node3D
{
    private sealed record WaterZone(string Name, WaterType Type, Rect2 Area, Color Color);
    private sealed record SpotArea(WaterType Water, SpotFeature Feature, Rect2 Area, Color Tint);

    // Areas are Rect2(x, z, width, depth) on the ground plane. Every spot sits within cast range (18 m) of a walkable edge.
    private static readonly WaterZone[] Waters =
    [
        new("Pond", WaterType.Pond, new Rect2(-22, -20, 14, 12), new Color(0.25f, 0.5f, 0.45f)),
        new("Lake", WaterType.Lake, new Rect2(4, -32, 28, 22), new Color(0.15f, 0.4f, 0.65f)),
        new("River", WaterType.River, new Rect2(-50, 16, 90, 6), new Color(0.2f, 0.5f, 0.7f)),
        new("Coast", WaterType.Coast, new Rect2(40, -50, 12, 100), new Color(0.12f, 0.36f, 0.58f)),
        new("Offshore", WaterType.Offshore, new Rect2(52, -50, 40, 100), new Color(0.06f, 0.2f, 0.42f)),
    ];

    private static readonly SpotArea[] Spots =
    [
        new(WaterType.Pond, SpotFeature.Weeds, new Rect2(-22, -20, 4, 6), new Color(0.3f, 0.6f, 0.2f)),
        new(WaterType.Pond, SpotFeature.Mud, new Rect2(-15, -20, 7, 5), new Color(0.45f, 0.33f, 0.2f)),
        new(WaterType.Pond, SpotFeature.Cover, new Rect2(-22, -12, 5, 4), new Color(0.35f, 0.25f, 0.15f)),
        new(WaterType.Pond, SpotFeature.Shallow, new Rect2(-11, -12, 3, 4), new Color(0.6f, 0.75f, 0.6f)),
        new(WaterType.Lake, SpotFeature.Weeds, new Rect2(4, -16, 8, 6), new Color(0.3f, 0.6f, 0.2f)),
        new(WaterType.Lake, SpotFeature.Rocks, new Rect2(24, -16, 8, 6), new Color(0.55f, 0.55f, 0.55f)),
        new(WaterType.Lake, SpotFeature.Deep, new Rect2(12, -30, 12, 10), new Color(0.02f, 0.08f, 0.25f)),
        new(WaterType.River, SpotFeature.FastWater, new Rect2(-50, 16, 20, 6), new Color(0.75f, 0.85f, 0.95f)),
        new(WaterType.River, SpotFeature.Deep, new Rect2(-10, 16, 12, 6), new Color(0.02f, 0.08f, 0.25f)),
        new(WaterType.River, SpotFeature.RiverMouth, new Rect2(30, 16, 10, 6), new Color(0.45f, 0.55f, 0.45f)),
        new(WaterType.Coast, SpotFeature.Sand, new Rect2(40, -12, 6, 10), new Color(0.85f, 0.78f, 0.55f)),
        new(WaterType.Coast, SpotFeature.Rocks, new Rect2(40, -40, 12, 10), new Color(0.55f, 0.55f, 0.55f)),
        new(WaterType.Coast, SpotFeature.Deep, new Rect2(47, 4, 5, 30), new Color(0.02f, 0.08f, 0.25f)),
        new(WaterType.Offshore, SpotFeature.Surface, new Rect2(56, -16, 10, 10), new Color(0.7f, 0.8f, 0.9f)),
        new(WaterType.Offshore, SpotFeature.Deep, new Rect2(70, -50, 22, 100), new Color(0.01f, 0.04f, 0.15f)),
    ];

    /// <summary>A walkable pier from the beach across the coast into offshore water.</summary>
    private static readonly Rect2 Pier = new(38, -1.5f, 26, 3);

    private static readonly Vector3 SpawnPoint = new(12, 0, -4);

    private enum Stall { Market, BaitShop }
    private static readonly (Stall Kind, string Name, Vector3 Position, Color Roof)[] Stalls =
    [
        (Stall.Market, "Fish market", new Vector3(6, 0, 4), new Color(0.2f, 0.45f, 0.75f)),
        (Stall.BaitShop, "Bait shop", new Vector3(18, 0, 4), new Color(0.75f, 0.35f, 0.2f)),
    ];
    private const float StallReach = 3.5f;
    private static readonly Rarity[] ChumTiers = [Rarity.Common, Rarity.Uncommon, Rarity.Rare];

    private const float MoveSpeed = 6f;
    private const float AimTurnSpeed = 1.6f;
    private const double PowerCycleSeconds = 1.2;

    private readonly List<FishingEvent> _events = [];
    private readonly Random _rng = new();
    private IReadOnlyList<FishDefinition> _roster = null!;
    private PlayerProgress _progress = null!;
    private LoadResult _loaded = null!;
    private string _savePath = "";
    private Rarity _chumTier = Rarity.Common;
    private Stall? _openStall;
    private FishingSession _session = null!;
    private WorldState _world = null!;
    private SliceHud _hud = null!;

    private Node3D _player = null!;
    private Camera3D _camera = null!;
    private float _cameraYaw;
    private MeshInstance3D _bobber = null!;
    private MeshInstance3D _aimMarker = null!;
    private StandardMaterial3D _aimMaterial = null!;
    private ImmediateMesh _lineMesh = null!;
    private DirectionalLight3D _sun = null!;
    private ProceduralSkyMaterial _sky = null!;
    private GodotEnvironment _environment = null!;

    private readonly Dictionary<SpotEvent, Node3D> _eventVisuals = [];
    private double _nextEventRollHour = 1;

    private int _baitIndex;
    private bool _charging;
    private double _chargeTime;
    private bool _needRelease;
    private Vector3 _landing;
    private Vector3 _castFrom;
    private double _flight;
    private double _clock;
    private WaterZone? _castWater;

    // Autoplay smoke test
    private bool _autoplay;
    private int _autoCatches;
    private bool _autoChummed;
    private int _autoChumCatch = -1;
    private double _autoTimeout = 300;

    public override void _Ready()
    {
        SliceInput.Register();
        _autoplay = OS.GetCmdlineUserArgs().Contains("--autoplay");

        var roster = FishDatabase.LoadAll();
        _roster = roster;
        LoadProfile();
        _session = new FishingSession(roster, new FishingTuning(), _rng);
        _world = new WorldState(_rng);
        _world.WeatherChanged += w => _hud.Say($"The weather turns {w.ToString().ToLowerInvariant()}.", 2.5);
        _world.SpotEventStarted += e => _hud.Say(e.Kind switch
        {
            WorldEvent.BirdsDiving => $"Birds are diving out on the {Label(e.Water)}!",
            WorldEvent.School => $"A school is churning the {Label(e.Water)}!",
            _ => $"You throw {Lower(e.ChumTier)} chum. {Capital(e.ChumTier + 1)} fish gather here for a while.",
        }, 3);

        BuildEnvironment();
        BuildWorld();
        BuildPlayer();
        _hud = new SliceHud();
        AddChild(_hud);
        _hud.SetCoins(_progress.Profile.Coins);

        if (_autoplay)
        {
            _world.SeasonOverride = Season.Spring;
            _world.AdvanceHours(9 - _world.TimeOfDayHours);
            GD.Print($"AUTOPLAY: {roster.Count} fish loaded");
        }
        _hud.Say(roster.Count > 0 ? "Face the lake and hold Space to cast." : "No fish data loaded: check the Output panel.", 5);
        if (_loaded.Status == LoadStatus.TooNew)
            _hud.Say("This save is from a newer version of the game. Progress this session won't be saved.", 8, new Color(1f, 0.4f, 0.35f));
        else if (_loaded.Status == LoadStatus.RecoveredFromCorrupt)
            _hud.Say("Your save couldn't be read, so a fresh one was started. The old file was kept as save.json.bak.", 8, new Color(1f, 0.4f, 0.35f));
    }

    public override void _Process(double delta)
    {
        _clock += delta;
        _world.Tick(delta);
        RollSpotEvents();
        HandleDebugKeys();

        bool fishPressed, fishHeld, fishReleased, cancel;
        if (_autoplay) AutoInput(delta, out fishPressed, out fishHeld, out fishReleased, out cancel);
        else
        {
            fishPressed = Input.IsActionJustPressed(SliceInput.Fish);
            fishHeld = Input.IsActionPressed(SliceInput.Fish);
            fishReleased = Input.IsActionJustReleased(SliceInput.Fish);
            cancel = Input.IsActionJustPressed(SliceInput.Cancel);
        }

        bool uiOpen = HandleUiKeys(cancel);
        if (uiOpen)
        {
            // Menus and the journal take the input; the line and the fight keep running.
            fishPressed = fishHeld = fishReleased = cancel = false;
            _needRelease = true;
        }

        if (!fishHeld) _needRelease = false;
        int baitStep = (Input.IsActionJustPressed(SliceInput.NextBait) ? 1 : 0) - (Input.IsActionJustPressed(SliceInput.PrevBait) ? 1 : 0);
        if (!uiOpen && baitStep != 0 && _session.State == FishingState.Idle) CycleBait(baitStep);
        if (!uiOpen && Input.IsActionJustPressed(SliceInput.NextChum)) CycleChum();
        if (!uiOpen && Input.IsActionJustPressed(SliceInput.ThrowChum)) ThrowChum();

        _events.Clear();
        if (cancel) { _charging = false; _session.Cancel(_events); }

        switch (_session.State)
        {
            case FishingState.Idle:
                if (_charging) UpdateCharge(delta, fishHeld, fishReleased);
                else
                {
                    if (!uiOpen) MovePlayer(delta);
                    if (fishPressed && !_needRelease)
                    {
                        _charging = true;
                        _chargeTime = 0;
                        if (_progress.BucketFull) _hud.Say("Your bucket is full: new catches go back in the water. Sell or grind at the fish market.", 3);
                    }
                }
                break;
            case FishingState.Waiting or FishingState.Biting:
                if (fishPressed) { _session.PressHook(_events); _needRelease = false; }
                break;
        }

        bool reeling = _session.State == FishingState.Reeling && fishHeld;
        _session.Tick(delta, reeling, _events);
        foreach (var e in _events) OnFishingEvent(e);

        UpdateCamera();
        UpdateBobberAndLine(delta);
        UpdateAimMarker();
        UpdateEventVisuals();
        UpdateSky();
        UpdateHud();

        if (_autoplay)
        {
            _autoTimeout -= delta;
            if (_autoTimeout <= 0) { GD.PrintErr($"AUTOPLAY: FAIL, {_autoCatches} catches before timeout"); GetTree().Quit(1); }
        }
    }

    // ---- Casting ----

    private double Power => 1 - Math.Abs(1 - (_chargeTime / PowerCycleSeconds * 2 % 2)); // ping-pong 0..1

    private void UpdateCharge(double delta, bool held, bool released)
    {
        _chargeTime += delta;
        float turn = Input.GetAxis(SliceInput.Right, SliceInput.Left);
        if (!_autoplay && turn != 0) _player.RotateY(turn * AimTurnSpeed * (float)delta);

        if (!released && held) return;
        _charging = false;
        _needRelease = true;

        var landing = LandingPoint(Power);
        var water = WaterAt(landing);
        if (water is null)
        {
            _hud.Say("That would land on grass. Aim at the water.", 2);
            return;
        }

        _castWater = water;
        _landing = landing;
        _castFrom = RodTip();
        _flight = 0;
        var conditions = _world.ConditionsAt(DateTime.UtcNow, water.Type, CurrentBait, SpotsAt(landing), landing.X, landing.Z);
        if (_autoplay && conditions.Chum is { } chum) GD.Print($"AUTOPLAY: casting into {Lower(chum)} chum");
        _session.Cast(Power, conditions, _events);
    }

    private Vector3 LandingPoint(double power)
    {
        var forward = -_player.GlobalBasis.Z;
        forward.Y = 0;
        var p = _player.GlobalPosition + forward.Normalized() * (float)FishingSession.DistanceForPower(_session.Tuning, power);
        return new Vector3(p.X, 0.05f, p.Z);
    }

    /// <summary>The water at a point, or null on land (the pier counts as land).</summary>
    private static WaterZone? WaterAt(Vector3 p)
    {
        var q = new Vector2(p.X, p.Z);
        return Pier.HasPoint(q) ? null : Waters.FirstOrDefault(w => w.Area.HasPoint(q));
    }

    private static HashSet<SpotFeature> SpotsAt(Vector3 p)
    {
        var water = WaterAt(p);
        var q = new Vector2(p.X, p.Z);
        return water is null ? [] : Spots.Where(s => s.Water == water.Type && s.Area.HasPoint(q)).Select(s => s.Feature).ToHashSet();
    }

    private static string Label(WaterType w) => w.ToString().ToLowerInvariant();

    private static string SpotLabel(IEnumerable<SpotFeature> spots)
    {
        var names = spots.Select(f => FactorValues.Name(f).Replace('_', ' ')).ToList();
        return names.Count == 0 ? "open water" : string.Join(", ", names);
    }

    // ---- Spot events: birds diving and schools come and go on salt water ----

    private void RollSpotEvents()
    {
        if (_world.TotalHours < _nextEventRollHour) return;
        _nextEventRollHour = _world.TotalHours + 1;
        if (_world.SpotEvents.Count(e => e.Kind != WorldEvent.Chum) >= 3 || _rng.NextDouble() > 0.5) return;

        var kind = _rng.Next(2) == 0 ? WorldEvent.BirdsDiving : WorldEvent.School;
        var zone = Waters.First(w => w.Type == (_rng.Next(2) == 0 ? WaterType.Coast : WaterType.Offshore));
        const float radius = 5;
        float x = zone.Area.Position.X + radius + (float)_rng.NextDouble() * Math.Max(0, zone.Area.Size.X - 2 * radius);
        float z = zone.Area.Position.Y + radius + (float)_rng.NextDouble() * Math.Max(0, zone.Area.Size.Y - 2 * radius);
        _world.StartSpotEvent(kind, zone.Type, x, z, radius, 1.5);
    }

    private void UpdateEventVisuals()
    {
        foreach (var gone in _eventVisuals.Keys.Where(e => !_world.SpotEvents.Contains(e)).ToList())
        {
            _eventVisuals[gone].QueueFree();
            _eventVisuals.Remove(gone);
        }
        foreach (var e in _world.SpotEvents)
        {
            if (!_eventVisuals.TryGetValue(e, out var node)) _eventVisuals[e] = node = BuildEventVisual(e);
            if (e.Kind == WorldEvent.Chum) node.Scale = Vector3.One * (1 + Mathf.Sin((float)_clock * 2) * 0.04f);
            // Birds circle above; a school's ripple disc pulses.
            float t = (float)_clock;
            for (int i = 0; i < node.GetChildCount(); i++)
            {
                var child = node.GetChild<Node3D>(i);
                if (child.HasMeta("bird"))
                {
                    float a = t * 1.3f + i * Mathf.Tau / 5;
                    child.Position = new Vector3(Mathf.Cos(a) * e.Radius * 0.6f, 3 + Mathf.Sin(t * 3 + i) * 0.8f, Mathf.Sin(a) * e.Radius * 0.6f);
                }
                else child.Scale = Vector3.One * (1 + Mathf.Sin(t * 4) * 0.06f);
            }
        }
    }

    private Node3D BuildEventVisual(SpotEvent e)
    {
        var node = new Node3D { Position = new Vector3(e.X, 0, e.Z) };
        bool birds = e.Kind == WorldEvent.BirdsDiving;
        var tint = e.Kind switch
        {
            WorldEvent.BirdsDiving => new Color(1, 1, 1, 0.25f),
            WorldEvent.Chum => new Color(0.6f, 0.3f, 0.2f, 0.45f),
            _ => new Color(0.05f, 0.1f, 0.15f, 0.45f),
        };
        node.AddChild(Overlay(new CylinderMesh { TopRadius = e.Radius, BottomRadius = e.Radius, Height = 0.02f }, tint, new Vector3(0, 0.09f, 0)));
        if (birds)
            for (int i = 0; i < 5; i++)
            {
                var bird = Mesh(new SphereMesh { Radius = 0.25f, Height = 0.3f }, new Color(0.95f, 0.95f, 0.95f), Vector3.Zero);
                bird.SetMeta("bird", true);
                node.AddChild(bird);
            }
        AddChild(node);
        return node;
    }

    private Vector3 RodTip() => _player.GlobalTransform * new Vector3(0.35f, 2.1f, -1.3f);

    // ---- Events ----

    private void OnFishingEvent(FishingEvent e)
    {
        switch (e.Kind)
        {
            case FishingEventKind.Landed: _hud.Say($"Waiting for a bite in the {_castWater!.Name.ToLowerInvariant()}...", 2.5); break;
            case FishingEventKind.Bite: _hud.Say("!", _session.Tuning.BiteWindowSeconds, new Color(1f, 0.85f, 0.2f)); break;
            case FishingEventKind.TooEarly: _hud.Say("Too early. You spooked it.", 2); break;
            case FishingEventKind.Hooked:
                string bait = CurrentBait;
                _progress.OnHooked(bait);
                if (_progress.HasBait(bait)) _hud.Say("Hooked! Reel while it rests, let go when it tugs.", 2.5);
                else
                {
                    _baitIndex = Baits.All.ToList().IndexOf(Shop.FreeBait);
                    _hud.Say($"Hooked! That was your last {Baits.DisplayName(bait)}: back to worms.", 3);
                }
                SaveProfile();
                break;
            case FishingEventKind.Missed: _hud.Say("It let go. Hook faster next time.", 2.5); break;
            case FishingEventKind.NothingBiting: _hud.Say("Nothing's biting here right now. Try another time, place or bait.", 3.5); break;
            case FishingEventKind.LineSnapped: _hud.Say("Snap! The line broke.", 2.5, new Color(1f, 0.4f, 0.35f)); break;
            case FishingEventKind.GotAway: _hud.Say("It swam off. Keep some tension on it.", 2.5); break;
            case FishingEventKind.Cancelled: _hud.Say("Reeled in.", 1.2); break;
            case FishingEventKind.Caught:
                var fish = e.Fish!;
                bool kept = _progress.RecordCatch(fish, e.SizeCm, DateTime.UtcNow);
                bool firstEver = _progress.Profile.Journal[fish.Id].Count == 1;
                string news = firstEver ? "   New journal entry!" : "";
                _hud.Say(kept
                    ? $"Caught a {fish.Name}! {e.SizeCm:0.0} cm   Bucket {_progress.Profile.Bucket.Count}/{Shop.BucketCapacity}{news}"
                    : $"Caught a {fish.Name}! {e.SizeCm:0.0} cm. Your bucket is full, so it went back.{news}", 3.5, new Color(0.5f, 1f, 0.6f));
                _hud.AddCatch($"{fish.Name}  {e.SizeCm:0.0} cm  ({Shop.SalePrice(fish, e.SizeCm)} coins)");
                SaveProfile();
                if (_autoplay) AutoAfterCatch(fish, e.SizeCm);
                break;
        }
        if (_autoplay && e.Kind is not FishingEventKind.Caught) GD.Print($"AUTOPLAY: {e.Kind}");
    }

    // ---- Per-frame visuals ----

    private void MovePlayer(double delta)
    {
        if (_autoplay) return;
        var input = Input.GetVector(SliceInput.Left, SliceInput.Right, SliceInput.Forward, SliceInput.Back);
        if (input == Vector2.Zero) return;

        var dir = new Vector3(input.X, 0, input.Y).Rotated(Vector3.Up, _cameraYaw).Normalized();
        var next = _player.GlobalPosition + dir * MoveSpeed * (float)delta;
        if (WaterAt(next) is null && next.X > -58 && next.X < 64 && Mathf.Abs(next.Z) < 58) _player.GlobalPosition = next;
        _player.Rotation = new Vector3(0, Mathf.Atan2(-dir.X, -dir.Z), 0);
    }

    private void UpdateCamera()
    {
        if (!_autoplay) _cameraYaw += Input.GetAxis(SliceInput.CamRight, SliceInput.CamLeft) * 1.8f * (float)GetProcessDeltaTime();
        // Sit behind and above the player, looking a few meters past them so the water ahead fills the view.
        var behind = new Vector3(0, 5.5f, 8.5f).Rotated(Vector3.Up, _cameraYaw);
        var ahead = new Vector3(0, 0, -5f).Rotated(Vector3.Up, _cameraYaw);
        _camera.GlobalPosition = _player.GlobalPosition + behind;
        _camera.LookAt(_player.GlobalPosition + ahead + Vector3.Up * 0.5f, Vector3.Up);
    }

    private void UpdateBobberAndLine(double delta)
    {
        var state = _session.State;
        _bobber.Visible = state != FishingState.Idle;
        _lineMesh.ClearSurfaces();
        if (!_bobber.Visible) return;

        Vector3 pos;
        float t = (float)_clock;
        switch (state)
        {
            case FishingState.Casting:
                _flight += delta;
                float k = Mathf.Clamp((float)(_flight / _session.Tuning.FlightSeconds), 0, 1);
                pos = _castFrom.Lerp(_landing, k) + Vector3.Up * (4f * k * (1 - k) * 3f);
                break;
            case FishingState.Biting:
                pos = _landing + Vector3.Down * 0.3f + new Vector3(Mathf.Sin(t * 40) * 0.05f, 0, 0);
                break;
            case FishingState.Reeling:
                var shore = _player.GlobalPosition - _player.GlobalBasis.Z * 1.5f;
                shore.Y = 0.05f;
                pos = _landing.Lerp(shore, (float)_session.Progress);
                if (_session.FishThrashing) pos += new Vector3(Mathf.Sin(t * 37) * 0.25f, -0.15f, Mathf.Cos(t * 31) * 0.25f);
                else if (_session.FishWindingUp) pos += new Vector3(Mathf.Sin(t * 60) * 0.08f, Mathf.Sin(t * 25) * 0.08f, 0);
                break;
            default:
                pos = _landing + Vector3.Up * (Mathf.Sin(t * 2.2f) * 0.04f);
                break;
        }
        _bobber.GlobalPosition = pos;

        _lineMesh.SurfaceBegin(Godot.Mesh.PrimitiveType.Lines);
        _lineMesh.SurfaceAddVertex(RodTip());
        _lineMesh.SurfaceAddVertex(pos);
        _lineMesh.SurfaceEnd();
    }

    private void UpdateAimMarker()
    {
        _aimMarker.Visible = _charging;
        if (!_charging) return;
        var p = LandingPoint(Power);
        _aimMarker.GlobalPosition = p;
        _aimMaterial.AlbedoColor = WaterAt(p) is null ? new Color(1, 0.3f, 0.3f, 0.8f) : new Color(0.4f, 1, 0.5f, 0.8f);
    }

    /// <summary>Daylight follows the clock; weather darkens the sky and adds fog. These are the signals players read.</summary>
    private void UpdateSky()
    {
        double h = _world.TimeOfDayHours;
        float day = Mathf.Clamp((float)Math.Sin((h - 6) / 12 * Math.PI), 0, 1); // 0 at night, 1 at noon
        float gloom = _world.Weather switch { Weather.Cloudy => 0.3f, Weather.Rain => 0.5f, Weather.Storm => 0.7f, Weather.Fog => 0.35f, _ => 0f };

        var dayTop = new Color(0.35f, 0.55f, 0.85f).Lerp(new Color(0.45f, 0.48f, 0.52f), gloom);
        var nightTop = new Color(0.03f, 0.04f, 0.1f);
        _sky.SkyTopColor = nightTop.Lerp(dayTop, day);
        _sky.SkyHorizonColor = new Color(0.08f, 0.08f, 0.15f).Lerp(new Color(0.7f, 0.75f, 0.8f).Lerp(new Color(0.55f, 0.57f, 0.6f), gloom), day);
        _sun.LightEnergy = 0.05f + day * (0.9f - gloom * 0.8f);
        _sun.Rotation = new Vector3(-Mathf.Lerp(0.15f, 1.2f, day), 0.6f, 0);
        _environment.AmbientLightEnergy = 0.12f + day * 0.3f;
        _environment.FogEnabled = _world.Weather is Weather.Fog or Weather.Rain or Weather.Storm;
        _environment.FogDensity = _world.Weather == Weather.Fog ? 0.04f : 0.012f;
    }

    private void UpdateHud()
    {
        var now = DateTime.UtcNow;
        var aimPoint = _session.State != FishingState.Idle ? _landing : LandingPoint(_charging ? Power : 0.5);
        var aimWater = _session.State != FishingState.Idle ? _castWater : WaterAt(aimPoint);
        string season = _world.SeasonAt(now) + (_world.SeasonOverride is null ? "" : " (debug)");
        string tide = _world.TideAt(now) + (_world.TideOverride is null ? "" : " (debug)");
        string moon = _world.MoonAt(now) + (_world.MoonOverride is null ? "" : " (debug)");
        string water = "-";
        if (aimWater is not null)
        {
            var c = _world.ConditionsAt(now, aimWater.Type, Baits.All[_baitIndex], SpotsAt(aimPoint), aimPoint.X, aimPoint.Z);
            var extras = c.EventSet.Where(e => e != WorldEvent.AfterRain).Select(e => FactorValues.Name(e).Replace('_', ' '));
            water = $"{aimWater.Name} ({string.Join(", ", new[] { SpotLabel(c.SpotSet) }.Concat(extras))}), {c.Temperature.ToString().ToLowerInvariant()}";
        }
        string sky = _world.Weather + (_world.AfterRain && _world.Weather is not (Weather.Rain or Weather.Storm) ? ", after rain" : "");
        var profile = _progress.Profile;
        string chum = ChumTiers.All(t => profile.ChumCount(t) == 0) ? "none"
            : string.Join(", ", ChumTiers.Where(t => profile.ChumCount(t) > 0)
                .Select(t => $"{Lower(t)} x{profile.ChumCount(t)}{(t == _chumTier ? " (C)" : "")}"));
        _hud.SetConditions(
            $"{WorldState.FormatTime(_world.TimeOfDayHours)} ({GameCalendar.PeriodAt(_world.TimeOfDayHours)})   {sky}\n" +
            $"Season: {season}   Tide: {tide}   Moon: {moon}\n" +
            $"Bait: {BaitName} {BaitStock(CurrentBait)}\n" +
            $"Water: {water}\n" +
            $"Bucket: {profile.Bucket.Count}/{Shop.BucketCapacity}   Chum: {chum}");
        _hud.SetCoins(profile.Coins);
        var stall = NearbyStall();
        _hud.SetPrompt(stall is { } st && !_hud.MenuOpen && !_hud.JournalOpen && _session.State == FishingState.Idle ? $"T: {st.Name}" : "");

        _hud.ShowPower(_charging, Power);
        string fishState = _session.FishThrashing ? "It's thrashing! Let go!" : _session.FishWindingUp ? "It's tugging..." : "Reel!";
        _hud.ShowFight(_session.State == FishingState.Reeling, _session.Tension, _session.Progress, fishState);
    }

    private void HandleDebugKeys()
    {
        if (Input.IsActionJustPressed(SliceInput.DebugWeather))
        {
            var all = Enum.GetValues<Weather>();
            _world.SetWeather(all[(Array.IndexOf(all, _world.Weather) + 1) % all.Length]);
        }
        if (Input.IsActionJustPressed(SliceInput.DebugTime)) _world.AdvanceHours(1);
        if (Input.IsActionJustPressed(SliceInput.DebugSeason))
            _world.SeasonOverride = _world.SeasonOverride switch
            {
                null => Season.Spring, Season.Spring => Season.Summer, Season.Summer => Season.Autumn,
                Season.Autumn => Season.Winter, _ => null,
            };
        if (Input.IsActionJustPressed(SliceInput.DebugTide))
            _world.TideOverride = _world.TideOverride switch
            {
                null => Tide.Low, Tide.Low => Tide.Rising, Tide.Rising => Tide.High, Tide.High => Tide.Falling, _ => null,
            };
        if (Input.IsActionJustPressed(SliceInput.DebugMoon))
            _world.MoonOverride = _world.MoonOverride switch
            {
                null => MoonPhase.New, MoonPhase.New => MoonPhase.Waxing, MoonPhase.Waxing => MoonPhase.Full, MoonPhase.Full => MoonPhase.Waning, _ => null,
            };
        if (Input.IsActionJustPressed(SliceInput.DebugEvent))
        {
            _nextEventRollHour = 0;
            var zone = WaterAt(LandingPoint(0.5));
            if (zone is { Type: WaterType.Coast or WaterType.Offshore })
            {
                var p = LandingPoint(0.5);
                _world.StartSpotEvent(_rng.Next(2) == 0 ? WorldEvent.BirdsDiving : WorldEvent.School, zone.Type, p.X, p.Z, 5, 1.5);
            }
            else _hud.Say("Face the coast or open sea to start a spot event.", 2);
        }
    }

    private string CurrentBait => Baits.All[_baitIndex];
    private string BaitName => Baits.DisplayName(CurrentBait);

    private string BaitStock(string bait) =>
        bait == Shop.FreeBait ? "(free)" : Shop.IsLure(bait) ? "(owned)" : $"x{_progress.Profile.BaitCount(bait)}";

    private static string Lower(Rarity? r) => r?.ToString().ToLowerInvariant() ?? "";
    private static string Capital(Rarity? r) => r?.ToString() ?? "";

    /// <summary>Steps through the baits you have; ones you have none of are skipped.</summary>
    private void CycleBait(int step)
    {
        int n = Baits.All.Count, i = _baitIndex;
        do i = (i + step + n) % n; while (!_progress.HasBait(Baits.All[i]) && i != _baitIndex);
        _baitIndex = i;
        _hud.Say($"Bait: {BaitName} {BaitStock(CurrentBait)}", 1.5);
    }

    // ---- Progression: save, stalls, chum, journal ----

    private void LoadProfile()
    {
        _savePath = ProjectSettings.GlobalizePath(_autoplay ? "user://autoplay_save.json" : "user://save.json");
        if (_autoplay && System.IO.File.Exists(_savePath)) System.IO.File.Delete(_savePath);
        _loaded = SaveStore.Load(_savePath, _roster.Select(f => f.Id).ToHashSet());
        foreach (var w in _loaded.Warnings) GD.PushWarning($"Save: {w}");
        _progress = new PlayerProgress(_loaded.Profile, _roster);
        GD.Print($"Save: {_loaded.Status} ({_savePath})");
    }

    private void SaveProfile()
    {
        if (!SaveStore.Save(_savePath, _progress.Profile, _loaded) && _loaded.CanSave)
            GD.PushError($"Could not write the save to {_savePath}");
    }

    private (Stall Kind, string Name)? NearbyStall()
    {
        foreach (var s in Stalls)
            if (_player.GlobalPosition.DistanceTo(s.Position) <= StallReach) return (s.Kind, s.Name);
        return null;
    }

    /// <summary>Opens and closes menus and the journal. Returns true while one is open.</summary>
    private bool HandleUiKeys(bool cancel)
    {
        bool interact = !_autoplay && Input.IsActionJustPressed(SliceInput.Interact);
        bool journal = !_autoplay && Input.IsActionJustPressed(SliceInput.Journal);
        bool idle = _session.State == FishingState.Idle && !_charging;

        if (_hud.MenuOpen)
        {
            if (cancel || interact) { _hud.CloseMenu(); _openStall = null; }
        }
        else if (_hud.JournalOpen)
        {
            if (cancel || journal) _hud.CloseJournal();
        }
        else if (interact && idle && NearbyStall() is { } stall)
        {
            _openStall = stall.Kind;
            RefreshStall();
        }
        else if (journal && idle) _hud.ShowJournal(JournalText());

        return _hud.MenuOpen || _hud.JournalOpen;
    }

    private void RefreshStall(int focus = 0)
    {
        if (_openStall == Stall.Market) ShowMarket(focus);
        else if (_openStall == Stall.BaitShop) ShowBaitShop(focus);
    }

    private void ShowMarket(int focus)
    {
        var items = new List<MenuItem>();
        int button = 0;
        void Add(string text, bool enabled, Action act)
        {
            int index = button++;
            items.Add(new MenuItem(text, enabled, () => { act(); SaveProfile(); RefreshStall(index); }));
        }

        var bucket = _progress.Profile.Bucket;
        items.Add(new MenuItem($"Your bucket ({bucket.Count}/{Shop.BucketCapacity})"));
        Add($"Sell everything   +{_progress.BucketValue} coins", bucket.Count > 0, () =>
        {
            int coins = _progress.SellAll();
            _hud.Say($"Sold for {coins} coins.", 2);
        });
        for (int i = 0; i < bucket.Count; i++)
        {
            int at = i;
            var b = bucket[i];
            Add($"Sell {_progress.Fish(b.FishId)?.Name ?? b.FishId}, {b.SizeCm:0.0} cm   +{_progress.PriceOf(b)}", true, () => _progress.Sell(at));
        }

        items.Add(new MenuItem("Grind into chum (cheapest fish first)"));
        foreach (var tier in ChumTiers)
        {
            int need = Shop.ChumRecipe[tier];
            Add($"{need} {Lower(tier)} fish -> 1 {Lower(tier)} chum   (in bucket: {_progress.InBucket(tier)}, chum: {_progress.Profile.ChumCount(tier)})",
                _progress.CanGrind(tier), () =>
                {
                    _progress.Grind(tier);
                    _chumTier = tier;
                    _hud.Say($"Made {Lower(tier)} chum. Throw it with C: {Lower(tier + 1)} fish bite more in it.", 3);
                });
        }

        _hud.ShowMenu("Fish market", items, $"Coins: {_progress.Profile.Coins}   Esc or T to close", focus);
    }

    private void ShowBaitShop(int focus)
    {
        var items = new List<MenuItem>();
        int button = 0;
        void Add(string text, bool enabled, Action act)
        {
            int index = button++;
            items.Add(new MenuItem(text, enabled, () => { act(); SaveProfile(); RefreshStall(index); }));
        }

        void Buy(string id)
        {
            var result = _progress.Buy(id);
            _hud.Say(result switch
            {
                BuyResult.Bought => $"Bought {Baits.DisplayName(id)}.",
                BuyResult.NotEnoughCoins => "Not enough coins.",
                BuyResult.AlreadyOwned => "You already have that lure.",
                _ => "That isn't for sale.",
            }, 2);
        }

        int coins = _progress.Profile.Coins;
        items.Add(new MenuItem($"Bait, packs of {Shop.BaitPackSize} (one is used each time a fish takes it)"));
        foreach (var (id, price) in Shop.Prices.Where(p => !Shop.IsLure(p.Key)).OrderBy(p => p.Value))
            Add($"{Baits.DisplayName(id)} x{Shop.BaitPackSize}   {price} coins   (have {_progress.Profile.BaitCount(id)})", coins >= price, () => Buy(id));

        items.Add(new MenuItem("Lures (bought once, kept forever)"));
        foreach (var (id, price) in Shop.Prices.Where(p => Shop.IsLure(p.Key)).OrderBy(p => p.Value))
        {
            bool owned = _progress.Profile.Lures.Contains(id);
            Add(owned ? $"{Baits.DisplayName(id)}   owned" : $"{Baits.DisplayName(id)}   {price} coins", !owned && coins >= price, () => Buy(id));
        }

        _hud.ShowMenu("Bait shop", items, $"Coins: {coins}   Worms are free   Esc or T to close", focus);
    }

    private string JournalText()
    {
        var profile = _progress.Profile;
        int caught = _roster.Count(f => profile.Journal.ContainsKey(f.Id));
        var text = new System.Text.StringBuilder($"Journal: {caught}/{_roster.Count} species   (J or Esc to close)\n");
        foreach (var water in Enum.GetValues<WaterType>())
        {
            var (c, t) = Journal.Completion(_roster, profile, water);
            if (t == 0) continue;
            text.Append($"\n{water}: {c}/{t}\n");
            foreach (var f in _roster.Where(f => f.Waters.Contains(water)).OrderBy(f => f.Rarity).ThenBy(f => f.Name))
            {
                if (profile.Journal.TryGetValue(f.Id, out var entry))
                    text.Append($"  {f.Name} ({Lower(f.Rarity)}): caught {entry.Count}, biggest {entry.BiggestCm:0.0} cm\n      {Journal.Hint(f)}\n");
                else
                    text.Append($"  ??? ({Lower(f.Rarity)}): bites in {Journal.When(f)}\n");
            }
        }
        return text.ToString();
    }

    private void CycleChum()
    {
        var owned = ChumTiers.Where(t => _progress.Profile.ChumCount(t) > 0).ToList();
        if (owned.Count == 0) { _hud.Say("No chum. Grind fish into chum at the fish market.", 2.5); return; }
        _chumTier = owned[(owned.IndexOf(_chumTier) + 1) % owned.Count];
        _hud.Say($"Chum: {Lower(_chumTier)} x{_progress.Profile.ChumCount(_chumTier)}", 1.5);
    }

    /// <summary>Throws chum where a half-power cast would land (the HUD's Water line shows that spot).</summary>
    private void ThrowChum()
    {
        if (_session.State != FishingState.Idle || _charging) { _hud.Say("Throw chum before you cast.", 2); return; }
        if (_progress.Profile.ChumCount(_chumTier) == 0)
        {
            var owned = ChumTiers.Where(t => _progress.Profile.ChumCount(t) > 0).ToList();
            if (owned.Count == 0) { _hud.Say("No chum. Grind fish into chum at the fish market.", 2.5); return; }
            _chumTier = owned[0];
        }
        var p = LandingPoint(0.5);
        var water = WaterAt(p);
        if (water is null) { _hud.Say("Face the water to throw chum.", 2); return; }
        _progress.UseChum(_chumTier);
        _world.ThrowChum(_chumTier, water.Type, p.X, p.Z);
        SaveProfile();
    }

    // ---- Autoplay: casts at half power into the lake, hooks on the bite, reels while the fish rests ----
    // Then exercises progression: grind three commons into chum, throw it, catch in it, sell, buy, save and reload.

    private void AutoAfterCatch(FishDefinition fish, double sizeCm)
    {
        _autoCatches++;
        GD.Print($"AUTOPLAY: caught {fish.Id} {sizeCm:0.0} cm in the {_castWater!.Name}, bucket {_progress.Profile.Bucket.Count}");

        if (!_autoChummed && _progress.CanGrind(Rarity.Common))
        {
            _progress.Grind(Rarity.Common);
            _chumTier = Rarity.Common;
            ThrowChum();
            _autoChummed = _world.SpotEvents.Any(e => e.Kind == WorldEvent.Chum);
            _autoChumCatch = _autoCatches;
            GD.Print($"AUTOPLAY: ground 3 commons, chum thrown: {_autoChummed}");
            if (!_autoChummed) AutoFail("chum was not thrown");
            return;
        }
        if (!_autoChummed)
        {
            if (_autoCatches >= 10) AutoFail("never had three commons to grind");
            return;
        }
        if (_autoCatches <= _autoChumCatch) return;
        // Keep fishing until the bucket pays for a pack of bread.
        if (_progress.BucketValue < Shop.Prices["bread"])
        {
            if (_autoCatches >= 12) AutoFail("bucket never worth a bread pack");
            return;
        }

        // At least one catch after the chum: finish up.
        int sold = _progress.SellAll();
        var bought = _progress.Buy("bread");
        SaveProfile();
        var reloaded = SaveStore.Load(_savePath, _roster.Select(f => f.Id).ToHashSet());
        var a = _progress.Profile;
        var b = reloaded.Profile;
        bool same = reloaded.Status == LoadStatus.Loaded && a.Coins == b.Coins && a.BaitCount("bread") == b.BaitCount("bread")
            && a.Journal.Count == b.Journal.Count && b.Bucket.Count == 0;
        GD.Print($"AUTOPLAY: sold for {sold}, bread {bought}, coins {a.Coins}, journal {a.Journal.Count} species, reload {reloaded.Status}");
        if (sold <= 0 || bought != BuyResult.Bought || !same) AutoFail("progression check failed");
        else { GD.Print($"AUTOPLAY: PASS, {_autoCatches} catches, chum, sell, buy and save checked"); GetTree().Quit(0); }
    }

    private void AutoFail(string why)
    {
        GD.PrintErr($"AUTOPLAY: FAIL, {why}");
        GetTree().Quit(1);
    }

    private double _autoChargeTarget = -1;

    private void AutoInput(double delta, out bool pressed, out bool held, out bool released, out bool cancel)
    {
        pressed = held = released = cancel = false;
        switch (_session.State)
        {
            case FishingState.Idle when !_charging:
                pressed = true; held = true;
                _autoChargeTarget = PowerCycleSeconds * 0.5 * 0.5; // power 0.5
                break;
            case FishingState.Idle:
                held = _chargeTime < _autoChargeTarget;
                released = !held;
                break;
            case FishingState.Biting:
                pressed = true; held = true;
                break;
            case FishingState.Reeling:
                held = !_session.FishThrashing && !_session.FishWindingUp && _session.Tension < 0.75;
                break;
        }
    }

    // ---- Scene construction ----

    private void BuildEnvironment()
    {
        _sky = new ProceduralSkyMaterial
        {
            GroundBottomColor = new Color(0.16f, 0.28f, 0.14f),
            GroundHorizonColor = new Color(0.3f, 0.42f, 0.28f),
        };
        _environment = new GodotEnvironment
        {
            BackgroundMode = GodotEnvironment.BGMode.Sky,
            Sky = new Sky { SkyMaterial = _sky },
            AmbientLightSource = GodotEnvironment.AmbientSource.Sky,
            TonemapMode = GodotEnvironment.ToneMapper.Filmic,
            FogLightColor = new Color(0.7f, 0.72f, 0.75f),
        };
        AddChild(new WorldEnvironment { Environment = _environment });

        _sun = new DirectionalLight3D { ShadowEnabled = true };
        AddChild(_sun);
    }

    private void BuildWorld()
    {
        AddChild(Mesh(new PlaneMesh { Size = new Vector2(600, 600) }, new Color(0.24f, 0.42f, 0.2f), Vector3.Zero));

        foreach (var w in Waters)
        {
            var center = w.Area.GetCenter();
            var water = Mesh(new BoxMesh { Size = new Vector3(w.Area.Size.X, 0.1f, w.Area.Size.Y) }, w.Color, new Vector3(center.X, 0.0f, center.Y));
            ((StandardMaterial3D)water.MaterialOverride).Roughness = 0.1f;
            ((StandardMaterial3D)water.MaterialOverride).Metallic = 0.2f;
            AddChild(water);
            AddChild(new Label3D { Text = w.Name, FontSize = 64, PixelSize = 0.03f, OutlineSize = 12, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, Modulate = new Color(1, 1, 1, 0.8f), Position = new Vector3(center.X, 4, center.Y) });
        }

        foreach (var s in Spots)
        {
            var center = s.Area.GetCenter();
            AddChild(Overlay(new BoxMesh { Size = new Vector3(s.Area.Size.X, 0.02f, s.Area.Size.Y) }, s.Tint with { A = 0.45f }, new Vector3(center.X, 0.07f, center.Y)));
            AddChild(new Label3D { Text = FactorValues.Name(s.Feature).Replace('_', ' '), FontSize = 48, PixelSize = 0.02f, OutlineSize = 10, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, Modulate = new Color(1, 1, 1, 0.7f), Position = new Vector3(center.X, 1.2f, center.Y) });
        }

        var pierCenter = Pier.GetCenter();
        AddChild(Mesh(new BoxMesh { Size = new Vector3(Pier.Size.X, 0.12f, Pier.Size.Y) }, new Color(0.5f, 0.36f, 0.22f), new Vector3(pierCenter.X, 0.06f, pierCenter.Y)));

        foreach (var (_, name, pos, roof) in Stalls)
        {
            AddChild(Mesh(new BoxMesh { Size = new Vector3(2.4f, 1.1f, 1.4f) }, new Color(0.55f, 0.4f, 0.25f), pos + Vector3.Up * 0.55f));
            AddChild(Mesh(new BoxMesh { Size = new Vector3(2.8f, 0.15f, 1.8f) }, roof, pos + Vector3.Up * 2.4f));
            AddChild(Mesh(new CylinderMesh { TopRadius = 0.06f, BottomRadius = 0.06f, Height = 2.4f }, new Color(0.4f, 0.3f, 0.2f), pos + new Vector3(-1.2f, 1.2f, 0)));
            AddChild(Mesh(new CylinderMesh { TopRadius = 0.06f, BottomRadius = 0.06f, Height = 2.4f }, new Color(0.4f, 0.3f, 0.2f), pos + new Vector3(1.2f, 1.2f, 0)));
            AddChild(new Label3D { Text = name, FontSize = 48, PixelSize = 0.02f, OutlineSize = 10, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, Position = pos + Vector3.Up * 3.1f });
        }

        // A few rocks and stumps for scale and landmarks.
        var props = new (Vector3 Pos, float Size)[] { (new(-4, 0, -9), 1.2f), (new(2, 0, 8), 0.8f), (new(-12, 0, 4), 1.6f), (new(26, 0, -6), 1f), (new(-30, 0, -4), 2f) };
        foreach (var (pos, size) in props)
            AddChild(Mesh(new BoxMesh { Size = new Vector3(size, size * 0.7f, size) }, new Color(0.45f, 0.42f, 0.38f), pos + Vector3.Up * size * 0.35f));
    }

    private void BuildPlayer()
    {
        _player = new Node3D { Position = SpawnPoint };
        AddChild(_player);
        _player.AddChild(Mesh(new CapsuleMesh { Radius = 0.4f, Height = 1.6f }, new Color(0.95f, 0.75f, 0.45f), new Vector3(0, 0.8f, 0)));
        _player.AddChild(Mesh(new SphereMesh { Radius = 0.14f, Height = 0.28f }, new Color(0.2f, 0.15f, 0.1f), new Vector3(0, 1.3f, -0.38f)));

        var rod = Mesh(new CylinderMesh { TopRadius = 0.02f, BottomRadius = 0.04f, Height = 1.8f }, new Color(0.35f, 0.22f, 0.12f), new Vector3(0.35f, 1.5f, -0.7f));
        rod.Rotation = new Vector3(-1.0f, 0, 0);
        _player.AddChild(rod);

        _camera = new Camera3D { Fov = 60, Current = true };
        AddChild(_camera);

        _bobber = Mesh(new SphereMesh { Radius = 0.22f, Height = 0.44f }, new Color(0.9f, 0.15f, 0.15f), Vector3.Zero);
        AddChild(_bobber);

        _lineMesh = new ImmediateMesh();
        AddChild(new MeshInstance3D
        {
            Mesh = _lineMesh,
            MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(0.95f, 0.95f, 0.95f) },
        });

        _aimMaterial = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha };
        _aimMarker = new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.6f, BottomRadius = 0.6f, Height = 0.03f }, MaterialOverride = _aimMaterial, Visible = false };
        AddChild(_aimMarker);
    }

    private static MeshInstance3D Overlay(Godot.Mesh mesh, Color color, Vector3 position) => new()
    {
        Mesh = mesh,
        Position = position,
        MaterialOverride = new StandardMaterial3D
        {
            AlbedoColor = color,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        },
    };

    private static MeshInstance3D Mesh(Godot.Mesh mesh, Color color, Vector3 position) => new()
    {
        Mesh = mesh,
        Position = position,
        MaterialOverride = new StandardMaterial3D { AlbedoColor = color },
    };
}
