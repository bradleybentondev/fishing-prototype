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
    private readonly ulong _contentHash;
    private readonly List<ulong> _members = [];
    private readonly Dictionary<ulong, MemberChange> _hints = [];
    private double _age;
    private ulong _joining;
    private ulong _ownerAtEntry;
    private int _maxMembers;
    private string? _occupancy;

    /// <summary>The content hash goes into the listing so the browser can hide lobbies this build can't play in.</summary>
    public LobbyLifecycle(ILobbyPlatform platform, string expectedGame, ulong contentHash = 0)
    {
        _platform = platform;
        _expectedGame = expectedGame;
        _contentHash = contentHash;
        _platform.CreateCompleted += OnCreateCompleted;
        _platform.EnterCompleted += OnEnterCompleted;
        _platform.MemberChanged += OnMemberChanged;
        _platform.LobbyUpdated += OnLobbyUpdated;
    }

    public LobbyState State { get; private set; }
    public ulong LobbyId { get; private set; }
    public ulong OwnerId { get; private set; }
    public bool Hosting { get; private set; }

    /// <summary>
    /// Off by default: when the owner leaves a lobby this player joined, the lobby ends (HostLeft). On: if the platform
    /// has handed the lobby to another member, this player stays, OwnerChanged is raised, and the game hands the
    /// session over (LakeSession.HandOff). HostLeft is then only for a lobby that is gone or has no owner.
    /// </summary>
    public bool MigrateHost { get; set; }

    /// <summary>Public rooms are closed until the safety review (#15); tests and a later release can open them.</summary>
    public bool PublicRoomsEnabled { get; set; } = LobbyDiscovery.PublicRoomsEnabled;

    /// <summary>Who can find the lobby this player hosts, after any fallback from public.</summary>
    public LobbyVisibility Visibility { get; private set; } = LobbyVisibility.FriendsOnly;

    /// <summary>True when the host asked players not to share discoveries.</summary>
    public bool NoSpoilers { get; private set; }

    /// <summary>Something the host should read about the room they created, such as "public rooms are closed". Null when nothing to say.</summary>
    public string? Note { get; private set; }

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

    /// <summary>
    /// With MigrateHost on: the lobby has a new owner and this player stays in it. The ID is the new owner, which may be
    /// the local player (Hosting is then already true and the listing metadata is already rewritten). The old owner's
    /// MemberLeft, if they left, was raised just before.
    /// </summary>
    public event Action<ulong>? OwnerChanged;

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

    /// <summary>
    /// Starts hosting. Ignored while busy or already in a lobby. A public request falls back to friends-only while
    /// public rooms are closed, and Note says so. Private rooms are never listed.
    /// </summary>
    public bool Create(int maxMembers, LobbyVisibility visibility = LobbyVisibility.FriendsOnly, bool noSpoilers = false)
    {
        if (IsBusy || InLobby) return false;
        Begin(LobbyState.Creating);
        _maxMembers = maxMembers;
        NoSpoilers = noSpoilers;
        Visibility = LobbyDiscovery.Effective(visibility, PublicRoomsEnabled);
        Note = Visibility != visibility ? LobbyDiscovery.PublicClosedNote : null;
        _platform.CreateLobby(maxMembers, Visibility);
        return true;
    }

    /// <summary>Changes who can find the lobby this player hosts. Public falls back like Create. False when not hosting.</summary>
    public bool SetVisibility(LobbyVisibility visibility)
    {
        if (!InLobby || !Hosting) return false;
        Visibility = LobbyDiscovery.Effective(visibility, PublicRoomsEnabled);
        Note = Visibility != visibility ? LobbyDiscovery.PublicClosedNote : null;
        _platform.SetVisibility(LobbyId, Visibility);
        _platform.SetData(LobbyId, LobbyMetadata.Visibility, LobbyDiscovery.Encode(Visibility));
        return true;
    }

    /// <summary>Tells browsers whether this room asks players not to share discoveries. False when not hosting.</summary>
    public bool SetNoSpoilers(bool noSpoilers)
    {
        if (!InLobby || !Hosting) return false;
        NoSpoilers = noSpoilers;
        _platform.SetData(LobbyId, LobbyMetadata.NoSpoilers, noSpoilers ? "1" : "0");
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
        Note = null;
        NoSpoilers = false;
        _maxMembers = 0;
        _occupancy = null;
        Visibility = LobbyVisibility.FriendsOnly;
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
        PublishListing(lobbyId);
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
        if (hosting) PublishOccupancy();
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
            if (Hosting) PublishOccupancy();
            _hints.Remove(id, out var why);
            MemberLeft?.Invoke(id, why == MemberChange.Joined ? MemberChange.Left : why);
            if (State != LobbyState.InLobby || LobbyId != lobby) return;
        }
        foreach (var id in current)
        {
            if (id == 0 || _members.Contains(id)) continue;
            _members.Add(id);
            if (Hosting) PublishOccupancy();
            MemberJoined?.Invoke(id);
            if (State != LobbyState.InLobby || LobbyId != lobby) return;
        }

        if (Hosting) return;
        var owner = _platform.OwnerOf(lobby);
        if (owner == _ownerAtEntry && owner != 0 && Contains(current, owner)) return;
        if (MigrateHost && owner != 0 && Contains(current, owner))
        {
            Migrate(owner);
            return;
        }
        _platform.LeaveLobby(lobby);
        Clear();
        Reason = "Host left";
        SetState(LobbyState.Idle);
        HostLeft?.Invoke("Host left");
    }

    /// <summary>
    /// The platform gave the lobby to another member. If that is this player, only the owner can write metadata, so the
    /// room's size and occupancy are read back and written again, and the listing settings are adopted from what the
    /// old owner wrote. Everything else the old owner set stays on the lobby.
    /// </summary>
    private void Migrate(ulong owner)
    {
        OwnerId = _ownerAtEntry = owner;
        if (owner == _platform.LocalId)
        {
            Hosting = true;
            _maxMembers = _platform.MemberLimitOf(LobbyId);
            if (_maxMembers <= 0 && LobbyListing.TryParseOccupancy(_platform.GetData(LobbyId, LobbyMetadata.Occupancy), out _, out var max))
                _maxMembers = max;
            Visibility = LobbyDiscovery.ParseVisibility(_platform.GetData(LobbyId, LobbyMetadata.Visibility));
            NoSpoilers = _platform.GetData(LobbyId, LobbyMetadata.NoSpoilers) == "1";
            _occupancy = null;
            PublishOccupancy();
        }
        OwnerChanged?.Invoke(owner);
    }

    /// <summary>Writes everything a browser reads about this lobby. The owner does this once, when the lobby exists.</summary>
    private void PublishListing(ulong lobbyId)
    {
        var name = LobbyDiscovery.CleanName(_platform.NameOf(_platform.LocalId));
        var listing = new LobbyListing(lobbyId, name.Length > 0 ? name + "'s lake" : "Lake", Visibility,
            _platform.LocalRegion, Math.Max(1, _members.Count), Math.Max(1, _maxMembers), _expectedGame,
            ProtocolLimits.ProtocolVersion, _contentHash, NoSpoilers);
        foreach (var (key, value) in listing.Encode()) _platform.SetData(lobbyId, key, value);
        _occupancy = LobbyListing.EncodeOccupancy(listing.Players, listing.MaxPlayers);
    }

    /// <summary>Keeps "current/max" in the metadata up to date; the owner only, and only when it changed.</summary>
    private void PublishOccupancy()
    {
        if (LobbyId == 0 || _maxMembers <= 0) return;
        var text = LobbyListing.EncodeOccupancy(Math.Clamp(_members.Count, 1, _maxMembers), _maxMembers);
        if (text == _occupancy) return;
        _occupancy = text;
        _platform.SetData(LobbyId, LobbyMetadata.Occupancy, text);
    }

    private static bool Contains(IReadOnlyList<ulong> list, ulong id)
    {
        for (int i = 0; i < list.Count; i++) if (list[i] == id) return true;
        return false;
    }
}
