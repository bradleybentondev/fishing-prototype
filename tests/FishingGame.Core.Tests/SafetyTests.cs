using FishingGame.Core.Game;
using FishingGame.Core.Net;
using FishingGame.Core.Progression;
using FishingGame.Core.Social;

namespace FishingGame.Core.Tests;

/// <summary>
/// Safety before public testing: the chat filter, kicks and bans, vote kick, and the local block and mute list.
/// The host enforces removal; each player enforces what they hide for themselves.
/// </summary>
public sealed class SafetyTests : IDisposable
{
    private const ulong HostId = Lobby.HostId;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fg-social-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static ChatFilter DefaultFilter() =>
        ChatFilter.LoadFile(Path.Combine(AppContext.BaseDirectory, "data", "chat", "blocked_words.txt"));

    /// <summary>A client with its raw transport, so a test can also send packets as that player.</summary>
    private static (GameClient Client, ITransport Net) Seat(Lobby lobby, ulong id)
    {
        var net = lobby.Hub.Connect(id);
        var client = new GameClient(net, HostId, Lobby.Roster);
        lobby.Host.AddMember(id);
        client.Connect();
        lobby.Clients.Add(client);
        return (client, net);
    }

    private static List<GameClient> JoinAll(Lobby lobby, params ulong[] ids)
    {
        var clients = ids.Select(id => lobby.Join(id)).ToList();
        lobby.Run(1, () => clients.All(c => c.Welcomed));
        Assert.All(clients, c => Assert.True(c.Welcomed));
        lobby.Run(0.5); // let everyone hear about everyone
        return clients;
    }

    /// <summary>Joins a player again after they were removed: a fresh client on the same Steam ID.</summary>
    private static GameClient Rejoin(Lobby lobby, GameClient old, ulong id)
    {
        lobby.Clients.Remove(old);
        var c = lobby.Join(id);
        lobby.Run(1, () => c.Welcomed || c.RemovedReason != null);
        return c;
    }

    // ---- Chat filter ----

    [Theory]
    [InlineData("you are a shit head", "you are a **** head")]
    [InlineData("SHIT", "****")]
    [InlineData("Shit!", "****!")]
    [InlineData("(shit)", "(****)")]
    [InlineData("what the Fuck", "what the ****")]
    [InlineData("hey bitch.", "hey *****.")]
    public void Blocked_words_are_masked_with_asterisks_of_the_same_length(string text, string expected) =>
        Assert.Equal(expected, DefaultFilter().Apply(text));

    [Theory]
    [InlineData("5h1t", "****")]
    [InlineData("$h!t", "****")]
    [InlineData("a$$", "***")]
    [InlineData("@ss", "***")]
    [InlineData("b!tch", "*****")]
    [InlineData("sh1t happens", "**** happens")]
    [InlineData("f.u.c.k", "*******")]
    [InlineData("b-i-t-c-h", "*********")]
    [InlineData("fuuuuuck", "********")]
    [InlineData("shiiiit", "*******")]
    [InlineData("ASSSSS", "******")]
    [InlineData("shït", "****")]
    [InlineData("you.shit", "you.****")]
    [InlineData("fucking", "*******")]
    [InlineData("shits", "*****")]
    [InlineData("assholes", "********")]
    [InlineData("damned", "******")]
    [InlineData("crappy", "******")]
    [InlineData("motherfucker", "************")]
    public void Case_leetspeak_repeats_separators_and_endings_are_seen_through(string text, string expected) =>
        Assert.Equal(expected, DefaultFilter().Apply(text));

    [Theory]
    [InlineData("class")]
    [InlineData("Classic glass of grass")]
    [InlineData("assassin")]
    [InlineData("assess the bassoon")]
    [InlineData("pass the passage")]
    [InlineData("Scunthorpe")]
    [InlineData("scrap")]
    [InlineData("hello shell")]
    [InlineData("as")]
    [InlineData("Dickens analysis")]
    [InlineData("I caught a 455 cm fish for 1000 coins")]
    [InlineData("P.S. see you at 5pm. U.S.A. rocks!")]
    [InlineData("wow!!! nice cast :)")]
    [InlineData("the bassist's mass")]
    public void Innocent_words_that_contain_a_blocked_word_pass(string text) =>
        Assert.Equal(text, DefaultFilter().Apply(text));

    [Fact]
    public void An_ambiguous_one_is_tried_as_i_and_as_l()
    {
        var filter = new ChatFilter(["hell"]);
        Assert.Equal("****", filter.Apply("he11"));
        Assert.Equal("hello shell", filter.Apply("hello shell"));
        Assert.Equal("Well ****!", filter.Apply("Well hell!"));
    }

