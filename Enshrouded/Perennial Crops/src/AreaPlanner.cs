using System;
using System.Collections.Generic;
using System.Linq;

namespace PerennialCrops;

// Area Planting's spots, without Kiln: the pattern around a planted seedling (grid, row or the connected plot), on the world's voxel grid or
// snapped to the rows of a crop nearby, and each spot judged through what the world can tell (ground height and soil, crops already there,
// the game's own placement check). The mod gives it the world on the server's tick thread, or nothing on a joined player's game (the preview
// then shows the pattern without judging it). The planner tests run it on a made-up world.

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
    /// <summary>Plantable, but beyond Max Plants (Fill Plot).</summary>
    Capped,
    /// <summary>The world couldn't answer yet (its ground query is busy this step): asked again.</summary>
    Pending,
    /// <summary>A planted crop is already there.</summary>
    Occupied,
    /// <summary>No ground under it.</summary>
    NoGround,
    /// <summary>Its ground is more than a metre above or below the planted spot.</summary>
    TooSteep,
    /// <summary>Not the planted spot's soil (Same Soil Only), or a soil the seedling doesn't take.</summary>
    WrongSoil,
    /// <summary>Farther from the planted spot than any pattern goes.</summary>
    OutOfReach,
    /// <summary>The game refuses building there (a no-build zone, outside the playable area).</summary>
    Refused,
}

public readonly record struct Point3(double X, double Y, double Z)
{
    public double HorizontalDistance(Point3 other) => Math.Sqrt((X - other.X) * (X - other.X) + (Z - other.Z) * (Z - other.Z));
}

/// <summary>The surface under a spot: its height and its voxel material.</summary>
public readonly record struct GroundHit(double Y, uint Material);

/// <summary>A ground question's answer: <see cref="Known"/> with a <see cref="Hit"/> (or none: no ground), or not known yet (ask again).</summary>
public readonly record struct GroundProbe(bool Known, GroundHit? Hit)
{
    public static readonly GroundProbe Unknown = new(false, null);

    public static GroundProbe Of(GroundHit? hit) => new(true, hit);
}

/// <summary>What the world can tell the planner about spots. <see cref="Knows"/> false: nothing (a joined player's game).</summary>
public interface IPlantingWorld
{
    bool Knows { get; }

    /// <summary>The surface under (x, z), looking down from <paramref name="fromY"/> for at most <paramref name="depth"/> metres.</summary>
    GroundProbe Ground(double x, double z, double fromY, double depth);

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

    public GroundProbe Ground(double x, double z, double fromY, double depth) => GroundProbe.Of(null);

    public IReadOnlyList<Point3> CropsNear(Point3 center, double radius) => Array.Empty<Point3>();

    public bool Refused(Point3 spot) => false;
}

/// <summary>One player's Area Planting choices, as the planner uses them (spacing already picked for crop or tree).</summary>
public sealed record PlantingPattern(PlantingMode Mode, int GridWidth, int GridLength, int RowLength, int MaxPlants, double Spacing, bool SameSoilOnly,
    bool SnapToRows)
{
    /// <summary>Grid and Row keep only the spots reached from the planted spot without crossing other terrain (other soil, no ground, a drop):
    /// the field aimed at, not one beyond rock. The first spot of other terrain on each side still shows, so the edge is visible.</summary>
    public bool StopAtOtherTerrain { get; init; }

    /// <summary>Spots as close to crops as the spacing allows (down to 0.5 m), closer than the game lets a seedling be placed by hand; the server
    /// plants such a seedling itself when the game refuses it. Off: the game's clearance (<see cref="AreaPlanner.CropClearance"/>).</summary>
    public bool AllowCloserThanVanilla { get; init; }

    /// <summary>The room the seedling itself needs around it (its placement blocker's reach, <see cref="PlantingFootprint"/>), 0 when not known.
    /// Without Allow Closer Than Vanilla, spacing and clearance are at least this (1.7.2).</summary>
    public double Footprint { get; init; }

    /// <summary>Natural Planting (1.7.4): each spot but the planted one moves off the lattice by up to <see cref="AreaPlanner.NaturalShare"/> of
    /// the spacing, the same way for the same lattice point on every game (<see cref="AreaPlanner.NaturalOffset"/>).</summary>
    public bool NaturalPlanting { get; init; }
}

