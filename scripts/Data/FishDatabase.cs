using System.Collections.Generic;
using FishingGame.Core.Fish;
using Godot;

namespace FishingGame.Data;

/// <summary>
/// Loads every fish from res://data/fish/*.json through the engine-free FishLoader.
/// Bad files are skipped and reported; one broken file never stops the game from starting.
/// </summary>
public static class FishDatabase
{
    public static BiteWindows LoadBiteWindows()
    {
        const string path = "res://data/bite-windows.json";
        if (FileAccess.FileExists(path))
        {
            try { return BiteWindows.Parse(FileAccess.GetFileAsString(path)); }
            catch (System.Text.Json.JsonException e)
            {
                GD.PushWarning($"Invalid {path}. Using default bite windows. {e.Message}");
                return new();
            }
        }
        GD.PushWarning($"Missing {path}. Using default bite windows.");
        return new();
    }

    public const string FishDir = "res://data/fish";

    public static IReadOnlyList<FishDefinition> LoadAll()
    {
        var roster = new List<FishDefinition>();
        foreach (var file in DirAccess.GetFilesAt(FishDir))
        {
            if (!file.EndsWith(".json")) continue;
            string path = $"{FishDir}/{file}";
            string json = FileAccess.GetFileAsString(path);
            if (json.Length == 0)
            {
                GD.PushError($"{path}: could not read file ({FileAccess.GetOpenError()})");
                continue;
            }

            var result = FishLoader.Load(json, path);
            if (result.Ok) roster.Add(result.Fish!);
            else foreach (var error in result.Errors) GD.PushError(error);
        }

        foreach (var error in FishValidator.ValidateRoster(roster)) GD.PushError(error);
        GD.Print($"FishDatabase: loaded {roster.Count} fish");
        return roster;
    }
}
