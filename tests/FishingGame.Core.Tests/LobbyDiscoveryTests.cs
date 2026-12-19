using FishingGame.Core.Net;

namespace FishingGame.Core.Tests;

/// <summary>Lobby listings, the filter, the public-rooms gate, owner-written metadata and the browser.</summary>
public class LobbyDiscoveryTests
{
    private const string Build = "lake-3";
    private const ulong Hash = 0xDEADBEEF12345678;
    private const ulong Friend = 8, Third = 9;

    private static LobbyListing Listing(
        LobbyVisibility visibility = LobbyVisibility.FriendsOnly, string region = "US", int players = 3, int max = 12,
        bool noSpoilers = false, string build = Build, ushort protocol = ProtocolLimits.ProtocolVersion, ulong hash = Hash,
        ulong id = FakeLobbyPlatform.LobbyA, string name = "Sam's lake") =>
        new(id, name, visibility, region, players, max, build, protocol, hash, noSpoilers);

    private static Dictionary<string, string> Metadata(LobbyListing listing) =>
        listing.Encode().ToDictionary(p => p.Key, p => p.Value);

    private static LobbyListing? Read(Dictionary<string, string> data, ulong id = FakeLobbyPlatform.LobbyA) =>
        LobbyListing.Decode(id, key => data.GetValueOrDefault(key));

    private static readonly LobbyCompat Compat = new(Build, ProtocolLimits.ProtocolVersion, Hash);

    // ---- Listing metadata ----

    [Fact]
    public void A_listing_survives_encode_and_decode()
    {
        foreach (var visibility in Enum.GetValues<LobbyVisibility>())
        {
            var listing = Listing(visibility, noSpoilers: true);
            Assert.Equal(listing, Read(Metadata(listing)));
        }
        var data = Metadata(Listing());
        Assert.Equal("fg_game lake-3|fg_name Sam's lake|fg_vis friends|fg_region US|fg_occ 3/12|fg_proto 2|fg_packs deadbeef12345678|fg_nospoil 0".Split('|'),
            data.Select(p => p.Key + " " + p.Value));
    }

    [Fact]
    public void Metadata_values_stay_small_enough_for_steam()
    {
        var listing = Listing(name: new string('x', 500), region: "a-very-long-region-name");
        foreach (var (key, value) in listing.Encode()) Assert.True(value.Length <= 64, $"{key}: {value.Length}");
        Assert.Equal(LobbyDiscovery.MaxNameChars, Read(Metadata(listing))!.Name.Length);
        Assert.Equal(LobbyDiscovery.MaxRegionChars, Read(Metadata(listing))!.Region.Length);
    }

    [Fact]
    public void Unknown_or_missing_visibility_reads_as_private()
    {
        var data = Metadata(Listing());
        foreach (var junk in new[] { "", "PUBLIC", "everyone", "friends ", "0" })
        {
            data[LobbyMetadata.Visibility] = junk;
            Assert.Equal(LobbyVisibility.Private, Read(data)!.Visibility);
        }
        data.Remove(LobbyMetadata.Visibility);
        Assert.Equal(LobbyVisibility.Private, Read(data)!.Visibility);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("3")]
    [InlineData("3/")]
    [InlineData("/12")]
    [InlineData("-1/12")]
    [InlineData("5/3")]
    [InlineData("0/0")]
    [InlineData("1/13")]
    [InlineData("1/999999999999")]
    [InlineData("a/b")]
    [InlineData("1/2/3")]
    [InlineData("1 / 2")]
    public void A_nonsense_occupancy_makes_the_listing_unusable(string? occupancy)
    {
        var data = Metadata(Listing());
        if (occupancy == null) data.Remove(LobbyMetadata.Occupancy);
        else data[LobbyMetadata.Occupancy] = occupancy;
        Assert.Null(Read(data));
    }

    [Fact]
    public void A_lobby_without_our_game_tag_is_not_a_listing()
    {
        var data = Metadata(Listing());
        data.Remove(LobbyMetadata.GameKey);
        Assert.Null(Read(data));
        data[LobbyMetadata.GameKey] = "";
        Assert.Null(Read(data));
        data[LobbyMetadata.GameKey] = new string('a', 500);
        Assert.Null(Read(data));
    }