/// <summary>What the planner needs to know besides the pattern: where the player looks, the soils the seedling takes, how many seedlings they have
/// (<see cref="Available"/>, the one in hand included: it goes to the planted spot unless a crop is already there).</summary>
public sealed record PlantingContext(double HeadingDegrees, uint? HandMaterial, IReadOnlyCollection<uint>? AllowedSoil, int? Available)
{
    /// <summary>No spot farther than this from the planted spot.</summary>
    public double MaxDistance { get; init; } = AreaPlanner.MaxDistanceFromHand;

    /// <summary>The game's own snapping (its Use Snapping toggle) is on: the pattern stands on voxel centres and Snap To Rows applies. Off: the
    /// pattern runs from the exact planted spot, so the player can place it freely.</summary>
    public bool GridSnapping { get; init; } = true;
}

public sealed record PlannedSpot(Point3 Position, SpotState State);

/// <summary>The planted spot (on the voxel grid, or moved onto a nearby crop's rows when <see cref="Snapped"/>) and every other spot of the
/// pattern, nearest first. <see cref="Pending"/>: the world didn't answer for some spots yet; plan again next step. <see cref="Crops"/> are the
/// crops the planner saw around, which the player's game snaps to between two plans.</summary>
public sealed record PlantingPlan(Point3 Hand, bool Snapped, IReadOnlyList<PlannedSpot> Spots, bool Pending, double Spacing, IReadOnlyList<Point3> Crops,
    IReadOnlyDictionary<uint, int> Soils)
{
    /// <summary>A planted crop already stands on the planted spot: the game refuses a seedling there, and the pattern is planted around it.</summary>
    public bool HandOccupied { get; init; }

    /// <summary>How the planted spot itself judges (ground, soil, a crop there, the game's no-build checks), for a seedling the server plants
    /// there itself: the game refuses one placed through the snapped building cursor (1.5.2).</summary>
    public SpotState HandState { get; init; } = SpotState.Plant;

    public IEnumerable<PlannedSpot> ToPlant => Spots.Where(s => s.State == SpotState.Plant);
}

public static class AreaPlanner
{
    public const int MinSide = 1;
    public const int MaxSide = 50;
    public const int DefaultSide = 3;
    public const int MinRow = 1;
    public const int MaxRow = 50;
    public const int DefaultRow = 5;
    public const int MinPlants = 1;
    public const int MaxPlantsLimit = 500;
    public const int DefaultMaxPlants = 25;
    /// <summary>The game refuses a seedling closer than this to a planted crop ("Not enough free space": a ripe crop's collision sphere is about
    /// 0.5 m, a seedling's 0.25 m), so no spot is planted closer, and spacing starts there (1.5.5), unless Allow Closer Than Vanilla (1.5.6).</summary>
    public const double CropClearance = 0.75;
    /// <summary>The smallest spacing, with Allow Closer Than Vanilla; without it spacing starts at <see cref="CropClearance"/>.</summary>
    public const double MinSpacing = 0.5;
    public const double MaxSpacing = 10.0;
    public const double SpacingStep = 0.25;
    public const double DefaultCropSpacing = 1.0;
    public const double DefaultTreeSpacing = 4.0;
    /// <summary>The slope check (1.7.2): the ground is probed this far east and north of a spot, and the spot is too steep when either probe
    /// rises or falls more than <see cref="SlopeRise"/> (about 36 degrees). The seedlings' data names no slope limit in numbers (floorAngle "Wide",
    /// and a deprecated maxTiltAngle of 20).</summary>
    public const double SlopeProbe = 0.22;
    public const double SlopeRise = 0.16;
    /// <summary>Natural Planting moves a spot by at most this share of the spacing (1.7.4).</summary>
    public const double NaturalShare = 0.2;
    /// <summary>The seedlings' own limit (minVerticalRelativeHeight -1, maxVerticalRelativeHeight 1).</summary>
    public const double HeightLimit = 1.0;
    /// <summary>No spot farther than this from the planted spot (the crops are spawned, so the game's 8 m reach from the player doesn't apply).</summary>
    public const double MaxDistanceFromHand = 64.0;
    /// <summary>How far above the planted spot the ground is looked for, and how deep below it.</summary>
    public const double GroundAbove = 1.5;
    public const double GroundDepth = GroundAbove + HeightLimit + 0.5;
    /// <summary>Snap To Rows looks for a crop within this many spacings of the aimed spot.</summary>
    public const double SnapReach = 1.5;
    /// <summary>The game's voxels: a seedling placed with the game's snapping stands at a voxel's centre.</summary>
    public const double VoxelSize = 0.5;
    // Fill Plot looks at no more lattice points than this, and shows no more spots beyond Max Plants than this.
    private const int MaxFillVisits = 4000;
    private const int MaxCappedShown = 200;

