namespace FishingGame.Core.Net;

/// <summary>
/// Create, join, membership and cleanup for one lobby at a time, independent of the engine and of Steam.
/// Tick it every frame with the elapsed time. Failures carry a readable reason and leave the object ready to retry.
/// Membership is a set of any size, so rooms are not limited to two players.
/// </summary>
public sealed class LobbyLifecycle : IDisposable
{
    public const double DefaultTimeoutSeconds = 15;

    private readonly ILobbyPlatform _platform;
    private readonly string _expectedGame;
    private readonly List<ulong> _members = [];
    private readonly Dictionary<ulong, MemberChange> _hints = [];
    private double _age;
    private ulong _joining;
    private ulong _ownerAtEntry;

    public LobbyLifecycle(ILobbyPlatform platform, string expectedGame)
    {
        _platform = platform;
        _expectedGame = expectedGame;
        _platform.CreateCompleted += OnCreateCompleted;
        _platform.EnterCompleted += OnEnterCompleted;
        _platform.MemberChanged += OnMemberChanged;
        _platform.LobbyUpdated += OnLobbyUpdated;
    }

    public LobbyState State { get; private set; }
    public ulong LobbyId { get; private set; }
    public ulong OwnerId { get; private set; }
    public bool Hosting { get; private set; }

    /// <summary>The latest status message, whether the lobby failed, ended or was left.</summary>
    public string? Reason { get; private set; }

    /// <summary>Seconds a create or join may wait for the platform before it fails.</summary>
    public double TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;

    public bool IsBusy => State is LobbyState.Creating or LobbyState.Joining;
    public bool InLobby => State == LobbyState.InLobby;

    /// <summary>Every member in the lobby, the local player included, in the order they were seen.</summary>
    public IReadOnlyList<ulong> Members => _members;

    /// <summary>Raised once the lobby is ready. The ID and whether this player hosts it.</summary>
    public event Action<ulong, bool>? Entered;

    public event Action<ulong>? MemberJoined;
    public event Action<ulong, MemberChange>? MemberLeft;

    /// <summary>The owner left a lobby this player had joined. The lobby is already cleaned up.</summary>
    public event Action<string>? HostLeft;

    /// <summary>Create, join or membership failed. The lobby is already cleaned up and a retry is allowed.</summary>
    public event Action<string>? Failed;

    public event Action<LobbyState>? StateChanged;

    /// <summary>True for a live member of the current lobby, checked against the platform right now.</summary>
    public bool IsMember(ulong id)
    {
        if (State != LobbyState.InLobby || id == 0) return false;
        foreach (var member in _platform.MembersOf(LobbyId)) if (member == id) return true;
        return false;
    }

