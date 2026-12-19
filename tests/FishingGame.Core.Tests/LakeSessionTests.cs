using FishingGame.Core.Fish;
using FishingGame.Core.Game;
using FishingGame.Core.Net;

namespace FishingGame.Core.Tests;

public class LakeSessionTests
{
    private readonly LoopbackHub hub = new();
    private readonly LakeSession host, guest;
    private const double Step = .025;

    public LakeSessionTests()
    {
        host = new(hub.Connect(1), 1, Lobby.Roster, new Random(31), maxPlayers: 2);
        guest = new(hub.Connect(2), 1, Lobby.Roster, new Random(32));
    }

    private void Tick(int steps = 1)
    {
        for (int i = 0; i < steps; i++)
        {
            hub.Advance(Step);
            guest.Tick(Step);
            host.Tick(Step);
        }
    }

    [Fact]
    public void Early_hello_retries_after_membership_and_leave_clears_guest()
    {
        Tick(15);
        Assert.True(host.Client.Welcomed);
        Assert.False(guest.Client.Welcomed);
        host.AddMember(2);
        Tick(40);
        Assert.True(guest.Client.Welcomed);
        Assert.Single(host.Client.Others);
        Assert.Equal(0, host.Seat);
        Assert.Equal(1, guest.Seat);
        Assert.Equal(LakeBank.StartX(1), guest.X);
        guest.Walk(-1, .1);
        Tick(10);
        Assert.Equal(guest.X, host.Client.Others[2].X);
        guest.Client.Cast(0, .5, "worm");
        Tick(2);
        Assert.Equal(FishingState.Casting, host.Client.Others[2].Line.State);
        host.RemoveMember(2);
        Tick(520);
        Assert.Empty(host.Client.Others);
        Assert.Equal("Host timed out", guest.Failure);
        Assert.Null(host.Failure);
    }

    [Fact]
    public void A_third_player_in_a_two_seat_room_is_refused_and_a_freed_seat_is_reused()
    {
        host.AddMember(2);
        Tick(40);
        var third = new LakeSession(hub.Connect(3), 1, Lobby.Roster, new Random(33));
        host.AddMember(3);
        for (int i = 0; i < 40; i++) { hub.Advance(Step); third.Tick(Step); host.Tick(Step); guest.Tick(Step); }
        Assert.Equal("Lake is full", third.Failure);
        Assert.False(third.Client.Welcomed);
        Assert.Single(host.Client.Others);

        host.RemoveMember(2);
        Tick(10);
        var fourth = new LakeSession(hub.Connect(4), 1, Lobby.Roster, new Random(34));
        host.AddMember(4);
        for (int i = 0; i < 40; i++) { hub.Advance(Step); fourth.Tick(Step); host.Tick(Step); }
        Assert.True(fourth.Client.Welcomed);
        Assert.Equal(1, fourth.Seat);
    }

    [Fact]
    public void Host_season_key_reaches_both_seats_and_the_guest_cannot_change_it()
    {
        host.AddMember(2);
        Tick(40);
        Assert.True(guest.Client.Welcomed);
        Assert.Null(guest.Client.World.SeasonOverride);

        Assert.False(guest.CycleSeason());
        Assert.True(host.CycleSeason());
        Tick(4);
        Assert.Equal(Season.Spring, host.Client.World.SeasonOverride);
        Assert.Equal(Season.Spring, guest.Client.World.SeasonOverride);

        for (int i = 0; i < 4; i++) host.CycleSeason();
        Tick(4);
        Assert.Null(guest.Client.World.SeasonOverride);
    }

    [Fact]
    public void Wrong_content_gets_an_explicit_rejection()
    {
        var other = new LakeSession(hub.Connect(3), 1, Lobby.Roster.Skip(1).ToList(), new Random());
        host.AddMember(3);
        other.Tick(.1);
        host.Tick(.1);
        other.Tick(.1);
        Assert.Contains("fish data", other.Failure);
        Assert.Empty(host.Client.Others);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_remote_seat_can_hook_one_second_after_bite(bool remote)
    {
        host.AddMember(2);
        Tick(5);
        var c = (remote ? guest : host).Client;
        c.Cast(0, .5, "worm");
        for (int i = 0; i < 500 && c.Line.State != FishingState.Biting; i++) Tick();
        Assert.Equal(FishingState.Biting, c.Line.State);
        Tick(40);
        c.Hook();
        Tick(2);
        Assert.Equal(remote, c.Line.State == FishingState.Reeling);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(.1)]
    public void Shared_chat_clues_and_five_matching_catches_per_seat(double delay)
    {
        hub.OneWayDelaySeconds = delay;
        host.AddMember(2);
        Tick(30);
        var clients = new[] { host.Client, guest.Client };
        var results = new[] { new List<(ulong, FishingEvent)>(), new List<(ulong, FishingEvent)>() };
        var chat = new[] { new List<ChatLine>(), new List<ChatLine>() };
        var counts = new int[2];
        var clues = new int[2];
        foreach (int i in new[] { 0, 1 })
        {
            var c = clients[i];
            c.ChatReceived += chat[i].Add;
            c.BiteReceived += signal =>
            {
                Assert.Contains(signal.Tug, new[] { "Light", "Strong", "Heavy" });
                Assert.True(signal.Seconds > 0);
                clues[i]++;
            };
            c.OwnNews += e =>
            {
                if (e.Kind == FishingEventKind.Bite) Assert.Null(e.Fish);
                if (e.Kind != FishingEventKind.Caught) return;
                Assert.NotNull(e.Fish);
                Assert.True(e.SizeCm > 0);
                results[i].Add((c.Id, e));
                counts[i]++;
            };
            c.OtherNews += (id, e) => { if (e.Kind == FishingEventKind.Caught) results[i].Add((id, e)); };
            c.Chat($"hello {i}");
        }
        bool simultaneous = false;
        for (int step = 0; step < 12000 && counts.Min() < 5; step++)
        {
            Tick();
            simultaneous |= clients.All(c => c.Line.State == FishingState.Waiting);
            for (int i = 0; i < 2; i++)
            {
                var c = clients[i];
                if (counts[i] >= 5) continue;
                if (c.Line.State == FishingState.Idle && step % 60 == 0) c.Cast(0, .5, "worm");
                if (c.Line.State == FishingState.Biting && step % 10 == 0) c.Hook();
                c.SetReeling(c.Line.State == FishingState.Reeling && !c.Line.Thrashing && !c.Line.WindingUp && c.Line.Tension < .7);
            }
        }
        Tick(30);
        Assert.True(simultaneous);
        Assert.Equal(2, chat[0].Count);
        Assert.Equal(chat[0], chat[1]);
        Assert.All(counts, n => Assert.Equal(5, n));
        Assert.True(clues[0] >= 10);
        Assert.Equal(clues[0], clues[1]);
        Assert.Equal(results[0], results[1]);
    }
}