    [Fact]
    public void Bad_protocol_and_hash_fall_back_to_values_that_fail_compatibility()
    {
        var data = Metadata(Listing());
        data[LobbyMetadata.Protocol] = "banana";
        data[LobbyMetadata.ContentPacks] = "not hex";
        var read = Read(data)!;
        Assert.Equal(0, read.Protocol);
        Assert.Equal(0ul, read.ContentHash);
        Assert.False(new LobbyFilter { Compatible = Compat }.Matches(read));

        data[LobbyMetadata.Protocol] = "99999999";
        data[LobbyMetadata.ContentPacks] = new string('f', 40);
        read = Read(data)!;
        Assert.Equal(0, read.Protocol);
        Assert.Equal(0ul, read.ContentHash);
    }

    [Fact]
    public void Random_garbage_never_throws()
    {
        var rng = new Random(9);
        string Junk()
        {
            var chars = new char[rng.Next(0, 24)];
            for (int i = 0; i < chars.Length; i++) chars[i] = (char)rng.Next(0, rng.Next(2) == 0 ? 128 : 0xFFFF);
            return new string(chars);
        }
        string[] keys = [LobbyMetadata.GameKey, LobbyMetadata.Name, LobbyMetadata.Visibility, LobbyMetadata.Region,
            LobbyMetadata.Occupancy, LobbyMetadata.Protocol, LobbyMetadata.ContentPacks, LobbyMetadata.NoSpoilers];
        for (int i = 0; i < 20_000; i++)
        {
            var data = keys.Where(_ => rng.Next(4) != 0).ToDictionary(k => k, _ => Rng(rng, Junk));
            var listing = LobbyListing.Decode(1, key => data.GetValueOrDefault(key));
            if (listing == null) continue;
            Assert.InRange(listing.MaxPlayers, 1, ProtocolLimits.MaxPlayers);
            Assert.InRange(listing.Players, 0, listing.MaxPlayers);
            Assert.True(listing.Name.Length <= LobbyDiscovery.MaxNameChars);
            Assert.True(listing.Region.Length <= LobbyDiscovery.MaxRegionChars);
            new LobbyFilter { Compatible = Compat }.Matches(listing);
        }

        static string Rng(Random r, Func<string> junk) => r.Next(3) == 0 ? "3/12" : junk();
    }

    [Fact]
    public void Names_lose_control_characters_and_regions_are_upper_case_words()
    {
        Assert.Equal("Sam's lake", LobbyDiscovery.CleanName("Sam's \n\tlake\0"));
        Assert.Equal("", LobbyDiscovery.CleanName("   "));
        Assert.Equal("EU-WEST", LobbyDiscovery.CleanRegion(" eu-west! "));
        Assert.Equal("", LobbyDiscovery.CleanRegion(null));
        Assert.Equal("Sam's lake · US · 3/12 · no spoilers", Listing(noSpoilers: true).Describe());
        Assert.Equal("Lake · any region · 3/12", Listing(region: "", name: "").Describe());
    }

    // ---- Filter ----

    [Fact]
    public void The_filter_shows_friends_only_lobbies_and_never_private_ones()
    {
        var filter = new LobbyFilter { Compatible = Compat };
        Assert.True(filter.Matches(Listing(LobbyVisibility.FriendsOnly)));
        Assert.False(filter.Matches(Listing(LobbyVisibility.Private)));
        Assert.False(new LobbyFilter { Compatible = Compat, IncludeFriends = false }.Matches(Listing(LobbyVisibility.FriendsOnly)));

        // Even a filter that asks for everything, with public rooms open, never lists a private lobby.
        var everything = new LobbyFilter { Compatible = Compat, IncludePublic = true, PublicRoomsEnabled = true };
        Assert.False(everything.Matches(Listing(LobbyVisibility.Private)));
    }

    [Fact]
    public void Public_listings_stay_hidden_while_public_rooms_are_closed()
    {
        Assert.False(LobbyDiscovery.PublicRoomsEnabled);
        var publicRoom = Listing(LobbyVisibility.Public);
        // Asking for public is not enough...
        Assert.False(new LobbyFilter { Compatible = Compat, IncludePublic = true }.Matches(publicRoom));
        // ...and neither is the switch on its own...
        Assert.False(new LobbyFilter { Compatible = Compat, PublicRoomsEnabled = true }.Matches(publicRoom));
        // ...both are needed.
        Assert.True(new LobbyFilter { Compatible = Compat, IncludePublic = true, PublicRoomsEnabled = true }.Matches(publicRoom));
    }

