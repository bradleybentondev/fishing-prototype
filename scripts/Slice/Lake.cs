using System;
using System.Collections.Generic;
using FishingGame.Core.Game;
using FishingGame.Core.World;
using FishingGame.Core.Fish;
using FishingGame.Core.Net;
using FishingGame.Core.Progression;
using FishingGame.Core.Social;
using FishingGame.Data;
using FishingGame.Net;
using Godot;

namespace FishingGame.Slice;

/// <summary>
/// The shared lake: up to 12 anglers side by side along the north bank, each in their own lane. Bodies, floats,
/// lines and name labels are made when a player appears and freed when they leave. A browser lists friends' lakes
/// and a player list shows everyone with their catch count.
/// </summary>
public partial class Lake : Node3D
{
    /// <summary>One angler's 3D parts. Created when they join, freed when they leave.</summary>
    private sealed class PlayerView
    {
        public Node3D Body = null!, Float = null!;
        public MeshInstance3D ThreadNode = null!;
        public ImmediateMesh Thread = null!;
        public Label3D Name = null!;
        public readonly List<StandardMaterial3D> Tinted = [];
        public int Seat = -1;
        public string Label = "";
        public bool Hidden;
    }

    /// <summary>One line of the player list. Actions holds the per-player buttons; HostActions only shows while hosting.</summary>
    private sealed class PlayerRow
    {
        public HBoxContainer Row = null!, Actions = null!, HostActions = null!;
        public ColorRect Swatch = null!;
        public Label Name = null!, Catches = null!;
        public Button Mute = null!, Block = null!;
        public int Seat = -1, Count = -1;
        public string Text = "";
        public bool Muted, Blocked;
    }

    /// <summary>What the world shows in place of a blocked player's Steam name.</summary>
    private const string HostRemovedReason = "Removed by host";
    private static readonly Color HiddenTint = new(1, 1, 1, .45f);

    private static readonly string[] SeatColors =
    [
        "ff9854", "cf98ef", "4fc3f7", "81c784", "ffd54f", "f06292",
        "a1887f", "90a4ae", "ba68c8", "4db6ac", "e57373", "aed581",
    ];

    private static readonly LobbyVisibility[] VisibilityChoices =
        [LobbyVisibility.FriendsOnly, LobbyVisibility.Private, LobbyVisibility.Public];

    private SteamTransport? net;
    private SteamLobbyPlatform? platform;
    private LobbyLifecycle? lobby;
    private LobbyBrowser? browser;
    private LakeSession? session, smokeGuest;
    private ChatFilter chatFilter = ChatFilter.Empty;
    private SocialFilter social = new();
    private readonly ConfirmationDialog confirm = new();
    private Action? pendingConfirm;
    private IReadOnlyList<FishDefinition> roster = [];
    private readonly Dictionary<ulong, BiteSignal> signals = [];
    private readonly CatchTally catches = new();
    private readonly Dictionary<ulong, string> names = [];
    private readonly Dictionary<ulong, PlayerView> views = [];
    private readonly Dictionary<ulong, PlayerRow> rows = [];
    private readonly List<ulong> scratch = [];
    private readonly Queue<string> lines = new();
    private readonly Label status = new(), log = new(), prompt = new();
    private readonly LineEdit code = new() { PlaceholderText = "Friend's lobby ID", MaxLength = 20 };
    private readonly LineEdit chat = new() { PlaceholderText = "Chat · Enter to send", MaxLength = 120 };
    private readonly Button create = new() { Text = "Host" }, join = new() { Text = "Join" };
    private readonly OptionButton visibility = new();
    private readonly CheckBox hostNoSpoilers = new() { Text = "No spoilers" };
    private readonly CheckBox filterNoSpoilers = new() { Text = "No-spoilers rooms only" };
    private readonly CheckBox filterRegion = new() { Text = "My region only" };
    private readonly Button refresh = new() { Text = "Refresh" };
    private readonly PanelContainer browserPanel = new(), playersPanel = new();
    private readonly VBoxContainer browserRows = new(), playerRows = new();
    private readonly Label browserEmpty = new(), playersTitle = new();
    private double clock, charge, landedAt, nameClock;
    private bool charging, previous, offline, busy, rowsDirty, cancelSent, previousSeasonKey;
    private bool smokeHostFirm, smokeGuestFirm;
    private int bait;

