using System.Collections.Generic;
using System.Linq;
using FishingGame.Core.Net;
using FishingGame.Net;
using Godot;
using Steamworks;

namespace FishingGame.Spike;

/// <summary>
/// One-day Steam SDK spike (docs/steam-spike.md). Answers five questions, each logged as PASS or FAIL:
/// can we start Steam from C#, create a public lobby, find it through the game-key filter, send P2P messages
/// through the real protocol gate, and survive the host leaving (ownership handoff plus bans kept in metadata).
/// Run it on two PCs with two Steam accounts.
/// </summary>
public partial class SteamSpike : Control
{
    private const int MaxMembers = 8;
    private const ulong FakeBannedId = 76561197960265729; // proves the ban list survives handoff

    private RichTextLabel _log = null!;
    private readonly HashSet<string> _passed = [];

    private CallResult<LobbyCreated_t>? _lobbyCreated;
    private CallResult<LobbyMatchList_t>? _lobbyList;
    private CallResult<LobbyEnter_t>? _lobbyJoined;
    private Callback<LobbyChatUpdate_t>? _chatUpdate;
    private Callback<LobbyDataUpdate_t>? _dataUpdate;

    private SteamTransport? _transport;
    private HostMessageGate _gate = new();
    private readonly List<ReceivedPacket> _inbox = [];
    private readonly List<CSteamID> _found = [];

    private CSteamID _lobby = CSteamID.Nil;
    private bool _isHost;
    private double _clock;

    public override void _Ready()
    {
        BuildUi();
        if (!SteamBootstrap.Start(out var message))
        {
            Fail("Steam init", message);
            return;
        }
        Pass("Steam init", $"signed in as {SteamFriends.GetPersonaName()} ({SteamUser.GetSteamID().m_SteamID}), app {SteamUtils.GetAppID()}");

        _lobbyCreated = CallResult<LobbyCreated_t>.Create(OnLobbyCreated);
        _lobbyList = CallResult<LobbyMatchList_t>.Create(OnLobbyList);
        _lobbyJoined = CallResult<LobbyEnter_t>.Create(OnLobbyEntered);
        _chatUpdate = Callback<LobbyChatUpdate_t>.Create(OnLobbyChatUpdate);
        _dataUpdate = Callback<LobbyDataUpdate_t>.Create(OnLobbyDataUpdate);
        _transport = new SteamTransport(IsLobbyMember);
    }

    public override void _Process(double delta)
    {
        _clock += delta;
        SteamBootstrap.Tick();
        if (_transport is null || !_lobby.IsValid()) return;

        _inbox.Clear();
        _transport.Receive(_inbox);
        foreach (var packet in _inbox)
        {
            if (_isHost) HandleAsHost(packet);
            else HandleAsClient(packet);
        }
    }

    public override void _ExitTree()
    {
        if (_lobby.IsValid()) SteamMatchmaking.LeaveLobby(_lobby);
        _transport?.Dispose();
        SteamBootstrap.Stop();
    }

    // ---- Lobby: create, find, join, leave ----

