using FishingGame.Core.Net;

namespace FishingGame.Core.Tests;

/// <summary>A scripted lobby service: tests choose when and how each request is answered.</summary>
internal sealed class FakeLobbyPlatform : ILobbyPlatform
{
    public const ulong Local = 100;
    public const ulong LobbyA = 0x1800000000000001;
    public const ulong LobbyB = 0x1800000000000002;

    private readonly Dictionary<ulong, List<ulong>> _members = [];
    private readonly Dictionary<ulong, ulong> _owners = [];
    private readonly Dictionary<ulong, Dictionary<string, string>> _data = [];
    private readonly Dictionary<ulong, int> _limits = [];

    public ulong LocalId => Local;
    public string LocalRegion { get; set; } = "us";
    public int CreateRequests { get; private set; }
    public (int Max, LobbyVisibility Visibility) LastCreate { get; private set; }
    public List<(ulong Lobby, LobbyVisibility Visibility)> VisibilityChanges { get; } = [];
    public List<LobbyQuery> ListRequests { get; } = [];

    /// <summary>Every SetData call, in order, so tests can check what the owner wrote and when.</summary>
    public List<(ulong Lobby, string Key, string Value)> Writes { get; } = [];
    public List<ulong> JoinRequests { get; } = [];
    public List<ulong> LeaveRequests { get; } = [];

    public event Action<LobbyCreateResult, ulong>? CreateCompleted;
    public event Action<ulong, LobbyEnterResponse>? EnterCompleted;
    public event Action<ulong, ulong, MemberChange>? MemberChanged;
    public event Action<ulong>? LobbyUpdated;
    public event Action<IReadOnlyList<ulong>>? LobbyListReceived;

    public bool IsLobbyId(ulong id) => (id >> 56) == 0x18;
    public void CreateLobby(int maxMembers, LobbyVisibility visibility)
    {
        CreateRequests++;
        LastCreate = (maxMembers, visibility);
    }

    public void SetVisibility(ulong lobbyId, LobbyVisibility visibility) => VisibilityChanges.Add((lobbyId, visibility));
    public int MemberLimitOf(ulong lobbyId) => _limits.GetValueOrDefault(lobbyId);
    public void RequestLobbyList(LobbyQuery query) => ListRequests.Add(query);
    public void AnswerList(params ulong[] ids) => LobbyListReceived?.Invoke(ids);
    public void SetLimit(ulong lobbyId, int limit) => _limits[lobbyId] = limit;
    public void JoinLobby(ulong lobbyId) => JoinRequests.Add(lobbyId);

    public void LeaveLobby(ulong lobbyId)
    {
        LeaveRequests.Add(lobbyId);
        _members.Remove(lobbyId);
        _owners.Remove(lobbyId);
    }

    public ulong OwnerOf(ulong lobbyId) => _owners.GetValueOrDefault(lobbyId);
    public IReadOnlyList<ulong> MembersOf(ulong lobbyId) =>
        _members.TryGetValue(lobbyId, out var list) ? list.ToArray() : [];
    public string? GetData(ulong lobbyId, string key) =>
        _data.TryGetValue(lobbyId, out var d) && d.TryGetValue(key, out var v) ? v : null;
    public void SetData(ulong lobbyId, string key, string value)
    {
        Writes.Add((lobbyId, key, value));
        Data(lobbyId)[key] = value;
    }
    public string NameOf(ulong id) => "Player" + id;

    /// <summary>Every profile the UI asked to open (Report), in order.</summary>
    public List<ulong> ProfilesOpened { get; } = [];
    public void OpenProfile(ulong id) => ProfilesOpened.Add(id);

    private Dictionary<string, string> Data(ulong lobbyId) =>
        _data.TryGetValue(lobbyId, out var d) ? d : _data[lobbyId] = [];

    /// <summary>Makes a lobby exist on the service with these members; the first is the owner.</summary>
    public void Seed(ulong lobbyId, string? game, params ulong[] members)
    {
        _members[lobbyId] = [.. members];
        _owners[lobbyId] = members[0];
        if (game != null) Data(lobbyId)[LobbyMetadata.GameKey] = game;
    }

