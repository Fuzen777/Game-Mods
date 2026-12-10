using System;
using System.Collections.Generic;
using System.Linq;

namespace PerennialCrops;

// Area Planting's spots, without Kiln: the pattern around a planted seedling (grid, row or the connected plot), snapped to the rows of a
// crop nearby, and each spot judged through what the world can tell (ground height and soil, crops already there, the game's own
// placement check). The mod gives it the world on the server's tick thread, or nothing on a joined player's game (the preview then shows
// the pattern without judging it). The planner tests run it on a made-up world.

/// <summary>Which spots a planted seedling plants around it.</summary>
public enum PlantingMode
{
    /// <summary>Grid Width x Grid Length around the planted spot.</summary>
    Grid = 0,
    /// <summary>Row Length spots in a line from the planted spot, the way the player looks.</summary>
    Row = 1,
    /// <summary>The connected spots of the same soil as the planted spot, up to Max Plants.</summary>
    FillPlot = 2,
}

/// <summary>What a spot of the pattern gets.</summary>
public enum SpotState
{
    /// <summary>Planted.</summary>
    Plant,
    /// <summary>Plantable, but beyond the seedlings the player has.</summary>
    Short,
    /// <summary>A planted crop is already there.</summary>
    Occupied,
    /// <summary>No ground under it within reach.</summary>
    NoGround,
    /// <summary>Its ground is more than a metre above or below the planted spot.</summary>
    TooSteep,
    /// <summary>Not the planted spot's soil (Same Soil Only), or a soil the seedling doesn't take.</summary>
    WrongSoil,
    /// <summary>Farther from the player than the seedling reaches.</summary>
    OutOfReach,
    /// <summary>The game refuses building there (a no-build zone, outside the playable area).</summary>
    Refused,
}

public readonly record struct Point3(double X, double Y, double Z)
{
    public double HorizontalDistance(Point3 other) => Math.Sqrt((X - other.X) * (X - other.X) + (Z - other.Z) * (Z - other.Z));
}

/// <summary>The surface under a spot: its height and its voxel material (the game's soil id).</summary>
public readonly record struct GroundHit(double Y, uint Material);

/// <summary>What the world can tell the planner about spots. <see cref="Knows"/> false: nothing (a joined player's game).</summary>
public interface IPlantingWorld
{
    bool Knows { get; }

    /// <summary>The surface under (x, z), looking down from <paramref name="fromY"/> for at most <paramref name="depth"/> metres; null when none.</summary>
    GroundHit? Ground(double x, double z, double fromY, double depth);

    /// <summary>The planted crops (their roots) within <paramref name="radius"/> metres of <paramref name="center"/>.</summary>
    IReadOnlyList<Point3> CropsNear(Point3 center, double radius);

    /// <summary>True when the game refuses placing the seedling there (its own no-build and playable-area checks).</summary>
    bool Refused(Point3 spot);
}

/// <summary>A world that knows nothing: every spot of the pattern is planted as asked, and Fill Plot has no plot.</summary>
public sealed class UnknownWorld : IPlantingWorld
{
    public static readonly UnknownWorld Instance = new UnknownWorld();

    public bool Knows => false;

    public GroundHit? Ground(double x, double z, double fromY, double depth) => null;

    public IReadOnlyList<Point3> CropsNear(Point3 center, double radius) => Array.Empty<Point3>();

    public bool Refused(Point3 spot) => false;
}

/// <summary>One player's Area Planting choices, as the planner uses them (spacing already picked for crop or tree).</summary>
public sealed record PlantingPattern(PlantingMode Mode, int GridWidth, int GridLength, int RowLength, int MaxPlants, double Spacing, bool SameSoilOnly,
    bool SnapToRows);

/// <summary>What the planner needs to know about the seedling and the player.</summary>
public sealed record PlantingContext(double HeadingDegrees, Point3? Player, double Reach, uint? HandMaterial, IReadOnlyCollection<uint>? AllowedSoil,
    int? Available);

public sealed record PlannedSpot(Point3 Position, SpotState State);

/// <summary>The planted spot (moved onto a nearby crop's rows when <see cref="Snapped"/>) and every other spot of the pattern, nearest first.</summary>
public sealed record PlantingPlan(Point3 Hand, bool Snapped, IReadOnlyList<PlannedSpot> Spots)
{
    public IEnumerable<PlannedSpot> ToPlant => Spots.Where(s => s.State == SpotState.Plant);
}