    [Fact]
    public void Letters_may_repeat_but_a_real_double_letter_is_required()
    {
        var filter = new ChatFilter(["ass"]);
        Assert.Equal("as a", filter.Apply("as a")); // one s is not "ass"
        Assert.Equal("*****", filter.Apply("aasss"));
    }

    [Fact]
    public void Word_lists_ignore_comments_and_blank_lines_and_a_missing_file_is_empty()
    {
        var filter = ChatFilter.FromText("# comment\n\n  Frog \r\n*toad\n#hidden\n");
        Assert.Equal(2, filter.WordCount);
        Assert.Equal("a **** and *****", filter.Apply("a frog and toads"));
        Assert.Equal("********", filter.Apply("bulltoad"));
        Assert.Equal("*****?", ChatFilter.FromText("frog").Apply("frogs?"));
        Assert.Equal("froglet-ish", ChatFilter.FromText("frog").Apply("froglet-ish")); // not a listed ending, so a longer word stays

        var missing = ChatFilter.LoadFile(Path.Combine(_dir, "nope.txt"));
        Assert.Equal(0, missing.WordCount);
        Assert.Equal("shit", missing.Apply("shit"));
        Assert.Equal("shit", ChatFilter.Empty.Apply("shit"));
    }

    [Fact]
    public void The_shipped_word_list_loads()
    {
        var filter = DefaultFilter();
        Assert.True(filter.WordCount >= 10);
        Assert.False(filter.IsClean("this is shit"));
        Assert.True(filter.IsClean("nice walleye, what bait?"));
    }

    [Fact]
    public void The_filter_never_throws_and_never_changes_length()
    {
        var filter = DefaultFilter();
        var rng = new Random(9);
        const string alphabet = "abcsfuktih1345!@$.-_ *\u00E9\u200B\uD83D\uDE00xyz\n\t";
        for (int i = 0; i < 20_000; i++)
        {
            var chars = new char[rng.Next(0, 60)];
            for (int c = 0; c < chars.Length; c++) chars[c] = alphabet[rng.Next(alphabet.Length)];
            var text = new string(chars);
            Assert.Equal(text.Length, filter.Apply(text).Length);
        }
    }

    // ---- Chat through the host and the receivers ----

    [Fact]
    public void The_host_filters_chat_for_everyone()
    {
        var lobby = new Lobby(chatFilter: DefaultFilter());
        var (a, b) = (lobby.Join(2), lobby.Join(3));
        var got = new[] { new List<string>(), new List<string>() };
        a.ChatReceived += m => got[0].Add(m.Text);
        b.ChatReceived += m => got[1].Add(m.Text);
        lobby.Run(1, () => a.Welcomed && b.Welcomed);

        a.Chat("what the shit");
        a.Chat("nice cast");
        lobby.Run(0.5);

        Assert.Equal(["what the ****", "nice cast"], got[0]);
        Assert.Equal(got[0], got[1]);
    }

    [Fact]
    public void Receivers_apply_their_own_filter_even_when_the_host_does_not()
    {
        var lobby = new Lobby(); // a host with no filter, as a modified one would be
        var (a, b) = (lobby.Join(2), lobby.Join(3));
        b.ChatFilter = DefaultFilter();
        var got = new[] { new List<string>(), new List<string>() };
        a.ChatReceived += m => got[0].Add(m.Text);
        b.ChatReceived += m => got[1].Add(m.Text);
        lobby.Run(1, () => a.Welcomed && b.Welcomed);

        a.Chat("what the shit");
        lobby.Run(0.5);

        Assert.Equal(["what the shit"], got[0]);
        Assert.Equal(["what the ****"], got[1]);
    }

    // ---- Kick and ban ----

    [Fact]
    public void Kick_tells_the_player_and_removes_them_for_everyone_else()
    {
        var lobby = new Lobby();
        var (a, b) = (lobby.Join(2), lobby.Join(3));
        Kicked? seen = null;
        a.KickedReceived += k => seen = k;
        var left = new List<ulong>();
        b.PlayerLeft += left.Add;
        lobby.Run(1, () => a.Welcomed && b.Welcomed && a.Others.Count == 1 && b.Others.Count == 1);

        Assert.True(lobby.Host.Kick(2, "spamming", ban: false));
        lobby.Run(0.5);

        Assert.Equal(new Kicked("spamming", false), seen);
        Assert.Equal("Removed by host: spamming", a.RemovedReason);
        Assert.Equal([2UL], left);
        Assert.DoesNotContain(2UL, lobby.Host.Players);
        Assert.Empty(lobby.Host.Bans);
        Assert.Equal([3UL], b.PlayerIds);
        Assert.Empty(a.PlayerIds);

        // The kicked client sends nothing more and hears nothing more, and the host would drop it anyway.
        var chat = new List<ChatLine>();
        b.ChatReceived += chat.Add;
        a.Chat("still here?");
        lobby.Run(0.5);
        Assert.Empty(chat);
    }

