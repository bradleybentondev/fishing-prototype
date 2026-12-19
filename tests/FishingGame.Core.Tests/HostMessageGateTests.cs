using FishingGame.Core.Net;

namespace FishingGame.Core.Tests;

public class HostMessageGateTests
{
    private const ulong Alice = 1001, Mallory = 666, Stranger = 42;
    private const uint Session = 0x5E55;

    private static HostMessageGate GreetedGate(params ulong[] players)
    {
        var gate = new HostMessageGate();
        foreach (var p in players) { gate.AddMember(p); gate.MarkGreeted(p, Session); }
        return gate;
    }

    private static byte[] Chat(string s) => MessageCodec.Encode(new ChatMessage(s), Session);

    [Fact]
    public void Member_message_is_accepted()
    {
        var r = GreetedGate(Alice).Accept(Alice, Chat("hi"), 0);
        Assert.Equal(GateVerdict.Accepted, r.Verdict);
        Assert.Equal("hi", ((ChatMessage)r.Message!).Text);
    }

    [Fact]
    public void Non_member_is_dropped() =>
        Assert.Equal(DropReason.NotAMember, GreetedGate(Alice).Accept(Stranger, Chat("hi"), 0).Reason);

    [Fact]
    public void Banned_player_is_dropped_even_if_still_listed()
    {
        var gate = GreetedGate(Alice, Mallory);
        gate.Ban(Mallory);
        gate.AddMember(Mallory);
        Assert.Equal(DropReason.Banned, gate.Accept(Mallory, Chat("hi"), 0).Reason);
    }

    [Fact]
    public void Only_hello_is_accepted_before_greeting()
    {
        var gate = new HostMessageGate();
        gate.AddMember(Alice);
        Assert.Equal(DropReason.NotHelloFirst, gate.Accept(Alice, Chat("hi"), 0).Reason);
        var hello = MessageCodec.Encode(new Hello(ProtocolLimits.ProtocolVersion, "dev", 0, 1));
        Assert.Equal(GateVerdict.Accepted, gate.Accept(Alice, hello, 0).Verdict);
        gate.MarkGreeted(Alice, Session);
        Assert.Equal(GateVerdict.Accepted, gate.Accept(Alice, Chat("hi"), 0.1).Verdict);
    }

    [Fact]
    public void Chat_burst_of_five_then_one_per_second()
    {
        var gate = GreetedGate(Alice);
        for (int i = 0; i < 5; i++) Assert.Equal(GateVerdict.Accepted, gate.Accept(Alice, Chat("spam"), 0).Verdict);
        Assert.Equal(DropReason.RateLimited, gate.Accept(Alice, Chat("spam"), 0).Reason);
        Assert.Equal(DropReason.RateLimited, gate.Accept(Alice, Chat("spam"), 0.5).Reason);
        Assert.Equal(GateVerdict.Accepted, gate.Accept(Alice, Chat("ok"), 1.5).Verdict);
    }

    [Fact]
    public void Rate_limits_are_per_sender()
    {
        var gate = GreetedGate(Alice, Mallory);
        for (int i = 0; i < 10; i++) gate.Accept(Mallory, Chat("spam"), 0);
        Assert.Equal(GateVerdict.Accepted, gate.Accept(Alice, Chat("hi"), 0).Verdict);
    }

    [Fact]
    public void Ten_malformed_messages_in_a_minute_means_kick()
    {
        var gate = GreetedGate(Mallory);
        for (int i = 0; i < ProtocolLimits.StrikesBeforeKick - 1; i++)
            Assert.Equal(GateVerdict.Dropped, gate.Accept(Mallory, [250, 1, 2], i).Verdict);
        Assert.Equal(GateVerdict.Kick, gate.Accept(Mallory, [250], 9).Verdict);
    }

    [Fact]
    public void Old_strikes_expire()
    {
        var gate = GreetedGate(Mallory);
        for (int i = 0; i < ProtocolLimits.StrikesBeforeKick - 1; i++) gate.Accept(Mallory, [250], 0);
        Assert.Equal(GateVerdict.Dropped, gate.Accept(Mallory, [250], 61).Verdict);
    }

    [Fact]
    public void Rate_limited_drops_do_not_count_as_strikes()
    {
        var gate = GreetedGate(Alice);
        for (int i = 0; i < 100; i++) Assert.NotEqual(GateVerdict.Kick, gate.Accept(Alice, Chat("hi"), 0).Verdict);
    }

    [Fact]
    public void Bans_survive_a_host_handoff_through_load()
    {
        var oldHost = GreetedGate(Alice, Mallory);
        oldHost.Ban(Mallory);

        var newHost = new HostMessageGate();
        newHost.LoadBans(oldHost.Banned);
        newHost.AddMember(Mallory);
        Assert.Equal(DropReason.Banned, newHost.Accept(Mallory, Chat("back"), 0).Reason);
    }

    [Fact]
    public void Loopback_carries_a_message_from_client_through_the_gate()
    {
        var hub = new LoopbackHub();
        var host = hub.Connect(1);
        var client = hub.Connect(Alice);
        var gate = GreetedGate(Alice);

        Assert.True(client.Send(1, MessageCodec.Encode(new CastRequest(0.5f, 0.8f, "worm", 1), Session), Delivery.Reliable));
        var inbox = new List<ReceivedPacket>();
        Assert.Equal(1, host.Receive(inbox));

        var result = gate.Accept(inbox[0].From, inbox[0].Data, 0);
        Assert.Equal(GateVerdict.Accepted, result.Verdict);
        Assert.Equal("worm", ((CastRequest)result.Message!).BaitId);
    }
}