    public void AnswerCreate(LobbyCreateResult result, ulong lobbyId = LobbyA)
    {
        if (result == LobbyCreateResult.Success)
        {
            _members[lobbyId] = [Local];
            _owners[lobbyId] = Local;
            _limits[lobbyId] = LastCreate.Max;
        }
        CreateCompleted?.Invoke(result, result == LobbyCreateResult.Success ? lobbyId : 0);
    }

    public void AnswerEnter(ulong lobbyId, LobbyEnterResponse response)
    {
        if (response == LobbyEnterResponse.Success && _members.TryGetValue(lobbyId, out var list) && !list.Contains(Local))
            list.Add(Local);
        EnterCompleted?.Invoke(lobbyId, response);
    }

    public void Join(ulong lobbyId, ulong member)
    {
        _members[lobbyId].Add(member);
        MemberChanged?.Invoke(lobbyId, member, MemberChange.Joined);
    }

    public void Depart(ulong lobbyId, ulong member, MemberChange how = MemberChange.Left, bool announce = true)
    {
        _members[lobbyId].Remove(member);
        if (_owners[lobbyId] == member) _owners[lobbyId] = _members[lobbyId].FirstOrDefault();
        if (announce) MemberChanged?.Invoke(lobbyId, member, how);
    }

    public void Update(ulong lobbyId) => LobbyUpdated?.Invoke(lobbyId);

    /// <summary>Steam hands the lobby to another member (the owner left, or SetLobbyOwner), then says the lobby changed.</summary>
    public void TransferOwner(ulong lobbyId, ulong newOwner, bool announce = true)
    {
        _owners[lobbyId] = newOwner;
        if (announce) LobbyUpdated?.Invoke(lobbyId);
    }
}

public class LobbyLifecycleTests
{
    private const ulong Host = 7, Friend = 8, Third = 9;
    private const string Game = "lake-2";

    private readonly FakeLobbyPlatform _platform = new();
    private readonly LobbyLifecycle _lobby;
    private readonly List<string> _failures = [];
    private readonly List<string> _hostLeft = [];
    private readonly List<ulong> _joined = [];
    private readonly List<(ulong Id, MemberChange How)> _left = [];
    private readonly List<(ulong Id, bool Hosting)> _entered = [];

    public LobbyLifecycleTests()
    {
        _lobby = new LobbyLifecycle(_platform, Game);
        _lobby.Failed += _failures.Add;
        _lobby.HostLeft += _hostLeft.Add;
        _lobby.MemberJoined += _joined.Add;
        _lobby.MemberLeft += (id, how) => _left.Add((id, how));
        _lobby.Entered += (id, hosting) => _entered.Add((id, hosting));
    }

    private void Hosted()
    {
        Assert.True(_lobby.Create(12));
        _platform.AnswerCreate(LobbyCreateResult.Success);
    }

    private void JoinedHostLobby(params ulong[] others)
    {
        _platform.Seed(FakeLobbyPlatform.LobbyB, Game, [Host, .. others]);
        Assert.True(_lobby.Join(FakeLobbyPlatform.LobbyB.ToString()));
        _platform.AnswerEnter(FakeLobbyPlatform.LobbyB, LobbyEnterResponse.Success);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("12ab")]
    [InlineData("-5")]
    [InlineData("0")]
    [InlineData("76561198000000000")]
    [InlineData("99999999999999999999999")]
    public void InvalidIdFailsWithReasonAndNeverCallsThePlatform(string? text)
    {
        Assert.False(_lobby.Join(text));

        Assert.Equal(LobbyState.Failed, _lobby.State);
        Assert.Single(_failures);
        Assert.False(string.IsNullOrWhiteSpace(_failures[0]));
        Assert.Empty(_platform.JoinRequests);
    }

    [Fact]
    public void InvalidIdReasonsAreSpecific()
    {
        _lobby.Join("");
        _lobby.Join("abc");
        _lobby.Join("0");
        _lobby.Join("76561198000000000");

        Assert.Equal(["Enter a lobby ID", "Lobby ID must be digits only", "Lobby ID can't be zero", "Not a lobby ID"], _failures);
    }