    [Fact]
    public void A_kicked_player_who_is_not_banned_can_join_again()
    {
        var lobby = new Lobby();
        var a = lobby.Join(2);
        lobby.Run(1, () => a.Welcomed);

        lobby.Host.Kick(2, "go away", ban: false);
        lobby.Host.RemoveMember(2);
        lobby.Run(0.2);
        var again = Rejoin(lobby, a, 2);

        Assert.True(again.Welcomed);
        Assert.Null(again.RemovedReason);
        Assert.Contains(2UL, lobby.Host.Players);
    }

    [Fact]
    public void The_same_client_can_try_again_after_being_removed_with_a_new_join()
    {
        var lobby = new Lobby();
        var a = lobby.Join(2);
        lobby.Run(1, () => a.Welcomed);
        lobby.Host.Kick(2, "", ban: false);
        lobby.Run(0.2);
        Assert.Equal("Removed by host", a.RemovedReason);

        lobby.Host.AddMember(2);
        a.NewJoin();
        a.Connect();
        lobby.Run(1, () => a.Welcomed);

        Assert.Null(a.RemovedReason);
        Assert.True(a.Welcomed);
    }

    [Fact]
    public void The_host_cannot_kick_itself_and_a_stranger_is_only_banned_not_kicked()
    {
        var lobby = new Lobby(localPlayerId: 10);
        Assert.False(lobby.Host.Kick(HostId, "me", ban: true));
        Assert.False(lobby.Host.Kick(10, "my seat", ban: true));
        Assert.False(lobby.Host.Kick(0, "nobody", ban: true));
        Assert.False(lobby.Host.Kick(77, "not here", ban: false));
        Assert.Empty(lobby.Host.Bans);

        Assert.True(lobby.Host.Kick(77, "left already", ban: true));
        Assert.Equal([77UL], lobby.Host.Bans);
        lobby.Host.LoadBans([10, HostId]);
        Assert.Equal([77UL], lobby.Host.Bans);
    }

    [Fact]
    public void Kick_reasons_are_cleaned_and_capped()
    {
        var lobby = new Lobby();
        var a = lobby.Join(2);
        lobby.Run(1, () => a.Welcomed);
        lobby.Host.Kick(2, "bad\u0007 " + new string('x', 500), ban: false);
        lobby.Run(0.2);

        Assert.NotNull(a.RemovedReason);
        Assert.True(a.RemovedReason!.Length <= "Removed by host: ".Length + ProtocolLimits.MaxKickReasonChars);
        Assert.DoesNotContain('\u0007', a.RemovedReason);
    }

    [Fact]
    public void A_ban_is_reported_in_a_form_lobby_metadata_can_store()
    {
        var lobby = new Lobby();
        var changes = new List<ulong[]>();
        lobby.Host.BansChanged += bans => changes.Add([.. bans]);
        JoinAll(lobby, 2, 3);

        lobby.Host.Kick(3, "x", ban: true);
        lobby.Host.Kick(2, "y", ban: true);
        lobby.Host.Kick(2, "again", ban: true); // already banned: no second event

        Assert.Equal(2, changes.Count);
        Assert.Equal(new ulong[] { 2, 3 }, changes[^1].Order());
        var stored = LobbyMetadata.EncodeBans(changes[^1]);
        Assert.Equal("2,3", stored);
        Assert.Equal(new ulong[] { 2, 3 }, LobbyMetadata.DecodeBans(stored).Order());
        Assert.Equal(lobby.Host.Bans.Order(), LobbyMetadata.DecodeBans(stored).Order());
    }

