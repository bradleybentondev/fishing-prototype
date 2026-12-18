using System;
using System.Collections.Generic;
using System.Linq;
using FishingGame.Core.Fish;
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

    private static readonly WaterZone[] Waters =
    [
        new("Pond", WaterType.Pond, new Rect2(-22, -20, 14, 12), new Color(0.25f, 0.5f, 0.45f)),
        new("Lake", WaterType.Lake, new Rect2(4, -32, 28, 22), new Color(0.15f, 0.4f, 0.65f)),
        new("River", WaterType.River, new Rect2(-50, 16, 100, 6), new Color(0.2f, 0.5f, 0.7f)),
        new("Sea", WaterType.Ocean, new Rect2(40, -50, 12, 100), new Color(0.1f, 0.3f, 0.55f)),
    ];

    private static readonly string[] BaitIds = ["worm", "cricket", "minnow", "chicken_liver"];
    private static readonly Vector3 SpawnPoint = new(12, 0, -4);

    private const float MoveSpeed = 6f;
    private const float AimTurnSpeed = 1.6f;
    private const double PowerCycleSeconds = 1.2;

    private readonly List<FishingEvent> _events = [];
    private readonly Random _rng = new();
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

    private int _baitIndex;
    private int _coins;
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
    private double _autoTimeout = 240;

    public override void _Ready()
    {
        SliceInput.Register();
        _autoplay = OS.GetCmdlineUserArgs().Contains("--autoplay");

        var roster = FishDatabase.LoadAll();
        _session = new FishingSession(roster, new FishingTuning(), _rng);
        _world = new WorldState(_rng);
        _world.WeatherChanged += w => _hud.Say($"The weather turns {w.ToString().ToLowerInvariant()}.", 2.5);

        BuildEnvironment();
        BuildWorld();
        BuildPlayer();
        _hud = new SliceHud();
        AddChild(_hud);

        if (_autoplay)
        {
            _world.SeasonOverride = Season.Spring;
            _world.AdvanceHours(9 - _world.TimeOfDayHours);
            GD.Print($"AUTOPLAY: {roster.Count} fish loaded");
        }
        _hud.Say(roster.Count > 0 ? "Face the lake and hold Space to cast." : "No fish data loaded: check the Output panel.", 5);
    }

    public override void _Process(double delta)
    {
        _clock += delta;
        _world.Tick(delta);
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

        if (!fishHeld) _needRelease = false;
        for (int i = 0; i < SliceInput.Baits.Length; i++)
            if (Input.IsActionJustPressed(SliceInput.Baits[i])) { _baitIndex = i; _hud.Say($"Bait: {BaitName(i)}", 1.5); }

        _events.Clear();
        if (cancel) { _charging = false; _session.Cancel(_events); }

        switch (_session.State)
        {
            case FishingState.Idle:
                if (_charging) UpdateCharge(delta, fishHeld, fishReleased);
                else
                {
                    MovePlayer(delta);
                    if (fishPressed && !_needRelease) { _charging = true; _chargeTime = 0; }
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
        UpdateSky();
        UpdateHud();

        if (_autoplay)
        {
            _autoTimeout -= delta;
            if (_autoCatches >= 3) { GD.Print("AUTOPLAY: PASS, 3 catches"); GetTree().Quit(0); }
            else if (_autoTimeout <= 0) { GD.PrintErr($"AUTOPLAY: FAIL, {_autoCatches} catches before timeout"); GetTree().Quit(1); }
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
        var conditions = _world.ConditionsAt(DateTime.UtcNow, water.Type, BaitIds[_baitIndex]);
        _session.Cast(Power, conditions, _events);
    }

    private Vector3 LandingPoint(double power)
    {
        var forward = -_player.GlobalBasis.Z;
        forward.Y = 0;
        var p = _player.GlobalPosition + forward.Normalized() * (float)FishingSession.DistanceForPower(_session.Tuning, power);
        return new Vector3(p.X, 0.05f, p.Z);
    }

    private static WaterZone? WaterAt(Vector3 p) =>
        Waters.FirstOrDefault(w => w.Area.HasPoint(new Vector2(p.X, p.Z)));

    private Vector3 RodTip() => _player.GlobalTransform * new Vector3(0.35f, 2.1f, -1.3f);

    // ---- Events ----

    private void OnFishingEvent(FishingEvent e)
    {
        switch (e.Kind)
        {
            case FishingEventKind.Landed: _hud.Say($"Waiting for a bite in the {_castWater!.Name.ToLowerInvariant()}...", 2.5); break;
            case FishingEventKind.Bite: _hud.Say("!", _session.Tuning.BiteWindowSeconds, new Color(1f, 0.85f, 0.2f)); break;
            case FishingEventKind.TooEarly: _hud.Say("Too early. You spooked it.", 2); break;
            case FishingEventKind.Hooked: _hud.Say("Hooked! Reel while it rests, let go when it tugs.", 2.5); break;
            case FishingEventKind.Missed: _hud.Say("It let go. Hook faster next time.", 2.5); break;
            case FishingEventKind.NothingBiting: _hud.Say("Nothing's biting here right now. Try another time, place or bait.", 3.5); break;
            case FishingEventKind.LineSnapped: _hud.Say("Snap! The line broke.", 2.5, new Color(1f, 0.4f, 0.35f)); break;
            case FishingEventKind.GotAway: _hud.Say("It swam off. Keep some tension on it.", 2.5); break;
            case FishingEventKind.Cancelled: _hud.Say("Reeled in.", 1.2); break;
            case FishingEventKind.Caught:
                _coins += e.Fish!.SellValue;
                _hud.Say($"Caught a {e.Fish.Name}! {e.SizeCm:0.0} cm", 3.5, new Color(0.5f, 1f, 0.6f));
                _hud.AddCatch($"{e.Fish.Name}  {e.SizeCm:0.0} cm  +{e.Fish.SellValue}", _coins);
                if (_autoplay) { _autoCatches++; GD.Print($"AUTOPLAY: caught {e.Fish.Id} {e.SizeCm:0.0} cm in the {_castWater!.Name}"); }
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
        if (WaterAt(next) is null && Mathf.Abs(next.X) < 58 && Mathf.Abs(next.Z) < 58) _player.GlobalPosition = next;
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
        var aimWater = _session.State != FishingState.Idle ? _castWater : WaterAt(LandingPoint(_charging ? Power : 0.5));
        string season = _world.SeasonAt(now) + (_world.SeasonOverride is null ? "" : " (debug)");
        string tide = _world.TideAt(now) + (_world.TideOverride is null ? "" : " (debug)");
        _hud.SetConditions(
            $"{WorldState.FormatTime(_world.TimeOfDayHours)}   {_world.Weather}\n" +
            $"Season: {season}   Tide: {tide}\n" +
            $"Bait: {BaitName(_baitIndex)}   Water: {aimWater?.Name ?? "-"}");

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
    }

    private static string BaitName(int i) => BaitIds[i].Replace('_', ' ');

    // ---- Autoplay: casts at half power into the lake, hooks on the bite, reels while the fish rests ----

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

    private static MeshInstance3D Mesh(Godot.Mesh mesh, Color color, Vector3 position) => new()
    {
        Mesh = mesh,
        Position = position,
        MaterialOverride = new StandardMaterial3D { AlbedoColor = color },
    };
}
