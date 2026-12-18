using FishingGame.Core.Net;

namespace FishingGame.Core.Tests;

public class LobbyMetadataTests
{
    [Fact]
    public void Bans_round_trip()
    {
        ulong[] bans = [76561197960287930, 76561198000000001];
        Assert.Equal(bans, LobbyMetadata.DecodeBans(LobbyMetadata.EncodeBans(bans)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(",,,")]
    public void Empty_ban_list_decodes_to_nothing(string? value) => Assert.Empty(LobbyMetadata.DecodeBans(value));

    [Fact]
    public void Garbage_in_ban_list_is_skipped() =>
        Assert.Equal([5UL, 7UL], LobbyMetadata.DecodeBans("5,abc,-3,0, 7 ,99999999999999999999999"));

    [Fact]
    public void Ban_list_fits_in_steam_lobby_value()
    {
        var bans = Enumerable.Range(0, 1000).Select(i => ulong.MaxValue - (ulong)i);
        var encoded = LobbyMetadata.EncodeBans(bans);
        Assert.True(encoded.Length <= 8192, $"{encoded.Length} chars");
        Assert.Equal(LobbyMetadata.MaxBans, LobbyMetadata.DecodeBans(encoded).Count);
    }
}
