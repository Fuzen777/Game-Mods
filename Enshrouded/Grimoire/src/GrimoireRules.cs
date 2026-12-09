using System;
using System.Collections.Generic;
using System.Linq;

namespace Grimoire;

/// <summary>
/// The rules of a book that have no game in them, so the tests run without Kiln: the player's order of the items, the rows the HUD's
/// list shows, where a stored stack goes, and which item comes next when one runs out. Items are the game's item ids.
/// </summary>
public static class GrimoireRules
{
    public const int MinSlots = 1;
    public const int MaxSlots = 32;
    public const int DefaultSlots = 12;

    public static int ClampSlots(int slots) => Math.Clamp(slots, MinSlots, MaxSlots);

    /// <summary>The tab the screen opens on (the user's rule, 24 Nov 2026): Arrows when no spell is in the backpack and either arrows are
    /// in the backpack or the grimoire holds arrows but no spells; Spells otherwise. "In the backpack" means loose stacks, not the
    /// grimoire's own equipped stack.</summary>
    public static bool OpenOnArrows(bool spellsInBackpack, bool spellsInGrimoire, bool arrowsInBackpack, bool arrowsInGrimoire) =>
        !spellsInBackpack && (arrowsInBackpack || (!spellsInGrimoire && arrowsInGrimoire));

