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
    private const long ToastGatherMilliseconds = 1_000;
    private const long ToastCountWaitMilliseconds = 1_000;

    private sealed class SeedlingUse
    {
        public SeedlingUse(ItemInfo item, WorldPosition at)
        {
            Item = item;
            At = at;
        }

        public ItemInfo Item { get; }
        public WorldPosition At { get; set; }
        public int Used { get; set; }
        public int Left { get; set; }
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

    /// <summary>Notes seedlings used for a player; the toast goes out once a second passes without more.</summary>
    private void RecordSeedlingUse(EntityId player, ItemInfo item, int used, WorldPosition at)
    {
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
        use.Used += used;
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
                use.Left = (bag?.Count(use.Item.Id) ?? 0) + Total(BaseStockAt(toast.Player, use.At, use.Item.Id));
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
    private bool ToastCountAnswered(string id, string counts)
    {
        SeedlingToast? toast = _seedlingToasts.Values.FirstOrDefault(t => t.CountId == id);
        if (toast == null)
        {
            return false;
        }
        string[] parts = counts.Split(',');
        int i = 0;
        foreach (SeedlingUse use in toast.Uses.Values)
        {
            if (i < parts.Length && int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int inChests))
            {
                use.Left += inChests;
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
        Log.Info($"seedling toast for player {toast.Player.Value}: {text.Replace("\n", "; ")}");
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
