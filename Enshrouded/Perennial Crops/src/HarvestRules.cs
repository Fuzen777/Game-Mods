using System;
using System.Collections.Generic;

namespace PerennialCrops;

/// <summary>
/// Which crops area harvest takes when a player harvests one by hand. No Kiln types, so the tests run without the game.
/// </summary>
public static class HarvestRules
{
    public const double MinAreaMeters = 1.0;
    public const double MaxAreaMeters = 100.0;
    public const double DefaultAreaMeters = 30.0;

    /// <summary>
    /// A crop around the harvested one is taken when it is perennial (a ripe stage this mod changed, or one of the game's perennials) and, unless
    /// Harvest Any Crop is on, of the same kind: the same ripe stage template.
    /// </summary>
    public static bool Takes(string? harvested, string? candidate, IReadOnlySet<string> perennialStages, bool anyCrop)
    {
        if (string.IsNullOrEmpty(harvested) || string.IsNullOrEmpty(candidate) || !perennialStages.Contains(candidate))
        {
            return false;
        }
        return anyCrop || string.Equals(harvested, candidate, StringComparison.Ordinal);
    }

    /// <summary>
    /// A planted plant harvested with a hit (tree, bush, Aloe, cactus) around the one a player harvested is hit too when its ripe stage is one area
    /// harvest hits, it is not a tree or Fell Trees is on, and, unless Harvest Any Crop is on, it is of the same kind (the same ripe stage template).
    /// <paramref name="hitStages"/>: ripe stage template name to true for a tree.
    /// </summary>
    public static bool TakesHit(string? harvested, string? candidate, IReadOnlyDictionary<string, bool> hitStages, bool anyCrop, bool fellTrees)
    {
        if (string.IsNullOrEmpty(harvested) || string.IsNullOrEmpty(candidate) || !hitStages.TryGetValue(candidate, out bool tree) || tree && !fellTrees)
        {
            return false;
        }
        return anyCrop || string.Equals(harvested, candidate, StringComparison.Ordinal);
    }

    /// <summary>How long a looted wild plant is removed after the game accepted its loot, when its empty state can't be read (ms).</summary>
    public const long WildRemoveAfterAcceptMs = 1_500;

    /// <summary>How long Kiln's "can't tell" is asked again before a looted plant is left alone (ms): Kiln reads the crops in a pass of its own,
    /// so an entity looted before that pass saw it answers unknown for a moment.</summary>
    public const long WildUnknownGiveUpMs = 5_000;

    /// <summary>How long a looted wild plant is watched for its produce to leave before it is left alone (a loot the game never carried out).</summary>
    public const long WildWatchGiveUpMs = 10_000;

    /// <summary>
    /// One step of watching a plant of a ripe stage this mod made perennial, after something looted it (a hand loot, another mod's injected loot,
    /// an auto loot): <paramref name="planted"/> is Kiln's answer now (null: can't tell), <paramref name="empty"/> whether its produce has left,
    /// <paramref name="sinceAcceptedMs"/> the time since the game accepted a loot of it (null: no answer seen). <paramref name="removePlanted"/>
    /// (1.7.1, Mode Replant or Off when it was looted): a planted one is removed like a wild one, as the game's DestroyOnLoot does with a one-shot crop.
    /// </summary>
    public static WildDecision DecideWild(bool gone, bool? planted, bool empty, long sinceWatchMs, long? sinceAcceptedMs, bool removePlanted = false)
    {
        if (gone)
        {
            return WildDecision.Gone;
        }
        if (planted == true && !removePlanted)
        {
            return WildDecision.Planted;
        }
        if (planted == null)
        {
            return sinceWatchMs >= WildUnknownGiveUpMs ? WildDecision.Unknown : WildDecision.Wait;
        }
        if (empty || sinceAcceptedMs >= WildRemoveAfterAcceptMs)
        {
            return WildDecision.Remove;
        }
        return sinceWatchMs >= WildWatchGiveUpMs ? WildDecision.NotLooted : WildDecision.Wait;
    }

    /// <summary>A watched ripe stage was emptied by something the mod didn't see (1.7.3): seen with produce at the last read, empty now. A stage
    /// first read empty (regrowing since before the watch, or a world switched from Regrow) is left alone.</summary>
    public static bool EmptiedUnseen(bool wasFull, bool emptyNow)
    {
        return wasFull && emptyNow;
    }

    /// <summary>Whether area harvest may take (or start from) a crop: anything but a plant Kiln says is wild. Without Kiln's crop answers (null)
    /// it keeps the 1.2.0 behaviour and takes it.</summary>
    public static bool AreaTakes(bool? planted)
    {
        return planted != false;
    }

    /// <summary>The area setting as used: 1 to 100 m, the default when it isn't a number.</summary>
    public static double AreaMeters(double configured)
    {
        return double.IsFinite(configured) ? Math.Clamp(configured, MinAreaMeters, MaxAreaMeters) : DefaultAreaMeters;
    }

    /// <summary>Inside the square of side <paramref name="sideMeters"/> centred on the harvested crop, any height (crops on terraces count).</summary>
    public static bool InSquare(double centerX, double centerZ, double x, double z, double sideMeters)
    {
        double half = sideMeters / 2.0;
        return Math.Abs(x - centerX) <= half && Math.Abs(z - centerZ) <= half;
    }
}

/// <summary>What to do with a watched plant this step (see <see cref="HarvestRules.DecideWild"/>).</summary>
public enum WildDecision
{
    /// <summary>Ask again next step.</summary>
    Wait,
    /// <summary>Wild and looted (or planted and looted outside Regrow mode): remove it, as the game's DestroyOnLoot did.</summary>
    Remove,
    /// <summary>A planted crop: it refills; stop watching.</summary>
    Planted,
    /// <summary>Kiln still can't tell after a while: leave it alone.</summary>
    Unknown,
    /// <summary>Wild, but its produce never left: the loot didn't happen; leave it alone.</summary>
    NotLooted,
    /// <summary>The entity is gone already.</summary>
    Gone,
}
