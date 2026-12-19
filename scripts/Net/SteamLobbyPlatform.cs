using System;
using System.Collections.Generic;
using FishingGame.Core.Net;
using Steamworks;

namespace FishingGame.Net;

/// <summary>
/// ILobbyPlatform over Steam matchmaking. Lobbies are friends-only unless the game opens public rooms
/// (LobbyDiscovery.PublicRoomsEnabled); private lobbies are never listed. Friends' lobbies are found through
/// each friend's current game, public ones through a filtered lobby search. Call SteamBootstrap.Start first and
/// pump callbacks with SteamBootstrap.Tick; Dispose before SteamBootstrap.Stop.
/// </summary>
public sealed class SteamLobbyPlatform : ILobbyPlatform, IDisposable
{
    private readonly CallResult<LobbyCreated_t> _created;
    private readonly CallResult<LobbyEnter_t> _entered;
    private readonly CallResult<LobbyMatchList_t> _listed;
    private List<ulong> _friendLobbies = [];
    private readonly Callback<LobbyChatUpdate_t> _chatUpdate;
    private readonly Callback<LobbyDataUpdate_t> _dataUpdate;

    public SteamLobbyPlatform()
    {
        _created = CallResult<LobbyCreated_t>.Create(OnCreated);
        _entered = CallResult<LobbyEnter_t>.Create(OnEntered);
        _listed = CallResult<LobbyMatchList_t>.Create(OnListed);
        _chatUpdate = Callback<LobbyChatUpdate_t>.Create(OnChatUpdate);
        _dataUpdate = Callback<LobbyDataUpdate_t>.Create(OnDataUpdate);
    }

    public event Action<LobbyCreateResult, ulong>? CreateCompleted;
    public event Action<ulong, LobbyEnterResponse>? EnterCompleted;
    public event Action<ulong, ulong, MemberChange>? MemberChanged;
    public event Action<ulong>? LobbyUpdated;
    public event Action<IReadOnlyList<ulong>>? LobbyListReceived;

    public ulong LocalId => SteamUser.GetSteamID().m_SteamID;

    public bool IsLobbyId(ulong id) => new CSteamID(id).IsLobby();

    /// <summary>Two-letter country code from Steam's IP lookup, upper case. Empty when Steam can't tell.</summary>
    public string LocalRegion => SteamUtils.GetIPCountry() ?? "";

    public void CreateLobby(int maxMembers, LobbyVisibility visibility) =>
        _created.Set(SteamMatchmaking.CreateLobby(TypeOf(visibility), maxMembers));

    public void SetVisibility(ulong lobbyId, LobbyVisibility visibility) =>
        SteamMatchmaking.SetLobbyType(new CSteamID(lobbyId), TypeOf(visibility));

    public int MemberLimitOf(ulong lobbyId) => SteamMatchmaking.GetLobbyMemberLimit(new CSteamID(lobbyId));

    // Public is refused here too, so a caller that skips the lifecycle still can't open a public room early.
    private static ELobbyType TypeOf(LobbyVisibility visibility) => LobbyDiscovery.Effective(visibility, LobbyDiscovery.PublicRoomsEnabled) switch
    {
        LobbyVisibility.Public => ELobbyType.k_ELobbyTypePublic,
        LobbyVisibility.Private => ELobbyType.k_ELobbyTypePrivate,
        _ => ELobbyType.k_ELobbyTypeFriendsOnly,
    };

    /// <summary>
    /// Friends-only lobbies don't appear in Steam's lobby search, so friends who are in a lobby of this game are read
    /// from their game info. Public lobbies (only when asked for) go through a filtered search and the answer is merged.
    /// </summary>
    public void RequestLobbyList(LobbyQuery query)
    {
        _friendLobbies = query.IncludeFriends ? FriendLobbies() : [];
        if (!query.IncludePublic)
        {
            LobbyListReceived?.Invoke(_friendLobbies);
            return;
        }
        SteamMatchmaking.AddRequestLobbyListStringFilter(LobbyMetadata.GameKey, query.Game, ELobbyComparison.k_ELobbyComparisonEqual);
        SteamMatchmaking.AddRequestLobbyListStringFilter(LobbyMetadata.Visibility, LobbyDiscovery.Encode(LobbyVisibility.Public), ELobbyComparison.k_ELobbyComparisonEqual);
        if (!string.IsNullOrEmpty(query.Region))
            SteamMatchmaking.AddRequestLobbyListStringFilter(LobbyMetadata.Region, LobbyDiscovery.CleanRegion(query.Region), ELobbyComparison.k_ELobbyComparisonEqual);
        if (query.RequireSpace) SteamMatchmaking.AddRequestLobbyListFilterSlotsAvailable(1);
        SteamMatchmaking.AddRequestLobbyListDistanceFilter(string.IsNullOrEmpty(query.Region)
            ? ELobbyDistanceFilter.k_ELobbyDistanceFilterFar
            : ELobbyDistanceFilter.k_ELobbyDistanceFilterWorldwide);
        SteamMatchmaking.AddRequestLobbyListResultCountFilter(LobbyDiscovery.MaxResults);
        _listed.Set(SteamMatchmaking.RequestLobbyList());
    }

    private static List<ulong> FriendLobbies()
    {
        var found = new List<ulong>();
        var app = SteamUtils.GetAppID();
        int friends = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
        for (int i = 0; i < friends; i++)
        {
            var friend = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
            if (!SteamFriends.GetFriendGamePlayed(friend, out FriendGameInfo_t info)) continue;
            if (info.m_gameID.AppID() != app || !info.m_steamIDLobby.IsValid() || !info.m_steamIDLobby.IsLobby()) continue;
            found.Add(info.m_steamIDLobby.m_SteamID);
            // Metadata of a lobby we haven't entered loads asynchronously; LobbyUpdated fires when it is ready.
            SteamMatchmaking.RequestLobbyData(info.m_steamIDLobby);
        }
        return found;
    }

    private void OnListed(LobbyMatchList_t result, bool ioFailure)
    {
        var ids = new List<ulong>(_friendLobbies);
        if (!ioFailure)
        {
            for (int i = 0; i < result.m_nLobbiesMatching; i++)
            {
                var id = SteamMatchmaking.GetLobbyByIndex(i).m_SteamID;
                if (!ids.Contains(id)) ids.Add(id);
            }
        }
        LobbyListReceived?.Invoke(ids);
    }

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

    public void OpenProfile(ulong id) => SteamFriends.ActivateGameOverlayToUser("steamid", new CSteamID(id));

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
        _listed.Dispose();
        _chatUpdate.Dispose();
        _dataUpdate.Dispose();
    }
}
