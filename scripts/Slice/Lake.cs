using System;
using System.Collections.Generic;
using FishingGame.Core.Game;
using FishingGame.Core.World;
using FishingGame.Core.Fish;
using FishingGame.Core.Net;
using FishingGame.Data;
using FishingGame.Net;
using Godot;
using Steamworks;

namespace FishingGame.Slice;

public partial class Lake : Node3D
{
    private SteamTransport? net;
    private CallResult<LobbyCreated_t>? created;
    private CallResult<LobbyEnter_t>? joined;
    private CSteamID lobby, owner;
    private LakeSession? session, smokeGuest;
    private readonly BiteSignal?[] signals = new BiteSignal?[2];
    private readonly int[] catches = new int[2];
    private readonly Queue<string> lines = new();
    private readonly Label status = new(), log = new(), prompt = new();
    private readonly LineEdit code = new() { PlaceholderText = "Friend's lobby ID", MaxLength = 20 };
    private readonly LineEdit chat = new() { PlaceholderText = "Chat · Enter to send", MaxLength = 120 };
    private readonly Button create = new() { Text = "Host friends" }, join = new() { Text = "Join" };
    private readonly Node3D[] bodies = new Node3D[2], floats = new Node3D[2];
    private readonly Label3D[] names = new Label3D[2];
    private readonly ImmediateMesh[] threads = new ImmediateMesh[2];
    private readonly string[] players = ["Host", "Guest"];
    private double clock, charge, landedAt;
    private bool charging, previous, offline;
    private bool smokeHostFirm, smokeGuestFirm;
    private int bait;
    private int Seat => session?.Hosting == true ? 0 : 1;