    [Fact]
    public void The_filter_checks_region_space_compatibility_and_no_spoilers()
    {
        var any = new LobbyFilter { Compatible = Compat };
        Assert.True(any.Matches(Listing(region: "DE")));
        Assert.True((any with { Region = "us" }).Matches(Listing(region: "US")));
        Assert.False((any with { Region = "US" }).Matches(Listing(region: "DE")));
        Assert.False((any with { Region = "US" }).Matches(Listing(region: "")));
        Assert.True((any with { Region = "" }).Matches(Listing(region: "DE")));

        Assert.True(any.Matches(Listing(players: 11)));
        Assert.False(any.Matches(Listing(players: 12)));
        Assert.True((any with { RequireSpace = false }).Matches(Listing(players: 12)));

        Assert.False(any.Matches(Listing(build: "lake-2")));
        Assert.False(any.Matches(Listing(protocol: 1)));
        Assert.False(any.Matches(Listing(hash: Hash + 1)));
        Assert.True((any with { Compatible = null }).Matches(Listing(build: "lake-2", protocol: 1, hash: 5)));

        Assert.True(any.Matches(Listing(noSpoilers: false)));
        var quiet = any with { NoSpoilersOnly = true };
        Assert.False(quiet.Matches(Listing(noSpoilers: false)));
        Assert.True(quiet.Matches(Listing(noSpoilers: true)));
    }

    [Fact]
    public void Several_rules_all_have_to_hold()
    {
        var filter = new LobbyFilter { Compatible = Compat, Region = "US", NoSpoilersOnly = true };
        var good = Listing(noSpoilers: true);
        Assert.Equal([good], filter.Apply([good, Listing(region: "DE", noSpoilers: true), Listing(noSpoilers: false),
            Listing(players: 12, noSpoilers: true), Listing(LobbyVisibility.Private, noSpoilers: true), Listing(hash: 1, noSpoilers: true)]));
    }

    // ---- Lifecycle writes the listing ----

    private readonly FakeLobbyPlatform _platform = new();

    private LobbyLifecycle NewLobby() => new(_platform, Build, Hash);

    private LobbyListing? ListingOf(ulong lobby) => LobbyListing.Decode(lobby, key => _platform.GetData(lobby, key));

    [Fact]
    public void Creating_a_public_room_falls_back_to_friends_only_with_a_note()
    {
        using var lobby = NewLobby();
        Assert.True(lobby.Create(12, LobbyVisibility.Public));
        Assert.Equal((12, LobbyVisibility.FriendsOnly), _platform.LastCreate);
        Assert.Equal(LobbyVisibility.FriendsOnly, lobby.Visibility);
        Assert.Equal(LobbyDiscovery.PublicClosedNote, lobby.Note);
        _platform.AnswerCreate(LobbyCreateResult.Success);
        Assert.Equal(LobbyVisibility.FriendsOnly, ListingOf(FakeLobbyPlatform.LobbyA)!.Visibility);
        Assert.Equal(LobbyDiscovery.PublicClosedNote, lobby.Note); // still readable once inside
    }

    [Fact]
    public void A_public_room_is_possible_only_when_public_rooms_are_open()
    {
        using var lobby = NewLobby();
        lobby.PublicRoomsEnabled = true;
        Assert.True(lobby.Create(12, LobbyVisibility.Public));
        Assert.Equal((12, LobbyVisibility.Public), _platform.LastCreate);
        Assert.Null(lobby.Note);
        _platform.AnswerCreate(LobbyCreateResult.Success);
        Assert.Equal(LobbyVisibility.Public, ListingOf(FakeLobbyPlatform.LobbyA)!.Visibility);
    }

    [Theory]
    [InlineData(LobbyVisibility.FriendsOnly)]
    [InlineData(LobbyVisibility.Private)]
    public void Friends_and_private_rooms_are_created_as_asked(LobbyVisibility visibility)
    {
        using var lobby = NewLobby();
        lobby.Create(12, visibility);
        Assert.Equal((12, visibility), _platform.LastCreate);
        Assert.Null(lobby.Note);
        _platform.AnswerCreate(LobbyCreateResult.Success);
        Assert.Equal(visibility, ListingOf(FakeLobbyPlatform.LobbyA)!.Visibility);
    }

