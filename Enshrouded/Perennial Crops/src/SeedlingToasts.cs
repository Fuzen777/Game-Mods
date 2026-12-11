using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Kiln;

namespace PerennialCrops;

/// <summary>
/// Seedling Toasts: after Auto Replant or Area Planting used seedlings for a player, one Kiln toast says which, how many, and how many are left
/// (backpack, base storage where the seedlings were used, and the linked chests when Streamlined Logistics answers). Uses within a second of
/// each other make one toast, a line per seedling kind. Each player's own setting (Seedling Toasts). Server world, tick thread.
/// </summary>
public sealed partial class PerennialCropsMod
{
    // Uses this close together make one toast (an area harvest's replants come within a few steps), and Streamlined Logistics' count is waited
    // for at most this long (it answers within a step): the toast shows about a quarter second after the last use.
    private const long ToastGatherMilliseconds = 250;
    private const long ToastCountWaitMilliseconds = 500;

    private sealed class SeedlingUse
    {
        public SeedlingUse(ItemInfo item, WorldPosition at)
        {
            Item = item;
            At = at;
        }

        public ItemInfo Item { get; }
        public WorldPosition At { get; set; }
        public int Used => FromBag + FromChests + FromBase + Hand;
        public int FromBag { get; set; }
        public int FromChests { get; set; }
        public int FromBase { get; set; }
        public int Hand { get; set; }
        public int Left => LeftBag + LeftChests + LeftBase;
        public int LeftBag { get; set; }
        public int LeftChests { get; set; }
        public int LeftBase { get; set; }
        public List<(EntityId Chest, int Count)> BaseStock { get; set; } = new();
    }

    private sealed class SeedlingToast
    {
        public SeedlingToast(EntityId player, long since)
        {
            Player = player;
            Since = since;
        }

        public EntityId Player { get; }
        public long Since { get; set; }
        public Dictionary<uint, SeedlingUse> Uses { get; } = new Dictionary<uint, SeedlingUse>();
        public string? CountId { get; set; }
        public long CountAskedAt { get; set; }
    }

    private readonly Dictionary<EntityId, SeedlingToast> _seedlingToasts = new Dictionary<EntityId, SeedlingToast>();

    /// <summary>Notes seedlings used for a player, by where they came from (<paramref name="hand"/>: planted by hand, taken by the game); the toast
    /// goes out once a second passes without more.</summary>
    private void RecordSeedlingUse(EntityId player, ItemInfo item, WorldPosition at, int fromBag, int fromChests, int fromBase, int hand)
    {
        fromBag = Math.Max(0, fromBag);
        int used = fromBag + fromChests + fromBase + hand;
        if (used <= 0 || player.IsNone || !PlantingPrefsOf(player).SeedlingToasts)
        {
            return;
        }
        long now = Environment.TickCount64;
        if (!_seedlingToasts.TryGetValue(player, out SeedlingToast? toast) || toast.CountId != null)
        {
            toast = new SeedlingToast(player, now);
            _seedlingToasts[player] = toast;
        }
        toast.Since = now;
        if (!toast.Uses.TryGetValue(item.Id.Value, out SeedlingUse? use))
        {
            use = new SeedlingUse(item, at);
            toast.Uses[item.Id.Value] = use;
        }
        use.FromBag += fromBag;
        use.FromChests += fromChests;
        use.FromBase += fromBase;
        use.Hand += hand;
        use.At = at;
    }

    /// <summary>Each step: counts what is left for the toasts whose second has passed, asks Streamlined Logistics for the linked chests, and shows them.</summary>
    private void StepSeedlingToasts()
    {
        if (_seedlingToasts.Count == 0)
        {
            return;
        }
        long now = Environment.TickCount64;
        foreach (SeedlingToast toast in _seedlingToasts.Values.ToList())
        {
            if (toast.CountId != null)
            {
                if (now - toast.CountAskedAt > ToastCountWaitMilliseconds)
                {
                    ShowSeedlingToast(toast);
                }
                continue;
            }
            if (now - toast.Since < ToastGatherMilliseconds)
            {
                continue;
            }
            InventoryContents? bag = Items.Available ? Items.Read(toast.Player) : null;
            foreach (SeedlingUse use in toast.Uses.Values)
            {
                use.LeftBag = bag?.Count(use.Item.Id) ?? 0;
                use.BaseStock = BaseStockAt(toast.Player, use.At, use.Item.Id);
                use.LeftBase = Total(use.BaseStock);
            }
            string id = Guid.NewGuid().ToString("N");
            string items = string.Join(",", toast.Uses.Keys.Select(k => k.ToString(CultureInfo.InvariantCulture)));
            if (Mods.Send(LogisticsId, CountItemMethod, string.Create(CultureInfo.InvariantCulture, $"{id};{items};{toast.Player.Value}")))
            {
                toast.CountId = id;
                toast.CountAskedAt = now;
                continue;
            }
            ShowSeedlingToast(toast);
        }
    }

    /// <summary>Streamlined Logistics' linked chest counts for a toast: added to what is left. False when the answer isn't a toast's.</summary>
    private bool ToastCountAnswered(string id, string counts, string? chests)
    {
        SeedlingToast? toast = _seedlingToasts.Values.FirstOrDefault(t => t.CountId == id);
        if (toast == null)
        {
            return false;
        }
        string[] parts = counts.Split(',');
        HashSet<uint>? linked = SeedlingCount.ParseIds(chests);
        LinkedIdsMissing(linked);
        int i = 0;
        foreach (SeedlingUse use in toast.Uses.Values)
        {
            if (i < parts.Length && int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int inChests))
            {
                use.LeftChests = inChests;
                // A base storage chest the linked chests counted too is counted once, with them.
                use.LeftBase = SeedlingCount.Outside(Ids(use.BaseStock), linked);
            }
            i++;
        }
        ShowSeedlingToast(toast);
        return true;
    }

    private void ShowSeedlingToast(SeedlingToast toast)
    {
        _seedlingToasts.Remove(toast.Player);
        string text = string.Join("\n", toast.Uses.Values.Select(u => $"{u.Item.DisplayName ?? u.Item.Name}: {u.Used} Used, {u.Left} Left"));
        foreach (SeedlingUse use in toast.Uses.Values.Where(_ => _harvest?.Value.DebugMode == true))
        {
            // Debug Mode: found before = left after + used (a seedling given back after a failed spawn is back in the backpack and not counted as used).
            Log.Info($"seedling toast for player {toast.Player.Value}: \"{use.Item.DisplayName ?? use.Item.Name}: {use.Used} Used, {use.Left} Left\"; " +
                     $"used {use.FromBag} backpack + {use.FromChests} linked chests + {use.FromBase} base storage + {use.Hand} planted by hand; " +
                     $"left after {use.LeftBag} backpack + {use.LeftChests} linked chests + {use.LeftBase} base storage; " +
                     $"found before {use.LeftBag + use.FromBag + use.Hand} backpack, {use.LeftChests + use.FromChests} linked chests, {use.LeftBase + use.FromBase} base storage");
        }
        try
        {
            NoticeResult shown = Notices.Show(toast.Player, text, ToastKind.Info, 4);
            if (!shown.Ok)
            {
                Log.Debug($"seedling toast for player {toast.Player.Value} not shown: {shown.Reason}");
            }
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            Log.Debug($"seedling toast not shown: {error.Message}");
        }
    }
}
