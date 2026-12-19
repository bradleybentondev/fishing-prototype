namespace FishingGame.Core.Net;

/// <summary>Why a lobby create request ended.</summary>
public enum LobbyCreateResult { Success, Timeout, NoConnection, AccessDenied, Failed }

/// <summary>How the platform answered a lobby join request.</summary>
public enum LobbyEnterResponse
{
    Success,
    DoesNotExist,
    NotAllowed,
    Full,
    Error,
    Banned,
    Limited,
    Blocked,
    RateLimited,
}

/// <summary>What happened to a lobby member.</summary>
public enum MemberChange { Joined, Left, Disconnected, Kicked, Banned }

/// <summary>
/// The thin surface the game needs from a lobby service such as Steam matchmaking.
/// Methods take the lobby ID so a late answer for an abandoned lobby can still be cleaned up.
/// </summary>
public interface ILobbyPlatform
{
    ulong LocalId { get; }

    /// <summary>True when the ID has the shape of a lobby on this platform.</summary>
    bool IsLobbyId(ulong id);

    /// <summary>The local player's region tag for listings (a country code on Steam), or empty when unknown.</summary>
    string LocalRegion { get; }

    /// <summary>Starts creating a lobby; the answer arrives through CreateCompleted.</summary>
    void CreateLobby(int maxMembers, LobbyVisibility visibility);

    /// <summary>Changes who can find a lobby this player owns. Private lobbies are never listed.</summary>
    void SetVisibility(ulong lobbyId, LobbyVisibility visibility);

    /// <summary>The member cap the lobby was created with, or 0 when unknown.</summary>
    int MemberLimitOf(ulong lobbyId);

    /// <summary>
    /// Starts a lobby search; the answer arrives once through LobbyListReceived. Lobby data may still be loading for
    /// some of the IDs, and LobbyUpdated fires when it lands.
    /// </summary>
    void RequestLobbyList(LobbyQuery query);

    /// <summary>Starts joining a lobby; the answer arrives through EnterCompleted.</summary>
    void JoinLobby(ulong lobbyId);

    void LeaveLobby(ulong lobbyId);

    /// <summary>The current owner, or 0 when the lobby is unknown or gone.</summary>
    ulong OwnerOf(ulong lobbyId);

    /// <summary>Every current member, the local player included.</summary>
    IReadOnlyList<ulong> MembersOf(ulong lobbyId);

    string? GetData(ulong lobbyId, string key);
    void SetData(ulong lobbyId, string key, string value);
    string NameOf(ulong id);

    /// <summary>Opens that player's profile (the Steam overlay), where they can be reported. Nothing is sent to the host.</summary>
    void OpenProfile(ulong id);

    event Action<LobbyCreateResult, ulong>? CreateCompleted;
    event Action<ulong, LobbyEnterResponse>? EnterCompleted;

    /// <summary>Lobby ID, the member concerned, and what happened to them.</summary>
    event Action<ulong, ulong, MemberChange>? MemberChanged;

    /// <summary>Lobby data or ownership may have changed.</summary>
    event Action<ulong>? LobbyUpdated;

    /// <summary>The lobby IDs one RequestLobbyList found (possibly none).</summary>
    event Action<IReadOnlyList<ulong>>? LobbyListReceived;
}