    /// <summary>Checks a typed lobby ID. On failure the reason is readable.</summary>
    public bool TryParseLobbyId(string? text, out ulong id, out string reason)
    {
        id = 0;
        reason = "";
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed)) { reason = "Enter a lobby ID"; return false; }
        if (!ulong.TryParse(trimmed, System.Globalization.NumberStyles.None, null, out id))
        {
            id = 0;
            reason = "Lobby ID must be digits only";
            return false;
        }
        if (id == 0) { reason = "Lobby ID can't be zero"; return false; }
        if (!_platform.IsLobbyId(id)) { id = 0; reason = "Not a lobby ID"; return false; }
        return true;
    }

    /// <summary>Starts hosting. Ignored while busy or already in a lobby.</summary>
    public bool Create(int maxMembers)
    {
        if (IsBusy || InLobby) return false;
        Begin(LobbyState.Creating);
        _platform.CreateLobby(maxMembers);
        return true;
    }

    /// <summary>Starts joining the typed lobby ID. A bad ID fails with a reason. Ignored while busy or in a lobby.</summary>
    public bool Join(string? text)
    {
        if (IsBusy || InLobby) return false;
        if (TryParseLobbyId(text, out var id, out var reason)) return Join(id);
        Fail(reason);
        return false;
    }

    public bool Join(ulong lobbyId)
    {
        if (IsBusy || InLobby) return false;
        if (lobbyId == 0 || !_platform.IsLobbyId(lobbyId)) { Fail("Not a lobby ID"); return false; }
        Begin(LobbyState.Joining);
        _joining = lobbyId;
        _platform.JoinLobby(lobbyId);
        return true;
    }

    /// <summary>Leaves the lobby or abandons a pending request and returns to Idle. Always safe to call.</summary>
    public void Leave(string reason = "Left lobby")
    {
        if (LobbyId != 0) _platform.LeaveLobby(LobbyId);
        Clear();
        Reason = reason;
        SetState(LobbyState.Idle);
    }

    public void Tick(double dt)
    {
        _age += dt;
        if (IsBusy && _age >= TimeoutSeconds) Fail("Timed out");
        else if (InLobby) Refresh();
    }

    public void Dispose()
    {
        _platform.CreateCompleted -= OnCreateCompleted;
        _platform.EnterCompleted -= OnEnterCompleted;
        _platform.MemberChanged -= OnMemberChanged;
        _platform.LobbyUpdated -= OnLobbyUpdated;
        if (LobbyId != 0) _platform.LeaveLobby(LobbyId);
        Clear();
        State = LobbyState.Idle;
    }

    public static string DescribeCreate(LobbyCreateResult result) => result switch
    {
        LobbyCreateResult.Timeout => "Timed out",
        LobbyCreateResult.NoConnection => "Connection failed",
        LobbyCreateResult.AccessDenied => "Steam account can't host lobbies",
        _ => "Could not host",
    };

    public static string DescribeEnter(LobbyEnterResponse response) => response switch
    {
        LobbyEnterResponse.DoesNotExist => "Lobby not found",
        LobbyEnterResponse.NotAllowed => "Not friends with the host, or the lobby is friends-only",
        LobbyEnterResponse.Full => "Lobby is full",
        LobbyEnterResponse.Banned => "You are banned from this lobby",
        LobbyEnterResponse.Limited => "Limited Steam accounts can't join",
        LobbyEnterResponse.Blocked => "Blocked by a lobby member",
        LobbyEnterResponse.RateLimited => "Too many attempts, wait a moment",
        _ => "Connection failed",
    };

    private void Begin(LobbyState state)
    {
        Clear();
        Reason = null;
        SetState(state);
    }

    private void SetState(LobbyState state)
    {
        State = state;
        _age = 0;
        StateChanged?.Invoke(state);
    }

    private void Clear()
    {
        LobbyId = OwnerId = _joining = _ownerAtEntry = 0;
        Hosting = false;
        _members.Clear();
        _hints.Clear();
    }

    /// <summary>Leaves any lobby that was entered, forgets everything and reports why.</summary>
    private void Fail(string reason, ulong leave = 0)
    {
        if (leave != 0) _platform.LeaveLobby(leave);
        Clear();
        Reason = reason;
        SetState(LobbyState.Failed);
        Failed?.Invoke(reason);
    }

    private void OnCreateCompleted(LobbyCreateResult result, ulong lobbyId)
    {
        if (State != LobbyState.Creating)
        {
            // The request was abandoned, so a lobby that appears late must not linger.
            if (result == LobbyCreateResult.Success && lobbyId != 0 && lobbyId != LobbyId) _platform.LeaveLobby(lobbyId);
            return;
        }
        if (result != LobbyCreateResult.Success || lobbyId == 0) { Fail(DescribeCreate(result)); return; }
        _platform.SetData(lobbyId, LobbyMetadata.GameKey, _expectedGame);
        Enter(lobbyId, true);
    }

    private void OnEnterCompleted(ulong lobbyId, LobbyEnterResponse response)
    {
        if (State != LobbyState.Joining || lobbyId != _joining)
        {
            if (response == LobbyEnterResponse.Success && lobbyId != LobbyId) _platform.LeaveLobby(lobbyId);
            return;
        }
        if (response != LobbyEnterResponse.Success) { Fail(DescribeEnter(response)); return; }
        if (_platform.OwnerOf(lobbyId) == _platform.LocalId) { Fail("That is your own lobby", lobbyId); return; }
        if (_platform.GetData(lobbyId, LobbyMetadata.GameKey) != _expectedGame) { Fail("Wrong game version", lobbyId); return; }
        Enter(lobbyId, false);
    }

    private void Enter(ulong lobbyId, bool hosting)
    {
        Clear();
        LobbyId = lobbyId;
        Hosting = hosting;
        OwnerId = hosting ? _platform.LocalId : _platform.OwnerOf(lobbyId);
        _ownerAtEntry = OwnerId;
        _members.AddRange(_platform.MembersOf(lobbyId));
        if (!_members.Contains(_platform.LocalId)) _members.Add(_platform.LocalId);
        Reason = null;
        SetState(LobbyState.InLobby);
        Entered?.Invoke(lobbyId, hosting);
        foreach (var id in _members.ToArray())
        {
            if (State != LobbyState.InLobby) return;
            if (id != _platform.LocalId) MemberJoined?.Invoke(id);
        }
    }

    private void OnMemberChanged(ulong lobbyId, ulong member, MemberChange change)
    {
        if (State != LobbyState.InLobby || lobbyId != LobbyId) return;
        if (change == MemberChange.Joined) _hints.Remove(member);
        else _hints[member] = change;
        Refresh();
    }

    private void OnLobbyUpdated(ulong lobbyId)
    {
        if (State == LobbyState.InLobby && lobbyId == LobbyId) Refresh();
    }

    /// <summary>Compares the platform's member list with ours and raises what changed, then checks the owner.</summary>
    private void Refresh()
    {
        var local = _platform.LocalId;
        if (_hints.TryGetValue(local, out var self) && self is MemberChange.Kicked or MemberChange.Banned)
        {
            Fail(self == MemberChange.Banned ? "You were banned from the lobby" : "You were removed from the lobby", LobbyId);
            return;
        }

        var lobby = LobbyId;
        var current = _platform.MembersOf(lobby);
        for (int i = _members.Count - 1; i >= 0; i--)
        {
            var id = _members[i];
            if (id == local || Contains(current, id)) continue;
            _members.RemoveAt(i);
            _hints.Remove(id, out var why);
            MemberLeft?.Invoke(id, why == MemberChange.Joined ? MemberChange.Left : why);
            if (State != LobbyState.InLobby || LobbyId != lobby) return;
        }
        foreach (var id in current)
        {
            if (id == 0 || _members.Contains(id)) continue;
            _members.Add(id);
            MemberJoined?.Invoke(id);
            if (State != LobbyState.InLobby || LobbyId != lobby) return;
        }

        if (Hosting) return;
        var owner = _platform.OwnerOf(lobby);
        if (owner == _ownerAtEntry && owner != 0 && Contains(current, owner)) return;
        _platform.LeaveLobby(lobby);
        Clear();
        Reason = "Host left";
        SetState(LobbyState.Idle);
        HostLeft?.Invoke("Host left");
    }

    private static bool Contains(IReadOnlyList<ulong> list, ulong id)
    {
        for (int i = 0; i < list.Count; i++) if (list[i] == id) return true;
        return false;
    }
}
