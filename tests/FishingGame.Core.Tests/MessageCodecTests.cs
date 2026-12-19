using System.Text;
using FishingGame.Core.Net;

namespace FishingGame.Core.Tests;

public class MessageCodecTests
{
    public static TheoryData<IClientMessage> AllMessages() =>
    [
        new Hello(ProtocolLimits.ProtocolVersion, "0.1.0-dev", 0xDEADBEEFUL, 7),
        new MoveState(1.5f, -2f, 30f, 3.14f, 7),
        new Emote(3),
        new ChatMessage("anyone know what bites in the rain?"),
        new CosmeticLoadout([1, 5, 9]),
        new CastRequest(1.2f, 0.75f, "worm", 3),
        new HookSet(3),
        new HookSet(3, FishingGame.Core.Fish.HookChoice.Gentle),
        new HookSet(3, FishingGame.Core.Fish.HookChoice.Firm),
        new ReelInput(3, 0.5f),
        new CancelCast(3),
        new ScoutRequest(12),
        new JournalShareOffer(76561197960287930UL),
        new JournalShareChunk(42, 0, 3, [1, 2, 3, 4]),
        new NotePlay(0, 64, 100),
        new PropInteract(2, 1f, 2f, 3f),
        new ChumThrow(0.5f, FishingGame.Core.Fish.Rarity.Uncommon),
        new VoteKick(76561197960287930UL),
    ];

    [Theory]
    [MemberData(nameof(AllMessages))]
    public void Every_message_round_trips(IClientMessage original)
    {
        var bytes = MessageCodec.Encode(original, 0xA1B2C3D4);
        Assert.True(bytes.Length <= ProtocolLimits.MaxMessageBytes);
        Assert.True(MessageCodec.TryDecode(bytes, out var decoded, out var session, out var error), error);
        Assert.Equal(original.Type == MessageType.Hello ? 0u : 0xA1B2C3D4, session);
        Assert.Equal(MessageCodec.Encode(decoded!, session), bytes);
    }

    [Fact]
    public void Every_message_type_has_a_round_trip_case()
    {
        var covered = ((IEnumerable<object[]>)AllMessages()).Select(row => ((IClientMessage)row[0]).Type).ToHashSet();
        Assert.Equal(Enum.GetValues<MessageType>().ToHashSet(), covered);
    }

    [Theory]
    [MemberData(nameof(AllMessages))]
    public void Every_truncation_is_rejected_without_throwing(IClientMessage original)
    {
        var bytes = MessageCodec.Encode(original);
        for (int len = 0; len < bytes.Length; len++)
            Assert.False(MessageCodec.TryDecode(bytes.AsSpan(0, len), out _, out _), $"accepted {len}/{bytes.Length} bytes");
    }

    [Theory]
    [MemberData(nameof(AllMessages))]
    public void Trailing_bytes_are_rejected(IClientMessage original)
    {
        var bytes = MessageCodec.Encode(original).Append((byte)0).ToArray();
        Assert.False(MessageCodec.TryDecode(bytes, out _, out var error));
        Assert.Contains("trailing", error);
    }

    [Fact]
    public void Unknown_type_is_rejected() => Assert.False(MessageCodec.TryDecode([200], out _, out _));

    [Fact]
    public void Oversized_packet_is_rejected() =>
        Assert.False(MessageCodec.TryDecode(new byte[ProtocolLimits.MaxMessageBytes + 1], out _, out _));

    [Fact]
    public void NaN_position_is_rejected() =>
        Assert.False(MessageCodec.TryDecode(MessageCodec.Encode(new MoveState(float.NaN, 0, 0, 0, 0)), out _, out _));

    [Fact]
    public void Infinite_yaw_is_rejected() =>
        Assert.False(MessageCodec.TryDecode(MessageCodec.Encode(new CastRequest(float.PositiveInfinity, 0.5f, "worm", 1)), out _, out _));

    [Fact]
    public void Invalid_utf8_chat_is_rejected()
    {
        byte[] packet = [(byte)MessageType.ChatMessage, 1, 0, 0, 0, 2, 0, 0xC3, 0x28];
        Assert.False(MessageCodec.TryDecode(packet, out _, out _));
    }

    [Fact]
    public void Chat_over_200_chars_is_rejected() =>
        Assert.False(MessageCodec.TryDecode(MessageCodec.Encode(new ChatMessage(new string('a', 201))), out _, out _));

    [Fact]
    public void Chat_control_and_invisible_chars_are_stripped()
    {
        var bytes = MessageCodec.Encode(new ChatMessage("  hi\u0007\u200B there\n "));
        Assert.True(MessageCodec.TryDecode(bytes, out var m, out _));
        Assert.Equal("hi there", ((ChatMessage)m!).Text);
    }

