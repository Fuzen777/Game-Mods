using System;
using System.Runtime.CompilerServices;
using Kiln;

namespace Grimoire;

/// <summary>
/// Whether the running Kiln can select an arrow or spell stack where it lies in a player storage (EquipOptions.InPlace, Kiln
/// 0.2.0-dev.32.30, kiln#186) with its charge and draw time intact. Before Kiln 0.2.0-dev.32.37 (kiln#186 again, our report r49) a
/// storage-selected spell or arrow had no charge time, so 1.5.2 also asks for Items.SelectedCell, new in 32.37. An older Kiln lacks
/// one of the two: the read then fails to bind (MissingMemberException) and counts as "no".
/// </summary>
internal static class InPlaceEquips
{
    public static bool Available
    {
        get
        {
            try
            {
                return Read();
            }
            catch (Exception error) when (error is MissingMemberException or TypeLoadException or KilnUnavailableException)
            {
                return false;
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Read() => Items.InPlaceEquipsAvailable && HasSelectedCell();

    // Binds Items.SelectedCell (Kiln 0.2.0-dev.32.37) without calling it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool HasSelectedCell()
    {
        Func<EntityId, EquipmentSlot, SlotId> selectedCell = Items.SelectedCell;
        return selectedCell != null;
    }
}