    /// <summary>True for an item that plants a crop: its name holds "Seedling" (every seedling item of the game does).</summary>
    public static bool IsSeedling(string? itemName) => itemName != null && itemName.Contains("Seedling", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for a tree sapling: a seedling whose name holds Tree, Pine or Palm (T1_Seedling_Greenhillzone_Tree_01, T5_Seedling_Pine,
    /// T6_Seedling_Coconut_Palm). The item names are the most reliable mark: the game files every sapling under a seedling item named so.</summary>
    public static bool IsTree(string? itemName) => itemName != null
        && (itemName.Contains("Tree", StringComparison.OrdinalIgnoreCase) || itemName.Contains("Pine", StringComparison.OrdinalIgnoreCase)
            || itemName.Contains("Palm", StringComparison.OrdinalIgnoreCase));

    public static double ClampSpacing(double meters) =>
        double.IsFinite(meters) ? Math.Clamp(Math.Round(meters / SpacingStep) * SpacingStep, MinSpacing, MaxSpacing) : DefaultCropSpacing;

    /// <summary>A spot closer than this to a planted crop is taken: the game's own clearance, whatever the spacing; with Allow Closer Than
    /// Vanilla, three quarters of the spacing (at most the game's clearance), so crops can stand as close as the spacing.
    /// Without it, the seedling's own footprint when larger (1.7.2): the game refuses it that close to a crop.</summary>
    public static double OccupiedRadius(double spacing, bool allowCloser = false, double footprint = 0) =>
        allowCloser ? Math.Min(CropClearance, spacing * 0.75) : Math.Max(CropClearance, Footprint(footprint));

    /// <summary>The spacing the pattern uses: the setting, at least <see cref="CropClearance"/> and the seedling's footprint unless closer than
    /// vanilla is allowed (then the setting as is).</summary>
    public static double EffectiveSpacing(double meters, bool allowCloser, double footprint = 0) =>
        allowCloser ? ClampSpacing(meters) : Math.Max(Math.Max(ClampSpacing(meters), CropClearance), Footprint(footprint));

    private static double Footprint(double footprint) => double.IsFinite(footprint) ? Math.Clamp(footprint, 0, MaxSpacing) : 0;

    /// <summary>How far Natural Planting may move a spot: <see cref="NaturalShare"/> of the spacing, less where two neighbours moved toward each
    /// other could come closer than <paramref name="minimumDistance"/> (the clearance, or the seedling's footprint); 0 when the spacing is at it.</summary>
    public static double NaturalOffsetLimit(double spacing, double minimumDistance) =>
        Math.Max(0, Math.Min(NaturalShare * spacing, (spacing - minimumDistance) / 2));

    /// <summary>Natural Planting's offset for a lattice point (x and z), uniform in a disc of radius <paramref name="limit"/>. Drawn from a hash
    /// of the point rounded to the centimetre, with no random state, so the player's preview and the server's planting move the same spots the
    /// same way, and the preview holds still while the aim stays on one voxel.</summary>
    public static (double X, double Z) NaturalOffset(Point3 lattice, double limit)
    {
        if (!(limit > 0))
        {
            return (0, 0);
        }
        ulong hash = Mix((ulong)(long)Math.Round(lattice.X * 100) * 0x9E3779B97F4A7C15UL ^ Mix((ulong)(long)Math.Round(lattice.Z * 100) + 0x632BE59BD9B4E019UL));
        double u1 = (hash >> 11) * (1.0 / (1UL << 53));
        double u2 = (Mix(hash) >> 11) * (1.0 / (1UL << 53));
        double radius = limit * Math.Sqrt(u1);
        double angle = 2 * Math.PI * u2;
        return (radius * Math.Cos(angle), radius * Math.Sin(angle));
    }

    // SplitMix64's finaliser: the same bits on every machine (string.GetHashCode is seeded per process).
    private static ulong Mix(ulong value)
    {
        value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
        value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
        return value ^ (value >> 31);
    }

    /// <summary>The centre of the voxel column a point stands in (x and z; y kept).</summary>
    public static Point3 VoxelCentre(Point3 p) =>
        new Point3((Math.Floor(p.X / VoxelSize) + 0.5) * VoxelSize, p.Y, (Math.Floor(p.Z / VoxelSize) + 0.5) * VoxelSize);

    /// <summary>The look direction snapped to the nearest of the four compass directions, as a unit step along the world's axes (x east, z north).</summary>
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

    /// <summary>The spots around a seedling planted (or aimed) at <paramref name="aim"/>, judged through <paramref name="world"/>, nearest first.
    /// The lattice runs along the world's axes through the planted spot: on a crop's rows with Snap To Rows, else through the centre of the voxel
    /// it stands on, so every spot is sampled at a voxel's centre.</summary>
    public static PlantingPlan Plan(Point3 aim, PlantingPattern pattern, PlantingContext context, IPlantingWorld world)
    {
        double spacing = EffectiveSpacing(pattern.Spacing, pattern.AllowCloserThanVanilla, pattern.Footprint);
        double extent = spacing * (Math.Max(Math.Max(pattern.GridWidth, pattern.GridLength), pattern.RowLength) + 2);
        if (pattern.Mode == PlantingMode.FillPlot)
        {
            extent = context.MaxDistance;
        }
        IReadOnlyList<Point3> crops = world.Knows ? world.CropsNear(aim, Math.Min(extent + spacing * 2, 64.0)) : Array.Empty<Point3>();
        bool snapped = false;
        Point3 hand = pattern.SnapToRows && context.GridSnapping ? Snap(aim, crops, spacing, out snapped) : aim;
        if (!snapped && context.GridSnapping)
        {
            hand = VoxelCentre(hand);
        }
        uint? handMaterial = context.HandMaterial;
        bool pending = false;
        var soils = new Dictionary<uint, int>();
        if (world.Knows)
        {
            GroundProbe handGround = world.Ground(hand.X, hand.Z, hand.Y + GroundAbove, GroundDepth);
            if (!handGround.Known)
            {
                pending = true;
            }
            else if (handGround.Hit is GroundHit g)
            {
                hand = hand with { Y = g.Y };
                handMaterial ??= g.Material;
            }
        }
        (int fx, int fz) = Forward(context.HeadingDegrees);
        (int rx, int rz) = (fz, -fx);
        double occupied = OccupiedRadius(spacing, pattern.AllowCloserThanVanilla, pattern.Footprint);

        double natural = pattern.NaturalPlanting ? NaturalOffsetLimit(spacing, occupied) : 0;

        // A lattice point, moved by Natural Planting before it is judged, so every check runs on the spot that gets planted.
        Point3 At(int across, int along)
        {
            var lattice = new Point3(hand.X + (rx * across + fx * along) * spacing, hand.Y, hand.Z + (rz * across + fz * along) * spacing);
            if (natural <= 0)
            {
                return lattice;
            }
            (double dx, double dz) = NaturalOffset(lattice, natural);
            return lattice with { X = lattice.X + dx, Z = lattice.Z + dz };
        }

        SpotState Judge(ref Point3 spot) => JudgeAt(ref spot, false);

        SpotState JudgeAt(ref Point3 spot, bool isHand)
        {
            if (!isHand && spot.HorizontalDistance(hand) > context.MaxDistance)
            {
                return SpotState.OutOfReach;
            }
            if (world.Knows)
            {
                GroundProbe probe = world.Ground(spot.X, spot.Z, hand.Y + GroundAbove, GroundDepth);
                if (!probe.Known)
                {
                    pending = true;
                    return SpotState.Pending;
                }
                if (probe.Hit is not GroundHit g)
                {
                    return SpotState.NoGround;
                }
                if (!isHand)
                {
                    soils[g.Material] = soils.TryGetValue(g.Material, out int seen) ? seen + 1 : 1;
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
            if (!isHand && spot.HorizontalDistance(hand) < occupied)
            {
                return SpotState.Occupied;
            }
            if (world.Knows && !isHand)
            {
                // The slope check (1.7.2): crops are spawned, so the game never checks the ground's steepness at these spots. Last, after the
                // checks that need no ray, so a spot already left costs no probe.
                SpotState slope = Slope(spot);
                if (slope != SpotState.Plant)
                {
                    return slope;
                }
            }
            return world.Knows && world.Refused(spot) ? SpotState.Refused : SpotState.Plant;
        }

        // The ground a little east and north of a spot that found ground: too steep when either rises or falls more than SlopeRise, or has no
        // ground (an edge). Not known yet: pending, asked again next step like the spot itself (the probes go through the same ray budget).
        SpotState Slope(Point3 spot)
        {
            foreach ((double dx, double dz) in new[] { (SlopeProbe, 0.0), (0.0, SlopeProbe) })
            {
                GroundProbe probe = world.Ground(spot.X + dx, spot.Z + dz, hand.Y + GroundAbove, GroundDepth);
                if (!probe.Known)
                {
                    pending = true;
                    return SpotState.Pending;
                }
                if (probe.Hit is not GroundHit g || Math.Abs(g.Y - spot.Y) > SlopeRise)
                {
                    return SpotState.TooSteep;
                }
            }
            return SpotState.Plant;
        }

        Point3 handSpot = hand;
        SpotState handState = JudgeAt(ref handSpot, true);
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
            var judged = new Dictionary<(int, int), PlannedSpot>();
            foreach ((int across, int along) in PatternSteps(pattern))
            {
                Point3 spot = At(across, along);
                SpotState state = Judge(ref spot);
                judged[(across, along)] = new PlannedSpot(spot, state);
            }
            spots.AddRange(pattern.StopAtOtherTerrain ? Reached(judged) : judged.Values);
        }
        List<PlannedSpot> ordered = spots.OrderBy(s => s.Position.HorizontalDistance(hand)).ToList();
        if (pattern.Mode == PlantingMode.FillPlot)
        {
            // Max Plants: the nearest plantable spots of the whole plot; the rest show as capped.
            int cap = Math.Clamp(pattern.MaxPlants, MinPlants, MaxPlantsLimit);
            for (int i = 0; i < ordered.Count; i++)
            {
                if (ordered[i].State == SpotState.Plant && cap-- <= 0)
                {
                    ordered[i] = ordered[i] with { State = SpotState.Capped };
                }
            }
        }
        bool handOccupied = crops.Any(c => c.HorizontalDistance(hand) < occupied && Math.Abs(c.Y - hand.Y) <= HeightLimit * 2);
        if (context.Available is int available)
        {
            // The seedling in hand goes to the planted spot, unless a crop is already there.
            int left = Math.Max(0, handOccupied ? available : available - 1);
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
        return new PlantingPlan(hand, snapped, ordered, pending, spacing, crops, soils) { HandOccupied = handOccupied, HandState = handState };
    }

    private delegate SpotState JudgeSpot(ref Point3 spot);

    /// <summary>Other terrain: the ground changes there (Stop at Other Terrain does not cross it).</summary>
    public static bool IsOtherTerrain(SpotState state) =>
        state is SpotState.NoGround or SpotState.TooSteep or SpotState.WrongSoil or SpotState.OutOfReach;

    /// <summary>The spots of a grid or a row reached from the planted spot (0, 0) through lattice neighbours that are not other terrain, plus the
    /// first spot of other terrain met on each side (shown as blocked). A spot not answered yet (pending) is crossed.</summary>
    private static IEnumerable<PlannedSpot> Reached(Dictionary<(int, int), PlannedSpot> judged)
    {
        var seen = new HashSet<(int, int)> { (0, 0) };
        var queue = new Queue<(int, int)>();
        queue.Enqueue((0, 0));
        var kept = new List<PlannedSpot>();
        while (queue.Count > 0)
        {
            (int a, int b) = queue.Dequeue();
            foreach ((int da, int db) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                (int, int) next = (a + da, b + db);
                if (!judged.TryGetValue(next, out PlannedSpot? spot) || !seen.Add(next))
                {
                    continue;
                }
                kept.Add(spot);
                if (!IsOtherTerrain(spot.State))
                {
                    queue.Enqueue(next);
                }
            }
        }
        return kept;
    }

    /// <summary>Fill Plot: from the planted spot, every lattice neighbour of a spot that is plantable or already planted: the whole connected plot,
    /// with up to <see cref="MaxCappedShown"/> plantable spots beyond Max Plants (shown as capped). A spot of other soil, without ground, too high
    /// or low, or too far ends the plot there and is not shown; a spot the world couldn't answer for yet is shown as pending and not followed.</summary>
    private static void FillPlot(Func<int, int, Point3> at, JudgeSpot judge, int maxPlants, List<PlannedSpot> spots)
    {
        var seen = new HashSet<(int, int)> { (0, 0) };
        var queue = new Queue<(int, int)>();
        queue.Enqueue((0, 0));
        int plantable = 0;
        int visits = 0;
        while (queue.Count > 0 && plantable < maxPlants + MaxCappedShown && visits < MaxFillVisits)
        {
            (int a, int b) = queue.Dequeue();
            foreach ((int da, int db) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                (int na, int nb) = (a + da, b + db);
                if (!seen.Add((na, nb)))
                {
                    continue;
                }
                visits++;
                Point3 spot = at(na, nb);
                SpotState state = judge(ref spot);
                if (state is SpotState.Plant or SpotState.Occupied or SpotState.Refused or SpotState.Pending)
                {
                    spots.Add(new PlannedSpot(spot, state));
                    if (state == SpotState.Plant)
                    {
                        plantable++;
                    }
                    if (state is SpotState.Plant or SpotState.Occupied)
                    {
                        queue.Enqueue((na, nb));
                    }
                }
            }
        }
    }
}

/// <summary>Seedling counts across sources. Streamlined Logistics' count-item answer names the linked chests it counted (since its 1.6.0); a
/// chest that is also in the base's storage is then counted once, with the linked chests.</summary>
public static class SeedlingCount
{
    /// <summary>The container ids of count-item's third part ("1252,1300"); null when there is none (an older Streamlined Logistics).</summary>
    public static HashSet<uint>? ParseIds(string? part)
    {
        if (part == null)
        {
            return null;
        }
        var ids = new HashSet<uint>();
        foreach (string id in part.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (uint.TryParse(id, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out uint value))
            {
                ids.Add(value);
            }
        }
        return ids;
    }

    /// <summary>The base storage count without the containers the linked chests already counted (all of it when <paramref name="linked"/> is null).</summary>
    public static int Outside(IEnumerable<(uint Container, int Count)> stock, IReadOnlySet<uint>? linked) =>
        stock.Where(s => linked == null || !linked.Contains(s.Container)).Sum(s => s.Count);
}