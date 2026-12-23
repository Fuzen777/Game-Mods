using System;
using System.Collections.Generic;
using System.Linq;
using Kiln;

namespace PerennialCrops;

/// <summary>
/// Mode and Regrowth Time while playing (1.7.1). The game starts with every planted crop perennial whatever Mode says. Outside Regrow mode, a
/// planted crop of a ripe stage this mod made perennial is removed once a loot took its produce, by any path (hand, area harvest, Hold to Harvest
/// Once, Kiln Auto Loot), as the game's DestroyOnLoot does with a one-shot crop: its ripe stage, then its growth root. Replant mode then
/// replants it as before. The game's own perennials (banana, coconut, coffee, date palm, hazelnut) and the crops the game keeps one-shot (artichoke)
/// are left to the game. Regrowth Time is set on the refilling ripe stages through Kiln's game data (InteractionLootRefill.waitTime): Regrowth Time
/// in Regrow mode, the game's own regrowth for its perennials in Replant and Off.
/// </summary>
public sealed partial class PerennialCropsMod
{
    private const int RemoveInfoLines = 40;
    // Unseen harvests (1.7.3): ripe stages read per step, every few steps, and how far a player may be to pay the replant's seedling.
    private const int UnseenPerStep = 128;
    private const int UnseenEverySteps = 6;
    private const double UnseenPlayerMeters = 60.0;
    private const int UnseenInfoLines = 16;

    // A 1.7.1 plan: the crops were made perennial whatever Mode said, so Mode switches while playing.
    private bool _modeLive;
    private List<RefillWait> _refillWaits = new List<RefillWait>();
    private volatile bool _waitsReady;
    private (bool Regrow, int Seconds)? _waitsApplied;
    private bool _waitsFailed;
    private int _removeLines;
    // Ripe stage -> it was seen with produce at the last read.
    private readonly Dictionary<uint, bool> _seenFull = new Dictionary<uint, bool>();
    private List<uint> _unseenOrder = new List<uint>();
    private int _unseenCursor;
    private int _unseenStep;
    private int _unseenLines;

    /// <summary>A planted crop of a made perennial stage looted now is removed after the loot (Mode Replant or Off, with a 1.7.1 plan).</summary>
    private bool RemovesAfterHarvest => _modeLive && _crops?.Value.Mode is CropMode.Replant or CropMode.Off;

    /// <summary>A planted crop looted at an early harvest stage now is removed after the loot (1.8.2: Mode Off only; Regrow and Replant keep it
    /// growing to its ripe stage).</summary>
    private bool RemovesEarlyHarvest => _modeLive && _crops?.Value.Mode is CropMode.Off;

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

    /// <summary>
    /// Outside Regrow mode, finds the planted crops of a made perennial stage whose produce left with no loot the mod saw (1.7.3). Kiln Auto Loot
    /// takes a plant's produce in place, which raises neither a loot nor a pickup from the plant, so in 1.7.1 and 1.7.2 the crops it emptied
    /// were never removed and kept regrowing in Replant mode (seen in game on 13 Dec 2026: 37 of 64 sugar canes). Each ripe stage the crop
    /// watch knows is read every few steps; one seen with produce and then empty, and not already watched, is handled as a harvest by the
    /// nearest player: removed, and in Replant mode replanted with that player's seedling. With no player within 60 m it is left as it is.
    /// </summary>
    private void StepUnseenHarvests()
    {
        if (!RemovesAfterHarvest || _ripe.Count == 0 || !Lifecycle.IsServerRunning || !Ecs.Available || ++_unseenStep < UnseenEverySteps)
        {
            return;
        }
        _unseenStep = 0;
        if (_unseenCursor >= _unseenOrder.Count)
        {
            _unseenOrder = _ripe.Keys.ToList();
            _unseenCursor = 0;
            foreach (uint stale in _seenFull.Keys.Where(id => !_ripe.ContainsKey(id)).ToList())
            {
                _seenFull.Remove(stale);
            }
        }
        int end = Math.Min(_unseenOrder.Count, _unseenCursor + UnseenPerStep);
        for (; _unseenCursor < end; _unseenCursor++)
        {
            uint id = _unseenOrder[_unseenCursor];
            if (!_ripe.TryGetValue(id, out RipeCrop? ripe) || _wildWatch.ContainsKey(id))
            {
                continue;
            }
            var stage = new EntityId(id);
            if (!Ecs.TryGet(stage, out Ecs.InventoryEmptyState inventory))
            {
                if (Spawn.Inspect(stage) == null)
                {
                    _ripe.Remove(id);
                    _seenFull.Remove(id);
                }
                continue;
            }
            bool wasFull = _seenFull.TryGetValue(id, out bool full) && full;
            _seenFull[id] = !inventory.isEmpty;
            if (HarvestRules.EmptiedUnseen(wasFull, inventory.isEmpty))
            {
                UnseenHarvest(stage, ripe);
            }
        }
    }

    private void UnseenHarvest(EntityId stage, RipeCrop ripe)
    {
        EntityId player = NearestPlayer(ripe.Position, UnseenPlayerMeters);
        string? template = Spawn.Inspect(stage)?.TemplateName;
        if (template == null || !_madeStages.Contains(template))
        {
            return;
        }
        if (player.Value == 0)
        {
            UnseenLine($"{template} {stage.Value}: emptied with no loot seen and no player within {UnseenPlayerMeters:0} m: left as it is (it regrows)");
            return;
        }
        if (!WatchWild(stage, "unseen take", accepted: true))
        {
            return;
        }
        bool replant = ReplantMode && !TakeSkipMark(stage, player);
        if (replant)
        {
            WatchReplant(stage, player);
        }
        UnseenLine($"{template} {stage.Value}: emptied with no loot seen (another mod took its produce, such as Kiln Auto Loot): removed in {_crops?.Value.Mode} mode"
            + (replant ? $", replanted with a seedling of player {player.Value}" : ""));
    }

    private static EntityId NearestPlayer(WorldPosition at, double withinMeters)
    {
        EntityId nearest = default;
        double best = withinMeters * withinMeters;
        foreach (Player player in Players.All)
        {
            if (Players.PositionOf(player.Entity) is not WorldPosition where)
            {
                continue;
            }
            double dx = where.X - at.X;
            double dy = where.Y - at.Y;
            double dz = where.Z - at.Z;
            double distance = dx * dx + dy * dy + dz * dz;
            if (distance <= best)
            {
                best = distance;
                nearest = player.Entity;
            }
        }
        return nearest;
    }

    private void UnseenLine(string line)
    {
        if (_unseenLines++ < UnseenInfoLines)
        {
            Log.Info(line);
        }
        else
        {
            Log.Debug(line);
        }
    }

    private void ForgetUnseenHarvests()
    {
        _seenFull.Clear();
        _unseenOrder.Clear();
        _unseenCursor = 0;
        _unseenStep = 0;
        _unseenLines = 0;
    }
}