    public override void _Ready()
    {
        BuildLake();
        var layer = new CanvasLayer();
        AddChild(layer);
        var panel = new PanelContainer { Position = new Vector2(14, 12) };
        layer.AddChild(panel);
        var box = new VBoxContainer();
        panel.AddChild(box);
        var bar = new HBoxContainer();
        box.AddChild(bar);
        foreach (Control element in new Control[] { create, code, join }) bar.AddChild(element);
        code.CustomMinimumSize = new Vector2(205, 0);
        var copy = new Button { Text = "Copy ID" };
        bar.AddChild(copy);
        copy.Pressed += () => { if (lobby.IsValid()) DisplayServer.ClipboardSet(lobby.m_SteamID.ToString()); };
        var leave = new Button { Text = "Leave" };
        bar.AddChild(leave);
        leave.Pressed += () => Leave("Left lake");
        foreach (var b in new[] { create, join, copy, leave }) b.FocusMode = Control.FocusModeEnum.None;
        box.AddChild(status);
        box.AddChild(prompt);
        box.AddChild(log);
        box.AddChild(chat);
        chat.TextSubmitted += text =>
        {
            var clean = MessageCodec.SanitizeChat(text);
            if (session?.Client.Welcomed == true && clean.Length > 0) session.Client.Chat(clean);
            chat.Clear();
            chat.ReleaseFocus();
        };
        var args = OS.GetCmdlineUserArgs();
        bool choiceOnly = args.Contains("--lake-smoke-choice");
        offline = choiceOnly || args.Contains("--lake-smoke");
        if (offline)
        {
            var fish = choiceOnly ? ChoiceSmokeRoster() : FishDatabase.LoadAll();
            var hub = new LoopbackHub();
            StartSession(hub.Connect(1), 1, fish);
            if (session == null) { GetTree().Quit(1); return; }
            session.SetGuest(2);
            smokeGuest = new LakeSession(hub.Connect(2), 1, fish, new Random(2));
            return;
        }
        if (!SteamBootstrap.Start(out var error)) { status.Text = error; return; }
        net = new SteamTransport(id => lobby.IsValid() && id == Other());
        created = CallResult<LobbyCreated_t>.Create((result, failed) =>
        {
            Busy(false);
            if (failed || result.m_eResult != EResult.k_EResultOK) { status.Text = "Could not host"; return; }
            lobby = new(result.m_ulSteamIDLobby);
            owner = SteamUser.GetSteamID();
            SteamMatchmaking.SetLobbyData(lobby, LobbyMetadata.GameKey, LakeSession.Build);
            players[0] = SteamFriends.GetPersonaName();
            StartSession(net, net.LocalId);
        });
        joined = CallResult<LobbyEnter_t>.Create((result, failed) =>
        {
            Busy(false);
            if (failed || result.m_EChatRoomEnterResponse != 1) { status.Text = "Could not join. Check friendship and ID."; return; }
            lobby = new(result.m_ulSteamIDLobby);
            owner = SteamMatchmaking.GetLobbyOwner(lobby);
            if (owner == SteamUser.GetSteamID() || SteamMatchmaking.GetLobbyData(lobby, LobbyMetadata.GameKey) != LakeSession.Build)
            { Leave("Wrong lobby or version"); return; }
            players[0] = SteamFriends.GetFriendPersonaName(owner);
            players[1] = SteamFriends.GetPersonaName();
            status.Text = "Waiting for host…";
            StartSession(net, owner.m_SteamID);
        });
        create.Pressed += () =>
        {
            if (lobby.IsValid()) return;
            Busy(true);
            created.Set(SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, 2));
        };
        join.Pressed += () =>
        {
            if (lobby.IsValid() || !ulong.TryParse(code.Text.Trim(), out var id) || !new CSteamID(id).IsLobby()) return;
            code.ReleaseFocus();
            Busy(true);
            joined.Set(SteamMatchmaking.JoinLobby(new CSteamID(id)));
        };
        status.Text = "Steam ready · Host or paste a friend's lobby ID";
        GD.Print("Lake Steam ready");
    }

    private void Busy(bool busy)
    {
        create.Disabled = join.Disabled = busy;
        if (busy) status.Text = "Connecting…";
    }

    private void StartSession(ITransport transport, ulong ownerId, IReadOnlyList<FishDefinition>? roster = null)
    {
        var fish = roster ?? FishDatabase.LoadAll();
        if (fish.Count == 0) { Leave("Missing fish data"); return; }
        if (net != null) net.Channel = (int)(lobby.m_SteamID & 0x7fffffff);
        session = new LakeSession(transport, ownerId, fish, offline ? new Random(31) : new Random(),
            transport.LocalId == ownerId ? FishDatabase.LoadBiteWindows() : null);
        var client = session.Client;
        int Index(ulong id) => id == ownerId ? 0 : 1;
        client.ChatReceived += m => Message(Index(m.PlayerId), m.Text);
        client.BiteReceived += m => signals[Index(m.PlayerId)] = m;
        client.OwnNews += e => News(Seat, e);
        client.OtherNews += (id, e) => News(Index(id), e);
        client.Refused += m => Message(Seat, $"Request refused · {m.Code}");
        client.PlayerLeft += _ => { catches[1] = 0; signals[1] = null; };
    }

    private void News(int seat, FishingEvent e)
    {
        if (e.Kind == FishingEventKind.Cast) signals[seat] = null;
        if (seat == Seat && e.Kind is (FishingEventKind.Landed or FishingEventKind.TooEarly)) landedAt = clock;
        if (e.Kind == FishingEventKind.Caught && e.Fish != null)
        {
            catches[seat]++;
            var clue = signals[seat] is { } s ? $" · {s.Tug} tug after {s.Seconds:0.0}s" : "";
            Message(seat, $"caught {e.Fish.Name} · {e.SizeCm:0.0} cm{clue}");
        }
        if (e.Kind is FishingEventKind.Missed or FishingEventKind.GotAway or FishingEventKind.LineSnapped
            or FishingEventKind.TooEarly or FishingEventKind.NothingBiting)
            Message(seat, $"Fishing ended · {e.Kind}");
    }

    private ulong Other()
    {
        for (int i = 0; i < SteamMatchmaking.GetNumLobbyMembers(lobby); i++)
        {
            var id = SteamMatchmaking.GetLobbyMemberByIndex(lobby, i).m_SteamID;
            if (id != net!.LocalId) return id;
        }
        return 0;
    }

    private void Message(int seat, string text)
    {
        lines.Enqueue(players[seat] + " · " + text.ReplaceLineEndings(" "));
        if (lines.Count > 4) lines.Dequeue();
        log.Text = string.Join("\n", lines);
    }

    private void Leave(string reason)
    {
        if (lobby.IsValid()) SteamMatchmaking.LeaveLobby(lobby);
        lobby = CSteamID.Nil;
        session = null;
        Array.Clear(signals);
        Array.Clear(catches);
        charging = previous = false;
        lines.Clear();
        log.Text = prompt.Text = "";
        status.Text = reason;
        chat.Clear();
        chat.ReleaseFocus();
        for (int i = 0; i < 2; i++) { bodies[i].Hide(); floats[i].Hide(); threads[i].ClearSurfaces(); }
    }

    public override void _ExitTree()
    {
        if (lobby.IsValid()) SteamMatchmaking.LeaveLobby(lobby);
        created?.Dispose();
        joined?.Dispose();
        net?.Dispose();
        if (!offline) SteamBootstrap.Stop();
    }

    public override void _Process(double delta)
    {
        clock += delta;
        if (!offline) SteamBootstrap.Tick();
        if (session == null) return;
        if (!offline)
        {
            if (SteamMatchmaking.GetLobbyOwner(lobby) != owner) { Leave("Host left"); return; }
            if (session.Hosting)
            {
                var id = Other();
                if (session.Peer != id && id != 0)
                    players[1] = SteamFriends.GetFriendPersonaName(new CSteamID(id));
                session.SetGuest(id);
            }
        }
        smokeGuest?.Tick(delta);
        session.Tick(Math.Min(.1, delta));
        if (session.Failure is { } reason) { Leave(reason); return; }
        var c = session.Client;
        if (!c.Welcomed) return;
        var world = c.World;
        var now = DateTime.UtcNow;
        c.Others.TryGetValue(session.Peer, out var other);
        status.Text = (Seat == 0 ? "Host" : "Guest") +
            $" · {world.SeasonAt(now)}{(world.SeasonOverride is null ? "" : " (debug)")}   {WorldState.FormatTime(world.TimeOfDayHours)}   {world.Weather}   {world.MoonAt(now)}" +
            (other == null ? " · Waiting for friend" : "");
        DrawRod(Seat, session.X - LakeBank.Center, c.Line);
        DrawRod(1 - Seat, (other?.X ?? LakeBank.Center) - LakeBank.Center, other?.Line);
        if (smokeGuest != null)
        {
            SmokeInput(c, ref smokeHostFirm);
            SmokeInput(smokeGuest.Client, ref smokeGuestFirm);
            if (catches[0] > 0 && catches[1] > 0 && other != null && signals[0] != null && signals[1] != null)
            {
                GD.Print("LAKE: PASS, both seats caught fish through GameHost");
                GetTree().Quit();
            }
            else if (clock > 120) { GD.PushError("Lake smoke timed out"); GetTree().Quit(1); }
        }
        else Controls(session, Math.Min(.1, delta));
    }

    private static IReadOnlyList<FishDefinition> ChoiceSmokeRoster() =>
    [
        new FishDefinition
        {
            FormatVersion = 1,
            Id = "smoke_perch",
            Name = "Smoke Perch",
            BaseWeight = 30,
            Seasons = Enum.GetValues<Season>(),
            Waters = [WaterType.Lake],
            MainFactors = [new(FactorKind.Bait, "worm", 2.5)],
            SizeCm = new(12, 30),
            SellValue = 5,
            Profile = new() { Tug = TugClass.Strong, Hookset = HookChoice.Firm, Tension = false }
        }
    ];

    private static void SmokeInput(GameClient c, ref bool firmOnHeavy)
    {
        if (!c.Welcomed) return;
        var line = c.Line;
        if (line.State == FishingState.Idle) c.Cast(0, .5, "worm");
        if (line.State == FishingState.Biting && c.CurrentBite is { } bite)
        {
            var choice = !bite.RequiresChoice ? HookChoice.Timed : bite.Tug switch
            {
                "Strong" => HookChoice.Firm,
                "Heavy" when firmOnHeavy => HookChoice.Firm,
                _ => HookChoice.Gentle
            };
            // Heavy does not reveal the authored choice. Alternate on each attempt.
            if (bite is { RequiresChoice: true, Tug: "Heavy" }) firmOnHeavy = !firmOnHeavy;
            c.Hook(choice);
        }
        c.SetReeling(line.State == FishingState.Reeling && !line.Thrashing && !line.WindingUp && line.Tension < .7);
    }

    private void Controls(LakeSession lake, double dt)
    {
        var client = lake.Client;
        var me = client.Line;
        bool typing = chat.HasFocus() || code.HasFocus();
        bool held = Input.IsKeyPressed(Key.Space);
        bool press = held && !previous;
        previous = held;
        bool seasonKey = Input.IsKeyPressed(Key.F3);
        if (seasonKey && !previousSeasonKey && !typing) lake.CycleSeason();
        previousSeasonKey = seasonKey;
        if (typing) { charging = false; if (Input.IsKeyPressed(Key.Escape)) { chat.ReleaseFocus(); code.ReleaseFocus(); } }
        else
        {
            if (Input.IsKeyPressed(Key.Escape))
            {
                if (charging || me.State != FishingState.Idle && !cancelSent) client.Cancel();
                cancelSent = true;
                charging = false;
            }
            else
            {
                cancelSent = false;
                if (me.State == FishingState.Idle)
                {
                    if (Input.IsKeyPressed(Key.Key1)) bait = 0;
                    if (Input.IsKeyPressed(Key.Key2)) bait = 5;
                    if (press) { charging = true; charge = 0; }
                    if (charging) charge = Math.Min(1, charge + dt / 1.2);
                    if (charging && !held) { client.Cast(0, charge, Baits.All[bait]); charging = false; }
                }
                else if (press && me.State == FishingState.Biting) client.Hook(HookInput.Read(client.CurrentBite));
            }
        }
        client.SetReeling(!typing && held && me.State == FishingState.Reeling);
        float dir = typing || charging ? 0 : Input.IsKeyPressed(Key.A) ? -1 : Input.IsKeyPressed(Key.D) ? 1 : 0;
        lake.Walk(dir, dt);
        var clue = signals[Seat];
        prompt.Text = me.State switch
        {
            FishingState.Idle when charging => $"Release Space to cast  {charge:P0}  ·  {Target(lake.X, charge)}",
            FishingState.Idle => $"A/D walk   1/2 bait ({Baits.All[bait]})   Hold Space to cast" + (lake.Hosting ? "   F3 season" : ""),
            FishingState.Waiting => $"Waiting {clock - landedAt:0.0}s  ·  Esc to reel in",
            FishingState.Biting => $"{HookInput.Prompt(clue)}  ·  {clue?.Seconds:0.0}s",
            FishingState.AutoReeling => "Hooked! Reeling in...",
            FishingState.Reeling => $"{(me.Thrashing || me.WindingUp ? "Release!" : "Hold Space")}   Tension {me.Tension:P0}   Landed {me.Progress:P0}",
            _ => "Casting…"
        };
    }
    private bool cancelSent, previousSeasonKey;

    private static string Target(float x, double power)
    {
        var spots = WorldMap.SpotsAt(x, LakeBank.Z - (float)FishingSession.DistanceForPower(new FishingTuning(), power));
        return spots.Count == 0 ? "Open water" : string.Join(", ", spots);
    }

    private void DrawRod(int index, float x, LineView? a)
    {
        var line = threads[index];
        line.ClearSurfaces();
        bodies[index].Visible = a != null;
        floats[index].Visible = a != null && a.State != FishingState.Idle;
        if (a == null) return;
        bodies[index].Position = new Vector3(x, 0, 0);
        names[index].Text = $"{players[index]} · {catches[index]}";
        if (!floats[index].Visible) return;
        float z = (float)((a.LandZ - LakeBank.Z) * (a.State is FishingState.Reeling or FishingState.AutoReeling ? 1 - a.Progress : 1));
        floats[index].Position = new(a.LandX - LakeBank.Center, a.State == FishingState.Biting ? .45f : .12f, z);
        line.SurfaceBegin(Godot.Mesh.PrimitiveType.Lines);
        line.SurfaceAddVertex(new(x + .28f, 1.9f, -1));
        line.SurfaceAddVertex(floats[index].Position);
        line.SurfaceEnd();
    }

    private static MeshInstance3D Shape(Node parent, Godot.Mesh mesh, Vector3 pos, string color)
    {
        var obj = new MeshInstance3D { Mesh = mesh, Position = pos, MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(color) } };
        parent.AddChild(obj);
        return obj;
    }

    private void BuildLake()
    {
        var camera = new Camera3D { Position = new(0, 11, 11), Current = true, Fov = 59 };
        AddChild(camera);
        camera.LookAt(new(0, 0, -7));
        AddChild(new DirectionalLight3D { RotationDegrees = new(-50, -30, 0), ShadowEnabled = true });
        AddChild(new WorldEnvironment { Environment = new Godot.Environment {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color("b9e4e0"),
            AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = .55f } });
        Shape(this, new BoxMesh { Size = new(80, 1, 14) }, new(0, -.5f, 5.5f), "94bd78");
        Shape(this, new BoxMesh { Size = new(80, 1, 11) }, new(0, -.55f, -6.5f), "53afac");
        Shape(this, new BoxMesh { Size = new(80, 1, 12) }, new(0, -.55f, -18), "37799b");
        Shape(this, new BoxMesh { Size = new(80, 2, 14) }, new(0, 0, -31), "719e65");
        for (int i = -12; i <= 12; i++)
        {
            float h = 4 + i*i%5;
            Shape(this, new CylinderMesh { TopRadius = 0, BottomRadius = 2, Height = h }, new(i*2.6f, h/2, -27+i%3), i%2==0 ? "28665a" : "3a826d");
        }
        for (int i = 0; i < 2; i++)
        {
            bodies[i] = new Node3D { Visible = false };
            AddChild(bodies[i]);
            string color = i == 0 ? "ff9854" : "cf98ef";
            Shape(bodies[i], new CapsuleMesh { Radius = .46f, Height = 1.65f }, new(0,.85f,0), color);
            for (int side = -1; side <= 1; side += 2)
                Shape(bodies[i], new SphereMesh { Radius = .17f, Height = .34f }, new(.29f*side,1.58f,0), color);
            Shape(bodies[i], new CylinderMesh { TopRadius=.03f, BottomRadius=.05f, Height=1.6f }, new(.28f,1.35f,-.55f), "734531").RotationDegrees = new(-40,0,0);
            names[i] = new Label3D { Position = new(0,2.35f,0), Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, PixelSize=.012f };
            bodies[i].AddChild(names[i]);
            floats[i] = Shape(this, new SphereMesh { Radius=.23f, Height=.46f }, Vector3.Zero, i == 0 ? "ff5722" : "f189ff");
            floats[i].Hide();
            threads[i] = new ImmediateMesh();
            AddChild(new MeshInstance3D { Mesh = threads[i] });
        }
    }
}