    [Fact]
    public void A_banned_player_who_comes_back_is_refused_once_and_never_welcomed()
    {
        var lobby = new Lobby();
        var (a, b) = (lobby.Join(2), lobby.Join(3));
        lobby.Run(1, () => a.Welcomed && b.Welcomed);

        lobby.Host.Kick(2, "cheating", ban: true);
        lobby.Host.RemoveMember(2); // Steam reports the departure too
        lobby.Run(0.2);
        Assert.Equal("Banned by host: cheating", a.RemovedReason);
        lobby.Clients.Remove(a);

        // Steam lets them back in: they are a lobby member again and say Hello three times.
        var net = lobby.Hub.Connect(2);
        lobby.Host.AddMember(2);
        var hello = MessageCodec.Encode(new Hello(ProtocolLimits.ProtocolVersion, "dev", ContentHash.Of(Lobby.Roster), 5));
        for (int i = 0; i < 3; i++) net.Send(HostId, hello, Delivery.Reliable);
        lobby.Run(1);

        var inbox = new List<ReceivedPacket>();
        net.Receive(inbox, 100);
        var replies = inbox.Select(p => { ServerCodec.TryDecode(p.Data, out var m, out _); return m; }).ToList();
        Assert.Equal(new Kicked("You are banned from this lobby", true), Assert.Single(replies));
        Assert.DoesNotContain(2UL, lobby.Host.Players);
        Assert.Equal([3UL], b.PlayerIds); // the other player never saw them
    }

    [Fact]
    public void A_banned_client_object_shows_the_ban_and_never_welcomes()
    {
        var lobby = new Lobby();
        lobby.Host.Kick(2, "earlier", ban: true);
        var a = lobby.Join(2);
        Kicked? seen = null;
        a.KickedReceived += k => seen = k;
        lobby.Run(1);

        Assert.False(a.Welcomed);
        Assert.True(seen?.Banned);
        Assert.StartsWith("Banned by host", a.RemovedReason);
        Assert.Empty(lobby.Host.Players);
    }

    [Fact]
    public void Bans_loaded_from_metadata_hold_on_a_fresh_host()
    {
        var lobby = new Lobby();
        var changes = 0;
        lobby.Host.BansChanged += _ => changes++;
        lobby.Host.LoadBans(LobbyMetadata.DecodeBans("2,notanid,0,9"));
        Assert.Equal(0, changes);
        Assert.Equal(new ulong[] { 2, 9 }, lobby.Host.Bans.Order());

        var banned = lobby.Join(2);
        var fine = lobby.Join(3);
        lobby.Run(1, () => fine.Welcomed);
        lobby.Run(0.2);

        Assert.True(fine.Welcomed);
        Assert.False(banned.Welcomed);
        Assert.StartsWith("Banned by host", banned.RemovedReason);
        Assert.Equal([3UL], lobby.Host.Players);
    }

    [Fact]
    public void Loading_a_ban_for_someone_already_in_the_lobby_kicks_them()
    {
        var lobby = new Lobby();
        var (a, b) = (lobby.Join(2), lobby.Join(3));
        lobby.Run(1, () => a.Welcomed && b.Welcomed);

        lobby.Host.LoadBans([2]);
        lobby.Run(0.3);

        Assert.StartsWith("Banned by host", a.RemovedReason);
        Assert.Equal([3UL], b.PlayerIds);
    }

    [Fact]
    public void Unban_lets_the_player_in_again_and_reports_the_change()
    {
        var lobby = new Lobby();
        var changes = new List<int>();
        lobby.Host.BansChanged += bans => changes.Add(bans.Count);
        var a = lobby.Join(2);
        lobby.Run(1, () => a.Welcomed);
        lobby.Host.Kick(2, "x", ban: true);
        lobby.Run(0.2);

        Assert.True(lobby.Host.Unban(2));
        Assert.False(lobby.Host.Unban(2));
        Assert.Equal([1, 0], changes);

        var back = Rejoin(lobby, a, 2);
        Assert.True(back.Welcomed);
    }

    // ---- Vote kick ----

    [Fact]
    public void A_vote_kick_message_round_trips_and_has_its_own_rate_limit()
    {
        var bytes = MessageCodec.Encode(new VoteKick(76561197960287930UL), 9);
        Assert.Equal((byte)16, bytes[0]);
        Assert.True(MessageCodec.TryDecode(bytes, out var m, out var session, out _));
        Assert.Equal(new VoteKick(76561197960287930UL), m);
        Assert.Equal(9u, session);
        Assert.False(MessageCodec.TryDecode(MessageCodec.Encode(new VoteKick(0), 9), out _, out _));

        var gate = new HostMessageGate();
        gate.AddMember(5);
        gate.MarkGreeted(5, 9);
        var vote = MessageCodec.Encode(new VoteKick(7), 9);
        Assert.Equal(GateVerdict.Accepted, gate.Accept(5, vote, 0).Verdict);
        Assert.Equal(GateVerdict.Accepted, gate.Accept(5, vote, 0).Verdict);
        Assert.Equal(DropReason.RateLimited, gate.Accept(5, vote, 0.1).Reason);
        Assert.Equal(GateVerdict.Accepted, gate.Accept(5, vote, 5.2).Verdict);
    }

