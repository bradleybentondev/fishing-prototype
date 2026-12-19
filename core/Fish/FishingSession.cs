namespace FishingGame.Core.Fish;

public enum FishingState { Idle, Casting, Waiting, Biting, Reeling, AutoReeling }

/// <summary>Wire values: never renumber, add at the end. Missed is a bite that expired; WrongHookset is a hook with the wrong choice.</summary>
public enum FishingEventKind { Cast, Landed, Bite, TooEarly, Hooked, Missed, NothingBiting, Caught, LineSnapped, GotAway, Cancelled, WrongHookset }

public sealed record FishingEvent(FishingEventKind Kind, FishDefinition? Fish = null, double SizeCm = 0);

/// <summary>
/// One player's line, from cast to catch. Pure rules with no engine code, so the host can run it
/// for every player later. The catch is rolled when the wait starts from the conditions captured at the cast.
///
/// The fight: the fish alternates between thrashing and resting. Reel while it rests to gain line;
/// reeling while it thrashes builds tension fast and snaps the line. Letting go releases tension but the fish swims off.
/// </summary>
public sealed class FishingSession(ICatchRoller roller, FishingTuning tuning, Random rng)
{
    public FishingSession(IReadOnlyList<FishDefinition> roster, FishingTuning tuning, Random rng)
        : this(new LocalCatchRoller(roster, rng), tuning, rng) { }

    public const double AutoReelSeconds = 0.65;
    private double _timer;
    private double _phaseTimer;
    private CastConditions? _conditions;
    private FishDefinition? _pendingFish;

    public FishingState State { get; private set; } = FishingState.Idle;
    public FishingTuning Tuning => tuning;

    /// <summary>Meters from the player to the bobber, set at cast.</summary>
    public double CastDistance { get; private set; }

    public FishDefinition? HookedFish { get; private set; }
    public double HookedSizeCm { get; private set; }

    /// <summary>0 to 1; the line snaps at 1.</summary>
    public double Tension { get; private set; }

    /// <summary>0 to 1; the fish is landed at 1 and lost at 0.</summary>
    public double Progress { get; private set; }

    public bool FishThrashing { get; private set; }

    /// <summary>True in the short warning before a thrash. Show it: it is the cue to stop reeling.</summary>
    public bool FishWindingUp { get; private set; }

    /// <summary>The hooked fish's strength, about 0.4 to 1.2.</summary>
    public double FishStrength { get; private set; }

    public static double DistanceForPower(FishingTuning t, double power) =>
        t.MinCastMeters + Math.Clamp(power, 0, 1) * (t.MaxCastMeters - t.MinCastMeters);

    /// <summary>Starts a cast. The conditions are where the bobber will land. Returns false unless idle.</summary>
    public bool Cast(double power, CastConditions conditionsAtLanding, List<FishingEvent> events)
    {
        if (State != FishingState.Idle) return false;
        _conditions = conditionsAtLanding;
        CastDistance = DistanceForPower(tuning, power);
        State = FishingState.Casting;
        _timer = tuning.FlightSeconds;
        events.Add(new(FishingEventKind.Cast));
        return true;
    }

    /// <summary>The fishing button was pressed. Hooks during a bite; spooks the fish during the wait.</summary>
    public void PressHook(List<FishingEvent> events, HookChoice choice = HookChoice.Timed)
    {
        switch (State)
        {
            case FishingState.Biting:
                if (_pendingFish!.Profile.Hookset != choice)
                {
                    // Names no fish: a wrong answer must not reveal what was on the line.
                    Clear();
                    events.Add(new(FishingEventKind.WrongHookset));
                    break;
                }
                HookedFish = _pendingFish;
                HookedSizeCm = roller.RollSizeCm(HookedFish!);
                events.Add(new(FishingEventKind.Hooked, HookedFish, HookedSizeCm));
                if (!HookedFish.Profile.Tension)
                {
                    State = FishingState.AutoReeling;
                    _timer = AutoReelSeconds;
                    break;
                }
                FishStrength = StrengthOf(HookedFish!, HookedSizeCm);
                Tension = 0;
                Progress = tuning.StartProgress;
                FishThrashing = true;
                _phaseTimer = Range(tuning.MinThrashSeconds, tuning.MaxThrashSeconds);
                State = FishingState.Reeling;
                break;
            case FishingState.Waiting:
                StartWait(extra: tuning.SpookExtraSeconds);
                events.Add(new(FishingEventKind.TooEarly));
                break;
        }
    }

    public void Cancel(List<FishingEvent> events)
    {
        if (State == FishingState.Idle) return;
        Clear();
        events.Add(new(FishingEventKind.Cancelled));
    }

    /// <summary>Advances time. Reeling is whether the fishing button is held.</summary>
    public void Tick(double dt, bool reeling, List<FishingEvent> events)
    {
        if (dt <= 0) return;
        switch (State)
        {
            case FishingState.Casting:
                _timer -= dt;
                if (_timer <= 0)
                {
                    events.Add(new(FishingEventKind.Landed));
                    StartWait(extra: 0);
                }
                break;

            case FishingState.Waiting:
                _timer -= dt;
                if (_timer > 0) break;
                if (_pendingFish is null)
                {
                    Clear();
                    events.Add(new(FishingEventKind.NothingBiting));
                    break;
                }
                State = FishingState.Biting;
                _timer = tuning.Windows.Duration(_pendingFish.Profile.RequiresChoice, tuning.RemoteSeat);
                events.Add(new(FishingEventKind.Bite, _pendingFish));
                break;

            case FishingState.Biting:
                _timer -= dt;
                if (_timer <= 0)
                {
                    var missed = _pendingFish;
                    Clear();
                    events.Add(new(FishingEventKind.Missed, missed));
                }
                break;

            case FishingState.AutoReeling:
                _timer -= dt;
                Progress = Math.Clamp(1 - _timer / AutoReelSeconds, 0, 1);
                if (_timer <= 0)
                {
                    events.Add(new(FishingEventKind.Caught, HookedFish, HookedSizeCm));
                    Clear();
                }
                break;
            case FishingState.Reeling:
                Fight(dt, reeling, events);
                break;
        }
    }

