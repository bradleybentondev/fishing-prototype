using System.Text.Json;
using System.Text.Json.Serialization;

namespace FishingGame.Core.Fish;

public sealed record FishLoadResult(FishDefinition? Fish, IReadOnlyList<string> Errors)
{
    public bool Ok => Fish is not null && Errors.Count == 0;
}

/// <summary>
/// Parses fish JSON. This is the only way fish data enters the game, for built-in content and for mods:
/// plain data, size-capped, strict about unknown fields, then validated. It never loads Godot resources.
/// </summary>
public static class FishLoader
{
    public const int MaxFileBytes = 64 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        MaxDepth = 16,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public static FishLoadResult Load(string json, string sourceName)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxFileBytes)
            return Fail($"{sourceName}: file is larger than {MaxFileBytes / 1024} KB");

        FishDefinition? fish;
        try
        {
            fish = JsonSerializer.Deserialize<FishDefinition>(json, Options);
        }
        catch (JsonException e)
        {
            return Fail($"{sourceName}: {e.Message}");
        }

        if (fish is null) return Fail($"{sourceName}: file is empty");

        var errors = FishValidator.Validate(fish).Select(e => $"{sourceName}: {e}").ToList();
        return errors.Count == 0 ? new(fish, errors) : new(null, errors);
    }

    private static FishLoadResult Fail(string error) => new(null, [error]);
}