    private void HostLobby()
    {
        if (!SteamReady()) return;
        Log("Creating public lobby...");
        _lobbyCreated!.Set(SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypePublic, MaxMembers));
    }

    private void OnLobbyCreated(LobbyCreated_t result, bool ioFailure)
    {
        if (ioFailure || result.m_eResult != EResult.k_EResultOK)
        {
            Fail("Create lobby", $"{result.m_eResult}, io failure {ioFailure}");
            return;
        }
        _lobby = new CSteamID(result.m_ulSteamIDLobby);
        SteamMatchmaking.SetLobbyData(_lobby, LobbyMetadata.GameKey, LobbyMetadata.GameValue);
        SteamMatchmaking.SetLobbyData(_lobby, LobbyMetadata.Name, $"{SteamFriends.GetPersonaName()}'s spike");
        SteamMatchmaking.SetLobbyData(_lobby, LobbyMetadata.Bans, LobbyMetadata.EncodeBans([FakeBannedId]));
        BecomeHost("created the lobby");
        Pass("Create lobby", $"lobby {_lobby.m_SteamID}, tagged {LobbyMetadata.GameKey}={LobbyMetadata.GameValue}");
    }

    private void FindLobbies()
    {
        if (!SteamReady()) return;
        Log("Searching for lobbies with our game key (worldwide)...");
        SteamMatchmaking.AddRequestLobbyListStringFilter(LobbyMetadata.GameKey, LobbyMetadata.GameValue, ELobbyComparison.k_ELobbyComparisonEqual);
        SteamMatchmaking.AddRequestLobbyListDistanceFilter(ELobbyDistanceFilter.k_ELobbyDistanceFilterWorldwide);
        _lobbyList!.Set(SteamMatchmaking.RequestLobbyList());
    }

    private void OnLobbyList(LobbyMatchList_t result, bool ioFailure)
    {
        _found.Clear();
        if (ioFailure) { Fail("Find lobby", "io failure"); return; }

        int foreign = 0;
        for (int i = 0; i < result.m_nLobbiesMatching; i++)
        {
            var id = SteamMatchmaking.GetLobbyByIndex(i);
            if (SteamMatchmaking.GetLobbyData(id, LobbyMetadata.GameKey) != LobbyMetadata.GameValue) { foreign++; continue; }
            _found.Add(id);
            Log($"  [{_found.Count - 1}] {SteamMatchmaking.GetLobbyData(id, LobbyMetadata.Name)} - {SteamMatchmaking.GetNumLobbyMembers(id)}/{MaxMembers}");
        }

        if (foreign > 0) Fail("Lobby filter", $"{foreign} lobbies without our game key got through the filter");
        if (_found.Count > 0) Pass("Find lobby", $"{_found.Count} lobby(s) with our key; press Join first");
        else Log("No lobbies found. Is the other PC hosting? Lobby search can take a few seconds to see a new lobby.");
    }

    private void JoinFirst()
    {
        if (!SteamReady()) return;
        if (_found.Count == 0) { Log("Find lobbies first."); return; }
        Log($"Joining {_found[0].m_SteamID}...");
        _lobbyJoined!.Set(SteamMatchmaking.JoinLobby(_found[0]));
    }

    private void OnLobbyEntered(LobbyEnter_t result, bool ioFailure)
    {
        if (ioFailure || result.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
        {
            Fail("Join lobby", $"response {result.m_EChatRoomEnterResponse}, io failure {ioFailure}");
            return;
        }
        _lobby = new CSteamID(result.m_ulSteamIDLobby);
        var owner = SteamMatchmaking.GetLobbyOwner(_lobby);
        Pass("Join lobby", $"{SteamMatchmaking.GetNumLobbyMembers(_lobby)} members, owner {SteamFriends.GetFriendPersonaName(owner)}");

        if (owner == SteamUser.GetSteamID()) { BecomeHost("joined as owner"); return; }
        _isHost = false;
        SendToHost(new Hello(ProtocolLimits.ProtocolVersion, "spike", 0, 1));
        SendToHost(new ChatMessage("hello from the spike"));
        Log("Sent Hello and a chat message to the host.");
    }

    private void LeaveLobby()
    {
        if (!_lobby.IsValid()) { Log("Not in a lobby."); return; }
        SteamMatchmaking.LeaveLobby(_lobby);
        Log($"Left lobby {_lobby.m_SteamID}. If you were host, the other PC should now log a HANDOFF.");
        _lobby = CSteamID.Nil;
        _isHost = false;
    }

    // ---- Membership and handoff ----

    private void OnLobbyChatUpdate(LobbyChatUpdate_t update)
    {
        if (update.m_ulSteamIDLobby != _lobby.m_SteamID) return;
        var who = new CSteamID(update.m_ulSteamIDUserChanged);
        var change = (EChatMemberStateChange)update.m_rgfChatMemberStateChange;
        Log($"Member {SteamFriends.GetFriendPersonaName(who)}: {change}");

        if (_isHost)
        {
            if ((change & EChatMemberStateChange.k_EChatMemberStateChangeEntered) != 0) _gate.AddMember(who.m_SteamID);
            else _gate.RemoveMember(who.m_SteamID);
        }

        CheckForHandoff();
    }

    private void OnLobbyDataUpdate(LobbyDataUpdate_t update)
    {
        if (update.m_ulSteamIDLobby == _lobby.m_SteamID) CheckForHandoff();
    }

    private void CheckForHandoff()
    {
        if (_isHost || !_lobby.IsValid() || SteamMatchmaking.GetLobbyOwner(_lobby) != SteamUser.GetSteamID()) return;

        BecomeHost("HANDOFF: Steam made me the lobby owner");
        var bans = LobbyMetadata.DecodeBans(SteamMatchmaking.GetLobbyData(_lobby, LobbyMetadata.Bans));
        if (bans.Contains(FakeBannedId)) Pass("Host handoff", $"I own the lobby now, and the ban list survived ({bans.Count} ban)");
        else Fail("Host handoff", "I own the lobby, but the ban list was lost from metadata");
    }

    private void BecomeHost(string why)
    {
        _isHost = true;
        _gate = new HostMessageGate();
        _gate.LoadBans(LobbyMetadata.DecodeBans(SteamMatchmaking.GetLobbyData(_lobby, LobbyMetadata.Bans)));
        foreach (var member in Members()) if (member != SteamUser.GetSteamID()) _gate.AddMember(member.m_SteamID);
        Log($"I am the host now ({why}).");
    }

    // ---- Messages ----

    private void HandleAsHost(ReceivedPacket packet)
    {
        var result = _gate.Accept(packet.From, packet.Data, _clock);
        string who = SteamFriends.GetFriendPersonaName(new CSteamID(packet.From));
        switch (result.Verdict)
        {
            case GateVerdict.Accepted when result.Message is Hello hello:
                _gate.MarkGreeted(packet.From, 0); // the spike sends no session ids
                Pass("P2P to host", $"Hello from {who}, protocol v{hello.ProtocolVersion}");
                break;
            case GateVerdict.Accepted when result.Message is ChatMessage chat:
                Log($"{who}: {chat.Text}");
                _transport!.Send(packet.From, MessageCodec.Encode(new ChatMessage($"host echo: {chat.Text}")), Delivery.Reliable);
                break;
            case GateVerdict.Accepted:
                Log($"{who}: {result.Message!.Type}");
                break;
            case GateVerdict.Dropped:
                Log($"Dropped from {who}: {result.Reason} {result.Detail}");
                break;
            case GateVerdict.Kick:
                Log($"Would kick {who}: {result.Detail}");
                break;
        }
    }

    private void HandleAsClient(ReceivedPacket packet)
    {
        if (packet.From != SteamMatchmaking.GetLobbyOwner(_lobby).m_SteamID) return;
        if (MessageCodec.TryDecode(packet.Data, out var message, out _) && message is ChatMessage chat)
            Pass("P2P from host", chat.Text);
    }

    private void SendPing()
    {
        if (!_lobby.IsValid() || _isHost) { Log("Join someone else's lobby first."); return; }
        SendToHost(new ChatMessage($"ping at {Time.GetTimeStringFromSystem()}"));
    }

    private void SendGarbage()
    {
        if (!_lobby.IsValid() || _isHost) { Log("Join someone else's lobby first."); return; }
        for (int i = 0; i < ProtocolLimits.StrikesBeforeKick; i++)
            _transport!.Send(SteamMatchmaking.GetLobbyOwner(_lobby).m_SteamID, [250, 1, 2, 3], Delivery.Reliable);
        Log($"Sent {ProtocolLimits.StrikesBeforeKick} malformed packets; the host should log drops, then 'Would kick'.");
    }

    private void SendToHost(IClientMessage message) =>
        _transport!.Send(SteamMatchmaking.GetLobbyOwner(_lobby).m_SteamID, MessageCodec.Encode(message), Delivery.Reliable);

    private bool IsLobbyMember(ulong steamId) => _lobby.IsValid() && Members().Any(m => m.m_SteamID == steamId);

    private IEnumerable<CSteamID> Members()
    {
        int n = SteamMatchmaking.GetNumLobbyMembers(_lobby);
        for (int i = 0; i < n; i++) yield return SteamMatchmaking.GetLobbyMemberByIndex(_lobby, i);
    }

    // ---- UI and log ----

    private bool SteamReady()
    {
        if (SteamBootstrap.Running) return true;
        Log("Steam is not running; see the first log line.");
        return false;
    }

    private void BuildUi()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        var root = new VBoxContainer();
        root.SetAnchorsPreset(LayoutPreset.FullRect);
        root.AddThemeConstantOverride("separation", 8);
        AddChild(root);

        var buttons = new HBoxContainer();
        root.AddChild(buttons);
        void Button(string text, System.Action action)
        {
            var b = new Button { Text = text };
            b.Pressed += action;
            buttons.AddChild(b);
        }
        Button("Host lobby", HostLobby);
        Button("Find lobbies", FindLobbies);
        Button("Join first", JoinFirst);
        Button("Send ping", SendPing);
        Button("Send garbage", SendGarbage);
        Button("Leave lobby", LeaveLobby);
        Button("Summary", Summary);

        _log = new RichTextLabel { BbcodeEnabled = true, ScrollFollowing = true, SelectionEnabled = true, SizeFlagsVertical = SizeFlags.ExpandFill };
        root.AddChild(_log);
        Log("Steam spike. Steps: PC A 'Host lobby'. PC B 'Find lobbies', then 'Join first'. Then PC A 'Leave lobby' to test handoff.");
    }

    private void Summary()
    {
        string[] checks = ["Steam init", "Create lobby", "Find lobby", "Join lobby", "P2P to host", "P2P from host", "Host handoff"];
        Log("---- Summary (this PC) ----");
        foreach (var c in checks) Log(_passed.Contains(c) ? $"[color=green]PASS[/color] {c}" : $"[color=gray]not yet[/color] {c}");
    }

    private void Pass(string check, string detail)
    {
        _passed.Add(check);
        Log($"[color=green]PASS[/color] {check}: {detail}");
    }

    private void Fail(string check, string detail) => Log($"[color=red]FAIL[/color] {check}: {detail}");

    private void Log(string line)
    {
        _log.AppendText($"[{Time.GetTimeStringFromSystem()}] {line}\n");
        GD.Print(line);
    }
}
