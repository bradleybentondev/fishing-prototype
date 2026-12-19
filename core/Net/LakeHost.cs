using FishingGame.Core.Fish;
using FishingGame.Core.World;
using System.Text.Json;

namespace FishingGame.Core.Net;

public record Angler(float X, FishingState State, double Distance, double Tension, double Progress,
    bool Pulling, string Tug, double Wait, int Catches);
public record LakeFrame(long Sequence, Angler Left, Angler? Right, string Conditions);
public record LakeNotice(int Seat, string Text, string? Species = null, double Size = 0);
public record LakePacket(ulong Lobby, LakeFrame? Frame = null, LakeNotice? Notice = null)
{
    public byte[] Encode() => JsonSerializer.SerializeToUtf8Bytes(this);
    public static LakePacket? Read(byte[] bytes, ulong lobby)
    {
        if (bytes.Length > ProtocolLimits.MaxMessageBytes) return null;
        try
        {
            var p = JsonSerializer.Deserialize<LakePacket>(bytes);
            if (p?.Lobby != lobby || (p.Frame is null) == (p.Notice is null)) return null;
            if (p.Notice is { } n && (n.Seat is < 0 or > 1 || n.Text is null)) return null;
            if (p.Frame is { } f && (f.Left is null || f.Conditions is null)) return null;
            return p;
        }
        catch (JsonException) { return null; }
    }
}

// Two bank positions, facing straight out over a lake. No client supplies a landing or fish.
public sealed class LakeHost(IReadOnlyList<FishDefinition> roster, Random random, ulong owner)
{
    public const string Build = "lake-1";

    /// <summary>
    /// Extra seconds on the guest's bite window. The host's own seat reacts with no delay; the guest sees the bite
    /// a frame plus one trip late and its hook needs another trip, so without slack the guest seat misses more.
    /// 0.25 s covers about a 300 ms round trip.
    /// </summary>
    public double GuestBiteSlackSeconds { get; init; } = 0.25;
    public WorldState World { get; } = new(random);
    public event Action<LakeNotice>? Published;
    public ulong Guest { get; private set; }
    private readonly HostMessageGate gate = new();
    private readonly Rod left = new(roster, random, -2, new FishingTuning { BiteClues = true });
    private Rod? right;
    private double clock;
    private long sequence;

    private sealed class Rod(IReadOnlyList<FishDefinition> fish, Random rng, float x, FishingTuning tuning)
    {
        public readonly FishingSession Sim = new(fish, tuning, rng);
        public readonly List<FishingEvent> Events = [];
        public float X = x, Direction;
        public double MoveUntil, ReelUntil, Wait;
        public string Tug = "";
        public int Catches;
        public Angler View() => new(X, Sim.State, Sim.CastDistance, Sim.Tension, Sim.Progress,
            Sim.FishThrashing || Sim.FishWindingUp, Tug, Math.Round(Wait, 1), Catches);
    }

    public void Disconnect()
    {
        gate.RemoveMember(Guest);
        Guest = 0;
        right = null;
    }

    // Caller supplies the Steam lobby member obtained from Steam, never from packet data.
    public GateVerdict Receive(ReceivedPacket packet, ulong member)
    {
        if (member == 0 || member == owner || packet.From != member) return GateVerdict.Dropped;
        gate.AddMember(member);
        var result = gate.Accept(member, packet.Data, clock);
        if (result.Verdict != GateVerdict.Accepted) return result.Verdict;
        if (result.Message is Hello hello)
        {
            if (hello != new Hello(ProtocolLimits.ProtocolVersion, Build, 0)) return GateVerdict.Dropped;
            Guest = member;
            right ??= new(roster, random, 2, new FishingTuning
            {
                BiteClues = true,
                BiteWindowSeconds = new FishingTuning().BiteWindowSeconds + GuestBiteSlackSeconds,
            });
            gate.MarkGreeted(member);
        }
        else if (Guest == member && right != null) Apply(right, 1, result.Message!);
        return GateVerdict.Accepted;
    }

    public void Local(IClientMessage input) => Apply(left, 0, input);

    private void Apply(Rod rod, int seat, IClientMessage input)
    {
        var sim = rod.Sim;
        switch (input)
        {
            case MoveState m when float.IsFinite(m.X):
                rod.Direction = Math.Clamp(m.X, -1, 1);
                rod.MoveUntil = clock + .2;
                break;
            case ChatMessage chat when !string.IsNullOrWhiteSpace(chat.Text):
                Published?.Invoke(new(seat, chat.Text.Length <= 120 ? chat.Text : chat.Text[..120]));
                break;
            case CastRequest c when sim.State == FishingState.Idle && c.Yaw == 0 &&
                c.Power is >= 0 and <= 1 && Baits.All.Contains(c.BaitId):
                rod.Tug = "";
                rod.Wait = rod.ReelUntil = 0;
                double distance = FishingSession.DistanceForPower(sim.Tuning, c.Power);
                HashSet<SpotFeature> spots = [distance >= 12 ? SpotFeature.Deep : SpotFeature.Weeds];
                sim.Cast(c.Power, World.ConditionsAt(DateTime.UtcNow, WaterType.Lake, c.BaitId, spots), rod.Events);
                break;
            case HookSet when sim.State is FishingState.Waiting or FishingState.Biting:
                sim.PressHook(rod.Events);
                break;
            case ReelInput r when sim.State == FishingState.Reeling:
                rod.ReelUntil = r.Strength > .5 ? clock + .22 : 0;
                break;
            case CancelCast: sim.Cancel(rod.Events); break;
        }
    }

    public LakeFrame Tick(double dt)
    {
        clock += dt;
        World.Tick(dt);
        Advance(left, 0, dt);
        if (right != null) Advance(right, 1, dt);
        var now = DateTime.UtcNow;
        return new(++sequence, left.View(), right?.View(),
            $"{World.SeasonAt(now)}   {WorldState.FormatTime(World.TimeOfDayHours)}   {World.Weather}   {World.MoonAt(now)}");
    }

    private void Advance(Rod rod, int seat, double dt)
    {
        var sim = rod.Sim;
        if (sim.State == FishingState.Idle && clock < rod.MoveUntil)
            rod.X = Math.Clamp(rod.X + rod.Direction * (float)dt * 4, seat == 0 ? -5 : .6f, seat == 0 ? -.6f : 5);
        if (sim.State == FishingState.Waiting) rod.Wait += dt;
        sim.Tick(dt, clock < rod.ReelUntil, rod.Events);
        foreach (var e in rod.Events)
        {
            if (e.Kind == FishingEventKind.Bite) rod.Tug = FishingSession.TugFor(e.Fish!);
            if (e.Kind == FishingEventKind.Caught)
            {
                rod.Catches++;
                Published?.Invoke(new(seat, $"caught {e.Fish!.Name} · {e.SizeCm:0.0} cm · {rod.Tug} tug after {rod.Wait:0.0}s", e.Fish.Id, e.SizeCm));
            }
            if (e.Kind is FishingEventKind.Missed or FishingEventKind.GotAway or FishingEventKind.LineSnapped
                or FishingEventKind.TooEarly or FishingEventKind.NothingBiting)
                Published?.Invoke(new(seat, $"Fishing ended · {e.Kind}"));
        }
        rod.Events.Clear();
    }
}