    [Fact]
    public void FailedValidationAllowsAnImmediateRetry()
    {
        _lobby.Join("abc");
        Assert.True(_lobby.Join(" " + FakeLobbyPlatform.LobbyA + " "));

        Assert.Equal(LobbyState.Joining, _lobby.State);
        Assert.Equal([FakeLobbyPlatform.LobbyA], _platform.JoinRequests);
    }

    [Fact]
    public void CreateMovesThroughCreatingToInLobbyAndTagsTheGame()
    {
        Hosted();

        Assert.Equal(LobbyState.InLobby, _lobby.State);
        Assert.True(_lobby.Hosting);
        Assert.Equal(FakeLobbyPlatform.LobbyA, _lobby.LobbyId);
        Assert.Equal(FakeLobbyPlatform.Local, _lobby.OwnerId);
        Assert.Equal(Game, _platform.GetData(FakeLobbyPlatform.LobbyA, LobbyMetadata.GameKey));
        Assert.Equal([(FakeLobbyPlatform.LobbyA, true)], _entered);
        Assert.Equal([FakeLobbyPlatform.Local], _lobby.Members);
    }

    [Theory]
    [InlineData(LobbyCreateResult.Timeout, "Timed out")]
    [InlineData(LobbyCreateResult.NoConnection, "Connection failed")]
    [InlineData(LobbyCreateResult.Failed, "Could not host")]
    public void CreateFailureGivesAReadableReasonAndAllowsRetry(LobbyCreateResult result, string reason)
    {
        _lobby.Create(2);
        _platform.AnswerCreate(result);

        Assert.Equal(LobbyState.Failed, _lobby.State);
        Assert.Equal([reason], _failures);
        Assert.Equal(reason, _lobby.Reason);

        Hosted();
        Assert.Equal(LobbyState.InLobby, _lobby.State);
    }

    [Theory]
    [InlineData(LobbyEnterResponse.DoesNotExist, "Lobby not found")]
    [InlineData(LobbyEnterResponse.NotAllowed, "Not friends with the host, or the lobby is friends-only")]
    [InlineData(LobbyEnterResponse.Full, "Lobby is full")]
    [InlineData(LobbyEnterResponse.Banned, "You are banned from this lobby")]
    [InlineData(LobbyEnterResponse.Error, "Connection failed")]
    public void JoinRefusalMapsToAReadableReason(LobbyEnterResponse response, string reason)
    {
        _lobby.Join(FakeLobbyPlatform.LobbyA);
        _platform.AnswerEnter(FakeLobbyPlatform.LobbyA, response);

        Assert.Equal(LobbyState.Failed, _lobby.State);
        Assert.Equal([reason], _failures);
        Assert.Equal(0ul, _lobby.LobbyId);
        Assert.Empty(_lobby.Members);
        Assert.False(_lobby.IsBusy);
    }

    [Fact]
    public void WrongGameTagLeavesTheLobbyAndFails()
    {
        _platform.Seed(FakeLobbyPlatform.LobbyB, "lake-1", Host);
        _lobby.Join(FakeLobbyPlatform.LobbyB);
        _platform.AnswerEnter(FakeLobbyPlatform.LobbyB, LobbyEnterResponse.Success);

        Assert.Equal(["Wrong game version"], _failures);
        Assert.Equal([FakeLobbyPlatform.LobbyB], _platform.LeaveRequests);
        Assert.Equal(LobbyState.Failed, _lobby.State);
        Assert.False(_lobby.IsMember(Host));
    }

    [Fact]
    public void MissingGameTagIsRejected()
    {
        _platform.Seed(FakeLobbyPlatform.LobbyB, null, Host);
        _lobby.Join(FakeLobbyPlatform.LobbyB);
        _platform.AnswerEnter(FakeLobbyPlatform.LobbyB, LobbyEnterResponse.Success);

        Assert.Equal(["Wrong game version"], _failures);
    }

    [Fact]
    public void JoiningYourOwnLobbyIsRefused()
    {
        _platform.Seed(FakeLobbyPlatform.LobbyB, Game, FakeLobbyPlatform.Local);
        _lobby.Join(FakeLobbyPlatform.LobbyB);
        _platform.AnswerEnter(FakeLobbyPlatform.LobbyB, LobbyEnterResponse.Success);

        Assert.Equal(LobbyState.Failed, _lobby.State);
        Assert.Contains(FakeLobbyPlatform.LobbyB, _platform.LeaveRequests);
    }