    [Fact]
    public void Kicked_messages_with_a_bad_flag_or_too_long_a_reason_are_refused()
    {
        var bytes = ServerCodec.Encode(new Kicked("bye", true));
        bytes[^1] = 2;
        Assert.False(ServerCodec.TryDecode(bytes, out _, out _));
        Assert.True(ServerCodec.TryDecode(
            ServerCodec.Encode(new Kicked(new string('x', ProtocolLimits.MaxKickReasonChars), false)), out _, out _));
        var w = new PacketWriter();
        w.U8((byte)ServerMessageType.Kicked);
        w.Str(new string('x', ProtocolLimits.MaxKickReasonBytes + 1));
        w.U8(0);
        Assert.False(ServerCodec.TryDecode(w.ToArray(), out _, out _));
    }

    [Fact]
    public void A_majority_of_the_other_players_kicks_without_a_ban()
    {
        var lobby = new Lobby();
        var c = JoinAll(lobby, 2, 3, 4, 5); // target 5: three possible voters, so two votes are needed
        var left = new List<ulong>();
        c[0].PlayerLeft += left.Add;

        c[0].VoteKick(5);
        lobby.Run(0.3);
        Assert.Contains(5UL, lobby.Host.Players);
        Assert.Null(c[3].RemovedReason);

        c[1].VoteKick(5);
        lobby.Run(0.3);

        Assert.DoesNotContain(5UL, lobby.Host.Players);
        Assert.Equal("Removed by host: Removed by vote", c[3].RemovedReason);
        Assert.Equal([5UL], left);
        Assert.Empty(lobby.Host.Bans);
    }

    [Fact]
    public void A_minority_does_not_kick_and_repeat_votes_count_once()
    {
        var lobby = new Lobby();
        var c = JoinAll(lobby, 2, 3, 4, 5);

        // One player voting again and again is still one vote (the rate limit lets two through).
        c[0].VoteKick(5);
        c[0].VoteKick(5);
        lobby.Run(0.5);
        Assert.Contains(5UL, lobby.Host.Players);

        // Three players: the target's two possible voters must both agree.
        var small = new Lobby();
        var s = JoinAll(small, 2, 3, 4);
        s[0].VoteKick(4);
        small.Run(0.3);
        Assert.Contains(4UL, small.Host.Players);
        s[1].VoteKick(4);
        small.Run(0.3);
        Assert.DoesNotContain(4UL, small.Host.Players);
    }

    [Fact]
    public void A_player_kicked_by_vote_can_rejoin()
    {
        var lobby = new Lobby();
        var c = JoinAll(lobby, 2, 3, 4);
        c[0].VoteKick(4);
        c[1].VoteKick(4);
        lobby.Run(0.3);
        Assert.StartsWith("Removed by host", c[2].RemovedReason);

        lobby.Host.RemoveMember(4);
        var back = Rejoin(lobby, c[2], 4);

        Assert.True(back.Welcomed);
        Assert.Contains(4UL, lobby.Host.Players);
        Assert.Empty(lobby.Host.Bans);
    }

    [Fact]
    public void Invalid_votes_are_refused_as_not_allowed()
    {
        var lobby = new Lobby(localPlayerId: 10);
        var (a, aNet) = Seat(lobby, 2);
        var host = Seat(lobby, 10).Client; // the host's own seat
        JoinAll(lobby, 3);
        lobby.Host.AddMember(50); // a member who never said Hello
        lobby.Run(1, () => a.Welcomed && host.Welcomed);
        var refused = new List<ActionRejected>();
        a.Refused += refused.Add;

        void Vote(ulong target)
        {
            aNet.Send(HostId, MessageCodec.Encode(new VoteKick(target), a.SessionId), Delivery.Reliable);
            lobby.Run(5.1); // past the rate limit's refill
        }
        Vote(2); // yourself
        Vote(10); // the host's seat
        Vote(HostId); // the host itself
        Vote(99); // nobody
        Vote(50); // not greeted

        Assert.Equal(5, refused.Count);
        Assert.All(refused, r => Assert.Equal(new ActionRejected(MessageType.VoteKick, RejectCode.NotAllowed), r));
        Assert.Equal(new ulong[] { 2, 3, 10 }, lobby.Host.Players.Order());
    }

