using FishingGame.Core.Fish;
using FishingGame.Core.Net;

namespace FishingGame.Core.Tests;

public class LakeHostTests
{
    private static LakeHost NewLake()
    {
        var fish = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "data", "fish"), "*.json")
            .Order().Select(path => FishLoader.Load(File.ReadAllText(path), path).Fish!).ToList();
        var host = new LakeHost(fish, new Random(31), 1);
        host.World.SeasonOverride = Season.Spring;
        return host;
    }

    private static readonly Hello Hello = new(ProtocolLimits.ProtocolVersion, LakeHost.Build, 0);
    private static readonly CastRequest Cast = new(0, .5f, "worm");

    [Fact]
    public void Two_lines_catch_five_each_over_loopback()
    {
        var hub = new LoopbackHub();
        var server = hub.Connect(1);
        var client = hub.Connect(2);
        var host = NewLake();
        var inbox = new List<ReceivedPacket>();
        var notices = new List<LakeNotice>();
        host.Published += n => server.Send(2, new LakePacket(99, Notice: n).Encode(), Delivery.Reliable);
        void Guest(IClientMessage m) => client.Send(1, MessageCodec.Encode(m), Delivery.Reliable);
        Guest(Hello);
        Guest(new ChatMessage("hello"));
        host.Local(new ChatMessage("hi"));
        bool both = false;
        for (int tick = 0; tick < 6000; tick++)
        {
            inbox.Clear();
            server.Receive(inbox);
            foreach (var p in inbox) host.Receive(p, 2);
            var state = host.Tick(.05);
            server.Send(2, new LakePacket(99, state).Encode(), Delivery.Unreliable);
            inbox.Clear();
            client.Receive(inbox);
            foreach (var p in inbox)
            {
                var received = LakePacket.Read(p.Data, 99)!;
                if (received.Notice != null) notices.Add(received.Notice);
                if (received.Frame is not { } f) continue;
                Assert.Equal(state, f);
                Assert.NotNull(f.Right);
                both |= f.Left.State == FishingState.Waiting && f.Right.State == FishingState.Waiting;
                Play(f.Left, host.Local);
                Play(f.Right, Guest);
            }
            if (state.Left.Catches == 5 && state.Right?.Catches == 5) break;
        }
        Assert.True(both);
        Assert.Contains(notices, n => n.Seat == 1 && n.Text == "hello");
        Assert.Contains(notices, n => n.Seat == 0 && n.Text == "hi");
        foreach (var seat in new[] { 0, 1 })
            Assert.Equal(5, notices.Count(n => n.Seat == seat && n.Species != null && n.Size > 0));
    }

    private static void Play(Angler a, Action<IClientMessage> send)
    {
        if (a.Catches >= 5) return;
        if (a.State == FishingState.Idle) send(Cast);
        if (a.State == FishingState.Biting)
        {
            Assert.Contains(a.Tug, new[] { "Light", "Strong", "Heavy" });
            Assert.True(a.Wait > 0);
            send(new HookSet());
        }
        if (a.State == FishingState.Reeling) send(new ReelInput(a.Pulling || a.Tension > .7 ? 0 : 1));
    }

    [Fact]
    public void Membership_bait_timing_and_departure_are_host_controlled()
    {
        var lake = NewLake();
        GateVerdict Send(IClientMessage m, ulong id = 2) => lake.Receive(new(id, MessageCodec.Encode(m)), 2);
        Assert.Equal(GateVerdict.Dropped, Send(Hello, 3));
        Assert.Equal(GateVerdict.Dropped, Send(Cast));
        Send(Hello);
        Send(Cast with { BaitId = "missing" });
        Assert.Equal(FishingState.Idle, lake.Tick(1.1).Right!.State);
        Send(Cast);
        Send(new HookSet());
        lake.Local(Cast);
        Assert.Equal(FishingState.Casting, lake.Tick(.05).Right!.State);
        lake.Disconnect();
        Assert.Equal(GateVerdict.Dropped, Send(new HookSet()));
        var f = lake.Tick(.05);
        Assert.Null(f.Right);
        Assert.Equal(FishingState.Casting, f.Left.State);
    }

    [Fact]
    public void Reject_wrong_build_and_old_lobby()
    {
        var lake = NewLake();
        Assert.Equal(GateVerdict.Dropped, lake.Receive(new(2, MessageCodec.Encode(Hello with { BuildId = "old" })), 2));
        Assert.Null(lake.Tick(.01).Right);
        Assert.Null(LakePacket.Read(new LakePacket(1, lake.Tick(.01)).Encode(), 2));
        Assert.Null(LakePacket.Read([1,2,3], 1));
    }

    /// <summary>Casts for a seat until its line bites, recasting after "nothing biting". Returns the frame at the bite.</summary>
    private static LakeFrame UntilBiting(LakeHost lake, int seat, Action cast)
    {
        cast();
        for (int i = 0; i < 4000; i++)
        {
            var f = lake.Tick(.05);
            var a = seat == 0 ? f.Left : f.Right!;
            if (a.State == FishingState.Biting) return f;
            if (a.State == FishingState.Idle && i % 40 == 39) cast(); // CastRequest is limited to 1/s
        }
        throw new Xunit.Sdk.XunitException("never bit");
    }

    [Fact]
    public void The_guest_seat_gets_bite_slack_for_the_round_trip_and_the_host_seat_does_not()
    {
        // A hook 1.0 s after the bite: past the 0.9 s window, inside 0.9 + 0.25.
        var guestLake = NewLake();
        GateVerdict Guest(IClientMessage m) => guestLake.Receive(new(2, MessageCodec.Encode(m)), 2);
        Guest(Hello);
        UntilBiting(guestLake, 1, () => Guest(Cast));
        for (int i = 0; i < 20; i++) guestLake.Tick(.05);
        Guest(new HookSet());
        Assert.Equal(FishingState.Reeling, guestLake.Tick(.05).Right!.State);

        var hostLake = NewLake();
        UntilBiting(hostLake, 0, () => hostLake.Local(Cast));
        for (int i = 0; i < 20; i++) hostLake.Tick(.05);
        hostLake.Local(new HookSet());
        Assert.NotEqual(FishingState.Reeling, hostLake.Tick(.05).Left.State);
    }
}
