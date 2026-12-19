namespace FishingGame.Core.Fish;

/// <summary>Host-only selection. A null roll means no bite. Draw size only on a successful hook.</summary>
public interface ICatchRoller
{
    (FishDefinition Fish, double DelaySeconds)? Roll(CastConditions conditions, FishingTuning tuning);
    double RollSizeCm(FishDefinition fish);
}

public sealed class LocalCatchRoller(IReadOnlyList<FishDefinition> roster, Random rng) : ICatchRoller
{
    public (FishDefinition Fish, double DelaySeconds)? Roll(CastConditions conditions, FishingTuning tuning)
    {
        var fish = FishOdds.Roll(roster, conditions, rng);
        if (fish is null) return null;

        var range = tuning.BiteClues
            ? FishingSession.WaitRangeFor(fish, tuning)
            : new WaitRange(tuning.MinWaitSeconds, tuning.MaxWaitSeconds);
        double delay = range.Min + rng.NextDouble() * (range.Max - range.Min);
        return (fish, conditions.Chum is null ? delay : delay * tuning.ChumWaitFactor);
    }

    public double RollSizeCm(FishDefinition fish) => FishOdds.RollSizeCm(fish, rng);
}
