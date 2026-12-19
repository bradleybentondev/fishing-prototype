using System;
using System.Collections.Generic;
using FishingGame.Core.Net;
using Steamworks;

namespace FishingGame.Net;

/// <summary>
/// ILobbyPlatform over Steam matchmaking. Lobbies are friends-only. Call SteamBootstrap.Start first and
/// pump callbacks with SteamBootstrap.Tick; Dispose before SteamBootstrap.Stop.
/// </summary>
public sealed class SteamLobbyPlatform : ILobbyPlatform, IDisposable
{
    private readonly CallResult<LobbyCreated_t> _created;
    private readonly CallResult<LobbyEnter_t> _entered;
    private readonly Callback<LobbyChatUpdate_t> _chatUpdate;
    private readonly Callback<LobbyDataUpdate_t> _dataUpdate;

    public SteamLobbyPlatform()
    {
        _created = CallResult<LobbyCreated_t>.Create(OnCreated);
        _entered = CallResult<LobbyEnter_t>.Create(OnEntered);
        _chatUpdate = Callback<LobbyChatUpdate_t>.Create(OnChatUpdate);
        _dataUpdate = Callback<LobbyDataUpdate_t>.Create(OnDataUpdate);
    }

    public event Action<LobbyCreateResult, ulong>? CreateCompleted;
    public event Action<ulong, LobbyEnterResponse>? EnterCompleted;
    public event Action<ulong, ulong, MemberChange>? MemberChanged;
    public event Action<ulong>? LobbyUpdated;

    public ulong LocalId => SteamUser.GetSteamID().m_SteamID;

    public bool IsLobbyId(ulong id) => new CSteamID(id).IsLobby();

    public void CreateLobby(int maxMembers) =>
        _created.Set(SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, maxMembers));

    public void JoinLobby(ulong lobbyId) => _entered.Set(SteamMatchmaking.JoinLobby(new CSteamID(lobbyId)));

    public void LeaveLobby(ulong lobbyId) => SteamMatchmaking.LeaveLobby(new CSteamID(lobbyId));

    public ulong OwnerOf(ulong lobbyId) => SteamMatchmaking.GetLobbyOwner(new CSteamID(lobbyId)).m_SteamID;

    public IReadOnlyList<ulong> MembersOf(ulong lobbyId)
    {
        var lobby = new CSteamID(lobbyId);
        int count = SteamMatchmaking.GetNumLobbyMembers(lobby);
        var members = new List<ulong>(count);
        for (int i = 0; i < count; i++) members.Add(SteamMatchmaking.GetLobbyMemberByIndex(lobby, i).m_SteamID);
        return members;
    }

    public string? GetData(ulong lobbyId, string key)
    {
        var value = SteamMatchmaking.GetLobbyData(new CSteamID(lobbyId), key);
        return string.IsNullOrEmpty(value) ? null : value;
    }

    public void SetData(ulong lobbyId, string key, string value) =>
        SteamMatchmaking.SetLobbyData(new CSteamID(lobbyId), key, value);

    public string NameOf(ulong id) => SteamFriends.GetFriendPersonaName(new CSteamID(id));

    private void OnCreated(LobbyCreated_t result, bool ioFailure)
    {
        if (ioFailure) { CreateCompleted?.Invoke(LobbyCreateResult.NoConnection, 0); return; }
        var outcome = result.m_eResult switch
        {
            EResult.k_EResultOK => LobbyCreateResult.Success,
            EResult.k_EResultTimeout => LobbyCreateResult.Timeout,
            EResult.k_EResultNoConnection => LobbyCreateResult.NoConnection,
            EResult.k_EResultAccessDenied or EResult.k_EResultLimitExceeded => LobbyCreateResult.AccessDenied,
            _ => LobbyCreateResult.Failed,
        };
        CreateCompleted?.Invoke(outcome, outcome == LobbyCreateResult.Success ? result.m_ulSteamIDLobby : 0);
    }

    private void OnEntered(LobbyEnter_t result, bool ioFailure)
    {
        var response = ioFailure ? LobbyEnterResponse.Error : result.m_EChatRoomEnterResponse switch
        {
            1 => LobbyEnterResponse.Success,
            2 => LobbyEnterResponse.DoesNotExist,
            3 => LobbyEnterResponse.NotAllowed,
            4 => LobbyEnterResponse.Full,
            6 => LobbyEnterResponse.Banned,
            7 => LobbyEnterResponse.Limited,
            9 or 10 or 11 => LobbyEnterResponse.Blocked,
            12 => LobbyEnterResponse.RateLimited,
            _ => LobbyEnterResponse.Error,
        };
        EnterCompleted?.Invoke(result.m_ulSteamIDLobby, response);
    }

    private void OnChatUpdate(LobbyChatUpdate_t update)
    {
        var flags = (EChatMemberStateChange)update.m_rgfChatMemberStateChange;
        var change = flags.HasFlag(EChatMemberStateChange.k_EChatMemberStateChangeEntered) ? MemberChange.Joined
            : flags.HasFlag(EChatMemberStateChange.k_EChatMemberStateChangeBanned) ? MemberChange.Banned
            : flags.HasFlag(EChatMemberStateChange.k_EChatMemberStateChangeKicked) ? MemberChange.Kicked
            : flags.HasFlag(EChatMemberStateChange.k_EChatMemberStateChangeDisconnected) ? MemberChange.Disconnected
            : MemberChange.Left;
        MemberChanged?.Invoke(update.m_ulSteamIDLobby, update.m_ulSteamIDUserChanged, change);
    }

    private void OnDataUpdate(LobbyDataUpdate_t update) => LobbyUpdated?.Invoke(update.m_ulSteamIDLobby);

    public void Dispose()
    {
        _created.Dispose();
        _entered.Dispose();
        _chatUpdate.Dispose();
        _dataUpdate.Dispose();
    }
}
