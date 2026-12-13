using System;
using System.Collections.Generic;

namespace PerennialCrops;

// Stop at Other Terrain for area harvest (1.7.0), without Kiln: which crops of the harvest square are reached from the harvested one without
// crossing other terrain. The crops are linked to the ones near them (a few metres, more for trees), and a link holds when the ground along it,
// sampled at every voxel, stays the harvested crop's soil with no step of more than a metre (the seedlings' own height limit, which Area
// Planting uses too). The mod gives it the server's ground query; the planner tests a made-up world.

/// <summary>What <see cref="HarvestTerrain.Reachable"/> found. <see cref="Pending"/>: the ground query didn't answer everything yet (its budget
/// per step); ask again next step. <see cref="Unjudged"/>: no ground under the harvested crop, so nothing can be told and every crop counts.</summary>
public sealed record TerrainAnswer(IReadOnlyList<int> Reached, bool Pending, bool Unjudged);

public static class HarvestTerrain
{
    /// <summary>Crops this close are linked: rows up to 3 m apart stay one field, a path of other ground between two crops still splits it.</summary>
    public const double CropLinkMeters = 3.0;
    /// <summary>Trees are linked up to the widest Area Planting spacing.</summary>
    public const double TreeLinkMeters = AreaPlanner.MaxSpacing + 0.5;

    /// <summary>The indexes of <paramref name="crops"/> reached from <paramref name="origin"/> (the harvested crop) through links of at most
    /// <paramref name="linkMeters"/> over the same soil, with no step of more than <see cref="AreaPlanner.HeightLimit"/>.</summary>
    public static TerrainAnswer Reachable(Point3 origin, IReadOnlyList<Point3> crops, double linkMeters, IPlantingWorld world)
    {
        var all = new List<int>(crops.Count);
        for (int i = 0; i < crops.Count; i++)
        {
            all.Add(i);
        }
        if (!world.Knows)
        {
            return new TerrainAnswer(all, false, true);
        }
        Point3 start = AreaPlanner.VoxelCentre(origin);
        GroundProbe originGround = world.Ground(start.X, start.Z, origin.Y + AreaPlanner.GroundAbove, AreaPlanner.GroundDepth);
        if (!originGround.Known)
        {
            return new TerrainAnswer(all, true, false);
        }
        if (originGround.Hit is not GroundHit ground)
        {
            return new TerrainAnswer(all, false, true);
        }
        uint soil = ground.Material;
        bool pending = false;
        var reached = new List<int>();
        var groundY = new double?[crops.Count];
        var queue = new Queue<(Point3 At, double Y)>();
        queue.Enqueue((origin, ground.Y));
        while (queue.Count > 0)
        {
            (Point3 from, double fromY) = queue.Dequeue();
            for (int i = 0; i < crops.Count; i++)
            {
                if (groundY[i] != null || crops[i].HorizontalDistance(from) > linkMeters)
                {
                    continue;
                }
                switch (Link(from, fromY, crops[i], soil, world, out double y))
                {
                    case LinkState.Holds:
                        groundY[i] = y;
                        reached.Add(i);
                        queue.Enqueue((crops[i], y));
                        break;
                    case LinkState.Unknown:
                        pending = true;
                        break;
                }
            }
        }
        reached.Sort();
        return new TerrainAnswer(reached, pending, false);
    }

    private enum LinkState
    {
        Holds,
        Broken,
        Unknown,
    }

    /// <summary>The ground from one crop to another, at the centre of every voxel the line crosses (the target's own voxel last).</summary>
    private static LinkState Link(Point3 from, double fromY, Point3 to, uint soil, IPlantingWorld world, out double toY)
    {
        toY = fromY;
        double distance = from.HorizontalDistance(to);
        int samples = Math.Max(1, (int)Math.Ceiling(distance / (AreaPlanner.VoxelSize / 2)));
        Point3 last = AreaPlanner.VoxelCentre(from);
        double y = fromY;
        for (int s = 1; s <= samples; s++)
        {
            double t = (double)s / samples;
            Point3 voxel = AreaPlanner.VoxelCentre(new Point3(from.X + (to.X - from.X) * t, 0, from.Z + (to.Z - from.Z) * t));
            if (voxel.X == last.X && voxel.Z == last.Z)
            {
                continue;
            }
            last = voxel;
            // Looked for from half-metre heights, so the answers repeat across links (the mod keeps them for a few seconds).
            double fromHeight = Math.Round(y / AreaPlanner.VoxelSize) * AreaPlanner.VoxelSize + AreaPlanner.GroundAbove;
            GroundProbe probe = world.Ground(voxel.X, voxel.Z, fromHeight, AreaPlanner.GroundDepth);
            if (!probe.Known)
            {
                return LinkState.Unknown;
            }
            if (probe.Hit is not GroundHit hit || hit.Material != soil || Math.Abs(hit.Y - y) > AreaPlanner.HeightLimit)
            {
                return LinkState.Broken;
            }
            y = hit.Y;
        }
        toY = y;
        return LinkState.Holds;
    }
}