public static class AreaPlanner
{
    public const int MinSide = 1;
    public const int MaxSide = 9;
    public const int DefaultSide = 3;
    public const int MinRow = 1;
    public const int MaxRow = 20;
    public const int DefaultRow = 5;
    public const int MinPlants = 1;
    public const int MaxPlantsLimit = 100;
    public const int DefaultMaxPlants = 25;
    public const double MinSpacing = 0.5;
    public const double MaxSpacing = 10.0;
    public const double SpacingStep = 0.25;
    public const double DefaultCropSpacing = 1.0;
    public const double DefaultTreeSpacing = 4.0;
    /// <summary>The seedlings' own limit (minVerticalRelativeHeight -1, maxVerticalRelativeHeight 1).</summary>
    public const double HeightLimit = 1.0;
    /// <summary>The seedlings' maxHorizontalDistance, when the item's data can't be read.</summary>
    public const double DefaultReach = 8.0;
    /// <summary>How far above the planted spot the ground is looked for, and how deep below it.</summary>
    public const double GroundAbove = 1.5;
    public const double GroundDepth = GroundAbove + HeightLimit + 0.5;
    /// <summary>Snap To Rows looks for a crop within this many spacings of the aimed spot.</summary>
    public const double SnapReach = 1.5;
    // Fill Plot looks at no more lattice points than this.
    private const int MaxFillVisits = 2000;

