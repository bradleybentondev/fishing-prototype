using System;
using System.Collections.Generic;
using System.Linq;
using FishingGame.Core.Fish;
using FishingGame.Core.Game;
using FishingGame.Core.Net;
using FishingGame.Core.Progression;
using FishingGame.Core.World;
using FishingGame.Data;
using Godot;
using GodotEnvironment = Godot.Environment;

namespace FishingGame.Slice;

/// <summary>
/// The fishing slice: walk, aim, cast, wait, hook and fight. Even alone, the game runs as a lobby: a GameHost
/// decides everything and this player is a GameClient talking to it over a loopback hub, the same messages a
/// Steam lobby will carry. Progression (coins, bait, bucket, journal) stays on this side, because saves are local.
/// Built in code so the scene file stays trivial while the design moves.
/// Flags after "--": --autoplay plays itself headless and exits 0 when the checks pass (the CI smoke test);
/// --bot adds a bot player (F7 toggles it too); --latency[=ms] simulates that round trip (150 ms if no number).
/// </summary>
public partial class FishingSlice : Node3D
{
    private const ulong HostId = 1, LocalId = 2, BotId = 3;

    private static readonly Dictionary<WaterType, Color> WaterColors = new()
    {
        [WaterType.Pond] = new Color(0.25f, 0.5f, 0.45f),
        [WaterType.Lake] = new Color(0.15f, 0.4f, 0.65f),
        [WaterType.River] = new Color(0.2f, 0.5f, 0.7f),
        [WaterType.Coast] = new Color(0.12f, 0.36f, 0.58f),
        [WaterType.Offshore] = new Color(0.06f, 0.2f, 0.42f),
    };

    private static readonly Dictionary<SpotFeature, Color> SpotTints = new()
    {
        [SpotFeature.Weeds] = new Color(0.3f, 0.6f, 0.2f),
        [SpotFeature.Mud] = new Color(0.45f, 0.33f, 0.2f),
        [SpotFeature.Cover] = new Color(0.35f, 0.25f, 0.15f),
        [SpotFeature.Shallow] = new Color(0.6f, 0.75f, 0.6f),
        [SpotFeature.Rocks] = new Color(0.55f, 0.55f, 0.55f),
        [SpotFeature.Deep] = new Color(0.02f, 0.08f, 0.25f),
        [SpotFeature.FastWater] = new Color(0.75f, 0.85f, 0.95f),
        [SpotFeature.RiverMouth] = new Color(0.45f, 0.55f, 0.45f),
        [SpotFeature.Sand] = new Color(0.85f, 0.78f, 0.55f),
        [SpotFeature.Surface] = new Color(0.7f, 0.8f, 0.9f),
    };

    /// <summary>The bot stands east of spawn and fishes the open lake (a straight walk over land from spawn).</summary>
    private const float BotX = 20, BotZ = -5, BotYaw = 0;

    private enum Stall { Market, BaitShop }
    private static readonly (Stall Kind, string Name, Vector3 Position, Color Roof)[] Stalls =
    [
        (Stall.Market, "Fish market", new Vector3(6, 0, 4), new Color(0.2f, 0.45f, 0.75f)),
        (Stall.BaitShop, "Bait shop", new Vector3(18, 0, 4), new Color(0.75f, 0.35f, 0.2f)),
    ];
    private const float StallReach = 3.5f;
    private static readonly Rarity[] ChumTiers = [Rarity.Common, Rarity.Uncommon, Rarity.Rare];

    private const float AimTurnSpeed = 1.6f;
    private const double PowerCycleSeconds = 1.2;
    /// <summary>The host takes one chum throw per 30 s and drops the rest; wait a little longer than that.</summary>
    private const double ChumCooldownSeconds = 31;

    private FishingTuning _tuning = new();
    private readonly Random _rng = new();
    private IReadOnlyList<FishDefinition> _roster = null!;
    private PlayerProgress _progress = null!;
    private LoadResult _loaded = null!;
    private string _savePath = "";
    private Rarity _chumTier = Rarity.Common;
    private Stall? _openStall;
    private LoopbackHub _hub = null!;
    private GameHost _host = null!;
    private GameClient _client = null!;
    private BotPlayer? _bot;
    private bool _worldHooked;
    private SliceHud _hud = null!;

    /// <summary>The world as this player sees it: a mirror of the host's.</summary>
    private WorldState World => _client.World;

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

    private sealed class RemoteVisual
    {
        public required Node3D Body;
        public required MeshInstance3D Bobber;
        public required ImmediateMesh Line;
        public required MeshInstance3D LineNode;
        public FishingState LastState;
        public double Flight;
        public Vector3 CastFrom;
    }
    private readonly Dictionary<ulong, RemoteVisual> _remotes = [];

