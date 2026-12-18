using FishingGame.Core.Fish;
using FishingGame.Core.World;

namespace FishingGame.Core.Tests;

public class WorldMapTests
{
    [Fact]
    public void Spawn_is_on_land_facing_the_lake()
    {
        Assert.True(WorldMap.Walkable(WorldMap.SpawnX, WorldMap.SpawnZ));
        var (x, z) = WorldMap.LandingPoint(WorldMap.SpawnX, WorldMap.SpawnZ, 0, 11);
        Assert.Equal(WaterType.Lake, WorldMap.WaterAt(x, z)?.Type);
    }

    [Fact]
    public void The_pier_is_land_over_the_sea()
    {
        Assert.True(WorldMap.Walkable(60, 0));
        Assert.Null(WorldMap.WaterAt(60, 0));
        Assert.Equal(WaterType.Offshore, WorldMap.WaterAt(60, 5)?.Type);
    }

    [Fact]
    public void Spots_only_count_in_their_own_water()
    {
        Assert.Contains(SpotFeature.Deep, WorldMap.SpotsAt(15, -25));
        Assert.Empty(WorldMap.SpotsAt(12, -4)); // land
    }

    [Fact]
    public void Landing_point_follows_yaw()
    {
        var (x, z) = WorldMap.LandingPoint(0, 0, MathF.PI / 2, 10); // quarter turn left faces -X
        Assert.Equal(-10, x, 3);
        Assert.Equal(0, z, 3);
    }

    /// <summary>Every spot must be reachable: some walkable point within max cast range.</summary>
    [Fact]
    public void Every_spot_is_within_cast_range_of_land()
    {
        double range = new FishingTuning().MaxCastMeters;
        foreach (var spot in WorldMap.Spots)
        {
            var (cx, cz) = spot.Area.Center;
            bool reachable = false;
            for (float dx = -20; dx <= 20 && !reachable; dx += 0.5f)
            for (float dz = -20; dz <= 20 && !reachable; dz += 0.5f)
            {
                float px = cx + dx, pz = cz + dz;
                if (!WorldMap.Walkable(px, pz)) continue;
                // Nearest point of the spot to the player.
                float nx = Math.Clamp(px, spot.Area.X, spot.Area.X + spot.Area.Width);
                float nz = Math.Clamp(pz, spot.Area.Z, spot.Area.Z + spot.Area.Depth);
                reachable = MathF.Sqrt((px - nx) * (px - nx) + (pz - nz) * (pz - nz)) <= range - 0.5;
            }
            Assert.True(reachable, $"{spot.Water} {spot.Feature} is out of cast range of land");
        }
    }
}