    [Fact]
    public void SuccessfulJoinEntersAsGuestAndReportsExistingMembers()
    {
        JoinedHostLobby(Friend);

        Assert.Equal(LobbyState.InLobby, _lobby.State);
        Assert.False(_lobby.Hosting);
        Assert.Equal(Host, _lobby.OwnerId);
        Assert.Equal([(FakeLobbyPlatform.LobbyB, false)], _entered);
        Assert.Equal([Host, Friend], _joined);
        Assert.Equal(3, _lobby.Members.Count);
    }

    [Fact]
    public void ConnectionTimeoutFailsJoinAndCreate()
    {
        _lobby.Join(FakeLobbyPlatform.LobbyA);
        _lobby.Tick(_lobby.TimeoutSeconds - 1);
        Assert.Equal(LobbyState.Joining, _lobby.State);
        _lobby.Tick(1.5);

        Assert.Equal(["Timed out"], _failures);
        Assert.Equal(LobbyState.Failed, _lobby.State);

        _lobby.Create(2);
        _lobby.Tick(_lobby.TimeoutSeconds + 1);
        Assert.Equal(["Timed out", "Timed out"], _failures);
    }

    [Fact]
    public void LateAnswerAfterTimeoutLeavesTheAbandonedLobby()
    {
        _platform.Seed(FakeLobbyPlatform.LobbyB, Game, Host);
        _lobby.Join(FakeLobbyPlatform.LobbyB);
        _lobby.Tick(60);
        _platform.AnswerEnter(FakeLobbyPlatform.LobbyB, LobbyEnterResponse.Success);

        Assert.Equal(LobbyState.Failed, _lobby.State);
        Assert.Equal([FakeLobbyPlatform.LobbyB], _platform.LeaveRequests);
        Assert.Empty(_entered);
    }

    [Fact]
    public void LateCreateAfterLeavingIsCleanedUp()
    {
        _lobby.Create(2);
        _lobby.Leave();
        _platform.AnswerCreate(LobbyCreateResult.Success);

        Assert.Equal(LobbyState.Idle, _lobby.State);
        Assert.Equal([FakeLobbyPlatform.LobbyA], _platform.LeaveRequests);
    }

    [Fact]
    public void DoubleCreateAndDoubleJoinAreIgnoredWhileBusy()
    {
        Assert.True(_lobby.Create(2));
        Assert.False(_lobby.Create(2));
        Assert.False(_lobby.Join(FakeLobbyPlatform.LobbyB));
        Assert.Equal(1, _platform.CreateRequests);
        Assert.Empty(_platform.JoinRequests);

        _lobby.Leave();
        Assert.True(_lobby.Join(FakeLobbyPlatform.LobbyB));
        Assert.False(_lobby.Join(FakeLobbyPlatform.LobbyB));
        Assert.False(_lobby.Create(2));
        Assert.Single(_platform.JoinRequests);
        Assert.Equal(1, _platform.CreateRequests);
    }

    [Fact]
    public void CreateAndJoinAreIgnoredWhileInALobby()
    {
        Hosted();

        Assert.False(_lobby.Create(2));
        Assert.False(_lobby.Join(FakeLobbyPlatform.LobbyB));
        Assert.False(_lobby.Join("not an id"));
        Assert.Equal(LobbyState.InLobby, _lobby.State);
        Assert.Empty(_failures);
    }

    [Fact]
    public void ThreeOrMoreMembersJoinAndLeaveWithEvents()
    {
        Hosted();
        _platform.Join(FakeLobbyPlatform.LobbyA, Friend);
        _platform.Join(FakeLobbyPlatform.LobbyA, Third);
        _platform.Join(FakeLobbyPlatform.LobbyA, 10);

        Assert.Equal([Friend, Third, 10], _joined);
        Assert.Equal(4, _lobby.Members.Count);
        Assert.True(_lobby.IsMember(Third));

        _platform.Depart(FakeLobbyPlatform.LobbyA, Third, MemberChange.Disconnected);
        _platform.Depart(FakeLobbyPlatform.LobbyA, Friend);

        Assert.Equal([(Third, MemberChange.Disconnected), (Friend, MemberChange.Left)], _left);
        Assert.Equal([FakeLobbyPlatform.Local, 10], _lobby.Members);
        Assert.False(_lobby.IsMember(Third));
        Assert.Empty(_hostLeft);
    }

