using FishingGame.Core.Game;
using FishingGame.Core.Net;

namespace FishingGame.Core.Tests;

/// <summary>The moderation features as the lake scene reaches them: through LakeSession and ILobbyPlatform.</summary>
public class SafetyWiringTests
{
    private const double Step = .025;
    private readonly LoopbackHub hub = new();

    private LakeSession Host(ChatFilter? filter = null) =>
        new(hub.Connect(1), 1, Lobby.Roster, new Random(31), chatFilter: filter);

    private LakeSession Guest(ulong id, ChatFilter? filter = null) =>
        new(hub.Connect(id), 1, Lobby.Roster, new Random((int)id), chatFilter: filter);

    private void Run(LakeSession host, LakeSession guest, int steps = 60)
    {
        for (int i = 0; i < steps; i++)
        {
            hub.Advance(Step);
            guest.Tick(Step);
            host.Tick(Step);
        }
    }

    private (LakeSession Host, LakeSession Guest) Seated(ChatFilter? hostFilter = null, ChatFilter? guestFilter = null)
    {
        var host = Host(hostFilter);
        var guest = Guest(2, guestFilter);
        host.AddMember(2);
        Run(host, guest);
        Assert.True(guest.Client.Welcomed);
        return (host, guest);
    }

    [Fact]
    public void A_kicked_guest_sees_the_kick_reason_not_a_timeout()
    {
        var (host, guest) = Seated();
        Assert.Null(guest.Failure);

        Assert.True(host.Kick(2, "Removed by host", ban: false));
        Run(host, guest, 10);

        Assert.Equal("Removed by host: Removed by host", guest.Failure);
        Assert.Empty(host.Client.Others);
        Assert.Empty(host.Bans);

        // The reason stays put: it must not turn into "Host timed out" while the lake scene is leaving.
        Run(host, guest, 600);
        Assert.Equal("Removed by host: Removed by host", guest.Failure);
    }

    [Fact]
    public void A_banned_guest_sees_the_ban_reason_and_the_host_refuses_it_afterwards()
    {
        var (host, guest) = Seated();

        Assert.True(host.Kick(2, "Removed by host", ban: true));
        Run(host, guest, 10);
        Assert.Equal("Banned by host: Removed by host", guest.Failure);

        // Steam lists the banned player as a member again; the host answers with the ban and never seats them.
        var again = Guest(2);
        host.AddMember(2);
        Run(host, again);
        Assert.False(again.Client.Welcomed);
        Assert.Equal("Banned by host: You are banned from this lobby", again.Failure);
        Assert.Empty(host.Client.Others);
    }

    [Fact]
    public void A_kicked_player_who_is_not_banned_can_be_seated_again()
    {
        var (host, guest) = Seated();
        Assert.True(host.Kick(2, "Removed by host", ban: false));
        Run(host, guest, 10);

        var again = Guest(2);
        host.AddMember(2);
        Run(host, again);

        Assert.True(again.Client.Welcomed);
        Assert.Null(again.Failure);
        Assert.Single(host.Client.Others);
    }

    [Fact]
    public void The_chat_filter_given_to_the_session_masks_chat_on_the_host_seat_and_the_guest_seat()
    {
        var filter = new ChatFilter(["badword"]);
        var (host, guest) = Seated(filter, filter);
        var hostSaw = new List<string>();
        var guestSaw = new List<string>();
        host.Client.ChatReceived += m => hostSaw.Add(m.Text);
        guest.Client.ChatReceived += m => guestSaw.Add(m.Text);

        guest.Client.Chat("you badword");
        host.Client.Chat("hello");
        Run(host, guest, 20);

        Assert.Equal(["hello", "you *******"], hostSaw.Order());
        Assert.Equal(["hello", "you *******"], guestSaw.Order());
    }

    [Fact]
    public void A_receiver_masks_chat_with_its_own_filter_even_when_the_host_has_none()
    {
        var (host, guest) = Seated(hostFilter: null, guestFilter: new ChatFilter(["badword"]));
        var hostSaw = new List<string>();
        var guestSaw = new List<string>();
        host.Client.ChatReceived += m => hostSaw.Add(m.Text);
        guest.Client.ChatReceived += m => guestSaw.Add(m.Text);

        host.Client.Chat("badword");
        Run(host, guest, 20);

        Assert.Equal(["badword"], hostSaw);
        Assert.Equal(["*******"], guestSaw);
    }

    [Fact]
    public void Bans_are_forwarded_from_the_host_and_loaded_bans_refuse_the_guest()
    {
        var host = Host();
        var changes = new List<ulong[]>();
        host.BansChanged += bans => changes.Add([.. bans.Order()]);

        // What the lake scene does at startup: restore the list from lobby metadata, then add the members.
        host.LoadBans(LobbyMetadata.DecodeBans("2,7"));
        Assert.Equal([2UL, 7UL], host.Bans.Order());
        Assert.Empty(changes);

        var guest = Guest(2);
        host.AddMember(2);
        Run(host, guest);
        Assert.False(guest.Client.Welcomed);
        Assert.Equal("Banned by host: You are banned from this lobby", guest.Failure);
        Assert.Empty(host.Client.Others);

        Assert.True(host.Kick(3, "Removed by host", ban: true));
        Assert.Equal([[2UL, 3UL, 7UL]], changes);
        Assert.Equal("2,3,7", LobbyMetadata.EncodeBans(host.Bans));

        Assert.True(host.Unban(2));
        Assert.False(host.Unban(2));
        Assert.Equal([2UL, 3UL, 7UL], changes[0]);
        Assert.Equal([3UL, 7UL], changes[1]);
        Assert.Equal(2, changes.Count);

        // Lifted: the player can be seated.
        var back = Guest(2);
        host.RemoveMember(2);
        host.AddMember(2);
        Run(host, back);
        Assert.True(back.Client.Welcomed);
    }

    [Fact]
    public void Moderation_calls_do_nothing_on_a_guest_session()
    {
        var host = Host();
        var guest = Guest(2);
        bool raised = false;
        guest.BansChanged += _ => raised = true;

        Assert.False(guest.Hosting);
        Assert.False(guest.Kick(1, "Removed by host", ban: true));
        Assert.False(guest.Unban(1));
        guest.LoadBans([5, 6]);

        Assert.Empty(guest.Bans);
        Assert.False(raised);
        Assert.Empty(host.Bans);
    }

    [Fact]
    public void The_host_cannot_kick_its_own_seat()
    {
        var host = Host();
        Assert.False(host.Kick(1, "Removed by host", ban: true));
        Assert.Empty(host.Bans);
        Assert.True(host.Client.Welcomed || host.Failure == null);
    }

    [Fact]
    public void Reporting_opens_the_players_profile_and_sends_nothing_to_the_host()
    {
        var platform = new FakeLobbyPlatform();
        platform.OpenProfile(76561197960287930);
        platform.OpenProfile(5);
        Assert.Equal([76561197960287930UL, 5UL], platform.ProfilesOpened);
        Assert.Empty(platform.Writes);
    }
}