    [Fact]
    public void Votes_expire_after_two_minutes()
    {
        var lobby = new Lobby();
        var c = JoinAll(lobby, 2, 3, 4, 5);
        c[0].VoteKick(5);
        lobby.Run(GameHost.VoteLifetimeSeconds + 1);

        c[1].VoteKick(5); // the first vote is stale, so this is only one live vote of three players
        lobby.Run(0.3);
        Assert.Contains(5UL, lobby.Host.Players);

        c[2].VoteKick(5); // two live votes now
        lobby.Run(0.3);
        Assert.DoesNotContain(5UL, lobby.Host.Players);
    }

    [Fact]
    public void Votes_are_cleared_when_the_voter_or_the_target_leaves()
    {
        // Five players, target 6: three of four possible voters are needed.
        var lobby = new Lobby();
        var c = JoinAll(lobby, 2, 3, 4, 5, 6);
        c[0].VoteKick(6);
        c[1].VoteKick(6);
        lobby.Run(0.3);
        Assert.Contains(6UL, lobby.Host.Players);

        // Voter 2 leaves and comes back: their old vote must not count.
        lobby.Host.RemoveMember(2);
        var back = Rejoin(lobby, c[0], 2);
        Assert.True(back.Welcomed);
        c[2].VoteKick(6);
        lobby.Run(0.3);
        Assert.Contains(6UL, lobby.Host.Players);

        // The target leaves and comes back: the votes against them don't follow.
        lobby.Host.RemoveMember(6);
        var target = Rejoin(lobby, c[4], 6);
        Assert.True(target.Welcomed);
        c[3].VoteKick(6);
        lobby.Run(0.3);
        Assert.Contains(6UL, lobby.Host.Players);
    }

    // ---- Hiding players locally ----

    [Fact]
    public void Blocked_and_muted_players_are_hidden_from_that_receiver_only()
    {
        var lobby = new Lobby();
        var c = JoinAll(lobby, 2, 3, 4); // 2 talks; 3 blocks 2; 4 mutes 2
        c[1].Social = new SocialFilter();
        c[1].Social!.Block(2);
        c[2].Social = new SocialFilter();
        c[2].Social!.Mute(2);
        var got = c.Select(_ => new List<string>()).ToArray();
        for (int i = 0; i < c.Count; i++) { int n = i; c[n].ChatReceived += m => got[n].Add(m.Text); }

        c[0].Chat("hello lake");
        c[1].Chat("hi back");
        lobby.Run(0.5);

        Assert.Equal(["hello lake", "hi back"], got[0]);
        Assert.Equal(["hi back"], got[1]);
        Assert.Equal(["hi back"], got[2]);
        Assert.True(c[1].IsHidden(2));
        Assert.True(c[2].IsHidden(2));
        Assert.False(c[0].IsHidden(2));

        c[2].Social!.Unmute(2);
        c[0].Chat("again");
        lobby.Run(0.5);
        Assert.Contains("again", got[2]);
        Assert.DoesNotContain("again", got[1]);
    }

    [Fact]
    public void A_reconnecting_guest_is_still_filtered_and_still_blocked()
    {
        var lobby = new Lobby(chatFilter: DefaultFilter());
        var c = JoinAll(lobby, 2, 3);
        c[1].Social = new SocialFilter();
        c[1].Social!.Block(2);
        var got = new List<string>();
        c[1].ChatReceived += m => got.Add(m.Text);

        // Player 3 restarts their join (a reconnect) and then 2 does the same.
        c[1].NewJoin();
        c[1].Connect();
        c[0].NewJoin();
        c[0].Connect();
        lobby.Run(1, () => c.All(x => x.Welcomed));
        Assert.All(c, x => Assert.True(x.Welcomed));
        Assert.Equal([2UL, 3UL], lobby.Host.Players.Order());

        c[0].Chat("blocked talk");
        lobby.Run(0.3);
        Assert.Empty(got);

        var fromHost = new List<string>();
        c[0].ChatReceived += m => fromHost.Add(m.Text);
        c[1].Chat("what the shit");
        lobby.Run(0.3);
        Assert.Equal(["what the ****"], fromHost);
        Assert.Equal(new ulong[] { 2, 3 }, c[1].PlayerIds.Order());
    }

