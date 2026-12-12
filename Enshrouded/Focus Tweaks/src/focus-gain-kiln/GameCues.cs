using System;
using System.Runtime.CompilerServices;
using Kiln;

namespace FocusGain;

/// <summary>
/// The game's own focus cues, through Kiln 0.2.0-dev.32.37 (kiln#259, our report r48): the focus bar's tick marks
/// (Ui.PlayerBars.SetTickSpacing), the HUD's focus-full sound (Ui.PlayerBars.PlayFocusFullCue) and the weapon's charged glow and sound
/// as when focus fills (Abilities.SpecialAbility.FireLocal). An older Kiln lacks them: each call binds in a no-inline method, and a
/// missing member counts as "not here", so ReadySignal falls back to its own sound and glow.
/// </summary>
internal static class GameCues
{
    /// <summary>The bar's ticks and the HUD's sound: Kiln's player bars service on a game client.</summary>
    public static bool BarAvailable => Try(ReadBarAvailable);

    /// <summary>The weapon's glow: Kiln's special ability service.</summary>
    public static bool GlowAvailable => Try(ReadGlowAvailable);

    /// <summary>Ticks on the focus bar at every multiple of <paramref name="spacing"/> focus.</summary>
    public static bool SetTicks(float spacing) => Try(() => { WriteTicks(spacing); return true; });

    public static void ClearTicks() => Try(() => { DropTicks(); return true; });

    public static bool PlayHudSound() => Try(() => { CueHud(); return true; });

    public static bool FireGlow() => Try(() => { CueGlow(); return true; });

    private static bool Try(Func<bool> read)
    {
        try
        {
            return read();
        }
        catch (Exception error) when (error is MissingMemberException or TypeLoadException or KilnUnavailableException or InvalidOperationException)
        {
            return false;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ReadBarAvailable() => Ui.PlayerBars.Available;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ReadGlowAvailable() => Abilities.SpecialAbility.Available;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WriteTicks(float spacing) => Ui.PlayerBars.SetTickSpacing(PlayerBar.Focus, spacing);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DropTicks() => Ui.PlayerBars.ClearTickSpacing(PlayerBar.Focus);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CueHud() => Ui.PlayerBars.PlayFocusFullCue();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CueGlow() => Abilities.SpecialAbility.FireLocal();
}