    [Fact]
    public void Chat_that_is_only_whitespace_is_rejected() =>
        Assert.False(MessageCodec.TryDecode(MessageCodec.Encode(new ChatMessage(" \u200B\n")), out _, out _));

    [Theory]
    [InlineData(-0.01f)]
    [InlineData(1.01f)]
    public void Cast_power_out_of_range_is_rejected(float power) =>
        Assert.False(MessageCodec.TryDecode(MessageCodec.Encode(new CastRequest(0, power, "worm", 1)), out _, out _));

    [Fact]
    public void Bad_bait_id_is_rejected() =>
        Assert.False(MessageCodec.TryDecode(MessageCodec.Encode(new CastRequest(0, 0.5f, "../../etc", 1)), out _, out _));

    [Fact]
    public void Reel_strength_is_clamped()
    {
        Assert.True(MessageCodec.TryDecode(MessageCodec.Encode(new ReelInput(1, 5f)), out var m, out _));
        Assert.Equal(1f, ((ReelInput)m!).Strength);
    }

    [Fact]
    public void Prop_impulse_is_clamped_to_max()
    {
        Assert.True(MessageCodec.TryDecode(MessageCodec.Encode(new PropInteract(1, 1000f, 0, 0)), out var m, out _));
        var p = (PropInteract)m!;
        Assert.Equal(ProtocolLimits.MaxPropImpulse, p.ImpulseX, 3);
    }

    [Fact]
    public void Too_many_cosmetics_are_rejected() =>
        Assert.False(MessageCodec.TryDecode(MessageCodec.Encode(new CosmeticLoadout([1, 2, 3, 4, 5, 6, 7, 8, 9])), out _, out _));

    [Fact]
    public void Duplicate_cosmetics_are_rejected() =>
        Assert.False(MessageCodec.TryDecode(MessageCodec.Encode(new CosmeticLoadout([4, 4])), out _, out _));

    [Theory]
    [InlineData(3, 3)]
    [InlineData(0, 0)]
    [InlineData(0, 74)]
    public void Bad_journal_chunk_index_is_rejected(ushort index, ushort total) =>
        Assert.False(MessageCodec.TryDecode(MessageCodec.Encode(new JournalShareChunk(1, index, total, [1])), out _, out _));

    [Fact]
    public void Full_size_journal_chunk_fits_in_one_message()
    {
        var bytes = MessageCodec.Encode(new JournalShareChunk(1, 0, 1, new byte[ProtocolLimits.JournalChunkBytes]));
        Assert.True(bytes.Length <= ProtocolLimits.MaxMessageBytes);
        Assert.True(MessageCodec.TryDecode(bytes, out _, out _));
    }

    [Fact]
    public void Note_above_midi_range_is_rejected() =>
        Assert.False(MessageCodec.TryDecode(MessageCodec.Encode(new NotePlay(0, 128, 10)), out _, out _));

    [Fact]
    public void Random_bytes_never_throw()
    {
        var rng = new Random(99);
        for (int i = 0; i < 50_000; i++)
        {
            var packet = new byte[rng.Next(0, 64)];
            rng.NextBytes(packet);
            if (packet.Length > 0) packet[0] = (byte)rng.Next(0, 16);
            MessageCodec.TryDecode(packet, out _, out _);
        }
    }

    [Fact]
    public void Encoder_refuses_messages_over_the_cap() =>
        Assert.Throws<InvalidOperationException>(() => MessageCodec.Encode(new ChatMessage(new string('a', 2000))));

    [Fact]
    public void Wire_layout_is_stable()
    {
        // Changing this breaks old clients: bump ProtocolVersion if it has to change.
        // type, u32 session, payload
        Assert.Equal(new byte[] { 3, 9, 0, 0, 0, 5, 0 }, MessageCodec.Encode(new Emote(5), 9));
        Assert.Equal(new byte[] { 4, 9, 0, 0, 0, 2, 0 }.Concat(Encoding.UTF8.GetBytes("hi")), MessageCodec.Encode(new ChatMessage("hi"), 9));
        // Hello has no session field: type, u16 version, string build, u64 pack hash, u32 nonce
        Assert.Equal(new byte[] { 1, 2, 0, 1, 0, (byte)'a', 5, 0, 0, 0, 0, 0, 0, 0, 7, 0, 0, 0 },
            MessageCodec.Encode(new Hello(2, "a", 5, 7), 99));
    }

    [Fact]
    public void Chum_tier_must_be_common_uncommon_or_rare()
    {
        var bytes = MessageCodec.Encode(new ChumThrow(0, FishingGame.Core.Fish.Rarity.Rare));
        bytes[^1] = (byte)FishingGame.Core.Fish.Rarity.Legendary;
        Assert.False(MessageCodec.TryDecode(bytes, out _, out var error));
        Assert.Equal("bad chum tier", error);
    }
}
