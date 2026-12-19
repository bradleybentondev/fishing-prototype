using System;
using System.Collections.Generic;
using System.Linq;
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
    private LakeHost? host;
    private LakeFrame? frame;
    private ulong member, blocked;
    private readonly List<ReceivedPacket> inbox = [];
    private readonly Queue<string> lines = new();
    private readonly Label status = new(), log = new(), prompt = new();
    private readonly LineEdit code = new() { PlaceholderText = "Friend's lobby ID", MaxLength = 20 };
    private readonly LineEdit chat = new() { PlaceholderText = "Chat · Enter to send", MaxLength = 120 };
    private readonly Button create = new() { Text = "Host friends" }, join = new() { Text = "Join" };
    private readonly Node3D[] bodies = new Node3D[2], floats = new Node3D[2];
    private readonly Label3D[] names = new Label3D[2];
    private readonly ImmediateMesh[] threads = new ImmediateMesh[2];
    private readonly string[] players = ["Host", "Guest"];
    private double nextInput, nextFrame, clock, charge, deadline, nextHello;
    private bool charging, previous, offline;
    private int bait;
    private int Seat => host == null ? 1 : 0;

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
            if (frame != null && clean.Length > 0) Send(new ChatMessage(clean));
            chat.Clear();
            chat.ReleaseFocus();
        };
        offline = OS.GetCmdlineUserArgs().Contains("--lake-smoke");
        if (offline) { BeginHost(1); return; }
        if (!SteamBootstrap.Start(out var error)) { status.Text = error; return; }
        net = new SteamTransport(id => lobby.IsValid() && id == Other());
        created = CallResult<LobbyCreated_t>.Create((result, failed) =>
        {
            Busy(false);
            if (failed || result.m_eResult != EResult.k_EResultOK) { status.Text = "Could not host"; return; }
            lobby = new(result.m_ulSteamIDLobby);
            owner = SteamUser.GetSteamID();
            SteamMatchmaking.SetLobbyData(lobby, LobbyMetadata.GameKey, LakeHost.Build);
            BeginHost(net.LocalId);
        });
        joined = CallResult<LobbyEnter_t>.Create((result, failed) =>
        {
            Busy(false);
            if (failed || result.m_EChatRoomEnterResponse != 1) { status.Text = "Could not join. Check friendship and ID."; return; }
            lobby = new(result.m_ulSteamIDLobby);
            owner = SteamMatchmaking.GetLobbyOwner(lobby);
            if (owner == SteamUser.GetSteamID() || SteamMatchmaking.GetLobbyData(lobby, LobbyMetadata.GameKey) != LakeHost.Build)
            { Leave("Wrong lobby or version"); return; }
            players[0] = SteamFriends.GetFriendPersonaName(owner);
            players[1] = SteamFriends.GetPersonaName();
            status.Text = "Waiting for host…";
            deadline = clock + 20;
            nextHello = 0; // _Process sends it, and again each second until the host answers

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

    private void BeginHost(ulong id)
    {
        players[0] = offline ? "Local" : SteamFriends.GetPersonaName();
        var fish = FishDatabase.LoadAll();
        if (fish.Count == 0) { Leave("Missing fish data"); return; }
        host = new LakeHost(fish, new Random(), id);
        host.Published += notice =>
        {
            ShowNotice(notice);
            Broadcast(new(lobby.m_SteamID, Notice: notice), Delivery.Reliable);
        };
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

    private void Send(IClientMessage input)
    {
        if (host != null) host.Local(input);
        else if (lobby.IsValid()) net!.Send(owner.m_SteamID, MessageCodec.Encode(input),
            input is MoveState or ReelInput ? Delivery.Unreliable : Delivery.Reliable);
    }

    private void Broadcast(LakePacket packet, Delivery mode)
    {
        if (host is { Guest: > 0 }) net!.Send(host.Guest, packet.Encode(), mode);
    }

    private void ShowNotice(LakeNotice n)
    {
        lines.Enqueue(players[n.Seat] + " · " + n.Text.ReplaceLineEndings(" "));
        if (lines.Count > 4) lines.Dequeue();
        log.Text = string.Join("\n", lines);
    }

    private void Leave(string reason)
    {
        if (lobby.IsValid()) SteamMatchmaking.LeaveLobby(lobby);
        lobby = CSteamID.Nil;
        host = null;
        frame = null;
        charging = previous = false;
        blocked = member = 0;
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
        if (!offline)
        {
            SteamBootstrap.Tick();
            if (!lobby.IsValid()) return;
            if (SteamMatchmaking.GetLobbyOwner(lobby) != owner) { Leave("Host left"); return; }
            var other = Other();
            if (member != other)
            {
                member = other;
                host?.Disconnect();
                if (host != null && member != 0) players[1] = SteamFriends.GetFriendPersonaName(new CSteamID(member));
            }
            inbox.Clear();
            net!.Receive(inbox);
            foreach (var p in inbox)
            {
                if (p.From != member || p.From == blocked) continue;
                if (host != null)
                {
                    if (host.Receive(p, member) == GateVerdict.Kick) { blocked = member; host.Disconnect(); }
                }
                else if (p.From == owner.m_SteamID && LakePacket.Read(p.Data, lobby.m_SteamID) is { } packet)
                {
                    if (packet.Frame is { Right: not null } state && state.Sequence > (frame?.Sequence ?? 0))
                    { frame = state; deadline = clock + 10; }
                    if (packet.Notice != null) ShowNotice(packet.Notice);
                }
            }
            if (host == null && clock > deadline) { Leave("Host timed out"); return; }
            // Steam may deliver our first packet before the host sees us in the lobby; it drops that one.
            // Keep saying Hello until the first frame with our rod arrives.
            if (host == null && frame == null && clock >= nextHello)
            {
                nextHello = clock + 1;
                Send(new Hello(ProtocolLimits.ProtocolVersion, LakeHost.Build, 0));
            }
        }
        if (host != null)
        {
            frame = host.Tick(Math.Min(.1, delta));
            if (clock >= nextFrame)
            {
                Broadcast(new(lobby.m_SteamID, frame), Delivery.Unreliable);
                nextFrame = clock + .05;
            }
        }
        if (frame == null) return;
        status.Text = (Seat == 0 ? "Host" : "Guest") + " · " + frame.Conditions + (frame.Right == null ? " · Waiting for friend" : "");
        DrawRod(0, frame.Left);
        DrawRod(1, frame.Right);
        Controls(Seat == 0 ? frame.Left : frame.Right!, delta);
    }

    private void Controls(Angler me, double dt)
    {
        bool typing = chat.HasFocus() || code.HasFocus();
        bool held = Input.IsKeyPressed(Key.Space);
        bool press = held && !previous;
        previous = held;
        if (typing) { charging = false; if (Input.IsKeyPressed(Key.Escape)) { chat.ReleaseFocus(); code.ReleaseFocus(); } }
        else
        {
            if (Input.IsKeyPressed(Key.Escape))
            {
                if (charging || me.State != FishingState.Idle && !cancelSent) Send(new CancelCast());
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
                    if (charging && !held) { Send(new CastRequest(0, (float)charge, Baits.All[bait])); charging = false; }
                }
                else if (press && me.State == FishingState.Biting) Send(new HookSet());
            }
        }
        if (clock >= nextInput)
        {
            nextInput = clock + .065;
            if (me.State == FishingState.Reeling) Send(new ReelInput(!typing && held ? 1 : 0));
            if (me.State == FishingState.Idle)
            {
                float dir = typing || charging ? 0 : Input.IsKeyPressed(Key.A) ? -1 : Input.IsKeyPressed(Key.D) ? 1 : 0;
                Send(new MoveState(dir, 0, 0, 0, 0));
            }
        }
        prompt.Text = me.State switch
        {
            FishingState.Idle when charging => $"Release Space to cast  {charge:P0}  ·  {(charge >= 8.0/14 ? "Deep" : "Weeds")}",
            FishingState.Idle => $"A/D walk   1/2 bait ({Baits.All[bait]})   Hold Space to cast",
            FishingState.Waiting => $"Waiting {me.Wait:0.0}s  ·  Esc to reel in",
            FishingState.Biting => $"{me.Tug} tug after {me.Wait:0.0}s  ·  Press Space!",
            FishingState.Reeling => $"{(me.Pulling ? "Release!" : "Hold Space")}   Tension {me.Tension:P0}   Landed {me.Progress:P0}",
            _ => "Casting…"
        };
    }
    private bool cancelSent;

    private void DrawRod(int index, Angler? a)
    {
        var line = threads[index];
        line.ClearSurfaces();
        bodies[index].Visible = a != null;
        floats[index].Visible = a != null && a.State != FishingState.Idle;
        if (a == null) return;
        bodies[index].Position = new Vector3(a.X, 0, 0);
        names[index].Text = $"{players[index]} · {a.Catches}";
        if (!floats[index].Visible) return;
        float z = (float)(-a.Distance * (a.State == FishingState.Reeling ? 1 - a.Progress : 1));
        floats[index].Position = new(a.X, a.State == FishingState.Biting ? .45f : .12f, z);
        line.SurfaceBegin(Godot.Mesh.PrimitiveType.Lines);
        line.SurfaceAddVertex(new(a.X + .28f, 1.9f, -1));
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