    private ulong LocalId => session?.Client.Id ?? 0;

    public override void _Ready()
    {
        BuildLake();
        BuildUi();
        bool choiceOnly = OS.GetCmdlineUserArgs().Contains("--lake-smoke-choice");
        roster = choiceOnly ? ChoiceSmokeRoster() : FishDatabase.LoadAll();
        chatFilter = ChatWords.Load();
        offline = choiceOnly || OS.GetCmdlineUserArgs().Contains("--lake-smoke");
        // The smoke test never touches the player's real block list.
        social = offline ? new SocialFilter() : SocialFilter.Load(ProjectSettings.GlobalizePath("user://blocks.json"));
        if (social.Status is LoadStatus.RecoveredFromCorrupt or LoadStatus.TooNew)
            GD.PushWarning($"Block list could not be read ({social.Status}); starting with an empty list");
        if (offline)
        {
            // The two-seat room: the host and one guest on a private loopback network.
            var hub = new LoopbackHub();
            StartSession(hub.Connect(1), 1, 2);
            if (session == null) { GetTree().Quit(1); return; }
            session.AddMember(2);
            smokeGuest = new LakeSession(hub.Connect(2), 1, roster, new Random(2), chatFilter: chatFilter);
            return;
        }
        if (!SteamBootstrap.Start(out var error)) { status.Text = error; return; }
        var steam = new SteamLobbyPlatform();
        var hash = ContentHash.Of(roster);
        var room = new LobbyLifecycle(steam, LakeSession.Build, hash);
        var transport = new SteamTransport(id => room.IsMember(id) && id != steam.LocalId);
        platform = steam;
        lobby = room;
        net = transport;
        var finder = new LobbyBrowser(steam, LakeSession.Build, new LobbyCompat(LakeSession.Build, ProtocolLimits.ProtocolVersion, hash));
        browser = finder;
        finder.Changed += RebuildBrowser;
        room.StateChanged += state => Busy(state is LobbyState.Creating or LobbyState.Joining);
        room.Failed += reason => { if (session != null) Leave(reason); else status.Text = reason; };
        // A3 host handoff: when the owner leaves, Steam picks a new owner and every client follows it. HostLeft is now
        // only raised when nobody owns the lobby any more.
        room.MigrateHost = true;
        room.HostLeft += Leave;
        room.OwnerChanged += newOwner =>
        {
            if (session == null) return;
            var bans = LobbyMetadata.DecodeBans(steam.GetData(room.LobbyId, LobbyMetadata.Bans));
            session.HandOff(newOwner, bans, room.Members);
            // HandOff already loaded the bans; the new owner only has to keep the metadata in step from now on.
            if (session.Hosting) StartModeration(steam, room, room.LobbyId, session, loadBans: false);
            status.Text = session.Hosting ? "The host left · you are hosting now" : "The host left · reconnecting to " + Shown(newOwner);
        };
        // A banned Steam ID that Steam lets back in is still given a Hello slot: the host answers it with Kicked(banned)
        // and removes it, so the player learns why. It never gets a seat, so it is never in Others and never drawn.
        room.MemberJoined += id => { names[id] = Resolve(id); session?.AddMember(id); };
        room.MemberLeft += (id, _) =>
        {
            catches.Left(id); // left the Steam lobby: their count goes, whoever is hosting
            if (session?.Hosting != true) return;
            session.RemoveMember(id);
            net?.ClosePeer(id);
        };
        room.Entered += (id, hosting) =>
        {
            var local = steam.LocalId;
            names[local] = Resolve(local);
            if (!hosting) status.Text = "Waiting for host…";
            StartSession(transport, hosting ? local : room.OwnerId, ProtocolLimits.MaxPlayers);
            if (hosting && session != null) StartModeration(steam, room, id, session);
        };
        create.Pressed += () =>
            room.Create(ProtocolLimits.MaxPlayers, VisibilityChoices[Math.Max(0, visibility.Selected)], hostNoSpoilers.ButtonPressed);
        join.Pressed += () =>
        {
            code.ReleaseFocus();
            room.Join(code.Text);
        };
        visibility.ItemSelected += index => room.SetVisibility(VisibilityChoices[(int)index]);
        hostNoSpoilers.Toggled += on => room.SetNoSpoilers(on);
        refresh.Pressed += () => finder.Refresh();
        filterNoSpoilers.Toggled += _ => ApplyBrowserFilter();
        filterRegion.Toggled += _ => ApplyBrowserFilter();
        status.Text = "Steam ready · Host, pick a friend's lake or paste a lobby ID";
        GD.Print("Lake Steam ready");
        finder.Refresh();
    }