    [Fact]
    public void KickedMemberReportsItsReason()
    {
        Hosted();
        _platform.Join(FakeLobbyPlatform.LobbyA, Friend);
        _platform.Depart(FakeLobbyPlatform.LobbyA, Friend, MemberChange.Kicked);

        Assert.Equal([(Friend, MemberChange.Kicked)], _left);
    }

    [Fact]
    public void MemberChangeWithoutACallbackIsFoundOnTick()
    {
        Hosted();
        _platform.Join(FakeLobbyPlatform.LobbyA, Friend);
        _platform.Depart(FakeLobbyPlatform.LobbyA, Friend, announce: false);
        _lobby.Tick(.016);

        Assert.Equal([(Friend, MemberChange.Left)], _left);
    }

    [Fact]
    public void DuplicateJoinNotificationsRaiseOnce()
    {
        Hosted();
        _platform.Join(FakeLobbyPlatform.LobbyA, Friend);
        _platform.Update(FakeLobbyPlatform.LobbyA);
        _lobby.Tick(.016);

        Assert.Equal([Friend], _joined);
    }

    [Fact]
    public void HostDepartureRaisesHostLeftAndClearsEverything()
    {
        JoinedHostLobby(Friend);
        _joined.Clear();

        _platform.Depart(FakeLobbyPlatform.LobbyB, Host);

        Assert.Equal(["Host left"], _hostLeft);
        Assert.Equal(LobbyState.Idle, _lobby.State);
        Assert.Equal("Host left", _lobby.Reason);
        Assert.Equal(0ul, _lobby.LobbyId);
        Assert.Equal(0ul, _lobby.OwnerId);
        Assert.Empty(_lobby.Members);
        Assert.False(_lobby.IsMember(Friend));
        Assert.Contains(FakeLobbyPlatform.LobbyB, _platform.LeaveRequests);
        Assert.Empty(_failures);
    }

    [Fact]
    public void HostDepartureIsDetectedByPollingWhenNoCallbackArrives()
    {
        JoinedHostLobby();
        _platform.Depart(FakeLobbyPlatform.LobbyB, Host, announce: false);
        _lobby.Tick(.016);

        Assert.Equal(["Host left"], _hostLeft);
    }

    [Fact]
    public void OwnershipMovingToAnotherMemberCountsAsHostLeft()
    {
        JoinedHostLobby(Friend);
        _platform.Depart(FakeLobbyPlatform.LobbyB, Host);

        Assert.Equal(["Host left"], _hostLeft);
        Assert.Equal(LobbyState.Idle, _lobby.State);
    }

    [Fact]
    public void GuestLeavingDoesNotEndTheHostsLobby()
    {
        Hosted();
        _platform.Join(FakeLobbyPlatform.LobbyA, Friend);
        _platform.Depart(FakeLobbyPlatform.LobbyA, Friend);

        Assert.Equal(LobbyState.InLobby, _lobby.State);
        Assert.Empty(_hostLeft);
    }

    [Fact]
    public void BeingKickedFailsWithAReasonAndLeaves()
    {
        JoinedHostLobby();
        _platform.Depart(FakeLobbyPlatform.LobbyB, FakeLobbyPlatform.Local, MemberChange.Kicked);

        Assert.Equal(["You were removed from the lobby"], _failures);
        Assert.Equal(LobbyState.Failed, _lobby.State);
        Assert.Contains(FakeLobbyPlatform.LobbyB, _platform.LeaveRequests);
    }

    [Fact]
    public void BeingBannedSaysSo()
    {
        JoinedHostLobby();
        _platform.Depart(FakeLobbyPlatform.LobbyB, FakeLobbyPlatform.Local, MemberChange.Banned);

        Assert.Equal(["You were banned from the lobby"], _failures);
    }