    [Fact]
    public void The_player_list_includes_self_and_follows_joins_and_leaves()
    {
        var lobby = new Lobby();
        var a = lobby.Join(2);
        int changes = 0;
        a.RosterChanged += () => changes++;
        Assert.Empty(a.PlayerIds);
        lobby.Run(1, () => a.Welcomed);
        Assert.Equal([2UL], a.PlayerIds);

        var b = lobby.Join(3);
        lobby.Run(1, () => a.Others.ContainsKey(3));
        Assert.Equal([2UL, 3UL], a.PlayerIds);

        lobby.Host.RemoveMember(3);
        lobby.Run(0.3);
        Assert.Equal([2UL], a.PlayerIds);
        Assert.True(changes >= 3);
    }

    // ---- Both seats of the two-player lake ----

    [Fact]
    public void The_host_seat_cannot_be_voted_off_but_can_vote_off_the_guest_who_can_rejoin()
    {
        var hub = new LoopbackHub();
        var host = new LakeSession(hub.Connect(1), 1, Lobby.Roster, new Random(31));
        var guest = new LakeSession(hub.Connect(2), 1, Lobby.Roster, new Random(32));
        void Tick(LakeSession g, int steps)
        {
            for (int i = 0; i < steps; i++) { hub.Advance(.025); g.Tick(.025); host.Tick(.025); }
        }

        host.AddMember(2);
        Tick(guest, 60);
        Assert.True(guest.Client.Welcomed);

        var refused = new List<ActionRejected>();
        guest.Client.Refused += refused.Add;
        guest.Client.VoteKick(1);
        Tick(guest, 10);
        Assert.Equal([new ActionRejected(MessageType.VoteKick, RejectCode.NotAllowed)], refused);
        Assert.True(guest.Client.Welcomed);
        Assert.Null(guest.Client.RemovedReason);

        host.Client.VoteKick(2);
        Tick(guest, 10);
        Assert.Equal("Removed by host: Removed by vote", guest.Client.RemovedReason);
        Assert.Empty(host.Client.Others);

        // The guest restarts and the owner seats them again.
        var again = new LakeSession(hub.Connect(2), 1, Lobby.Roster, new Random(33));
        host.RemoveMember(2);
        host.AddMember(2);
        Tick(again, 60);
        Assert.True(again.Client.Welcomed);
        Assert.Null(again.Client.RemovedReason);
        Assert.Single(host.Client.Others);
    }

    [Fact]
    public void Each_seat_hides_the_other_when_it_blocks_them()
    {
        var hub = new LoopbackHub();
        var host = new LakeSession(hub.Connect(1), 1, Lobby.Roster, new Random(31));
        var guest = new LakeSession(hub.Connect(2), 1, Lobby.Roster, new Random(32));
        host.AddMember(2);
        for (int i = 0; i < 60; i++) { hub.Advance(.025); guest.Tick(.025); host.Tick(.025); }
        Assert.True(guest.Client.Welcomed && host.Client.Welcomed);

        var hostSaw = new List<string>();
        var guestSaw = new List<string>();
        host.Client.ChatReceived += m => hostSaw.Add(m.Text);
        guest.Client.ChatReceived += m => guestSaw.Add(m.Text);
        guest.Client.Social = new SocialFilter();
        guest.Client.Social.Block(1);

        host.Client.Chat("from host");
        guest.Client.Chat("from guest");
        for (int i = 0; i < 20; i++) { hub.Advance(.025); guest.Tick(.025); host.Tick(.025); }

        Assert.Equal(["from host", "from guest"], hostSaw);
        Assert.Equal(["from guest"], guestSaw);
    }

    // ---- The block list on disk ----

    [Fact]
    public void Blocks_survive_a_restart_as_versioned_json()
    {
        var path = Path.Combine(_dir, "social", "blocks.json");
        var first = SocialFilter.Load(path);
        Assert.Equal(LoadStatus.New, first.Status);
        Assert.True(first.Block(76561197960287930));
        Assert.True(first.Block(5));
        Assert.False(first.Block(5));
        Assert.False(first.Block(0));
        first.Mute(8);

        Assert.False(File.Exists(path + ".tmp"));
        Assert.Contains("\"version\": 1", File.ReadAllText(path));

        var second = SocialFilter.Load(path);
        Assert.Equal(LoadStatus.Loaded, second.Status);
        Assert.Equal(new ulong[] { 5, 76561197960287930 }, second.Blocked.Order());
        Assert.True(second.IsHidden(5));
        Assert.False(second.IsHidden(8));
        Assert.False(second.IsMuted(8));

        Assert.True(second.Unblock(5));
        Assert.Equal([76561197960287930UL], SocialFilter.Load(path).Blocked);
    }

