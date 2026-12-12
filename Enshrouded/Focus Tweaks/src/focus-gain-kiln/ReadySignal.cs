using System;
using System.Collections.Generic;
using Kiln;

namespace FocusGain;

/// <summary>
/// Ready Sound and Ready Glow (2.3.0, client side). The game signals a ready special only when focus reaches its maximum (the HUD's
/// FbUiSoundsHud.specialAbilityFull sound and the player template's SpecialAbilityChargeFx glow), but a cheaper special can be used
/// as soon as focus reaches its cost (the game's cost check, client 0x419f90). While a Special Cost Multiplier is below 1, this plays
/// that sound when the local player's focus reaches the cost of the special in hand, and shows that glow until focus drops below it
/// again or reaches the maximum (where the game's own glow takes over). Read on the render frame, at most every 100 ms; the focus is
/// Kiln's last tick copy of the player (PlayerStates.Read off the world's thread). Never on a dedicated server (no render frames).
/// 2.3.1, on Kiln 0.2.0-dev.32.37 (kiln#259): the sound is the HUD's own focus-full cue and the glow the game's own weapon glow and
/// sound (Abilities.SpecialAbility.FireLocal, once as focus reaches the cost, as the game does at a full bar), and Focus Bar Ticks
/// draws the game's tick marks on the focus bar at every multiple of the cost (GameCues). On an older Kiln the 2.3.0 sound and VFX
/// stay, and there are no ticks.
/// </summary>
internal sealed class ReadySignal : IDisposable
{
    // FbUiBundle sounds.hud.specialAbilityFull (dump 27234833).
    private static readonly SoundId FullSound = SoundId.Of("c56b153d-a7fc-4024-8b9e-62a6a3478a98");
    // The player template's SpecialAbilityChargeFx notifier ba663a7a-... plays this VFX on the body's root.
    private static readonly VfxId ChargeGlow = VfxId.Of("8822f231-cfdc-493e-94da-dcb68762ef11");
    private const long CheckEveryMs = 100;
    private const int MaxLogLines = 5;

    private readonly Logger _log;
    private readonly Func<(bool Sound, bool Glow, bool Ticks)> _wanted;
    private readonly Func<bool, long> _cost;
    private readonly Func<IReadOnlySet<uint>> _toolItems;
    private IDisposable? _frames;
    private long _nextCheck;
    private bool _ready;
    private VfxHandle? _glow;
    private int _logLines;
    // The tick spacing this mod set on the focus bar (0: none).
    private float _ticks;

    /// <param name="wanted">Ready Sound, Ready Glow and Focus Bar Ticks as set.</param>
    /// <param name="cost">The special cost in place: true for tools (felling axe, pickaxe), false for weapons.</param>
    /// <param name="toolItems">The ids of the felling axes and pickaxes.</param>
    public ReadySignal(Logger log, Func<(bool Sound, bool Glow, bool Ticks)> wanted, Func<bool, long> cost, Func<IReadOnlySet<uint>> toolItems)
    {
        _log = log;
        _wanted = wanted;
        _cost = cost;
        _toolItems = toolItems;
    }

    /// <summary>Watches while it has something to do: a signal or the ticks turned on and a cost below the game's.</summary>
    public void Update(bool needed)
    {
        if (needed && _frames == null && Ui.Available)
        {
            _frames = Events.On<RenderFrameEvent>(OnFrame);
            _log.Info("ready signal: watching the focus against the special's cost");
        }
        else if (!needed && _frames != null)
        {
            Dispose();
        }
    }

    public void Dispose()
    {
        _frames?.Dispose();
        _frames = null;
        _ready = false;
        StopGlow();
        ClearTicks();
    }

    private void OnFrame(RenderFrameEvent frame)
    {
        long now = Environment.TickCount64;
        if (now < _nextCheck)
        {
            return;
        }
        _nextCheck = now + CheckEveryMs;
        try
        {
            Check();
        }
        catch (Exception error)
        {
            Note($"ready signal: {error.GetType().Name}: {error.Message}");
        }
    }

    private void Check()
    {
        if (!Client.HasLocalPlayer)
        {
            Lost();
            return;
        }
        EntityId player = Client.LocalPlayer;
        PlayerSnapshot? snapshot = PlayerStates.Read(player);
        if (snapshot?.SpecialAbility is not int focus || snapshot.SpecialAbilityMax is not int max || max <= 0)
        {
            Lost();
            return;
        }
        ItemId? held = GameInput.HeldItem;
        bool tool = held is ItemId item && _toolItems().Contains(item.Value);
        long cost = _cost(tool);
        // At the full cost the game's own signal is the one; at the maximum the game's glow and sound take over.
        bool ready = cost < max && focus >= cost && focus < max;
        (bool sound, bool glow, bool ticks) = _wanted();
        UpdateTicks(ticks && cost > 0 && cost < max ? cost : 0);
        // Kiln 32.37: the game's own glow, once as focus reaches the cost; before, Kiln.Vfx's copy of it, held while focus covers it.
        bool gameGlow = glow && GameCues.GlowAvailable;
        if (ready && !_ready)
        {
            if (sound)
            {
                PlaySound();
            }
            if (gameGlow)
            {
                if (!GameCues.FireGlow())
                {
                    Note("ready signal: the game's weapon glow could not be sent");
                }
            }
            else if (glow)
            {
                StartGlow(player);
            }
        }
        else if (ready && glow && !gameGlow && _glow == null)
        {
            StartGlow(player);
        }
        if (!ready || !glow || gameGlow)
        {
            StopGlow();
        }
        _ready = ready;
    }

    private void PlaySound()
    {
        if (GameCues.BarAvailable && GameCues.PlayHudSound())
        {
            return;
        }
        SoundHandle played = Sound.Play2D(FullSound);
        if (played == SoundHandle.None)
        {
            Note("ready signal: the game's focus-full sound did not start");
        }
    }

    // The game's tick marks on the focus bar at every multiple of the cost (0: none), set again only when the spacing changes.
    private void UpdateTicks(float spacing)
    {
        if (spacing == _ticks)
        {
            return;
        }
        if (spacing <= 0)
        {
            ClearTicks();
            return;
        }
        if (GameCues.BarAvailable && GameCues.SetTicks(spacing))
        {
            _ticks = spacing;
        }
    }

    private void ClearTicks()
    {
        if (_ticks > 0)
        {
            GameCues.ClearTicks();
            _ticks = 0;
        }
    }

    private void StartGlow(EntityId player)
    {
        _glow = Vfx.PlayOn(ChargeGlow, player, Slot.Root, lifetime: Vfx.UntilStopped);
    }

    private void StopGlow()
    {
        if (_glow is VfxHandle glow)
        {
            Vfx.Stop(glow);
            _glow = null;
        }
    }

    // No player (a menu, a world loading): nothing is ready, and the glow goes.
    private void Lost()
    {
        _ready = false;
        StopGlow();
        ClearTicks();
    }

    private void Note(string message)
    {
        if (_logLines < MaxLogLines)
        {
            _logLines++;
            _log.Warn(message);
        }
    }
}