    [Fact]
    public void The_host_writes_region_build_compatibility_occupancy_and_no_spoilers()
    {
        using var lobby = NewLobby();
        lobby.Create(12, LobbyVisibility.FriendsOnly, noSpoilers: true);
        _platform.AnswerCreate(LobbyCreateResult.Success);

        var listing = ListingOf(FakeLobbyPlatform.LobbyA)!;
        Assert.Equal(new LobbyListing(FakeLobbyPlatform.LobbyA, "Player100's lake", LobbyVisibility.FriendsOnly, "US", 1, 12,
            Build, ProtocolLimits.ProtocolVersion, Hash, true), listing);
        Assert.Equal(Build, _platform.GetData(FakeLobbyPlatform.LobbyA, LobbyMetadata.GameKey));
        Assert.True(new LobbyFilter { Compatible = Compat, NoSpoilersOnly = true }.Matches(listing));
    }

    [Fact]
    public void A_two_seat_room_reports_two_seats()
    {
        using var lobby = NewLobby();
        lobby.Create(2);
        _platform.AnswerCreate(LobbyCreateResult.Success);
        Assert.Equal("1/2", _platform.GetData(FakeLobbyPlatform.LobbyA, LobbyMetadata.Occupancy));
        Assert.Equal(2, _platform.MemberLimitOf(FakeLobbyPlatform.LobbyA));
    }

    [Fact]
    public void Occupancy_follows_members_as_they_join_and_leave()
    {
        using var lobby = NewLobby();
        lobby.Create(12);
        _platform.AnswerCreate(LobbyCreateResult.Success);
        string? Occupancy() => _platform.GetData(FakeLobbyPlatform.LobbyA, LobbyMetadata.Occupancy);
        Assert.Equal("1/12", Occupancy());

        _platform.Join(FakeLobbyPlatform.LobbyA, Friend);
        Assert.Equal("2/12", Occupancy());
        _platform.Join(FakeLobbyPlatform.LobbyA, Third);
        Assert.Equal("3/12", Occupancy());
        _platform.Depart(FakeLobbyPlatform.LobbyA, Friend);
        Assert.Equal("2/12", Occupancy());
        _platform.Depart(FakeLobbyPlatform.LobbyA, Third, MemberChange.Kicked);
        Assert.Equal("1/12", Occupancy());
    }

    [Fact]
    public void Occupancy_is_only_written_when_it_changes()
    {
        using var lobby = NewLobby();
        lobby.Create(12);
        _platform.AnswerCreate(LobbyCreateResult.Success);
        _platform.Join(FakeLobbyPlatform.LobbyA, Friend);
        var writes = _platform.Writes.Count;
        for (int i = 0; i < 20; i++) { lobby.Tick(0.1); _platform.Update(FakeLobbyPlatform.LobbyA); }
        Assert.Equal(writes, _platform.Writes.Count);
    }

    [Fact]
    public void A_twelve_player_room_fills_up_in_its_listing()
    {
        using var lobby = NewLobby();
        lobby.Create(12);
        _platform.AnswerCreate(LobbyCreateResult.Success);
        for (ulong id = 200; id < 211; id++) _platform.Join(FakeLobbyPlatform.LobbyA, id);
        var listing = ListingOf(FakeLobbyPlatform.LobbyA)!;
        Assert.Equal((12, 12, false), (listing.Players, listing.MaxPlayers, listing.HasSpace));
        Assert.False(new LobbyFilter { Compatible = Compat }.Matches(listing));
        _platform.Depart(FakeLobbyPlatform.LobbyA, 205);
        Assert.True(new LobbyFilter { Compatible = Compat }.Matches(ListingOf(FakeLobbyPlatform.LobbyA)!));
    }

    [Fact]
    public void A_guest_never_writes_lobby_metadata()
    {
        using var lobby = NewLobby();
        _platform.Seed(FakeLobbyPlatform.LobbyB, Build, 7);
        lobby.Join(FakeLobbyPlatform.LobbyB);
        _platform.AnswerEnter(FakeLobbyPlatform.LobbyB, LobbyEnterResponse.Success);
        _platform.Writes.Clear();
        _platform.Join(FakeLobbyPlatform.LobbyB, Friend);
        _platform.Depart(FakeLobbyPlatform.LobbyB, Friend);
        Assert.Empty(_platform.Writes);
        Assert.False(lobby.SetVisibility(LobbyVisibility.Private));
        Assert.False(lobby.SetNoSpoilers(true));
        Assert.Empty(_platform.Writes);
        Assert.Empty(_platform.VisibilityChanges);
    }

