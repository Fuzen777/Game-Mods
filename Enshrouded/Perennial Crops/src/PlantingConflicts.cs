using System;
using System.Collections.Generic;

namespace PerennialCrops;

/// <summary>
/// Other mods that plant grid patterns themselves (1.7.2). They place each seedling through the game's own placement, which fires the same
/// BuildEvent PlaceProp that starts Area Planting, so with both on Area Planting would plant around every spot they plant. While one of them
/// is loaded, Area Planting stays off: the server plants nothing around a seedling and the player's game shows no preview and no Snap To Rows.
/// Add an id here to cover another such mod.
/// </summary>
public static class PlantingConflicts
{
    /// <summary>Kiln ids of the conflicting mods, with the name shown when Kiln doesn't give one.</summary>
    public static readonly IReadOnlyList<(string Id, string Name)> Mods = new[]
    {
        ("embervale-cultivation", "Embervale Cultivation"),
        ("multi-planter", "Multi Planter"),
    };

    /// <summary>The name of the first conflicting mod that is loaded, or null. <paramref name="loadedName"/> answers a mod id with its name
    /// when that mod is loaded (an empty name for a loaded mod without one), else null.</summary>
    public static string? Find(Func<string, string?> loadedName)
    {
        foreach ((string id, string name) in Mods)
        {
            if (loadedName(id) is string shown)
            {
                return string.IsNullOrWhiteSpace(shown) ? name : shown;
            }
        }
        return null;
    }

    /// <summary>The toast and the window's status line.</summary>
    public static string Label(string mod) => $"Area Planting Off: {mod} Loaded";
}
