using FishingGame.Core.Fish;
using FishingGame.Core.Net;

namespace FishingGame.Core.Tests;

public class ServerCodecTests
{
    public static TheoryData<IServerMessage> AllMessages() => new()
    {
        new Welcome(2, 0xCAFE, 0xBEEF),
        new Welcome(2, 0xCAFE, 0xBEEF, 11),
        new BiteSignal(5, "Heavy", 3, 7, true, false),
        new LineUpdate(5, FishingState.AutoReeling, 1, -12, 0, .4f, false, false, 7, 1),
        new ChatLine(7, "Hello lake"),
        new BiteSignal(7, "Strong", 4.5f, 4),
        new Rejected("Your fish data differs from the host's"),
        new WorldSync(12.5, 7.25f, Weather.Rain, double.PositiveInfinity, Season.Winter, null, MoonPhase.Full),
        new SpotEventStarted(WorldEvent.Chum, Rarity.Uncommon, WaterType.Lake, 10, -20, 6, 15.5, 42),
        new SpotEventStarted(WorldEvent.BirdsDiving, null, WaterType.Coast, 45, 10, 5, 3, 0),
        new PlayerMoved(7, 1, 0, 2, 0.5f, 3),
        new PlayerLeft(7),
        new PlayerJoined(7),
        new LineUpdate(7, FishingState.Reeling, 12, -15, 0.4f, 0.6f, true, false, 4, 81),
        new FishingNews(7, FishingEventKind.Caught, "walleye", 52.5f, 4),
        new FishingNews(7, FishingEventKind.Bite, "", 0, 4),
        new ActionRejected(MessageType.CastRequest, RejectCode.Duplicate),
        new ActionRejected(MessageType.HookSet, RejectCode.Stale),
        new ActionRejected(MessageType.CastRequest, RejectCode.LandsOnLand),
        new PlayerCorrection(1, 2, 3),
        new Kicked("Removed by vote", false),
        new Kicked("", true),
    };

    [Theory]
    [MemberData(nameof(AllMessages))]
    public void Every_message_round_trips(IServerMessage message)
    {
        Assert.True(ServerCodec.TryDecode(ServerCodec.Encode(message), out var back, out var error), error);
        Assert.Equal(message, back);
    }

    [Fact]
    public void Every_message_type_is_covered() =>
        Assert.Equal(Enum.GetValues<ServerMessageType>().Order(),
            ((IEnumerable<object[]>)AllMessages()).Select(row => ((IServerMessage)row[0]).Type).Distinct().Order());

    [Fact]
    public void Bad_enums_and_ids_are_refused()
    {
        var line = ServerCodec.Encode(new LineUpdate(7, FishingState.Reeling, 0, 0, 0, 0, false, false, 1, 1));
        line[9] = 99; // state byte
        Assert.False(ServerCodec.TryDecode(line, out _, out _));

        var news = ServerCodec.Encode(new FishingNews(7, FishingEventKind.Caught, "walleye", 50, 1));
        news[13] = (byte)'W'; // uppercase breaks the id pattern
        Assert.False(ServerCodec.TryDecode(news, out _, out _));
    }

    [Fact]
    public void Welcome_seat_is_the_last_byte_and_a_seat_beyond_the_room_is_refused()
    {
        var bytes = ServerCodec.Encode(new Welcome(2, 7, 9, 5));
        Assert.Equal(1 + 2 + 4 + 4 + 1, bytes.Length);
        Assert.Equal(5, bytes[^1]);
        Assert.True(ServerCodec.TryDecode(bytes, out var message, out _));
        Assert.Equal(5, ((Welcome)message!).Seat);

        bytes[^1] = ProtocolLimits.MaxPlayers;
        Assert.False(ServerCodec.TryDecode(bytes, out _, out _));
        bytes[^1] = 255;
        Assert.False(ServerCodec.TryDecode(bytes, out _, out _));
        // The old layout, without a seat, is refused rather than guessed at.
        Assert.False(ServerCodec.TryDecode(bytes.AsSpan(0, bytes.Length - 1), out _, out _));
    }

    [Fact]
    public void Random_bytes_never_throw()
    {
        var rng = new Random(5);
        for (int i = 0; i < 20_000; i++)
        {
            var bytes = new byte[rng.Next(0, 64)];
            rng.NextBytes(bytes);
            if (bytes.Length > 0) bytes[0] = (byte)rng.Next(0, 12);
            ServerCodec.TryDecode(bytes, out _, out _);
        }
    }
}