    private void Fight(double dt, bool reeling, List<FishingEvent> events)
    {
        // Phases cycle: thrash -> rest -> wind-up -> thrash.
        _phaseTimer -= dt;
        if (_phaseTimer <= 0)
        {
            if (FishThrashing)
            {
                FishThrashing = false;
                _phaseTimer = Range(tuning.MinRestSeconds, tuning.MaxRestSeconds) / FishStrength;
            }
            else if (!FishWindingUp)
            {
                FishWindingUp = true;
                _phaseTimer = tuning.WindupSeconds;
            }
            else
            {
                FishWindingUp = false;
                FishThrashing = true;
                _phaseTimer = Range(tuning.MinThrashSeconds, tuning.MaxThrashSeconds);
            }
        }

        if (reeling)
        {
            double tensionRate = FishThrashing ? tuning.ThrashTensionPerSecond : tuning.RestTensionPerSecond;
            Tension += tensionRate * FishStrength * dt;
            Progress += tuning.ReelProgressPerSecond * (FishThrashing ? tuning.ThrashProgressFactor : 1) * dt;
        }
        else
        {
            Tension = Math.Max(0, Tension - tuning.TensionReleasePerSecond * dt);
            Progress -= tuning.SlackLossPerSecond * FishStrength * dt;
        }

        var fish = HookedFish;
        double size = HookedSizeCm;
        if (Tension >= 1) { Clear(); events.Add(new(FishingEventKind.LineSnapped, fish, size)); }
        else if (Progress >= 1) { Clear(); events.Add(new(FishingEventKind.Caught, fish, size)); }
        else if (Progress <= 0) { Clear(); events.Add(new(FishingEventKind.GotAway, fish, size)); }
    }

    /// <summary>
    /// Bigger species and bigger individuals fight harder. A 120 cm maximum is the reference for a strong species.
    /// </summary>
    public static double StrengthOf(FishDefinition fish, double sizeCm)
    {
        double species = Math.Clamp(fish.SizeCm.Max / 120.0, 0, 1);
        double span = fish.SizeCm.Max - fish.SizeCm.Min;
        double individual = span > 0 ? Math.Clamp((sizeCm - fish.SizeCm.Min) / span, 0, 1) : 0.5;
        return 0.4 + 0.5 * species + 0.3 * individual;
    }

    /// <summary>The tug a bite shows: the profile's, or by maximum size when it names none.</summary>
    public static TugClass TugOf(FishDefinition fish) => fish.Profile.Tug ?? DefaultTug(fish);

    /// <summary>The tug's wire name, as BiteSignal carries it. Heavy stays "Heavy" on the wire; players see it as Ferocious.</summary>
    public static string TugFor(FishDefinition fish) => TugOf(fish).ToString();

    /// <summary>What players read for a tug. The heaviest tug is presented as Ferocious.</summary>
    public static string DisplayName(TugClass tug) => tug == TugClass.Heavy ? "Ferocious" : tug.ToString();

    /// <summary>The display name for a BiteSignal's wire tug. Unknown names pass through unchanged.</summary>
    public static string DisplayName(string wireTug) => Enum.TryParse<TugClass>(wireTug, out var t) ? DisplayName(t) : wireTug;

    /// <summary>
    /// The range a bite-clue wait is drawn from, before chum. Fish without an authored profile get a
    /// band of the tuning window by their tug; the bands overlap so the delay stays a clue.
    /// </summary>
    public static WaitRange WaitRangeFor(FishDefinition fish, FishingTuning tuning)
    {
        if (fish.Profile.WaitSeconds is { } authored) return authored;
        double min = tuning.MinWaitSeconds, span = tuning.MaxWaitSeconds - min;
        double offset = TugOf(fish) switch { TugClass.Light => 0, TugClass.Strong => .2, _ => .4 };
        return new(min + span * offset, min + span * (offset + .6));
    }

    private static TugClass DefaultTug(FishDefinition fish) => fish.SizeCm.Max switch
    {
        <= 40 => TugClass.Light, <= 85 => TugClass.Strong, _ => TugClass.Heavy
    };

    private void StartWait(double extra)
    {
        State = FishingState.Waiting;
        var roll = roller.Roll(_conditions!, tuning);
        _pendingFish = roll?.Fish;
        _timer = roll?.DelaySeconds + extra ?? tuning.NothingBitesSeconds;
    }

    private void Clear()
    {
        State = FishingState.Idle;
        _pendingFish = null;
        HookedFish = null;
        HookedSizeCm = 0;
        Tension = 0;
        Progress = 0;
        FishThrashing = false;
        FishWindingUp = false;
        FishStrength = 0;
        _timer = 0;
    }

    private double Range(double min, double max) => min + rng.NextDouble() * (max - min);
}