    private void BuildUi()
    {
        var layer = new CanvasLayer();
        AddChild(layer);
        var root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        layer.AddChild(root);
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        // Left: hosting, joining by ID, chat and status.
        var panel = new PanelContainer();
        root.AddChild(panel);
        panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft, Control.LayoutPresetMode.Minsize, 12);
        var box = new VBoxContainer();
        panel.AddChild(box);
        var bar = new HBoxContainer();
        box.AddChild(bar);
        foreach (Control element in new Control[] { create, code, join }) bar.AddChild(element);
        code.CustomMinimumSize = new Vector2(205, 0);
        var copy = new Button { Text = "Copy ID" };
        bar.AddChild(copy);
        copy.Pressed += () => { if (lobby?.InLobby == true) DisplayServer.ClipboardSet(lobby.LobbyId.ToString()); };
        var leave = new Button { Text = "Leave" };
        bar.AddChild(leave);
        leave.Pressed += () => Leave("Left lake");
        var options = new HBoxContainer();
        box.AddChild(options);
        visibility.AddItem("Friends only");
        visibility.AddItem("Private (ID only)");
        visibility.AddItem("Public");
        visibility.SetItemDisabled(2, !LobbyDiscovery.PublicRoomsEnabled);
        visibility.SetItemTooltip(2, "Public rooms open after safety review (#15)");
        visibility.TooltipText = "Who can find your lake. Public rooms open after safety review (#15)";
        hostNoSpoilers.TooltipText = "Ask players not to share what they find";
        options.AddChild(visibility);
        options.AddChild(hostNoSpoilers);
        foreach (var b in new BaseButton[] { create, join, copy, leave, visibility, hostNoSpoilers }) b.FocusMode = Control.FocusModeEnum.None;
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

