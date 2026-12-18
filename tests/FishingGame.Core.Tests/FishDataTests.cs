using FishingGame.Core.Fish;

namespace FishingGame.Core.Tests;

/// <summary>Every shipped fish file must load and pass validation.</summary>
public class FishDataTests
{
    private static string DataDir => Path.Combine(AppContext.BaseDirectory, "data", "fish");

    public static TheoryData<string> FishFiles()
    {
        var data = new TheoryData<string>();
        foreach (var f in Directory.GetFiles(DataDir, "*.json").Order()) data.Add(Path.GetFileName(f));
        return data;
    }

    [Theory]
    [MemberData(nameof(FishFiles))]
    public void Shipped_fish_file_loads_and_validates(string file)
    {
        var result = FishLoader.Load(File.ReadAllText(Path.Combine(DataDir, file)), file);
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(Path.GetFileNameWithoutExtension(file), result.Fish!.Id);
    }

    [Fact]
    public void Shipped_roster_has_at_least_five_fish_and_unique_ids()
    {
        var roster = Directory.GetFiles(DataDir, "*.json")
            .Select(f => FishLoader.Load(File.ReadAllText(f), f).Fish!)
            .ToList();
        Assert.True(roster.Count >= 5);
        Assert.Empty(FishValidator.ValidateRoster(roster));
    }
}