    /// <summary>True for an item that plants a crop: its name holds "Seedling" (every seedling item of the game does).</summary>
    public static bool IsSeedling(string? itemName) => itemName != null && itemName.Contains("Seedling", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for a tree sapling: a seedling whose name holds Tree, Pine or Palm (T1_Seedling_Greenhillzone_Tree_01, T5_Seedling_Pine,
    /// T6_Seedling_Coconut_Palm). The item names are the most reliable mark: the game files every sapling under a seedling item named so.</summary>
    public static bool IsTree(string? itemName) => itemName != null
        && (itemName.Contains("Tree", StringComparison.OrdinalIgnoreCase) || itemName.Contains("Pine", StringComparison.OrdinalIgnoreCase)
            || itemName.Contains("Palm", StringComparison.OrdinalIgnoreCase));

    public static double ClampSpacing(double meters) =>
        double.IsFinite(meters) ? Math.Clamp(Math.Round(meters / SpacingStep) * SpacingStep, MinSpacing, MaxSpacing) : DefaultCropSpacing;

    /// <summary>Two plants closer than this are on the same spot.</summary>
    public static double OccupiedRadius(double spacing) => Math.Min(0.75, spacing * 0.75);

    /// <summary>The look direction snapped to the nearest of the four compass directions, as a unit step (x east, z north).</summary>
    public static (int X, int Z) Forward(double headingDegrees)
    {
        double h = double.IsFinite(headingDegrees) ? headingDegrees % 360.0 : 0.0;
        if (h < 0)
        {
            h += 360.0;
        }
        return ((int)Math.Round(h / 90.0) % 4) switch
        {
            0 => (0, 1),
            1 => (1, 0),
            2 => (0, -1),
            _ => (-1, 0),
        };
    }

    /// <summary>The 90 degree quarter of a heading (0 north, 1 east, 2 south, 3 west).</summary>
    public static int Quarter(double headingDegrees)
    {
        (int x, int z) = Forward(headingDegrees);
        return x == 0 ? (z > 0 ? 0 : 2) : (x > 0 ? 1 : 3);
    }

    /// <summary>The aimed spot moved onto the rows of the nearest crop within <see cref="SnapReach"/> spacings: that crop's position plus a whole
    /// number of spacings along x and z. Unchanged when no crop is near.</summary>
    public static Point3 Snap(Point3 aim, IReadOnlyList<Point3> crops, double spacing, out bool snapped)
    {
        snapped = false;
        Point3? nearest = null;
        double best = SnapReach * spacing;
        foreach (Point3 crop in crops)
        {
            double d = crop.HorizontalDistance(aim);
            if (d <= best && Math.Abs(crop.Y - aim.Y) <= HeightLimit * 2)
            {
                best = d;
                nearest = crop;
            }
        }
        if (nearest is not Point3 n)
        {
            return aim;
        }
        snapped = true;
        return new Point3(n.X + Math.Round((aim.X - n.X) / spacing) * spacing, aim.Y, n.Z + Math.Round((aim.Z - n.Z) / spacing) * spacing);
    }

    /// <summary>The lattice steps of a grid or a row around the planted spot (across, along), the planted spot (0, 0) left out.</summary>
    public static List<(int Across, int Along)> PatternSteps(PlantingPattern pattern)
    {
        var steps = new List<(int, int)>();
        if (pattern.Mode == PlantingMode.Row)
        {
            int length = Math.Clamp(pattern.RowLength, MinRow, MaxRow);
            for (int along = 1; along < length; along++)
            {
                steps.Add((0, along));
            }
            return steps;
        }
        int width = Math.Clamp(pattern.GridWidth, MinSide, MaxSide);
        int length2 = Math.Clamp(pattern.GridLength, MinSide, MaxSide);
        for (int along = -(length2 - 1) / 2; along <= length2 / 2; along++)
        {
            for (int across = -(width - 1) / 2; across <= width / 2; across++)
            {
                if (across != 0 || along != 0)
                {
                    steps.Add((across, along));
                }
            }
        }
        return steps;
    }

    /// <summary>The spots around a seedling planted (or aimed) at <paramref name="aim"/>, judged through <paramref name="world"/>, nearest first.</summary>
    public static PlantingPlan Plan(Point3 aim, PlantingPattern pattern, PlantingContext context, IPlantingWorld world)
    {
        double spacing = ClampSpacing(pattern.Spacing);
        double extent = spacing * (Math.Max(Math.Max(pattern.GridWidth, pattern.GridLength), pattern.RowLength) + 2) + context.Reach;
        IReadOnlyList<Point3> crops = world.Knows ? world.CropsNear(aim, Math.Min(extent, 64.0)) : Array.Empty<Point3>();
        bool snapped = false;
        Point3 hand = pattern.SnapToRows ? Snap(aim, crops, spacing, out snapped) : aim;
        uint? handMaterial = context.HandMaterial;
        if (world.Knows)
        {
            GroundHit? handGround = world.Ground(hand.X, hand.Z, hand.Y + GroundAbove, GroundDepth);
            if (handGround is GroundHit g)
            {
                hand = hand with { Y = g.Y };
                handMaterial ??= g.Material;
            }
        }
        (int fx, int fz) = Forward(context.HeadingDegrees);
        (int rx, int rz) = (fz, -fx);
        double occupied = OccupiedRadius(spacing);

        Point3 At(int across, int along) =>
            new Point3(hand.X + (rx * across + fx * along) * spacing, hand.Y, hand.Z + (rz * across + fz * along) * spacing);

        SpotState Judge(ref Point3 spot)
        {
            if (context.Player is Point3 player && spot.HorizontalDistance(player) > context.Reach)
            {
                return SpotState.OutOfReach;
            }
            if (world.Knows)
            {
                GroundHit? ground = world.Ground(spot.X, spot.Z, hand.Y + GroundAbove, GroundDepth);
                if (ground is not GroundHit g)
                {
                    return SpotState.NoGround;
                }
                if (Math.Abs(g.Y - hand.Y) > HeightLimit)
                {
                    return SpotState.TooSteep;
                }
                spot = spot with { Y = g.Y };
                if (context.AllowedSoil is { Count: > 0 } allowed && !allowed.Contains(g.Material)
                    || pattern.SameSoilOnly && handMaterial is uint same && g.Material != same)
                {
                    return SpotState.WrongSoil;
                }
            }
            foreach (Point3 crop in crops)
            {
                if (crop.HorizontalDistance(spot) < occupied && Math.Abs(crop.Y - spot.Y) <= HeightLimit * 2)
                {
                    return SpotState.Occupied;
                }
            }
            if (spot.HorizontalDistance(hand) < occupied)
            {
                return SpotState.Occupied;
            }
            return world.Knows && world.Refused(spot) ? SpotState.Refused : SpotState.Plant;
        }

        var spots = new List<PlannedSpot>();
        if (pattern.Mode == PlantingMode.FillPlot)
        {
            if (world.Knows)
            {
                FillPlot(At, Judge, Math.Clamp(pattern.MaxPlants, MinPlants, MaxPlantsLimit), spots);
            }
        }
        else
        {
            foreach ((int across, int along) in PatternSteps(pattern))
            {
                Point3 spot = At(across, along);
                SpotState state = Judge(ref spot);
                spots.Add(new PlannedSpot(spot, state));
            }
        }
        List<PlannedSpot> ordered = spots.OrderBy(s => s.Position.HorizontalDistance(hand)).ToList();
        if (context.Available is int available)
        {
            int left = Math.Max(0, available);
            for (int i = 0; i < ordered.Count; i++)
            {
                if (ordered[i].State != SpotState.Plant)
                {
                    continue;
                }
                if (left > 0)
                {
                    left--;
                }
                else
                {
                    ordered[i] = ordered[i] with { State = SpotState.Short };
                }
            }
        }
        return new PlantingPlan(hand, snapped, ordered);
    }

    private delegate SpotState JudgeSpot(ref Point3 spot);

    /// <summary>Fill Plot: from the planted spot, every lattice neighbour of a spot that is plantable or already planted, until Max Plants spots
    /// are found. A spot of other soil, without ground, too high or low, or out of reach ends the plot there and is not shown.</summary>
    private static void FillPlot(Func<int, int, Point3> at, JudgeSpot judge, int maxPlants, List<PlannedSpot> spots)
    {
        var seen = new HashSet<(int, int)> { (0, 0) };
        var queue = new Queue<(int, int)>();
        queue.Enqueue((0, 0));
        int plantable = 0;
        int visits = 0;
        while (queue.Count > 0 && plantable < maxPlants && visits < MaxFillVisits)
        {
            (int a, int b) = queue.Dequeue();
            foreach ((int da, int db) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                (int na, int nb) = (a + da, b + db);
                if (!seen.Add((na, nb)) || plantable >= maxPlants)
                {
                    continue;
                }
                visits++;
                Point3 spot = at(na, nb);
                SpotState state = judge(ref spot);
                if (state is SpotState.Plant or SpotState.Occupied or SpotState.Refused)
                {
                    spots.Add(new PlannedSpot(spot, state));
                    if (state == SpotState.Plant)
                    {
                        plantable++;
                    }
                    if (state != SpotState.Refused)
                    {
                        queue.Enqueue((na, nb));
                    }
                }
            }
        }
    }
}
