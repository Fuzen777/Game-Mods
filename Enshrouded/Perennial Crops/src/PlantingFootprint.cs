using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace PerennialCrops;

// The room a seedling needs around it, from its item's game data (1.7.2), without Kiln: the planner tests read the same shapes.
//
// Every seedling item of game build 26430625 carries, in equipment.placementColliders[*].dataArray[*], one sphere flagged PlacementBlocker
// (0.75 m for most crops, 0.6 m beets and brown mushrooms, 1 m berry and hazelnut bushes, wheat, sugar cane, rooibos and tentacle seed, 1.5 to
// 2 m for trees, cactus and yucca, centred on the root or 0.3 to 1 m above it) and a Combat and Interaction capsule (0.25 to 0.85 m). The
// game's clearance between crops, 0.75 m (seen in game, 1.5.5), is the common blocker's radius, so the footprint is the blocker's horizontal
// reach: its radius plus its offset's horizontal length. Bamboo has no blocker: its other colliders count instead.

/// <summary>One collider of a seedling's placement colliders: how far it reaches from the root horizontally, and whether it is the game's
/// placement blocker (<see cref="FlagsKnown"/> false: its flags could not be read).</summary>
public readonly record struct ColliderReach(double Reach, bool Blocker, bool FlagsKnown);

public static class PlantingFootprint
{
    public const string BlockerFlag = "PlacementBlocker";

    /// <summary>The colliders found anywhere in <paramref name="colliders"/> (the item's <c>equipment.placementColliders</c> as Kiln's game data or
    /// the offline dump gives it): each object with a <c>shape</c>. A sphere's shape is its radius (a bare number in Kiln's data, <c>{radius}</c> in
    /// the dump), a capsule's <c>{radius, length}</c>, a box's <c>{halfSize}</c>.</summary>
    public static List<ColliderReach> Read(JsonNode? colliders)
    {
        var found = new List<ColliderReach>();
        Visit(colliders, found, 0);
        return found;
    }

    /// <summary>The seedling's footprint in metres: the farthest reach of its placement blockers (of every collider when it has none), rounded up
    /// to the spacing step; 0 when there is no collider.</summary>
    public static double Of(IReadOnlyCollection<ColliderReach> colliders)
    {
        if (colliders.Count == 0)
        {
            return 0;
        }
        List<ColliderReach> blockers = colliders.Where(c => c.Blocker).ToList();
        double reach = (blockers.Count > 0 ? blockers : colliders).Max(c => c.Reach);
        return Round(reach);
    }

    /// <summary>A reach rounded up to the spacing step (0.25 m), at most the largest spacing; 0 for none.</summary>
    public static double Round(double reach) =>
        !double.IsFinite(reach) || reach <= 0 ? 0
            : Math.Min(Math.Ceiling(reach / AreaPlanner.SpacingStep - 1e-6) * AreaPlanner.SpacingStep, AreaPlanner.MaxSpacing);

    /// <summary>The footprint of a placement box (Kiln's <c>PlacementCheck.BoundsMin/Max</c>, the item's placementAABB): half its larger horizontal
    /// side. Every seedling's box is empty (all zeros) in build 26430625, which gives 0.</summary>
    public static double OfBounds(double minX, double minZ, double maxX, double maxZ) =>
        Round(Math.Max(Math.Abs(maxX - minX), Math.Abs(maxZ - minZ)) / 2);

    private static void Visit(JsonNode? node, List<ColliderReach> found, int depth)
    {
        node = Unwrap(node);
        if (node == null || depth > 12)
        {
            return;
        }
        if (node is JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                Visit(item, found, depth + 1);
            }
            return;
        }
        if (node is not JsonObject obj)
        {
            return;
        }
        if (obj.ContainsKey("shape"))
        {
            if (Collider(obj) is ColliderReach collider)
            {
                found.Add(collider);
            }
            return;
        }
        foreach (KeyValuePair<string, JsonNode?> member in obj)
        {
            Visit(member.Value, found, depth + 1);
        }
    }

    private static ColliderReach? Collider(JsonObject obj)
    {
        if (Unwrap(obj["enabled"]) is JsonValue enabled && enabled.TryGetValue(out bool on) && !on)
        {
            return null;
        }
        JsonNode? shape = Unwrap(obj["shape"]);
        double? radius = Number(shape);
        if (radius == null && shape is JsonObject parts)
        {
            radius = Number(parts["radius"]);
            if (radius == null && Unwrap(parts["halfSize"]) is JsonObject half)
            {
                radius = Math.Max(Math.Abs(Number(half["x"]) ?? 0), Math.Abs(Number(half["z"]) ?? 0));
            }
        }
        if (radius is not double r || !double.IsFinite(r) || r < 0)
        {
            return null;
        }
        double offset = 0;
        if (Unwrap(obj["offset"]) is JsonObject o)
        {
            double x = Number(o["x"]) ?? 0;
            double z = Number(o["z"]) ?? 0;
            offset = Math.Sqrt(x * x + z * z);
        }
        (bool blocker, bool known) = Flags(Unwrap(obj["flags"]));
        return new ColliderReach(r + offset, blocker, known);
    }

    // isA as a list of names ({"isA": ["PlacementBlocker"]}), or the flags as one string of names.
    private static (bool Blocker, bool Known) Flags(JsonNode? flags)
    {
        JsonNode? isA = flags is JsonObject f ? Unwrap(f["isA"]) : flags;
        if (isA is JsonArray names)
        {
            return (names.Any(n => Unwrap(n) is JsonValue v && v.TryGetValue(out string? s) && s == BlockerFlag), true);
        }
        if (isA is JsonValue text && text.TryGetValue(out string? all))
        {
            return (all.Contains(BlockerFlag, StringComparison.Ordinal), true);
        }
        return (false, false);
    }

    // Kiln's GetJson wraps a node as {path, type, value, ...}; the dump wraps a variant as {"$type", value}.
    private static JsonNode? Unwrap(JsonNode? node)
    {
        for (int i = 0; i < 4 && node is JsonObject obj && obj.ContainsKey("value")
                        && (obj.ContainsKey("$type") || obj.ContainsKey("type") || obj.ContainsKey("path")); i++)
        {
            node = obj["value"];
        }
        return node;
    }

    private static double? Number(JsonNode? node) =>
        Unwrap(node) is JsonValue value && value.TryGetValue(out double number) ? number : null;
}
