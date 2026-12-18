namespace FishingGame.Core.Fish;

/// <summary>Baits and lures the base game ships, in the order the player cycles them. Fish data may only use these.</summary>
public static class Baits
{
    public static readonly IReadOnlyList<string> All =
    [
        "worm", "cricket", "fly", "bread", "corn", "minnow", "crayfish", "stink_bait",
        "roe", "squid", "clam", "eel", "live_bait", "small_lure", "shiny_lure", "large_lure",
    ];

    public static string DisplayName(string id) => id.Replace('_', ' ');
}