    [Fact]
    public void The_host_can_change_visibility_and_no_spoilers_later()
    {
        using var lobby = NewLobby();
        Assert.False(lobby.SetVisibility(LobbyVisibility.Private)); // not hosting yet
        lobby.Create(12);
        _platform.AnswerCreate(LobbyCreateResult.Success);

        Assert.True(lobby.SetVisibility(LobbyVisibility.Private));
        Assert.Equal(LobbyVisibility.Private, ListingOf(FakeLobbyPlatform.LobbyA)!.Visibility);
        Assert.Equal((FakeLobbyPlatform.LobbyA, LobbyVisibility.Private), _platform.VisibilityChanges[^1]);

        Assert.True(lobby.SetVisibility(LobbyVisibility.Public));
        Assert.Equal(LobbyVisibility.FriendsOnly, ListingOf(FakeLobbyPlatform.LobbyA)!.Visibility);
        Assert.Equal(LobbyVisibility.FriendsOnly, _platform.VisibilityChanges[^1].Visibility);
        Assert.Equal(LobbyDiscovery.PublicClosedNote, lobby.Note);

        Assert.True(lobby.SetNoSpoilers(true));
        Assert.True(ListingOf(FakeLobbyPlatform.LobbyA)!.NoSpoilers);
        Assert.True(lobby.NoSpoilers);
    }

    [Fact]
    public void A_private_room_is_never_listed_for_anyone()
    {
        using var lobby = NewLobby();
        lobby.Create(12, LobbyVisibility.Private);
        _platform.AnswerCreate(LobbyCreateResult.Success);
        var listing = ListingOf(FakeLobbyPlatform.LobbyA)!;

        // Not under the friends filter, not under a filter that opens everything.
        Assert.False(new LobbyFilter { Compatible = Compat }.Matches(listing));
        Assert.False(new LobbyFilter { Compatible = Compat, IncludePublic = true, PublicRoomsEnabled = true }.Matches(listing));

        // And the browser drops it even if the platform hands the ID over.
        using var browser = new LobbyBrowser(_platform, Build, Compat);
        browser.Refresh();
        _platform.AnswerList(FakeLobbyPlatform.LobbyA);
        Assert.Empty(browser.Listings);
    }

    // ---- Browser ----

    private void Publish(ulong id, LobbyListing listing)
    {
        _platform.Seed(id, null, 7);
        foreach (var (key, value) in listing.Encode()) _platform.SetData(id, key, value);
    }

    [Fact]
    public void Refresh_asks_for_friends_and_never_for_public_while_public_rooms_are_closed()
    {
        using var browser = new LobbyBrowser(_platform, Build, Compat);
        browser.Filter = browser.Filter with { IncludePublic = true, Region = "US" };
        browser.Refresh();

        var query = Assert.Single(_platform.ListRequests);
        Assert.Equal(new LobbyQuery(Build, true, false, "US", true), query);
        Assert.True(browser.Busy);
    }

    [Fact]
    public void Public_is_requested_only_when_both_the_switch_and_the_filter_ask()
    {
        using var browser = new LobbyBrowser(_platform, Build, Compat);
        browser.Filter = browser.Filter with { IncludePublic = true, PublicRoomsEnabled = true };
        browser.Refresh();
        Assert.True(_platform.ListRequests[^1].IncludePublic);
    }

    [Fact]
    public void Nothing_is_requested_when_the_filter_wants_no_kind_of_lobby()
    {
        using var browser = new LobbyBrowser(_platform, Build, Compat);
        browser.Filter = browser.Filter with { IncludeFriends = false, IncludePublic = true };
        browser.Refresh();
        Assert.Empty(_platform.ListRequests);
        Assert.False(browser.Busy);
        Assert.Empty(browser.Listings);
    }

    [Fact]
    public void The_browser_lists_what_the_filter_allows_fullest_first()
    {
        Publish(FakeLobbyPlatform.LobbyA, Listing(players: 2, name: "Quiet", id: FakeLobbyPlatform.LobbyA));
        Publish(FakeLobbyPlatform.LobbyB, Listing(players: 9, name: "Busy", id: FakeLobbyPlatform.LobbyB));
        const ulong LobbyC = 0x1800000000000003, LobbyD = 0x1800000000000004, LobbyE = 0x1800000000000005, LobbyF = 0x1800000000000006;
        Publish(LobbyC, Listing(LobbyVisibility.Private, name: "Hidden", id: LobbyC));
        Publish(LobbyD, Listing(build: "lake-2", name: "Old build", id: LobbyD));
        Publish(LobbyE, Listing(players: 12, name: "Full", id: LobbyE));
        Publish(LobbyF, Listing(LobbyVisibility.Public, name: "Public", id: LobbyF));

        using var browser = new LobbyBrowser(_platform, Build, Compat);
        var changes = 0;
        browser.Changed += () => changes++;
        browser.Refresh();
        _platform.AnswerList(FakeLobbyPlatform.LobbyA, FakeLobbyPlatform.LobbyB, LobbyC, LobbyD, LobbyE, LobbyF);

        Assert.False(browser.Busy);
        Assert.Equal(["Busy", "Quiet"], browser.Listings.Select(l => l.Name));
        Assert.True(changes >= 2);

        // Changing the filter re-filters without asking the platform again.
        browser.Filter = browser.Filter with { RequireSpace = false };
        Assert.Equal(["Full", "Busy", "Quiet"], browser.Listings.Select(l => l.Name));
        Assert.Single(_platform.ListRequests);

        // A filter can't switch compatibility off or public on while public rooms are closed.
        browser.Filter = browser.Filter with { Compatible = null, IncludePublic = true };
        Assert.DoesNotContain(browser.Listings, l => l.Name is "Old build" or "Public" or "Hidden");
    }