    [Fact]
    public void A_blocked_players_name_is_the_placeholder_until_unblocked_and_after_a_restart()
    {
        const string steamName = "xX_DistinctiveAngler_Xx";
        var path = Path.Combine(_dir, "social", "blocks.json");
        var filter = SocialFilter.Load(path);
        Assert.Equal(steamName, filter.DisplayName(42, steamName));

        filter.Block(42);
        Assert.Equal(SocialFilter.BlockedName, filter.DisplayName(42, steamName));
        Assert.DoesNotContain("Distinctive", filter.DisplayName(42, steamName));
        Assert.Equal("Other", filter.DisplayName(43, "Other")); // only the blocked player is hidden

        // Rejoining (a new run that loads the saved list) still shows the placeholder.
        var again = SocialFilter.Load(path);
        Assert.Equal(SocialFilter.BlockedName, again.DisplayName(42, steamName));

        // A mute greys the player but keeps the name; an unblock brings the name back.
        again.Mute(43);
        Assert.Equal("Other", again.DisplayName(43, "Other"));
        Assert.True(again.Unblock(42));
        Assert.Equal(steamName, again.DisplayName(42, steamName));
    }

    [Fact]
    public void A_corrupt_block_list_is_backed_up_and_starts_empty()
    {
        Directory.CreateDirectory(_dir);
        foreach (var junk in new[] { "{not json", "", "null", "[1,2]", "{\"version\":0}", "{\"version\":\"x\"}" })
        {
            var path = Path.Combine(_dir, $"junk-{junk.Length}-{Math.Abs(junk.GetHashCode())}.json");
            File.WriteAllText(path, junk);

            var filter = SocialFilter.Load(path);

            Assert.Equal(LoadStatus.RecoveredFromCorrupt, filter.Status);
            Assert.Empty(filter.Blocked);
            Assert.Equal(junk, File.ReadAllText(path + ".bak"));

            Assert.True(filter.Block(9)); // and it recovers by saving a good file
            Assert.Equal([9UL], SocialFilter.Load(path).Blocked);
        }
    }

    [Fact]
    public void A_list_from_a_newer_game_is_left_alone_and_bad_entries_are_dropped()
    {
        Directory.CreateDirectory(_dir);
        var future = Path.Combine(_dir, "future.json");
        File.WriteAllText(future, "{\"version\":99,\"blocked\":[\"5\"]}");
        var tooNew = SocialFilter.Load(future);
        Assert.Equal(LoadStatus.TooNew, tooNew.Status);
        Assert.True(tooNew.Block(7)); // applies for this session
        Assert.True(tooNew.IsHidden(7));
        Assert.True(tooNew.SaveFailed);
        Assert.Equal("{\"version\":99,\"blocked\":[\"5\"]}", File.ReadAllText(future));

        var messy = Path.Combine(_dir, "messy.json");
        File.WriteAllText(messy, "{\"version\":1,\"blocked\":[\"5\",\"abc\",\"-3\",\"0\",\"\",null,\"7\",\"99999999999999999999999\"]}");
        Assert.Equal(new ulong[] { 5, 7 }, SocialFilter.Load(messy).Blocked.Order());
    }

    [Fact]
    public void The_block_list_never_throws_on_a_bad_path_or_a_failed_write()
    {
        Directory.CreateDirectory(_dir);
        var folder = Path.Combine(_dir, "folder");
        Directory.CreateDirectory(folder);
        var asDirectory = SocialFilter.Load(folder); // a folder where the file should be
        Assert.Empty(asDirectory.Blocked);
        Assert.True(asDirectory.Block(3)); // the write fails; the block still holds
        Assert.True(asDirectory.SaveFailed);
        Assert.True(asDirectory.IsBlocked(3));

        var file = Path.Combine(_dir, "a-file");
        File.WriteAllText(file, "x");
        var underFile = SocialFilter.Load(Path.Combine(file, "blocks.json")); // the parent is a file
        Assert.True(underFile.Block(4));
        Assert.True(underFile.SaveFailed);

        var memory = new SocialFilter();
        Assert.True(memory.Block(1));
        Assert.True(memory.Save());
        Assert.False(memory.SaveFailed);
    }

    [Fact]
    public void Changes_are_announced()
    {
        var filter = new SocialFilter();
        int changes = 0;
        filter.Changed += () => changes++;
        filter.Block(1);
        filter.Block(1);
        filter.Mute(2);
        filter.Unmute(2);
        filter.Unblock(1);
        filter.Unblock(1);
        Assert.Equal(4, changes);
    }
}
