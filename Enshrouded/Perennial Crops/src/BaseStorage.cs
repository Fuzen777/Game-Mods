using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Kiln;

namespace PerennialCrops;

/// <summary>
/// Base storage, the last place seedlings come from (after the backpack and Streamlined Logistics' linked chests), for Area Planting, Auto Replant
/// and Seedling Warning's count: the crafting stock of the base a spot lies in (Kiln's <c>Bases.At</c> and <c>Bases.Storage</c>: the chests the
/// game crafts from). Only for a player who may build in that base (Kiln's <c>Bases.MayBuild</c>: the user group's base right, and the base's
/// members where a mod keeps them); the host's own player always. Server world, tick thread.
/// </summary>
public sealed partial class PerennialCropsMod
{
    private bool _baseMissingLogged;
    private bool _linkedIdsMissingLogged;

    /// <summary>The base storage containers at <paramref name="at"/> that hold <paramref name="item"/>, with their counts, when the player may use
    /// them; empty otherwise (no base there, not allowed, Kiln can't read bases).</summary>
    private List<(EntityId Chest, int Count)> BaseStockAt(EntityId player, WorldPosition at, ItemId item)
    {
        var stock = new List<(EntityId, int)>();
        try
        {
            if (!Bases.Available || !Items.Available)
            {
                if (!_baseMissingLogged)
                {
                    _baseMissingLogged = true;
                    Log.Info($"base storage can't be read here: {Capabilities.Why(Stations.ReadCapability)}");
                }
                return stock;
            }
            if (Bases.At(at) is not BaseInfo found || !MayUseBase(player, found))
            {
                return stock;
            }
            foreach (EntityId chest in Bases.Storage(found.Id))
            {
                int count = Items.Read(chest)?.Count(item) ?? 0;
                if (count > 0)
                {
                    stock.Add((chest, count));
                }
            }
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            Log.Debug($"base storage not read: {error.Message}");
        }
        return stock;
    }

    private static IEnumerable<(uint Container, int Count)> Ids(List<(EntityId Chest, int Count)> stock) => stock.ConvertAll(s => (s.Chest.Value, s.Count));

    private void LinkedIdsMissing(HashSet<uint>? linked)
    {
        if (linked == null && !_linkedIdsMissingLogged)
        {
            _linkedIdsMissingLogged = true;
            Log.Info("Streamlined Logistics doesn't name the chests it counts (older than 1.6.0): a chest both linked and in base storage is counted twice in seedling counts");
        }
    }

    private static int Total(List<(EntityId Chest, int Count)> stock)
    {
        int total = 0;
        foreach ((EntityId _, int count) in stock)
        {
            total += count;
        }
        return total;
    }

    /// <summary>The host's own player always; anyone else when Kiln says they may build in that base.</summary>
    private static bool MayUseBase(EntityId player, BaseInfo found)
    {
        if (IsLocalPlayer(player))
        {
            return true;
        }
        return Bases.MayBuildAvailable && Players.Find(player) is Player who && Bases.MayBuild(who, found).Allowed;
    }

    /// <summary>Takes up to <paramref name="wanted"/> of the item from the stock, chest by chest: each take with its count.</summary>
    private List<(Task<ItemsResult> Take, int Count)> TakeFromBase(List<(EntityId Chest, int Count)> stock, ItemId item, int wanted)
    {
        var takes = new List<(Task<ItemsResult>, int)>();
        foreach ((EntityId chest, int count) in stock)
        {
            if (wanted <= 0)
            {
                break;
            }
            int n = Math.Min(wanted, count);
            try
            {
                takes.Add((Items.Take(chest, item, n), n));
                wanted -= n;
            }
            catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
            {
                Log.Debug($"base storage: could not take from container {chest.Value}: {error.Message}");
            }
        }
        return takes;
    }
}