    [Fact]
    public void Lobby_data_that_arrives_late_updates_the_list()
    {
        using var browser = new LobbyBrowser(_platform, Build, Compat);
        browser.Refresh();
        _platform.Seed(FakeLobbyPlatform.LobbyA, null, 7); // the ID is known, the data isn't loaded yet
        _platform.AnswerList(FakeLobbyPlatform.LobbyA);
        Assert.Empty(browser.Listings);

        foreach (var (key, value) in Listing(players: 4).Encode()) _platform.SetData(FakeLobbyPlatform.LobbyA, key, value);
        _platform.Update(FakeLobbyPlatform.LobbyA);
        Assert.Equal(4, Assert.Single(browser.Listings).Players);

        _platform.SetData(FakeLobbyPlatform.LobbyA, LobbyMetadata.Occupancy, "5/12");
        _platform.Update(FakeLobbyPlatform.LobbyA);
        Assert.Equal(5, Assert.Single(browser.Listings).Players);

        _platform.Update(FakeLobbyPlatform.LobbyB); // unrelated lobbies are ignored
        Assert.Single(browser.Listings);
    }

    [Fact]
    public void A_refresh_forgets_old_results_and_unasked_answers_are_ignored()
    {
        Publish(FakeLobbyPlatform.LobbyA, Listing());
        using var browser = new LobbyBrowser(_platform, Build, Compat);
        _platform.AnswerList(FakeLobbyPlatform.LobbyA); // nobody asked
        Assert.Empty(browser.Listings);

        browser.Refresh();
        _platform.AnswerList(FakeLobbyPlatform.LobbyA);
        Assert.Single(browser.Listings);

        browser.Refresh();
        Assert.Empty(browser.Listings);
        Assert.True(browser.Busy);
        _platform.AnswerList();
        Assert.Empty(browser.Listings);
        Assert.False(browser.Busy);
    }

    [Fact]
    public void A_search_that_never_answers_times_out()
    {
        using var browser = new LobbyBrowser(_platform, Build, Compat);
        browser.Refresh();
        browser.Tick(LobbyBrowser.TimeoutSeconds - 1);
        Assert.True(browser.Busy);
        browser.Tick(1.5);
        Assert.False(browser.Busy);
        _platform.AnswerList(FakeLobbyPlatform.LobbyA); // too late to matter
        Assert.Empty(browser.Listings);
    }

    [Fact]
    public void A_disposed_browser_stops_listening()
    {
        Publish(FakeLobbyPlatform.LobbyA, Listing());
        var browser = new LobbyBrowser(_platform, Build, Compat);
        browser.Refresh();
        browser.Dispose();
        _platform.AnswerList(FakeLobbyPlatform.LobbyA);
        Assert.Empty(browser.Listings);
    }

    [Fact]
    public void Joining_from_the_list_goes_through_the_normal_join_checks()
    {
        Publish(FakeLobbyPlatform.LobbyB, Listing(id: FakeLobbyPlatform.LobbyB));
        using var browser = new LobbyBrowser(_platform, Build, Compat);
        using var lobby = NewLobby();
        browser.Refresh();
        _platform.AnswerList(FakeLobbyPlatform.LobbyB);

        Assert.True(lobby.Join(browser.Listings[0].LobbyId));
        _platform.AnswerEnter(FakeLobbyPlatform.LobbyB, LobbyEnterResponse.Success);
        Assert.Equal(LobbyState.InLobby, lobby.State);
        Assert.Equal(7ul, lobby.OwnerId);
    }
}