    [Fact]
    public void LeaveClearsStalePeersAndReturnsToIdle()
    {
        Hosted();
        _platform.Join(FakeLobbyPlatform.LobbyA, Friend);

        _lobby.Leave("Left lake");

        Assert.Equal(LobbyState.Idle, _lobby.State);
        Assert.Equal("Left lake", _lobby.Reason);
        Assert.Empty(_lobby.Members);
        Assert.False(_lobby.IsMember(Friend));
        Assert.Equal(0ul, _lobby.LobbyId);
        Assert.Equal([FakeLobbyPlatform.LobbyA], _platform.LeaveRequests);
    }

    [Fact]
    public void LeaveWhenIdleIsHarmless()
    {
        _lobby.Leave();
        _lobby.Leave();

        Assert.Equal(LobbyState.Idle, _lobby.State);
        Assert.Empty(_platform.LeaveRequests);
    }

    [Fact]
    public void RejoinAfterLeavingGivesFreshMembership()
    {
        JoinedHostLobby(Friend);
        _lobby.Leave();
        _entered.Clear();
        _joined.Clear();

        _platform.Seed(FakeLobbyPlatform.LobbyA, Game, Third);
        Assert.True(_lobby.Join(FakeLobbyPlatform.LobbyA));
        _platform.AnswerEnter(FakeLobbyPlatform.LobbyA, LobbyEnterResponse.Success);

        Assert.Equal(LobbyState.InLobby, _lobby.State);
        Assert.Equal(Third, _lobby.OwnerId);
        Assert.Equal([Third], _joined);
        Assert.False(_lobby.IsMember(Friend));
        Assert.Equal([(FakeLobbyPlatform.LobbyA, false)], _entered);
    }

    [Fact]
    public void RejoinAfterHostLeftWorks()
    {
        JoinedHostLobby();
        _platform.Depart(FakeLobbyPlatform.LobbyB, Host);

        _platform.Seed(FakeLobbyPlatform.LobbyA, Game, Friend);
        Assert.True(_lobby.Join(FakeLobbyPlatform.LobbyA));
        _platform.AnswerEnter(FakeLobbyPlatform.LobbyA, LobbyEnterResponse.Success);

        Assert.Equal(LobbyState.InLobby, _lobby.State);
        Assert.Equal(FakeLobbyPlatform.LobbyA, _lobby.LobbyId);
    }

    [Fact]
    public void RetryAfterEachKindOfFailureSucceeds()
    {
        _lobby.Join("abc");
        _lobby.Join(FakeLobbyPlatform.LobbyA);
        _platform.AnswerEnter(FakeLobbyPlatform.LobbyA, LobbyEnterResponse.Full);
        _lobby.Join(FakeLobbyPlatform.LobbyA);
        _lobby.Tick(60);
        _platform.Seed(FakeLobbyPlatform.LobbyB, "other", Host);
        _lobby.Join(FakeLobbyPlatform.LobbyB);
        _platform.AnswerEnter(FakeLobbyPlatform.LobbyB, LobbyEnterResponse.Success);
        Assert.Equal(["Lobby ID must be digits only", "Lobby is full", "Timed out", "Wrong game version"], _failures);

        Hosted();
        Assert.Equal(LobbyState.InLobby, _lobby.State);
    }

    [Fact]
    public void CallbacksForOtherLobbiesAreIgnored()
    {
        Hosted();
        _platform.Seed(FakeLobbyPlatform.LobbyB, Game, Host);
        _platform.Join(FakeLobbyPlatform.LobbyB, Friend);

        Assert.Empty(_joined);
        Assert.Equal([FakeLobbyPlatform.Local], _lobby.Members);
    }

    [Fact]
    public void DisposeLeavesTheLobbyAndStopsListening()
    {
        Hosted();
        _lobby.Dispose();
        _platform.Seed(FakeLobbyPlatform.LobbyA, Game, FakeLobbyPlatform.Local);
        _platform.Join(FakeLobbyPlatform.LobbyA, Friend);

        Assert.Contains(FakeLobbyPlatform.LobbyA, _platform.LeaveRequests);
        Assert.Empty(_joined);
    }

    [Fact]
    public void StateChangesAreReportedInOrder()
    {
        var states = new List<LobbyState>();
        _lobby.StateChanged += states.Add;

        Hosted();
        _lobby.Leave();

        Assert.Equal([LobbyState.Creating, LobbyState.InLobby, LobbyState.Idle], states);
    }
}
