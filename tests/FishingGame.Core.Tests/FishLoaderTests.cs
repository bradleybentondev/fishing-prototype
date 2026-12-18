using FishingGame.Core.Fish;

namespace FishingGame.Core.Tests;

public class FishLoaderTests
{
    private const string Valid = """
    {
      "formatVersion": 1, "id": "test_fish", "name": "Test Fish", "baseWeight": 10,
      "seasons": ["summer"], "timeWindows": [{ "from": 6, "to": 18 }], "waters": ["lake"],
      "mainFactors": [
        { "kind": "weather", "is": "rain", "multiplier": 3 },
        { "kind": "bait", "is": "worm", "multiplier": 2 }
      ],
      "minorModifiers": [{ "kind": "tide", "is": "high", "multiplier": 1.1 }],
      "sizeCm": { "min": 10, "max": 20 }, "sellValue": 5
    }
    """;

    [Fact]
    public void Valid_fish_loads() => Assert.True(FishLoader.Load(Valid, "t").Ok);

    [Fact]
    public void Unknown_field_is_rejected() =>
        Assert.False(FishLoader.Load(Valid.Replace("\"sellValue\": 5", "\"sellValue\": 5, \"script\": \"x\""), "t").Ok);

    [Fact]
    public void Missing_required_field_is_rejected() =>
        Assert.False(FishLoader.Load(Valid.Replace("\"sellValue\": 5", "\"unused\": 0").Replace(", \"unused\": 0", ""), "t").Ok);

    [Fact]
    public void Unknown_enum_value_is_rejected() =>
        Assert.False(FishLoader.Load(Valid.Replace("\"summer\"", "\"monsoon\""), "t").Ok);

    [Fact]
    public void Integer_enum_value_is_rejected() =>
        Assert.False(FishLoader.Load(Valid.Replace("\"summer\"", "1"), "t").Ok);

    [Fact]
    public void Malformed_json_returns_error_instead_of_throwing() =>
        Assert.False(FishLoader.Load("{ not json", "t").Ok);

    [Fact]
    public void Oversized_file_is_rejected() =>
        Assert.False(FishLoader.Load(new string(' ', FishLoader.MaxFileBytes + 1) + Valid, "t").Ok);

    [Fact]
    public void One_main_factor_is_rejected()
    {
        var json = Valid.Replace(",\n    { \"kind\": \"bait\", \"is\": \"worm\", \"multiplier\": 2 }", "");
        var result = FishLoader.Load(json, "t");
        Assert.Contains(result.Errors, e => e.Contains("main factors"));
    }

    [Fact]
    public void Weak_main_factor_is_rejected()
    {
        var result = FishLoader.Load(Valid.Replace("\"multiplier\": 3", "\"multiplier\": 1.2"), "t");
        Assert.Contains(result.Errors, e => e.Contains("too weak"));
    }

    [Fact]
    public void Strong_minor_modifier_is_rejected()
    {
        var result = FishLoader.Load(Valid.Replace("\"multiplier\": 1.1", "\"multiplier\": 2"), "t");
        Assert.Contains(result.Errors, e => e.Contains("minor modifier"));
    }

    [Fact]
    public void Duplicate_factor_is_rejected()
    {
        var result = FishLoader.Load(Valid.Replace("\"kind\": \"tide\", \"is\": \"high\"", "\"kind\": \"bait\", \"is\": \"worm\""), "t");
        Assert.Contains(result.Errors, e => e.Contains("more than once"));
    }

    [Fact]
    public void Bad_id_is_rejected() =>
        Assert.False(FishLoader.Load(Valid.Replace("test_fish", "../Evil"), "t").Ok);
}
