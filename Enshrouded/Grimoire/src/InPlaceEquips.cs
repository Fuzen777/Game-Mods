using System;
using System.Runtime.CompilerServices;
using Kiln;

namespace Grimoire;

/// <summary>
/// Whether the running Kiln can select an arrow or spell stack where it lies in a player storage (EquipOptions.InPlace, Kiln
/// 0.2.0-dev.32.30, kiln#186). Kiln older than that has no Items.InPlaceEquipsAvailable: the read then fails to bind
/// (MissingMemberException) and counts as "no".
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
    private static bool Read() => Items.InPlaceEquipsAvailable;
}
