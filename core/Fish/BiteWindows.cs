using System.Text.Json;
using System.Text.Json.Serialization;

namespace FishingGame.Core.Fish;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BiteWindows
{
    public double TimedSeconds { get; init; } = 0.9;
    public double ChoiceSeconds { get; init; } = 1.5;
    public double GuestExtraSeconds { get; init; } = 0.25;

    public double Duration(bool requiresChoice, bool guest = false) =>
        (requiresChoice ? ChoiceSeconds : TimedSeconds) + (guest ? GuestExtraSeconds : 0);

    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static BiteWindows Parse(string json)
    {
        var values = JsonSerializer.Deserialize<BiteWindows>(json, Options) ?? throw new JsonException("Missing bite settings");
        if (values.TimedSeconds <= 0 || values.ChoiceSeconds <= 0 || values.GuestExtraSeconds < 0 ||
            !double.IsFinite(values.Duration(false, true)) || !double.IsFinite(values.Duration(true, true)))
            throw new JsonException("Bite times must be positive and finite. Guest extra time must be nonnegative.");
        return values;
    }
}