    /// <summary>Adds the items present that the order does not know yet at its end, in the order given. An item the order knows keeps its
    /// place, also while it is absent, so it comes back where it was.</summary>
    public static bool Merge(List<uint> order, IEnumerable<uint> present)
    {
        bool changed = false;
        foreach (uint item in present)
        {
            if (item != 0 && !order.Contains(item))
            {
                order.Add(item);
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>The book's entries as shown: the order's items that are present, then any present item the order lacks.</summary>
    public static List<uint> Shown(IReadOnlyList<uint> order, IReadOnlyCollection<uint> present)
    {
        var shown = new List<uint>(present.Count);
        foreach (uint item in order)
        {
            if (present.Contains(item) && !shown.Contains(item))
            {
                shown.Add(item);
            }
        }
        foreach (uint item in present)
        {
            if (item != 0 && !shown.Contains(item))
            {
                shown.Add(item);
            }
        }
        return shown;
    }

    /// <summary>Moves the shown entry at <paramref name="from"/> to the place of the shown entry at <paramref name="to"/> (or after the last
    /// one when <paramref name="to"/> is past the end), in the order that holds absent items too.</summary>
    public static bool MoveEntry(List<uint> order, IReadOnlyList<uint> shown, int from, int to)
    {
        if (from < 0 || from >= shown.Count || to < 0 || from == to)
        {
            return false;
        }
        uint moved = shown[from];
        Merge(order, shown);
        order.Remove(moved);
        if (to >= shown.Count)
        {
            int last = order.IndexOf(shown[^1]);
            order.Insert(last < 0 ? order.Count : last + 1, moved);
            return true;
        }
        int target = order.IndexOf(shown[to]);
        if (target < 0)
        {
            order.Add(moved);
            return true;
        }
        // Moving down puts it after the target, moving up before it, as a drag onto a row reads.
        order.Insert(from < to ? target + 1 : target, moved);
        return true;
    }

    /// <summary>The entry to equip after <paramref name="item"/> ran out: the one that followed it in <paramref name="shownBefore"/> (the
    /// entries before it ran out) and is still in <paramref name="available"/>, wrapping around; null when none is left.</summary>
    public static uint? NextAfter(IReadOnlyList<uint> shownBefore, uint item, IReadOnlyCollection<uint> available)
    {
        if (available.Contains(item))
        {
            return item; // more of it is stored
        }
        int at = -1;
        for (int i = 0; i < shownBefore.Count; i++)
        {
            if (shownBefore[i] == item)
            {
                at = i;
                break;
            }
        }
        for (int step = 1; step <= shownBefore.Count; step++)
        {
            uint next = shownBefore[((at < 0 ? -1 : at) + step + shownBefore.Count) % shownBefore.Count];
            if (next != item && available.Contains(next))
            {
                return next;
            }
        }
        foreach (uint other in available)
        {
            if (other != item && other != 0)
            {
                return other;
            }
        }
        return null;
    }

    /// <summary>The storage slot a stack of <paramref name="item"/> goes into: the slot that holds the same item (one slot per item, as the
    /// player sees it), else the first empty one; -1 when the storage is full. <paramref name="slotItems"/> holds 0 for an empty slot.</summary>
    public static int FreeIndex(IReadOnlyList<uint> slotItems, uint item)
    {
        int free = -1;
        for (int i = 0; i < slotItems.Count; i++)
        {
            if (slotItems[i] == item)
            {
                return i;
            }
            if (slotItems[i] == 0 && free < 0)
            {
                free = i;
            }
        }
        return free;
    }

    /// <summary>The HUD list: the book's entries in their order with what is stored of each, the equipped stack counted on its entry,
    /// then the rows of the game's list the book does not show, in the game's order. With <paramref name="hideOthers"/> (Hide Other
    /// Spells And Arrows) only one of those stays: the player's own equipped item (<paramref name="ownEquipped"/>), because the game
    /// switches to the first row when the equipped item is missing from the list.
    /// The game's rows can be newer than the book's view, or older (1.2.1): a swap reaches the game's list before the view that follows
    /// it (on a dedicated server a round trip before). The game keeps a swapped-out stack's row at count 0, so a view that still had it
    /// equipped took that 0 as its count and showed the spell at x0 until the view came. Now the game's count of the view's equipped
    /// stack is used only while it has stock or no other entry has stock in the game's rows (it ran out); otherwise the view's count
    /// stays. Another entry the game holds with stock shows at least that stock (the stack the swap just moved into the backpack).</summary>
    public static List<(uint Item, int Count)> HudRows(IReadOnlyList<uint> shown, IReadOnlyDictionary<uint, int> stored, uint equipped, int equippedCount,
        IEnumerable<(uint Item, int Count)> gameRows, bool hideOthers = false, uint ownEquipped = 0)
    {
        var rows = new List<(uint Item, int Count)>();
        var listed = new HashSet<uint>();
        var game = gameRows.ToList();
        // The game's count of an item: its first row, or -1 when the game lists none.
        int Live(uint item)
        {
            foreach ((uint at, int count) in game)
            {
                if (at == item)
                {
                    return count;
                }
            }
            return -1;
        }
        bool otherLive = shown.Any(item => item != equipped && Live(item) > 0);
        foreach (uint item in shown)
        {
            int kept = stored.TryGetValue(item, out int value) ? value : 0;
            int live = Live(item);
            // The game's own count of the equipped stack is fresher than the book's picture of it, unless the game has moved on.
            int count = item == equipped
                ? kept + (live > 0 || (live == 0 && !otherLive) ? live : equippedCount)
                : Math.Max(kept, live);
            if (listed.Add(item))
            {
                rows.Add((item, count));
            }
        }
        foreach ((uint item, int count) in game)
        {
            if (hideOthers && (item == 0 || item != ownEquipped))
            {
                continue;
            }
            if (listed.Add(item))
            {
                rows.Add((item, count));
            }
        }
        return rows;
    }

    /// <summary>The F3 notice when Kiln holds the grimoire back (1.4.2, Nexus report 9 Dec 2026: "we lost all our spells" after a game
    /// update, while Kiln kept them): a label and its tooltip, or null when there is nothing to say. notReady is the view's reason
    /// ("Storage Parked", "Player Storage Not Available"...), held counts the stacks Kiln keeps aside (parked and quarantined) while the
    /// storage is ready; fullKey is the storage's Kiln key ("grimoire:spells").</summary>
    public static (string Label, string Tooltip)? StorageNotice(string? notReady, int held, string kindName, string fullKey)
    {
        string kind = kindName.ToLowerInvariant();
        const string Kept = "Nothing is lost: Kiln keeps them in its own files in the game folder (kiln\\data), not in the game save, so don't restore an old save for this.";
        string release = "The server admin (you, if you play solo or host) can type /playerstorage list <your name> in chat to see them, then "
            + $"/playerstorage release <your name> {fullKey} to get them back in your backpack (only if they aren't there already), and add them to the grimoire again from here.";
        switch (notReady)
        {
            case null when held > 0:
                return ($"{held} {(held == 1 ? "Stack" : "Stacks")} Held By Kiln",
                    $"Kiln kept {held} of your grimoire's {kind} aside instead of putting them back in it, usually because the character changed outside Kiln (an older save restored, or played without mods). {Kept} {release}");
            case "Player Storage Not Available":
                return ("Kiln Storage Off: Update Kiln",
                    $"Kiln's player storage isn't working with this game version, so the grimoire can't show your {kind}. {Kept} Update Kiln: they come back once it supports this game version.");
            case "Storage Waiting":
            case "Storage None":
                return ("Waiting For Kiln",
                    $"Kiln hasn't restored your grimoire yet; it normally shows up within a few seconds. If it stays like this, update Kiln. {Kept}");
            case "Storage Locked":
                return ("Saved By A Newer Kiln: Update Kiln",
                    $"Your grimoire was saved by a newer Kiln than this one, which leaves it untouched. Update Kiln to see your {kind}. {Kept}");
            case "Storage Parked":
                return ("Held By Kiln",
                    $"Kiln is holding your grimoire's {kind} back instead of restoring them, usually because the character changed outside Kiln (an older save restored, or played without mods). {Kept} {release}");
            default:
                return null;
        }
    }
}
