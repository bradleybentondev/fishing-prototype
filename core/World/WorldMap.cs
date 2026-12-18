using FishingGame.Core.Fish;

namespace FishingGame.Core.World;

/// <summary>An axis-aligned rectangle on the ground plane: X runs east, Z runs south.</summary>
public readonly record struct Area(float X, float Z, float Width, float Depth)
{
    public bool Contains(float x, float z) => x >= X && x < X + Width && z >= Z && z < Z + Depth;
    public (float X, float Z) Center => (X + Width / 2, Z + Depth / 2);
}

public sealed record WaterZone(string Name, WaterType Type, Area Area);

public sealed record SpotArea(WaterType Water, SpotFeature Feature, Area Area);

/// <summary>
/// The map's layout: where the water is, which spots it has, and where a player may stand.
/// The host uses it to check casts and movement; the client draws it. Every spot sits within
/// cast range (18 m) of a walkable edge.
/// </summary>
public static class WorldMap
{
    public static readonly IReadOnlyList<WaterZone> Waters =
    [
        new("Pond", WaterType.Pond, new Area(-22, -20, 14, 12)),
        new("Lake", WaterType.Lake, new Area(4, -32, 28, 22)),
        new("River", WaterType.River, new Area(-50, 16, 90, 6)),
        new("Coast", WaterType.Coast, new Area(40, -50, 12, 100)),
        new("Offshore", WaterType.Offshore, new Area(52, -50, 40, 100)),
    ];

    public static readonly IReadOnlyList<SpotArea> Spots =
    [
        new(WaterType.Pond, SpotFeature.Weeds, new Area(-22, -20, 4, 6)),
        new(WaterType.Pond, SpotFeature.Mud, new Area(-15, -20, 7, 5)),
        new(WaterType.Pond, SpotFeature.Cover, new Area(-22, -12, 5, 4)),
        new(WaterType.Pond, SpotFeature.Shallow, new Area(-11, -12, 3, 4)),
        new(WaterType.Lake, SpotFeature.Weeds, new Area(4, -16, 8, 6)),
        new(WaterType.Lake, SpotFeature.Rocks, new Area(24, -16, 8, 6)),
        new(WaterType.Lake, SpotFeature.Deep, new Area(12, -30, 12, 10)),
        new(WaterType.River, SpotFeature.FastWater, new Area(-50, 16, 20, 6)),
        new(WaterType.River, SpotFeature.Deep, new Area(-10, 16, 12, 6)),
        new(WaterType.River, SpotFeature.RiverMouth, new Area(30, 16, 10, 6)),
        new(WaterType.Coast, SpotFeature.Sand, new Area(40, -12, 6, 10)),
        new(WaterType.Coast, SpotFeature.Rocks, new Area(40, -40, 12, 10)),
        new(WaterType.Coast, SpotFeature.Deep, new Area(47, 4, 5, 30)),
        new(WaterType.Offshore, SpotFeature.Surface, new Area(56, -16, 10, 10)),
        new(WaterType.Offshore, SpotFeature.Deep, new Area(70, -50, 22, 100)),
    ];

    /// <summary>A walkable pier from the beach across the coast into offshore water.</summary>
    public static readonly Area Pier = new(38, -1.5f, 26, 3);

    public const float MinX = -58, MaxX = 64, MaxAbsZ = 58;

    public const float SpawnX = 12, SpawnZ = -4;

    /// <summary>Walking speed in meters per second. The host allows some slack on top.</summary>
    public const float MoveSpeed = 6f;

    /// <summary>The water at a point, or null on land. The pier counts as land.</summary>
    public static WaterZone? WaterAt(float x, float z) =>
        Pier.Contains(x, z) ? null : Waters.FirstOrDefault(w => w.Area.Contains(x, z));

    public static HashSet<SpotFeature> SpotsAt(float x, float z)
    {
        var water = WaterAt(x, z);
        return water is null ? [] : Spots.Where(s => s.Water == water.Type && s.Area.Contains(x, z)).Select(s => s.Feature).ToHashSet();
    }

    public static bool Walkable(float x, float z) => WaterAt(x, z) is null && x > MinX && x < MaxX && MathF.Abs(z) < MaxAbsZ;

    /// <summary>
    /// Where a cast lands. Yaw is the player's rotation about the up axis in radians, Godot style:
    /// 0 faces -Z (north), positive turns toward -X.
    /// </summary>
    public static (float X, float Z) LandingPoint(float x, float z, float yaw, double distance) =>
        (x - MathF.Sin(yaw) * (float)distance, z - MathF.Cos(yaw) * (float)distance);
}