        // Right: the lake browser before joining, the player list after.
        var column = new VBoxContainer { GrowHorizontal = Control.GrowDirection.Begin };
        root.AddChild(column);
        column.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopRight, Control.LayoutPresetMode.Minsize, 12);
        column.AddChild(browserPanel);
        column.AddChild(playersPanel);

        var browse = new VBoxContainer();
        browserPanel.AddChild(browse);
        var head = new HBoxContainer();
        browse.AddChild(head);
        head.AddChild(new Label { Text = "Friends' lakes", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        head.AddChild(refresh);
        browse.AddChild(filterNoSpoilers);
        browse.AddChild(filterRegion);
        browserEmpty.Text = "Press Refresh to look for friends' lakes";
        browse.AddChild(browserEmpty);
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(340, 150),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        browse.AddChild(scroll);
        browserRows.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        scroll.AddChild(browserRows);
        foreach (var b in new BaseButton[] { refresh, filterNoSpoilers, filterRegion }) b.FocusMode = Control.FocusModeEnum.None;
        browserPanel.Visible = false;

        var players = new VBoxContainer();
        playersPanel.AddChild(players);
        players.AddChild(playersTitle);
        players.AddChild(playerRows);
        playersPanel.Visible = false;

        AddChild(confirm);
        confirm.DialogAutowrap = true;
        confirm.MinSize = new Vector2I(380, 0);
        confirm.Confirmed += () =>
        {
            var action = pendingConfirm;
            pendingConfirm = null;
            action?.Invoke();
        };
        confirm.Canceled += () => pendingConfirm = null;
    }

    /// <summary>Asks first; the action runs only on OK. While the dialog is open the lake ignores gameplay keys.</summary>
    private void Ask(string title, string text, string okText, Action action)
    {
        pendingConfirm = action;
        confirm.Title = title;
        confirm.DialogText = text;
        confirm.OkButtonText = okText;
        confirm.PopupCentered();
    }

    private void Busy(bool value)
    {
        busy = value;
        create.Disabled = join.Disabled = value;
        if (value) status.Text = "Connecting…";
        RebuildBrowser();
    }

    private void ApplyBrowserFilter()
    {
        if (browser == null) return;
        browser.Filter = browser.Filter with
        {
            NoSpoilersOnly = filterNoSpoilers.ButtonPressed,
            Region = filterRegion.ButtonPressed ? platform?.LocalRegion : null,
        };
    }

    private void RebuildBrowser()
    {
        foreach (var child in browserRows.GetChildren())
        {
            browserRows.RemoveChild(child);
            child.QueueFree();
        }
        if (browser == null) return;
        refresh.Disabled = browser.Busy;
        browserEmpty.Text = browser.Busy ? "Searching…" : browser.Listings.Count == 0 ? "No friends are hosting a lake right now" : "";
        browserEmpty.Visible = browserEmpty.Text.Length > 0;
        foreach (var listing in browser.Listings)
        {
            var row = new HBoxContainer();
            browserRows.AddChild(row);
            row.AddChild(new Label
            {
                Text = listing.Describe(),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                CustomMinimumSize = new Vector2(240, 0),
            });
            var go = new Button { Text = "Join", Disabled = busy || lobby?.InLobby == true, FocusMode = Control.FocusModeEnum.None };
            var id = listing.LobbyId;
            go.Pressed += () => lobby?.Join(id);
            row.AddChild(go);
        }
    }

    private void StartSession(ITransport transport, ulong ownerId, int maxPlayers)
    {
        if (roster.Count == 0) { Leave("Missing fish data"); return; }
        if (net != null) net.Channel = (int)(lobby!.LobbyId & 0x7fffffff);
        session = new LakeSession(transport, ownerId, roster, offline ? new Random(31) : new Random(), maxPlayers, chatFilter,
            FishDatabase.LoadBiteWindows());
        var client = session.Client;
        client.Social = social;
        names[client.Id] = Resolve(client.Id);
        client.ChatReceived += m => Message(m.PlayerId, m.Text);
        client.BiteReceived += m => signals[m.PlayerId] = m;
        client.OwnNews += e => News(client.Id, e);
        client.OtherNews += News;
        client.Refused += m =>
        {
            if (m.For == MessageType.VoteKick && m.Code == RejectCode.NotAllowed)
                Notice("You can't vote to remove that player");
            else if (m.For == MessageType.HookSet)
            {
                // A stale repeat after the line already ended says nothing new; a late hook says why it failed.
                if (HookFeedback.Refused(m) is { } late) Notice(late);
            }
            else Message(client.Id, $"Request refused · {m.Code}");
        };
        client.PlayerLeft += Forget;
        catches.Watch(client);
    }

    /// <summary>A player left: free their body, row and counters.</summary>
    private void Forget(ulong id)
    {
        catches.Left(id);
        names.Remove(id);
        DropView(id);
    }

    /// <summary>
    /// A player is missing from the roster, which can be for a moment (a host handoff rebuilds it as players greet the
    /// new host): free the body and row but keep their catch count until they really leave.
    /// </summary>
    private void DropView(ulong id)
    {
        signals.Remove(id);
        RemoveView(id);
    }

    /// <summary>The name shown for a player in the roster, on the bank and in dialogs: a placeholder if blocked.</summary>
    private string Shown(ulong id) => id == LocalId ? NameFor(id) : social.DisplayName(id, NameFor(id));

    /// <summary>The owner keeps the ban list in lobby metadata, so it survives a host handoff and a restart.</summary>
    private void StartModeration(SteamLobbyPlatform steam, LobbyLifecycle room, ulong lobbyId, LakeSession lake,
        bool loadBans = true)
    {
        // Before the lobby's members are added, so a banned ID that is already in the lobby is refused from the start.
        if (loadBans) lake.LoadBans(LobbyMetadata.DecodeBans(steam.GetData(lobbyId, LobbyMetadata.Bans)));
        lake.BansChanged += bans =>
        {
            if (room.Hosting) steam.SetData(lobbyId, LobbyMetadata.Bans, LobbyMetadata.EncodeBans(bans));
        };
    }

    private string Resolve(ulong id)
    {
        var name = platform?.NameOf(id) ?? (id == 1 ? "Host" : "Guest " + id);
        return string.IsNullOrWhiteSpace(name) ? "Player" : name;
    }

    private string NameFor(ulong id) => names.TryGetValue(id, out var name) ? name : names[id] = Resolve(id);

    private void News(ulong id, FishingEvent e)
    {
        if (e.Kind == FishingEventKind.Cast) signals.Remove(id);
        if (id == LocalId && e.Kind is (FishingEventKind.Landed or FishingEventKind.TooEarly)) landedAt = clock;
        if (e.Kind == FishingEventKind.Caught && e.Fish != null)
        {
            var clue = signals.TryGetValue(id, out var s) ? $" · {FishingSession.DisplayName(s.Tug)} tug after {s.Seconds:0.0}s" : "";
            Message(id, $"caught {e.Fish.Name} · {e.SizeCm:0.0} cm{clue}");
        }
        if (e.Kind is FishingEventKind.Missed or FishingEventKind.WrongHookset or FishingEventKind.GotAway
            or FishingEventKind.LineSnapped or FishingEventKind.TooEarly or FishingEventKind.NothingBiting)
            Message(id, $"Fishing ended · {e.Kind}");
        if (id == LocalId && e.Kind is (FishingEventKind.Missed or FishingEventKind.WrongHookset or FishingEventKind.Cancelled)
            && HookFeedback.Ended(e.Kind, signals.GetValueOrDefault(id)) is { } why)
            Notice(why);
    }

    // Steam's highest ping to the other PCs in the room, refreshed once a second, for the F1 report.
    // Only host-guest sessions exist, so a guest sees its ping to the host and the host its worst guest.
    private string PingText(GameClient c)
    {
        if (net == null || c.Others.Count == 0) return "";
        if (clock >= nextPing)
        {
            nextPing = clock + 1;
            int worst = -1;
            bool relayed = false;
            foreach (var id in c.Others.Keys)
                if (net.Quality(id) is { } q)
                {
                    worst = Math.Max(worst, q.PingMs);
                    relayed |= q.Relayed;
                }
            ping = worst < 0 ? " · ping …" : $" · ping {worst} ms{(relayed ? " (relay)" : "")}";
        }
        return ping;
    }
    private double nextPing;
    private string ping = "";

    private void Message(ulong id, string text)
    {
        // Nothing from a blocked or muted player reaches the log, fishing news included.
        if (id != LocalId && social.IsHidden(id)) return;
        Notice(NameFor(id) + " · " + text);
    }

    private void Notice(string text)
    {
        lines.Enqueue(text.ReplaceLineEndings(" "));
        if (lines.Count > 4) lines.Dequeue();
        log.Text = string.Join("\n", lines);
    }

    private void Leave(string reason)
    {
        if (net != null)
        {
            if (session?.Hosting == true)
                foreach (var id in session.Members) if (id != LocalId) net.ClosePeer(id);
            if (lobby is { Hosting: false, OwnerId: not 0 }) net.ClosePeer(lobby.OwnerId);
        }
        lobby?.Leave(reason);
        session = null;
        signals.Clear();
        catches.Clear();
        names.Clear();
        scratch.Clear();
        scratch.AddRange(views.Keys);
        foreach (var id in scratch) RemoveView(id);
        charging = previous = false;
        confirm.Hide();
        pendingConfirm = null;
        lines.Clear();
        log.Text = prompt.Text = "";
        status.Text = reason;
        chat.Clear();
        chat.ReleaseFocus();
        browser?.Refresh();
    }

    public override void _ExitTree()
    {
        browser?.Dispose();
        lobby?.Dispose();
        platform?.Dispose();
        net?.Dispose();
        if (!offline) SteamBootstrap.Stop();
    }

    public override void _Process(double delta)
    {
        clock += delta;
        if (!offline)
        {
            SteamBootstrap.Tick();
            lobby?.Tick(delta);
            browser?.Tick(delta);
        }
        browserPanel.Visible = browser != null && session == null;
        playersPanel.Visible = session?.Client.Welcomed == true;
        if (session == null) return;
        smokeGuest?.Tick(delta);
        session.Tick(Math.Min(.1, delta));
        if (session.Failure is { } reason) { Leave(reason); return; }
        var c = session.Client;
        if (!c.Welcomed) return;
        var world = c.World;
        var now = DateTime.UtcNow;
        status.Text = $"Seat {c.Seat + 1} · {c.Others.Count + 1}/{ProtocolLimits.MaxPlayers} anglers · " +
            $"{world.SeasonAt(now)}{(world.SeasonOverride is null ? "" : " (debug)")}   {WorldState.FormatTime(world.TimeOfDayHours)}   {world.Weather}   {world.MoonAt(now)}" +
            (lobby?.Note is { } note ? " · " + note : "") +
            (c.Others.Count == 0 ? " · Waiting for friends" : "") + PingText(c);
        RefreshNames(delta);
        SyncPlayers(c);
        if (smokeGuest != null)
        {
            SmokeInput(c, ref smokeHostFirm);
            SmokeInput(smokeGuest.Client, ref smokeGuestFirm);
            if (catches[c.Id] > 0 && catches[smokeGuest.Client.Id] > 0
                && c.Others.ContainsKey(smokeGuest.Client.Id) && signals.ContainsKey(c.Id) && signals.ContainsKey(smokeGuest.Client.Id)
                && c.Seat == 0 && smokeGuest.Client.Seat == 1)
            {
                GD.Print("LAKE: PASS, both seats caught fish through GameHost");
                GetTree().Quit();
            }
            else if (clock > 120) { GD.PushError("Lake smoke timed out"); GetTree().Quit(1); }
        }
        else Controls(session, Math.Min(.1, delta));
    }

    /// <summary>Steam names can arrive late or change, so they are read again now and then.</summary>
    private void RefreshNames(double delta)
    {
        nameClock += delta;
        if (nameClock < 2) return;
        nameClock = 0;
        scratch.Clear();
        scratch.AddRange(names.Keys);
        foreach (var id in scratch) names[id] = Resolve(id);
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
        bool typing = chat.HasFocus() || code.HasFocus() || confirm.Visible;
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
        signals.TryGetValue(client.Id, out var clue);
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

    private static string Target(float x, double power)
    {
        var spots = WorldMap.SpotsAt(x, LakeBank.Z - (float)FishingSession.DistanceForPower(new FishingTuning(), power));
        return spots.Count == 0 ? "Open water" : string.Join(", ", spots);
    }

    /// <summary>Makes a body for each new player, moves everyone, and frees the bodies of players who are gone.</summary>
    private void SyncPlayers(GameClient c)
    {
        var bank = session!.Bank;
        Present(c.Id, c.Seat, session.X, c.Line);
        foreach (var (id, other) in c.Others) Present(id, bank.SeatAt(other.X), other.X, other.Line);
        scratch.Clear();
        foreach (var id in views.Keys) if (id != c.Id && !c.Others.ContainsKey(id)) scratch.Add(id);
        foreach (var id in scratch) DropView(id);
        if (rowsDirty) SortRows();
    }

    private void Present(ulong id, int seat, float x, LineView line)
    {
        if (!views.TryGetValue(id, out var view)) view = AddView(id);
        if (seat >= 0 && seat != view.Seat) SetSeat(id, view, seat);
        int count = catches[id];
        var name = Shown(id);
        bool hidden = id != LocalId && social.IsHidden(id);
        DrawRod(view, x - LakeBank.Center, line, name, count, hidden);
        UpdateRow(id, name, count);
    }

    private void SetSeat(ulong id, PlayerView view, int seat)
    {
        view.Seat = seat;
        var color = new Color(SeatColors[seat % SeatColors.Length]);
        foreach (var material in view.Tinted) material.AlbedoColor = color;
        if (rows.TryGetValue(id, out var row))
        {
            row.Seat = seat;
            row.Swatch.Color = color;
        }
        rowsDirty = true;
    }

    private PlayerView AddView(ulong id)
    {
        var view = new PlayerView { Body = new Node3D() };
        views[id] = view;
        AddChild(view.Body);
        var body = Shape(view.Body, new CapsuleMesh { Radius = .46f, Height = 1.65f }, new(0, .85f, 0), "ffffff");
        view.Tinted.Add((StandardMaterial3D)body.MaterialOverride);
        for (int side = -1; side <= 1; side += 2)
        {
            var ear = Shape(view.Body, new SphereMesh { Radius = .17f, Height = .34f }, new(.29f * side, 1.58f, 0), "ffffff");
            view.Tinted.Add((StandardMaterial3D)ear.MaterialOverride);
        }
        Shape(view.Body, new CylinderMesh { TopRadius = .03f, BottomRadius = .05f, Height = 1.6f }, new(.28f, 1.35f, -.55f), "734531").RotationDegrees = new(-40, 0, 0);
        view.Name = new Label3D
        {
            Position = new(0, 2.35f, 0),
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            PixelSize = .01f,
            NoDepthTest = true,
        };
        view.Body.AddChild(view.Name);
        view.Float = new Node3D { Visible = false };
        AddChild(view.Float);
        var bobber = Shape(view.Float, new SphereMesh { Radius = .23f, Height = .46f }, Vector3.Zero, "ffffff");
        view.Tinted.Add((StandardMaterial3D)bobber.MaterialOverride);
        view.Thread = new ImmediateMesh();
        view.ThreadNode = new MeshInstance3D { Mesh = view.Thread };
        AddChild(view.ThreadNode);
        AddRow(id);
        return view;
    }

    private void RemoveView(ulong id)
    {
        if (views.Remove(id, out var view))
        {
            view.Body.QueueFree();
            view.Float.QueueFree();
            view.ThreadNode.QueueFree();
        }
        if (rows.Remove(id, out var row))
        {
            playerRows.RemoveChild(row.Row);
            row.Row.QueueFree();
        }
        playersTitle.Text = $"Anglers {rows.Count}/{ProtocolLimits.MaxPlayers}";
    }

    private void DrawRod(PlayerView view, float x, LineView a, string name, int count, bool hidden)
    {
        var thread = view.Thread;
        thread.ClearSurfaces();
        view.Body.Position = new Vector3(x, 0, 0);
        var label = (name.Length > 12 ? name[..11] + "…" : name) + " · " + count;
        if (label != view.Label) view.Name.Text = view.Label = label;
        if (hidden != view.Hidden)
        {
            view.Hidden = hidden;
            view.Name.Modulate = hidden ? HiddenTint : Colors.White;
        }
        view.Float.Visible = a.State != FishingState.Idle;
        if (!view.Float.Visible) return;
        float z = (float)((a.LandZ - LakeBank.Z) * (a.State is FishingState.Reeling or FishingState.AutoReeling ? 1 - a.Progress : 1));
        view.Float.Position = new(a.LandX - LakeBank.Center, a.State == FishingState.Biting ? .45f : .12f, z);
        thread.SurfaceBegin(Godot.Mesh.PrimitiveType.Lines);
        thread.SurfaceAddVertex(new(x + .28f, 1.9f, -1));
        thread.SurfaceAddVertex(view.Float.Position);
        thread.SurfaceEnd();
    }

    private void AddRow(ulong id)
    {
        var row = new PlayerRow
        {
            Row = new HBoxContainer(),
            Swatch = new ColorRect { CustomMinimumSize = new Vector2(12, 12), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter },
            Name = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(150, 0), TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis },
            Catches = new Label { HorizontalAlignment = HorizontalAlignment.Right, CustomMinimumSize = new Vector2(34, 0) },
            Actions = new HBoxContainer(),
            HostActions = new HBoxContainer { Visible = false },
        };
        row.Row.AddChild(row.Swatch);
        row.Row.AddChild(row.Name);
        row.Row.AddChild(row.Catches);
        row.Row.AddChild(row.Actions);
        row.Row.AddChild(row.HostActions);
        playerRows.AddChild(row.Row);
        rows[id] = row;
        playersTitle.Text = $"Anglers {rows.Count}/{ProtocolLimits.MaxPlayers}";
        OnPlayerRowAdded(id, row.Actions);
    }

    /// <summary>
    /// Per-player buttons for every angler but yourself: Mute, Block, Report and Vote for everyone, and Kick and Ban
    /// in HostActions, which shows only while this player is the host. Blocks and mutes are local; Report opens the
    /// player's Steam profile; nothing but a vote or a host kick is ever sent to the host.
    /// </summary>
    protected virtual void OnPlayerRowAdded(ulong id, HBoxContainer actions)
    {
        if (id == LocalId || !rows.TryGetValue(id, out var row)) return;
        row.Mute = ActionButton(actions, "Mute", "Hide this player's chat until you quit");
        row.Block = ActionButton(actions, "Block", "Hide this player everywhere, permanently");
        var report = ActionButton(actions, "Report", "Open their Steam profile to report them");
        var vote = ActionButton(actions, "Vote", "Vote to remove this player; more than half of the others must agree");
        var kick = ActionButton(row.HostActions, "Kick", "Remove this player. They can rejoin");
        var ban = ActionButton(row.HostActions, "Ban", "Remove this player for good");

        row.Mute.Pressed += () =>
        {
            if (social.IsMuted(id)) social.Unmute(id);
            else social.Mute(id);
        };
        row.Block.Pressed += () =>
        {
            if (social.IsBlocked(id)) { social.Unblock(id); return; }
            Ask("Block player", $"Block {NameFor(id)}? You won't see their chat or name in any lake until you unblock them.",
                "Block", () =>
                {
                    social.Block(id);
                    if (social.SaveFailed) Notice("Couldn't save your block list; it applies until you quit");
                });
        };
        report.Pressed += () => platform?.OpenProfile(id);
        vote.Pressed += () =>
        {
            session?.Client.VoteKick(id);
            Notice($"You voted to remove {Shown(id)}");
        };
        kick.Pressed += () => Ask("Kick player", $"Remove {Shown(id)} from this lake? They can rejoin.", "Kick",
            () => RemovePlayer(id, ban: false));
        ban.Pressed += () => Ask("Ban player", $"Ban {Shown(id)}? They can't rejoin this lake.", "Ban",
            () => RemovePlayer(id, ban: true));
    }

    private static Button ActionButton(Container parent, string text, string tooltip)
    {
        // Focus stays off so a click never takes Space (cast) away from the lake.
        var button = new Button { Text = text, TooltipText = tooltip, FocusMode = Control.FocusModeEnum.None };
        button.AddThemeFontSizeOverride(ThemeFontSizeName, 12);
        parent.AddChild(button);
        return button;
    }

    private static readonly StringName ThemeFontSizeName = "font_size";

    private void RemovePlayer(ulong id, bool ban)
    {
        var name = Shown(id);
        if (session?.Kick(id, HostRemovedReason, ban) == true) Notice($"{(ban ? "Banned" : "Removed")} {name}");
    }

    private void UpdateRow(ulong id, string name, int count)
    {
        if (!rows.TryGetValue(id, out var row)) return;
        bool muted = id != LocalId && social.IsMuted(id), blocked = id != LocalId && social.IsBlocked(id);
        // A blocked player's name is already the placeholder; Unblock on the row brings the real one back.
        var text = name + (id == LocalId ? " (you)" : blocked ? "" : muted ? " (muted)" : "");
        if (text != row.Text)
        {
            row.Text = text;
            row.Name.Text = text;
        }
        if (muted != row.Muted || blocked != row.Blocked)
        {
            row.Muted = muted;
            row.Blocked = blocked;
            // Grey the player, not the buttons: Unmute and Unblock must stay easy to read.
            var tint = muted || blocked ? HiddenTint : Colors.White;
            row.Swatch.Modulate = row.Name.Modulate = row.Catches.Modulate = tint;
            if (row.Mute != null) row.Mute.Text = muted ? "Unmute" : "Mute";
            if (row.Block != null) row.Block.Text = blocked ? "Unblock" : "Block";
        }
        row.HostActions.Visible = session?.Hosting == true && id != LocalId;
        if (count == row.Count) return;
        row.Count = count;
        row.Catches.Text = count.ToString();
    }

    /// <summary>Rows follow seat order, never Steam's member order.</summary>
    private void SortRows()
    {
        rowsDirty = false;
        scratch.Clear();
        scratch.AddRange(rows.Keys);
        scratch.Sort((a, b) =>
        {
            int bySeat = rows[a].Seat.CompareTo(rows[b].Seat);
            return bySeat != 0 ? bySeat : a.CompareTo(b);
        });
        for (int i = 0; i < scratch.Count; i++) playerRows.MoveChild(rows[scratch[i]].Row, i);
    }

    private static MeshInstance3D Shape(Node parent, Godot.Mesh mesh, Vector3 pos, string color)
    {
        var obj = new MeshInstance3D { Mesh = mesh, Position = pos, MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(color) } };
        parent.AddChild(obj);
        return obj;
    }

    private void BuildLake()
    {
        // Twelve lanes span 28 m of bank, so the camera is set by width: every lane stays in view at any aspect ratio.
        var camera = new Camera3D { Position = new(0, 14, 17), Current = true, Fov = 71, KeepAspect = Camera3D.KeepAspectEnum.Width };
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
    }
}