    private int _baitIndex;
    private bool _charging;
    private double _chargeTime;
    private bool _needRelease;
    private Vector3 _castFrom;
    private double _flight;
    private double _clock;
    private FishingState _lastLineState = FishingState.Idle;
    private string _castBait = Shop.FreeBait;
    /// <summary>A cast went to the host and its answer hasn't come back yet.</summary>
    private bool _castPending;
    private double _castPendingSince;
    private double _lastChumAt = double.NegativeInfinity;
    private Vector3 _sentPosition = new(float.NaN, 0, 0);
    private float _sentYaw;
    private double _rttMs;

    // Autoplay smoke test
    private bool _autoplay;
    private int _autoCatches;
    private bool _autoWantChum;
    private bool _autoChumSent;
    private bool _autoChummed;
    private int _autoChumCatch = -1;
    private double _autoTimeout = 300;

    public override void _Ready()
    {
        SliceInput.Register();
        var args = OS.GetCmdlineUserArgs();
        _autoplay = args.Contains("--autoplay");
        _rttMs = LatencyArg(args);
        _tuning = new FishingTuning { Windows = FishDatabase.LoadBiteWindows() };

        var roster = FishDatabase.LoadAll();
        _roster = roster;
        LoadProfile();
        StartLobby();

        BuildEnvironment();
        BuildWorld();
        BuildPlayer();
        _hud = new SliceHud();
        AddChild(_hud);
        _hud.SetCoins(_progress.Profile.Coins);

        if (_autoplay)
        {
            _host.World.SeasonOverride = Season.Spring;
            _host.World.AdvanceHours(9 - _host.World.TimeOfDayHours);
            _host.SyncWorldNow();
            GD.Print($"AUTOPLAY: {roster.Count} fish loaded");
        }
        if (_autoplay || args.Contains("--bot")) ToggleBot();
        if (_rttMs > 0) GD.Print($"Simulating {_rttMs:0} ms round trip to the host");
        _hud.Say(roster.Count > 0 ? "Face the lake and hold Space to cast." : "No fish data loaded: check the Output panel.", 5);
        if (_loaded.Status == LoadStatus.TooNew)
            _hud.Say("This save is from a newer version of the game. Progress this session won't be saved.", 8, new Color(1f, 0.4f, 0.35f));
        else if (_loaded.Status == LoadStatus.RecoveredFromCorrupt)
            _hud.Say("Your save couldn't be read, so a fresh one was started. The old file was kept as save.json.bak.", 8, new Color(1f, 0.4f, 0.35f));
    }

    // ---- The lobby: a host, this player's client and maybe a bot, all on one loopback hub ----

    private static double LatencyArg(string[] args)
    {
        foreach (var a in args)
        {
            if (a == "--latency") return 150;
            if (a.StartsWith("--latency=") && double.TryParse(a["--latency=".Length..], out var ms)) return Math.Max(0, ms);
        }
        return 0;
    }

    private void StartLobby()
    {
        _hub = new LoopbackHub { OneWayDelaySeconds = _rttMs / 2000 };
        _host = new GameHost(_hub.Connect(HostId), _roster, new Random(), _tuning)
        {
            // A local player sees the bite at once, so the window only needs slack when latency is simulated.
            LocalPlayerId = _rttMs > 0 ? null : LocalId,
        };
        _host.Log += m => GD.Print($"Host: {m}");

        _client = new GameClient(_hub.Connect(LocalId), HostId, _roster);
        _host.AddMember(LocalId);
        _client.Connect();
        _client.OwnNews += OnFishingEvent;
        _client.OtherNews += OnOtherNews;
        _client.Refused += OnRefused;
        _client.Corrected += (x, y, z) =>
        {
            _player.GlobalPosition = new Vector3(x, y, z);
            _sentPosition = _player.GlobalPosition;
            GD.Print($"Host corrected the player to ({x:0.0}, {z:0.0})");
        };
        _client.OwnChumThrown += OnOwnChumThrown;
        _client.PlayerLeft += RemoveRemote;
    }

    /// <summary>
    /// World toasts start once the host has welcomed us, so the first sync doesn't announce the weather
    /// as if it had just changed.
    /// </summary>
    private void HookWorldEvents()
    {
        _worldHooked = true;
        World.WeatherChanged += w => _hud.Say($"The weather turns {w.ToString().ToLowerInvariant()}.", 2.5);
        World.SpotEventStarted += e => _hud.Say(e.Kind switch
        {
            WorldEvent.BirdsDiving => $"Birds are diving out on the {Label(e.Water)}!",
            WorldEvent.School => $"A school is churning the {Label(e.Water)}!",
            _ when e.ByPlayer == _client.Id => $"You throw {Lower(e.ChumTier)} chum. {Capital(e.ChumTier + 1)} fish gather here for a while.",
            _ => $"{PlayerName(e.ByPlayer)} threw {Lower(e.ChumTier)} chum in the {Label(e.Water)}.",
        }, 3);
    }

