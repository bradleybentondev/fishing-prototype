namespace FishingGame.Core.Fish;

/// <summary>Seconds from the bobber settling to the bite, before chum shortens it.</summary>
public sealed record WaitRange(double Min, double Max);
