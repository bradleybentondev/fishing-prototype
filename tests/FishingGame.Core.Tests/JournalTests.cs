using FishingGame.Core.Fish;
using FishingGame.Core.Progression;

namespace FishingGame.Core.Tests;

public class JournalTests
{
    private static readonly IReadOnlyList<FishDefinition> Roster =
        Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "data", "fish"), "*.json")
            .Select(f => FishLoader.Load(File.ReadAllText(f), f).Fish!)
            .ToList();

    private static FishDefinition Get(string id) => Roster.Single(f => f.Id == id);

    [Fact]
    public void Hints_read_like_sentences()
    {
        Assert.Equal("Bites best: weeds, dawn or dusk, cloudy weather.", Journal.Hint(Get("largemouth_bass")));
        Assert.Contains("deep water", Journal.Hint(Get("lake_trout")));
        Assert.Contains("cold water", Journal.Hint(Get("lake_trout")));
        Assert.Contains("new moon", Journal.Hint(Get("american_eel")));
        Assert.Contains("birds diving", Journal.Hint(Get("bluefish")));
    }

    [Fact]
    public void Every_fish_has_a_hint_without_raw_data_names()
    {
        foreach (var f in Roster)
        {
            string hint = Journal.Hint(f);
            Assert.DoesNotContain("_", hint);
            Assert.DoesNotContain("|", hint);
            Assert.EndsWith(".", hint);
            Assert.False(string.IsNullOrWhiteSpace(Journal.WhereAndWhen(f)));
        }
    }

    [Fact]
    public void Completion_counts_species_per_water()
    {
        var p = new PlayerProfile();
        var (caught, total) = Journal.Completion(Roster, p, WaterType.Lake);
        Assert.Equal(0, caught);
        Assert.Equal(7, total);
        p.Journal["walleye"] = new JournalEntry { Count = 1 };
        p.Journal["bluegill"] = new JournalEntry { Count = 1 }; // pond fish
        Assert.Equal((1, 7), Journal.Completion(Roster, p, WaterType.Lake));
    }
}
