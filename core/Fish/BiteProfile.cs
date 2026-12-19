namespace FishingGame.Core.Fish;

/// <summary>How hard a fish pulls at the bite. Sent on the wire by name in BiteSignal.</summary>
public enum Tug { Light, Strong, Heavy }

/// <summary>Seconds from the bobber settling to the bite, before chum shortens it.</summary>
public sealed record WaitRange(double Min, double Max);

/// <summary>
/// The clues a bite gives when bite clues are on: the tug, and a wait drawn from WaitSeconds.
/// Author ranges that overlap other fish in the same water and season, so a clue narrows the guess
/// without naming the species. Optional: without it the clue comes from the species' maximum size.
/// </summary>
public sealed record BiteProfile(Tug Tug, WaitRange WaitSeconds);
