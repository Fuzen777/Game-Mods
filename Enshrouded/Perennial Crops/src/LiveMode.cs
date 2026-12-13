using System;
using System.Collections.Generic;
using System.Linq;
using Kiln;

namespace PerennialCrops;

/// <summary>
/// Mode and Regrowth Time while playing (1.7.1). The game starts with every planted crop perennial whatever Mode says. Outside Regrow mode, a
/// planted crop of a ripe stage this mod made perennial is removed once a loot took its produce, by any path (hand, area harvest, Hold to Skip
/// Replant, Kiln Auto Loot), as the game's DestroyOnLoot does with a one-shot crop: its ripe stage, then its growth root. Replant mode then
/// replants it as before. The game's own perennials (banana, coconut, coffee, date palm, hazelnut) and the crops the game keeps one-shot (artichoke)
/// are left to the game. Regrowth Time is set on the refilling ripe stages through Kiln's game data (InteractionLootRefill.waitTime): Regrowth Time
/// in Regrow mode, the game's own regrowth for its perennials in Replant and Off.
/// </summary>
public sealed partial class PerennialCropsMod
{
    private const int RemoveInfoLines = 40;

    // A 1.7.1 plan: the crops were made perennial whatever Mode said, so Mode switches while playing.
    private bool _modeLive;
    private List<RefillWait> _refillWaits = new List<RefillWait>();
    private volatile bool _waitsReady;
    private (bool Regrow, int Seconds)? _waitsApplied;
    private bool _waitsFailed;
    private int _removeLines;

    /// <summary>A planted crop of a made perennial stage looted now is removed after the loot (Mode Replant or Off, with a 1.7.1 plan).</summary>
    private bool RemovesAfterHarvest => _modeLive && _crops?.Value.Mode is CropMode.Replant or CropMode.Off;

    private void StartLiveMode(PlanRecord plan)
    {
        _modeLive = plan.AlwaysPerennial;
        _refillWaits = plan.RefillWaits ?? new List<RefillWait>();
        if (_modeLive)
        {
            Log.Info($"Mode is live: templates perennial ({_madeStages.Count} made perennial), Off and Replant remove a planted crop after its harvest; "
                + $"Regrowth Time on {_refillWaits.Count} ripe stages through Kiln's game data");
        }
        else
        {
            Log.Info($"Mode {plan.Settings.Mode} at start with a crop plan from before 1.7.1: switching to or from Regrow waits for a restart");
        }
    }

    /// <summary>Kiln's game data is ready (again): the wait times are set at the next step.</summary>
    private void RefillWaitsReady()
    {
        _waitsApplied = null;
        _waitsReady = true;
    }

    /// <summary>Each step: sets the ripe stages' wait time when Mode or Regrowth Time changed since the last set.</summary>
    private void StepRefillWaits()
    {
        if (!_waitsReady || _waitsFailed || _refillWaits.Count == 0 || _crops?.Value is not CropSettings settings)
        {
            return;
        }
        int seconds = Math.Clamp(settings.RegrowthSeconds, CropSettings.MinSeconds, CropSettings.MaxSeconds);
        bool regrow = settings.Mode == CropMode.Regrow || !_modeLive;
        (bool, int) wanted = (regrow, seconds);
        if (_waitsApplied == wanted)
        {
            return;
        }
        _waitsApplied = wanted;
        int set = 0;
        int gameOwn = 0;
        var failures = new List<string>();
        foreach (RefillWait wait in _refillWaits)
        {
            // Outside Regrow the game's perennials keep their own regrowth; a made perennial is removed after its harvest there.
            double value = !regrow && wait.GameSeconds is double game && game > 0 ? game : seconds;
            try
            {
                GameDataEntry? template = Content.Templates.Get(wait.Template);
                if (template == null)
                {
                    failures.Add($"{wait.TemplateName}: not found");
                    continue;
                }
                template.Set("InteractionLootRefill.waitTime", TimeSpan.FromSeconds(value));
                set++;
                if (value != seconds)
                {
                    gameOwn++;
                }
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or KilnUnavailableException)
            {
                failures.Add($"{wait.TemplateName}: {e.Message}");
            }
        }
        string what = $"regrowth time: {set} of {_refillWaits.Count} ripe stages set (Mode {settings.Mode}, Regrowth Time {seconds} s"
            + (gameOwn > 0 ? $", {gameOwn} of the game's perennials at their own regrowth" : "") + ")";
        if (failures.Count == 0)
        {
            Log.Info(what);
            return;
        }
        if (set == 0)
        {
            // Every set refused: the boot values stay, and this isn't tried again each step.
            _waitsFailed = true;
        }
        Log.Error($"{what}; these keep the regrowth time the game started with: {string.Join("; ", failures.Take(8))}");
    }

    /// <summary>A planted crop looted in Replant or Off mode whose produce has left: removes its ripe stage, then its growth root, as the game's
    /// DestroyOnLoot does. A Replant watch on the crop sees both gone and replants.</summary>
    private void RemoveHarvested(WildWatch watch, bool empty, double seconds)
    {
        // The root, asked while the stage still stands.
        RipeCrop? ripe = AskRipe(watch.Plant);
        try
        {
            bool removed = Spawn.Destroy(watch.Plant);
            bool rootRemoved = ripe != null && Spawn.Inspect(ripe.Root) != null && Spawn.Destroy(ripe.Root);
            string line = $"{watch.Template} {watch.Plant.Value} ({watch.Via}): planted, harvested in {_crops?.Value.Mode} mode: "
                + (removed ? $"removed ({(empty ? "emptied" : "loot accepted")}, {seconds:0.0} s)" : "already gone")
                + (ripe == null ? ", root unknown (left to the game)" : rootRemoved ? $", root {ripe.Root.Value} removed" : $", root {ripe.Root.Value} already gone");
            if (_removeLines++ < RemoveInfoLines)
            {
                Log.Info(line);
            }
            else
            {
                Log.Debug(line);
            }
        }
        catch (Exception error) when (error is InvalidOperationException || error is KilnUnavailableException || error is ArgumentException)
        {
            WildLine(watch, $"planted, harvested in {_crops?.Value.Mode} mode, but not removed (it will regrow): {error.Message}", warn: true);
        }
    }
}