    private void ToggleBot()
    {
        if (_bot is null)
        {
            var botClient = new GameClient(_hub.Connect(BotId), HostId, _roster);
            _host.AddMember(BotId);
            _bot = new BotPlayer(botClient, BotX, BotZ, BotYaw) { ReactionSeconds = 0.25 };
            _bot.Start();
            _hud.Say("A bot joined. It walks to the lake and fishes.", 2.5);
        }
        else
        {
            _host.RemoveMember(BotId);
            _hub.Disconnect(BotId);
            _bot = null;
            _hud.Say("The bot left.", 2);
        }
    }

    private static string PlayerName(ulong id) => id == BotId ? "The bot" : $"Player {id}";

    /// <summary>On our side of the game we're idle: no line out and no cast waiting on the host.</summary>
    private bool LocalIdle => _client.Line.State == FishingState.Idle && !_castPending;

    public override void _Process(double delta)
    {
        _clock += delta;
        _hub.Advance(delta);
        _host.Tick(delta);
        _client.Tick(delta);
        _bot?.Tick(delta);
        if (!_worldHooked && _client.Welcomed) HookWorldEvents();
        if (_client.RejectedReason is { } rejected) { GD.PrintErr($"The host refused us: {rejected}"); GetTree().Quit(1); return; }

        var line = _client.Line;
        if (line.State != FishingState.Idle) _castPending = false;
        else if (_castPending && _clock - _castPendingSince > 2 + _rttMs / 1000) _castPending = false; // lost answer: let them try again
        if (line.State == FishingState.Casting && _lastLineState != FishingState.Casting) { _flight = 0; _castFrom = RodTip(); }
        _lastLineState = line.State;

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
        if (!uiOpen && baitStep != 0 && LocalIdle) CycleBait(baitStep);
        if (!uiOpen && Input.IsActionJustPressed(SliceInput.NextChum)) CycleChum();
        if (!uiOpen && Input.IsActionJustPressed(SliceInput.ThrowChum)) ThrowChum();

        if (cancel)
        {
            _charging = false;
            if (line.State != FishingState.Idle) _client.Cancel();
        }

        if (LocalIdle)
        {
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
        }
        else if (line.State is FishingState.Waiting or FishingState.Biting && fishPressed)
        {
            _client.Hook(_autoplay ? BotPlayer.ChoiceFor(_client.CurrentBite) : HookInput.Read(_client.CurrentBite));
            _needRelease = false;
        }

        _client.SetReeling(line.State == FishingState.Reeling && fishHeld);
        SendPosition();

        UpdateCamera();
        UpdateBobberAndLine(delta);
        UpdateRemotes(delta);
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

    private float Yaw => _player.Rotation.Y;

    /// <summary>
    /// Releasing the charge asks the host to cast. Landing on land is caught here first so the player gets
    /// the message at once; the host checks again from where it saw us.
    /// </summary>
    private void UpdateCharge(double delta, bool held, bool released)
    {
        _chargeTime += delta;
        float turn = Input.GetAxis(SliceInput.Right, SliceInput.Left);
        if (!_autoplay && turn != 0) _player.RotateY(turn * AimTurnSpeed * (float)delta);

        if (!released && held) return;
        _charging = false;
        _needRelease = true;

        double power = Power;
        var landing = LandingPoint(power);
        var water = WaterAt(landing);
        if (water is null)
        {
            _hud.Say("That would land on grass. Aim at the water.", 2);
            return;
        }

        if (_autoplay && World.ConditionsAt(DateTime.UtcNow, water.Type, CurrentBait, SpotsAt(landing), landing.X, landing.Z).Chum is { } chum)
            GD.Print($"AUTOPLAY: casting into {Lower(chum)} chum");
        _castBait = CurrentBait;
        _castPending = true;
        _castPendingSince = _clock;
        _client.Cast(Yaw, power, _castBait);
    }

    private Vector3 LandingPoint(double power)
    {
        var p = _player.GlobalPosition;
        var (x, z) = WorldMap.LandingPoint(p.X, p.Z, Yaw, FishingSession.DistanceForPower(_tuning, power));
        return new Vector3(x, 0.05f, z);
    }

    private static WaterZone? WaterAt(Vector3 p) => WorldMap.WaterAt(p.X, p.Z);

    private static HashSet<SpotFeature> SpotsAt(Vector3 p) => WorldMap.SpotsAt(p.X, p.Z);

    private Vector3 LineLanding => new(_client.Line.LandX, 0.05f, _client.Line.LandZ);

    /// <summary>Tells the host where we stand and face, when that changed. The client sends at most 15 a second.</summary>
    private void SendPosition()
    {
        var p = _player.GlobalPosition;
        if (p.DistanceSquaredTo(_sentPosition) < 0.0001f && Mathf.Abs(Mathf.AngleDifference(Yaw, _sentYaw)) < 0.01f) return;
        _sentPosition = p;
        _sentYaw = Yaw;
        _client.Move(p.X, p.Y, p.Z, Yaw);
    }

    private void OnRefused(ActionRejected m)
    {
        if (m.For == MessageType.CastRequest) _castPending = false;
        if (m.For == MessageType.HookSet)
        {
            // A stale hook repeats one the line already answered (wrong set, cancel, catch): keep that message up.
            if (HookFeedback.Refused(m) is { } late) _hud.Say(late, 2.5);
            if (_autoplay) GD.Print($"AUTOPLAY: host refused {m.For} ({m.Code})");
            return;
        }
        _hud.Say((m.For, m.Code) switch
        {
            (MessageType.ChumThrow, RejectCode.LandsOnLand) => "Face the water to throw chum.",
            (MessageType.ChumThrow, RejectCode.Busy) => "Throw chum before you cast.",
            (_, RejectCode.LandsOnLand) => "That would land on grass. Aim at the water.",
            (_, RejectCode.Busy) => "Your line is already out.",
            (_, RejectCode.UnknownBait) => "The host doesn't know that bait.",
            _ => $"The host refused that ({m.Code}).",
        }, 2);
        if (_autoplay) GD.Print($"AUTOPLAY: host refused {m.For} ({m.Code})");
    }

    private static string Label(WaterType w) => w.ToString().ToLowerInvariant();

    private static string SpotLabel(IEnumerable<SpotFeature> spots)
    {
        var names = spots.Select(f => FactorValues.Name(f).Replace('_', ' ')).ToList();
        return names.Count == 0 ? "open water" : string.Join(", ", names);
    }

    // ---- Spot events: the host starts birds diving and schools on salt water; players throw chum ----

    private void UpdateEventVisuals()
    {
        foreach (var gone in _eventVisuals.Keys.Where(e => !World.SpotEvents.Contains(e)).ToList())
        {
            _eventVisuals[gone].QueueFree();
            _eventVisuals.Remove(gone);
        }
        foreach (var e in World.SpotEvents)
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

    private string CastWaterName => (WorldMap.WaterAt(_client.Line.LandX, _client.Line.LandZ)?.Name ?? "water").ToLowerInvariant();

    // ---- Events: what the host says happened on our line ----

    private void OnFishingEvent(FishingEvent e)
    {
        switch (e.Kind)
        {
            case FishingEventKind.Landed: _hud.Say($"Waiting for a bite in the {CastWaterName}...", 2.5); break;
            case FishingEventKind.Bite: _hud.Say(HookInput.Prompt(_client.CurrentBite), _tuning.Windows.Duration(_client.CurrentBite?.RequiresChoice == true, _rttMs > 0), new Color(1f, 0.85f, 0.2f)); break;
            case FishingEventKind.TooEarly: _hud.Say(HookFeedback.Ended(e.Kind, _client.CurrentBite)!, 2); break;
            case FishingEventKind.Hooked:
                // The host doesn't track bait stock: we spend the bait this cast was made with.
                string bait = _castBait;
                _progress.OnHooked(bait);
                if (_progress.HasBait(bait))
                    _hud.Say(_client.CurrentBite is { Tension: false } ? "Hooked! Reeling in..." :
                        "Hooked! Reel while it rests, let go when it tugs.", 2.5);
                else
                {
                    if (CurrentBait == bait) _baitIndex = Baits.All.ToList().IndexOf(Shop.FreeBait);
                    _hud.Say($"Hooked! That was your last {Baits.DisplayName(bait)}: back to worms.", 3);
                }
                SaveProfile();
                break;
            case FishingEventKind.Missed or FishingEventKind.WrongHookset:
                _hud.Say(HookFeedback.Ended(e.Kind, _client.CurrentBite)!, 3.5);
                break;
            case FishingEventKind.NothingBiting: _hud.Say("Nothing's biting here right now. Try another time, place or bait.", 3.5); break;
            case FishingEventKind.LineSnapped: _hud.Say("Snap! The line broke.", 2.5, new Color(1f, 0.4f, 0.35f)); break;
            case FishingEventKind.GotAway: _hud.Say("It swam off. Keep some tension on it.", 2.5); break;
            case FishingEventKind.Cancelled: _hud.Say(HookFeedback.Ended(e.Kind, _client.CurrentBite)!, 1.2); break;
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

    private void OnOtherNews(ulong player, FishingEvent e)
    {
        if (e.Kind == FishingEventKind.Caught && e.Fish is { } fish)
        {
            _hud.AddCatch($"{PlayerName(player)}: {fish.Name}  {e.SizeCm:0.0} cm");
            if (LocalIdle && !_charging) _hud.Say($"{PlayerName(player)} caught a {fish.Name}!", 2);
        }
    }

    private void OnOwnChumThrown(Rarity tier)
    {
        if (!_progress.UseChum(tier)) GD.PushWarning($"The host took {tier} chum we don't have");
        SaveProfile();
        if (_autoplay)
        {
            _autoChummed = true;
            GD.Print($"AUTOPLAY: host accepted {Lower(tier)} chum");
        }
    }

    // ---- Per-frame visuals ----

    private void MovePlayer(double delta)
    {
        if (_autoplay) return;
        var input = Input.GetVector(SliceInput.Left, SliceInput.Right, SliceInput.Forward, SliceInput.Back);
        if (input == Vector2.Zero) return;

        var dir = new Vector3(input.X, 0, input.Y).Rotated(Vector3.Up, _cameraYaw).Normalized();
        var next = _player.GlobalPosition + dir * WorldMap.MoveSpeed * (float)delta;
        if (WorldMap.Walkable(next.X, next.Z)) _player.GlobalPosition = next;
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
        var line = _client.Line;
        _bobber.Visible = line.State != FishingState.Idle;
        _lineMesh.ClearSurfaces();
        if (!_bobber.Visible) return;

        if (line.State == FishingState.Casting) _flight += delta;
        var pos = BobberAt(line, _player, _castFrom, _flight, (float)_clock);
        _bobber.GlobalPosition = pos;
        DrawLine(_lineMesh, RodTip(), pos);
    }

    /// <summary>Where a line's bobber is drawn, for our line and for other players' lines alike.</summary>
    private Vector3 BobberAt(LineView line, Node3D angler, Vector3 castFrom, double flight, float t)
    {
        var landing = new Vector3(line.LandX, 0.05f, line.LandZ);
        switch (line.State)
        {
            case FishingState.Casting:
                float k = Mathf.Clamp((float)(flight / _tuning.FlightSeconds), 0, 1);
                return castFrom.Lerp(landing, k) + Vector3.Up * (4f * k * (1 - k) * 3f);
            case FishingState.Biting:
                return landing + Vector3.Down * 0.3f + new Vector3(Mathf.Sin(t * 40) * 0.05f, 0, 0);
            case FishingState.AutoReeling:
            case FishingState.Reeling:
                var shore = angler.GlobalPosition - angler.GlobalBasis.Z * 1.5f;
                shore.Y = 0.05f;
                var pos = landing.Lerp(shore, line.Progress);
                if (line.Thrashing) pos += new Vector3(Mathf.Sin(t * 37) * 0.25f, -0.15f, Mathf.Cos(t * 31) * 0.25f);
                else if (line.WindingUp) pos += new Vector3(Mathf.Sin(t * 60) * 0.08f, Mathf.Sin(t * 25) * 0.08f, 0);
                return pos;
            default:
                return landing + Vector3.Up * (Mathf.Sin(t * 2.2f) * 0.04f);
        }
    }

    private static void DrawLine(ImmediateMesh mesh, Vector3 from, Vector3 to)
    {
        mesh.SurfaceBegin(Godot.Mesh.PrimitiveType.Lines);
        mesh.SurfaceAddVertex(from);
        mesh.SurfaceAddVertex(to);
        mesh.SurfaceEnd();
    }

    // ---- Other players: drawn from what the host relays ----

    private void UpdateRemotes(double delta)
    {
        float t = (float)_clock;
        foreach (var (id, p) in _client.Others)
        {
            var target = new Vector3(p.X, p.Y, p.Z);
            if (!_remotes.TryGetValue(id, out var v))
            {
                _remotes[id] = v = BuildRemote(id);
                v.Body.GlobalPosition = target;
            }
            // Positions come 10 times a second: glide between them.
            v.Body.GlobalPosition = v.Body.GlobalPosition.Lerp(target, Mathf.Clamp((float)delta * 12, 0, 1));
            v.Body.Rotation = new Vector3(0, Mathf.LerpAngle(v.Body.Rotation.Y, p.Yaw, Mathf.Clamp((float)delta * 12, 0, 1)), 0);

            var rodTip = v.Body.GlobalTransform * new Vector3(0.35f, 2.1f, -1.3f);
            if (p.Line.State == FishingState.Casting && v.LastState != FishingState.Casting) { v.Flight = 0; v.CastFrom = rodTip; }
            v.LastState = p.Line.State;
            if (p.Line.State == FishingState.Casting) v.Flight += delta;

            v.Bobber.Visible = p.Line.State != FishingState.Idle;
            v.Line.ClearSurfaces();
            if (!v.Bobber.Visible) continue;
            var pos = BobberAt(p.Line, v.Body, v.CastFrom, v.Flight, t);
            v.Bobber.GlobalPosition = pos;
            DrawLine(v.Line, rodTip, pos);
        }
    }

    private RemoteVisual BuildRemote(ulong id)
    {
        var body = new Node3D();
        AddChild(body);
        body.AddChild(Mesh(new CapsuleMesh { Radius = 0.4f, Height = 1.6f }, new Color(0.55f, 0.75f, 0.95f), new Vector3(0, 0.8f, 0)));
        body.AddChild(Mesh(new SphereMesh { Radius = 0.14f, Height = 0.28f }, new Color(0.2f, 0.15f, 0.1f), new Vector3(0, 1.3f, -0.38f)));
        var rod = Mesh(new CylinderMesh { TopRadius = 0.02f, BottomRadius = 0.04f, Height = 1.8f }, new Color(0.35f, 0.22f, 0.12f), new Vector3(0.35f, 1.5f, -0.7f));
        rod.Rotation = new Vector3(-1.0f, 0, 0);
        body.AddChild(rod);
        body.AddChild(new Label3D { Text = PlayerName(id), FontSize = 40, PixelSize = 0.015f, OutlineSize = 8, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, Position = new Vector3(0, 2.2f, 0) });

        var bobber = Mesh(new SphereMesh { Radius = 0.22f, Height = 0.44f }, new Color(0.95f, 0.85f, 0.2f), Vector3.Zero);
        bobber.Visible = false;
        AddChild(bobber);
        var line = new ImmediateMesh();
        var lineNode = new MeshInstance3D
        {
            Mesh = line,
            MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(0.95f, 0.95f, 0.95f) },
        };
        AddChild(lineNode);
        return new RemoteVisual { Body = body, Bobber = bobber, Line = line, LineNode = lineNode };
    }

    private void RemoveRemote(ulong id)
    {
        if (!_remotes.Remove(id, out var v)) return;
        v.Body.QueueFree();
        v.Bobber.QueueFree();
        v.LineNode.QueueFree();
        if (!_autoplay) _hud.Say($"{PlayerName(id)} left.", 2);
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
        double h = World.TimeOfDayHours;
        float day = Mathf.Clamp((float)Math.Sin((h - 6) / 12 * Math.PI), 0, 1); // 0 at night, 1 at noon
        float gloom = World.Weather switch { Weather.Cloudy => 0.3f, Weather.Rain => 0.5f, Weather.Storm => 0.7f, Weather.Fog => 0.35f, _ => 0f };

        var dayTop = new Color(0.35f, 0.55f, 0.85f).Lerp(new Color(0.45f, 0.48f, 0.52f), gloom);
        var nightTop = new Color(0.03f, 0.04f, 0.1f);
        _sky.SkyTopColor = nightTop.Lerp(dayTop, day);
        _sky.SkyHorizonColor = new Color(0.08f, 0.08f, 0.15f).Lerp(new Color(0.7f, 0.75f, 0.8f).Lerp(new Color(0.55f, 0.57f, 0.6f), gloom), day);
        _sun.LightEnergy = 0.05f + day * (0.9f - gloom * 0.8f);
        _sun.Rotation = new Vector3(-Mathf.Lerp(0.15f, 1.2f, day), 0.6f, 0);
        _environment.AmbientLightEnergy = 0.12f + day * 0.3f;
        _environment.FogEnabled = World.Weather is Weather.Fog or Weather.Rain or Weather.Storm;
        _environment.FogDensity = World.Weather == Weather.Fog ? 0.04f : 0.012f;
    }

    private void UpdateHud()
    {
        var now = DateTime.UtcNow;
        var line = _client.Line;
        var aimPoint = line.State != FishingState.Idle ? LineLanding : LandingPoint(_charging ? Power : 0.5);
        var aimWater = WaterAt(aimPoint);
        string season = World.SeasonAt(now) + (World.SeasonOverride is null ? "" : " (debug)");
        string tide = World.TideAt(now) + (World.TideOverride is null ? "" : " (debug)");
        string moon = World.MoonAt(now) + (World.MoonOverride is null ? "" : " (debug)");
        string water = "-";
        if (aimWater is not null)
        {
            var c = World.ConditionsAt(now, aimWater.Type, line.State != FishingState.Idle ? _castBait : CurrentBait, SpotsAt(aimPoint), aimPoint.X, aimPoint.Z);
            var extras = c.EventSet.Where(e => e != WorldEvent.AfterRain).Select(e => FactorValues.Name(e).Replace('_', ' '));
            water = $"{aimWater.Name} ({string.Join(", ", new[] { SpotLabel(c.SpotSet) }.Concat(extras))}), {c.Temperature.ToString().ToLowerInvariant()}";
        }
        string sky = World.Weather + (World.AfterRain && World.Weather is not (Weather.Rain or Weather.Storm) ? ", after rain" : "");
        var profile = _progress.Profile;
        string chum = ChumTiers.All(t => profile.ChumCount(t) == 0) ? "none"
            : string.Join(", ", ChumTiers.Where(t => profile.ChumCount(t) > 0)
                .Select(t => $"{Lower(t)} x{profile.ChumCount(t)}{(t == _chumTier ? " (C)" : "")}"));
        string online = _client.Others.Count > 0 ? $"   Players: {_client.Others.Count + 1}" : "";
        string lag = _rttMs > 0 ? $"   Ping: {_rttMs:0} ms (simulated)" : "";
        _hud.SetConditions(
            $"{WorldState.FormatTime(World.TimeOfDayHours)} ({GameCalendar.PeriodAt(World.TimeOfDayHours)})   {sky}{online}{lag}\n" +
            $"Season: {season}   Tide: {tide}   Moon: {moon}\n" +
            $"Bait: {BaitName} {BaitStock(CurrentBait)}\n" +
            $"Water: {water}\n" +
            $"Bucket: {profile.Bucket.Count}/{Shop.BucketCapacity}   Chum: {chum}");
        _hud.SetCoins(profile.Coins);
        var stall = NearbyStall();
        _hud.SetPrompt(stall is { } st && !_hud.MenuOpen && !_hud.JournalOpen && LocalIdle ? $"T: {st.Name}" : "");

        _hud.ShowPower(_charging, Power);
        string fishState = line.Thrashing ? "It's thrashing! Let go!" : line.WindingUp ? "It's tugging..." : "Reel!";
        _hud.ShowFight(line.State == FishingState.Reeling, line.Tension, line.Progress, fishState);
    }

    /// <summary>Debug keys change the host's world (it is ours to change in a local lobby); the mirror follows on the next sync.</summary>
    private void HandleDebugKeys()
    {
        var world = _host.World;
        bool changed = true;
        if (Input.IsActionJustPressed(SliceInput.DebugWeather))
        {
            var all = Enum.GetValues<Weather>();
            world.SetWeather(all[(Array.IndexOf(all, world.Weather) + 1) % all.Length]);
        }
        else if (Input.IsActionJustPressed(SliceInput.DebugTime)) world.AdvanceHours(1);
        else if (Input.IsActionJustPressed(SliceInput.DebugSeason)) world.CycleSeasonOverride();
        else if (Input.IsActionJustPressed(SliceInput.DebugTide))
            world.TideOverride = world.TideOverride switch
            {
                null => Tide.Low, Tide.Low => Tide.Rising, Tide.Rising => Tide.High, Tide.High => Tide.Falling, _ => null,
            };
        else if (Input.IsActionJustPressed(SliceInput.DebugMoon))
            world.MoonOverride = world.MoonOverride switch
            {
                null => MoonPhase.New, MoonPhase.New => MoonPhase.Waxing, MoonPhase.Waxing => MoonPhase.Full, MoonPhase.Full => MoonPhase.Waning, _ => null,
            };
        else changed = false;
        if (changed) _host.SyncWorldNow();

        if (Input.IsActionJustPressed(SliceInput.DebugEvent))
        {
            var p = LandingPoint(0.5);
            if (WaterAt(p) is { Type: WaterType.Coast or WaterType.Offshore } zone)
                world.StartSpotEvent(_rng.Next(2) == 0 ? WorldEvent.BirdsDiving : WorldEvent.School, zone.Type, p.X, p.Z, 5, 1.5);
            else _hud.Say("Face the coast or open sea to start a spot event.", 2);
        }
        if (Input.IsActionJustPressed(SliceInput.DebugBot)) ToggleBot();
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
        bool idle = LocalIdle && !_charging;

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
                    text.Append($"  {f.Name} ({Lower(f.Rarity)}): caught {entry.Count}, biggest {entry.BiggestCm:0.0} cm\n      {Journal.Hint(f)}{(Journal.HooksetHint(f) is { } set ? " " + set : "")}\n");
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

    /// <summary>
    /// Asks the host to throw chum where a half-power cast would land (the HUD's Water line shows that spot).
    /// It leaves the bucket only when the host says it landed (OnOwnChumThrown).
    /// </summary>
    private void ThrowChum()
    {
        if (!LocalIdle || _charging) { _hud.Say("Throw chum before you cast.", 2); return; }
        if (_progress.Profile.ChumCount(_chumTier) == 0)
        {
            var owned = ChumTiers.Where(t => _progress.Profile.ChumCount(t) > 0).ToList();
            if (owned.Count == 0) { _hud.Say("No chum. Grind fish into chum at the fish market.", 2.5); return; }
            _chumTier = owned[0];
        }
        double wait = _lastChumAt + ChumCooldownSeconds - _clock;
        if (wait > 0) { _hud.Say($"Let the last chum settle: {Math.Ceiling(wait)} s.", 2); return; }
        if (WaterAt(LandingPoint(0.5)) is null) { _hud.Say("Face the water to throw chum.", 2); return; }
        _lastChumAt = _clock;
        _client.ThrowChum(Yaw, _chumTier);
    }

    // ---- Autoplay: casts at half power into the lake, hooks on the bite, reels while the fish rests ----
    // Then exercises progression: grind three commons into chum, throw it, catch in it, sell, buy, save and reload.

    private void AutoAfterCatch(FishDefinition fish, double sizeCm)
    {
        _autoCatches++;
        GD.Print($"AUTOPLAY: caught {fish.Id} {sizeCm:0.0} cm in the {CastWaterName}, bucket {_progress.Profile.Bucket.Count}");

        if (!_autoChumSent && _progress.CanGrind(Rarity.Common))
        {
            // The line is still settling (this runs inside the host's Caught news): throw once we're idle.
            _progress.Grind(Rarity.Common);
            _chumTier = Rarity.Common;
            _autoWantChum = true;
            _autoChumSent = true;
            _autoChumCatch = _autoCatches;
            GD.Print("AUTOPLAY: ground 3 commons into chum");
            return;
        }
        if (!_autoChumSent)
        {
            if (_autoCatches >= 10) AutoFail("never had three commons to grind");
            return;
        }
        if (!_autoChummed) { AutoFail("the host never accepted the chum"); return; }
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
        bool botSeen = _client.Others.ContainsKey(BotId) && _remotes.ContainsKey(BotId);
        GD.Print($"AUTOPLAY: bot seen {botSeen}, at {_host.PositionOf(BotId)}, caught {_bot?.Caught}, snapped {_bot?.Snapped}, escaped {_bot?.Escaped}");
        if (sold <= 0 || bought != BuyResult.Bought || !same) AutoFail("progression check failed");
        else if (!botSeen) AutoFail("the bot never showed up");
        else { GD.Print($"AUTOPLAY: PASS, {_autoCatches} catches through the host, chum, sell, buy, save and a second player checked"); GetTree().Quit(0); }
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
        var line = _client.Line;
        if (!_client.Welcomed) return;
        if (LocalIdle && !_charging && _autoWantChum)
        {
            _autoWantChum = false;
            ThrowChum();
            return;
        }
        switch (line.State)
        {
            case FishingState.Idle when _castPending:
                break;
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
                held = !line.Thrashing && !line.WindingUp && line.Tension < 0.75;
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

        foreach (var w in WorldMap.Waters)
        {
            var center = w.Area.Center;
            var water = Mesh(new BoxMesh { Size = new Vector3(w.Area.Width, 0.1f, w.Area.Depth) }, WaterColors[w.Type], new Vector3(center.X, 0.0f, center.Z));
            ((StandardMaterial3D)water.MaterialOverride).Roughness = 0.1f;
            ((StandardMaterial3D)water.MaterialOverride).Metallic = 0.2f;
            AddChild(water);
            AddChild(new Label3D { Text = w.Name, FontSize = 64, PixelSize = 0.03f, OutlineSize = 12, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, Modulate = new Color(1, 1, 1, 0.8f), Position = new Vector3(center.X, 4, center.Z) });
        }

        foreach (var s in WorldMap.Spots)
        {
            var center = s.Area.Center;
            AddChild(Overlay(new BoxMesh { Size = new Vector3(s.Area.Width, 0.02f, s.Area.Depth) }, SpotTints[s.Feature] with { A = 0.45f }, new Vector3(center.X, 0.07f, center.Z)));
            AddChild(new Label3D { Text = FactorValues.Name(s.Feature).Replace('_', ' '), FontSize = 48, PixelSize = 0.02f, OutlineSize = 10, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, Modulate = new Color(1, 1, 1, 0.7f), Position = new Vector3(center.X, 1.2f, center.Z) });
        }

        var pier = WorldMap.Pier;
        AddChild(Mesh(new BoxMesh { Size = new Vector3(pier.Width, 0.12f, pier.Depth) }, new Color(0.5f, 0.36f, 0.22f), new Vector3(pier.Center.X, 0.06f, pier.Center.Z)));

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
        _player = new Node3D { Position = new Vector3(WorldMap.SpawnX, 0, WorldMap.SpawnZ) };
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
