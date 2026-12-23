using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Kiln;

namespace PerennialCrops;

/// <summary>
/// Makes every planted crop perennial the way the game makes its own (banana, coconut, coffee, date palm, hazelnut): the ripe stage keeps its
/// inventory and refills it on a timer instead of being destroyed when looted. The changes are Kiln resource patches on the game's own templates,
/// staged in OnBoot from the crop settings and written before the game reads its data. A crop's ripe stage is often the template its wild version
/// uses too (Kiln cannot copy the refill parts onto a private clone yet), so in a hosted world the mod asks Kiln's Crops which looted plants are
/// wild and removes those once looted, as the game's DestroyOnLoot did; without Kiln's crop answers wild crops of those kinds refill as well.
/// Which item a refill gives is a reference, which resource patches cannot set: OnBoot keeps the plan in the mod's data folder and the running mod
/// sets those through Kiln's game data once the world's content is ready.
/// While a world is hosted, harvesting a perennial crop by hand also harvests the ripe ones of the same kind around it (area harvest), and
/// harvesting a planted plant with a hit (Aloe, cactus, yucca, bush, bamboo, and trees with Fell Trees on) also hits the ripe ones of the same kind
/// around it through Kiln's Harvesting.Hit, so the game makes its own drops. Shift+F6 opens the settings window.
/// </summary>
public sealed partial class PerennialCropsMod : Mod
{
    private const string PlanFile = "plan.json";
    private const string ResourceType = "keen::ecs::TemplateResource";
    private const string WindowBindingId = "perennial-crops.settings";
    private const string WindowDefaultKey = "Shift+F6";
    private const int MaxDiagnosticLines = 16;
    // The answer to a sent request comes within a few steps; a crop without one (gone meanwhile) may be queued again after this.
    private const long QueuedForgetMilliseconds = 10_000;
    private const string TooManyPending = "Gameplay.Inject: too many pending requests";
    // Harvesting hits sent per step: a big area of trees falls over a few steps instead of all at once.
    private const int HitsPerStep = 8;
    // Decision lines logged per world at Info; the rest go to Debug.
    private const int WildInfoLines = 40;
    // Wild plants' verb: how often the area around each player is looked at, how far (half a side, m), and how many writes per look.
    private const long VerbScanMilliseconds = 1_000;
    private const double VerbScanHalfMeters = 15.0;
    private const int VerbWritesPerScan = 16;
    private const string OfferComponent = "InteractionOfferRuntime";
    private const long VerbMissingWarnMilliseconds = 60_000;
    private const string CropsCapability = "queries.crops";

    private ModConfig<CropSettings>? _crops;
    private ModConfig<HarvestSettings>? _harvest;
    private CropSettings? _bootCrops;
    // Joined to a Kiln server: the server's crop settings differ from the ones this game started with (they wait for a restart here).
    private volatile bool _serverCropsDiffer;
    private bool _serverCropsSeen;
    private HashSet<string> _perennialStages = new HashSet<string>(StringComparer.Ordinal);
    private bool? _harvestReady;
    private bool _missingLogged;
    private readonly Dictionary<uint, long> _queuedAt = new Dictionary<uint, long>();
    private readonly Queue<(EntityId Player, EntityId Crop, uint Offer, bool LootAll)> _pending = new Queue<(EntityId, EntityId, uint, bool)>();
    private int _harvestLines;
    private int _declineLines;
    private bool _noNameLogged;
    private Dictionary<string, string> _hitRoots = new Dictionary<string, string>(StringComparer.Ordinal);
    private Dictionary<string, bool> _hitStages = new Dictionary<string, bool>(StringComparer.Ordinal);
    private bool? _hitReady;
    private bool _hitMissingLogged;
    // Entities our own hits landed on, and harvested plants that already set off an area harvest: their drops set off nothing more.
    private readonly Dictionary<uint, long> _hitAt = new Dictionary<uint, long>();
    private readonly Queue<(EntityId Player, EntityId Plant)> _hitPending = new Queue<(EntityId, EntityId)>();
    private int _hitLines;
    private int _hitFailLines;
    private HashSet<string> _madeStages = new HashSet<string>(StringComparer.Ordinal);
    // 1.8.1: growing stages with an early harvest that no longer destroys them (removed after a loot outside Regrow mode, and wild ones).
    private HashSet<string> _earlyStages = new HashSet<string>(StringComparer.Ordinal);
    // 1.8.2: growing stages that offer the ripe harvest, which the Unripe Warning asks about.
    private HashSet<string> _unripeStages = new HashSet<string>(StringComparer.Ordinal);
    private bool? _cropsReady;
    private bool _cropsMissingLogged;
    // Plants of a ripe stage this mod made perennial that something looted (by hand, another mod's injected loot, an auto loot): asked each step
    // whether Kiln says planted or wild, and a wild one is removed once its produce has left (HarvestRules.DecideWild).
    private readonly Dictionary<uint, WildWatch> _wildWatch = new Dictionary<uint, WildWatch>();
    private int _wildLines;
    // The made perennial stages' own verbs (the copied hazelnut offer carries the planted perennials' Repot): put back on wild plants.
    private Dictionary<string, uint> _ownVerbs = new Dictionary<string, uint>(StringComparer.Ordinal);
    private readonly HashSet<uint> _verbSettled = new HashSet<uint>();
    private long _verbNextScan;
    private long? _verbMissingSince;
    private int _verbWritten;
    private bool? _verbReady;
    private bool _verbMissingLogged;
    private int _verbLines;
    private int _offerLines;
    private UiWindow? _window;
    private KeyBinding? _windowKey;

    public override void OnBoot(BootContext boot)
    {
        ModConfig<CropSettings> cropsFile = Config.Register<CropSettings>(ConfigKind.Common, null);
        // Mode before 1.6.2 (settings not migrated yet): what the old Crops Regrow and Auto Replant say. OnLoad writes the same value.
        CropSettings settings = Copy(cropsFile.Value);
        if (OldMode(cropsFile, Config.Register<HarvestSettings>(ConfigKind.Server, null)) is CropMode old)
        {
            settings.Mode = old;
        }
        string planPath = Path.Combine(Context.DataDirectory, PlanFile);
        Directory.CreateDirectory(Context.DataDirectory);
        if (!settings.Enabled)
        {
            File.WriteAllText(planPath, JsonSerializer.Serialize(new PlanRecord(Copy(settings), new List<ItemRecord>(), new List<string>())));
            Log.Info("Mod Enabled is off: every crop stays the game's own");
            return;
        }

        double? growth = settings.SyncGrowthTime ? settings.GrowthSeconds : null;
        // The reason Kiln gave for the last read it could not answer: it tells a kiln-mode start (no template reads in boot) from a game change.
        string? readFailure = null;
        Func<string, GameRecord?> read = query =>
        {
            GameRecord? record = Read(boot, query, out string? reason);
            if (record == null && reason != null)
            {
                readFailure = reason;
            }
            return record;
        };
        CropPlan plan;
        try
        {
            // Since 1.7.1 every Mode boots with the crops perennial: outside Regrow the running mod removes a harvested one (LiveMode.cs), so Mode
            // switches while playing.
            plan = CropPlanner.Plan(read, growth, settings.RegrowthSeconds, settings.HideWhileRegrowing, regrow: true);
        }
        catch (InvalidOperationException e)
        {
            // Nothing is staged yet: load without changing any crop rather than keep the whole mod (and its settings window) out.
            File.WriteAllText(planPath, JsonSerializer.Serialize(new PlanRecord(Copy(settings), new List<ItemRecord>(), new List<string>())));
            string kiln = readFailure != null ? $" (Kiln: {readFailure})" : "";
            Log.Error($"every crop stays the game's own this session: {e.Message}{kiln}");
            return;
        }
        var definitions = BootDefinitions.For(boot);
        foreach (TemplatePatch patch in plan.Patches)
        {
            var block = new ResourcePatchBlock
            {
                Resource = patch.Resource,
                Type = ResourceType,
                RemoveComponents = patch.RemoveComponents.Count > 0 ? new List<string>(patch.RemoveComponents) : null,
                CopyComponents = patch.CopyComponents.Count > 0 ? new Dictionary<string, Guid>(patch.CopyComponents) : null,
            };
            foreach (KeyValuePair<string, object> set in patch.Set)
            {
                block.Set[set.Key] = set.Value switch
                {
                    long whole => whole,
                    int whole => whole,
                    double number => number,
                    bool flag => flag,
                    string name => name,
                    _ => throw new InvalidOperationException($"{patch.TemplateName}: {set.Key} has a value of type {set.Value.GetType().Name}"),
                };
            }
            var staged = definitions.Define(patch.Key, block);
            if (!staged.Ok)
            {
                // A refusal keeps the whole mod out rather than half of the crops changed.
                throw new InvalidOperationException($"{patch.TemplateName}: {staged.Reason}");
            }
        }

        var items = plan.Items.Select(i => new ItemRecord(i.Template, i.TemplateName, i.Slot, i.Item)).ToList();
        File.WriteAllText(planPath, JsonSerializer.Serialize(new PlanRecord(Copy(settings), items, plan.PerennialStages)
        {
            MadePerennialStages = new List<string>(plan.MadePerennialStages),
            EarlyStages = new List<string>(plan.EarlyStages),
            UnripeStages = new List<string>(plan.UnripeStages),
            OwnVerbs = new Dictionary<string, uint>(plan.OwnVerbs, StringComparer.Ordinal),
            HitRoots = new Dictionary<string, string>(plan.HitRoots, StringComparer.Ordinal),
            HitStages = new Dictionary<string, bool>(plan.HitStages, StringComparer.Ordinal),
            Seedlings = new Dictionary<string, string>(plan.Seedlings, StringComparer.Ordinal),
            PlantedBy = new Dictionary<string, string>(plan.PlantedBy, StringComparer.Ordinal),
            AlwaysPerennial = true,
            RefillWaits = new List<RefillWait>(plan.RefillWaits),
        }));
        foreach (string line in plan.Report)
        {
            Log.Info(line);
        }
        string regrowth = $"Mode {settings.Mode} (switches while playing), regrowth {settings.RegrowthSeconds} s, hide while regrowing {(settings.HideWhileRegrowing ? "on" : "off")}";
        Log.Info($"{plan.Summary}; growth {(growth is double g ? g + " s for every plant" : "the game's own")}, {regrowth}; {plan.Patches.Count} templates patched");
    }

    public override void OnLoad()
    {
        _crops = Config.Register<CropSettings>(ConfigKind.Common, null);
        _harvest = Config.Register<HarvestSettings>(ConfigKind.Server, null);
        _planting = Config.Register<PlantingSettings>(ConfigKind.Client, null);
        MigrateReplantSources();
        MigrateMode();
        RefreshFileCrops();
        OpenWindowOnKey();

        BootModReport boot = Mods.BootState(Context.Info.Id);
        if (boot.State != BootModState.Committed)
        {
            string issues = string.Join("; ", boot.Issues.Select(i => i.ToString()));
            Log.Warn($"the crop changes are not in the game ({boot.State}){(issues.Length > 0 ? ": " + issues : "")}; restart the game after fixing it");
            return;
        }
        PlanRecord? plan;
        try
        {
            plan = JsonSerializer.Deserialize<PlanRecord>(File.ReadAllText(Path.Combine(Context.DataDirectory, PlanFile)));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Error($"the crop plan could not be read ({e.Message}): perennial crops would refill the hazelnut's or banana's produce; restart the game");
            return;
        }
        if (plan == null)
        {
            return;
        }
        _bootCrops = plan.Settings;
        _perennialStages = new HashSet<string>(plan.PerennialStages ?? new List<string>(), StringComparer.Ordinal);
        _madeStages = new HashSet<string>(plan.MadePerennialStages ?? new List<string>(), StringComparer.Ordinal);
        _earlyStages = new HashSet<string>(plan.EarlyStages ?? new List<string>(), StringComparer.Ordinal);
        _unripeStages = new HashSet<string>(plan.UnripeStages ?? new List<string>(), StringComparer.Ordinal);
        _ownVerbs = new Dictionary<string, uint>(plan.OwnVerbs ?? new Dictionary<string, uint>(), StringComparer.Ordinal);
        _hitRoots = new Dictionary<string, string>(plan.HitRoots ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        _hitStages = new Dictionary<string, bool>(plan.HitStages ?? new Dictionary<string, bool>(), StringComparer.Ordinal);
        StartLiveMode(plan);
        StartAreaHarvest();
        StartReplanting(plan.Seedlings);
        StartAreaPlanting(plan.PlantedBy);
        List<ItemRecord> items = plan.Items ?? new List<ItemRecord>();
        if (items.Count == 0 && _refillWaits.Count == 0)
        {
            return;
        }
        if (!Content.Available || !Content.GameDataAvailable)
        {
            Log.Error("kiln.content or kiln.gamedata is not available: perennial crops would refill the hazelnut's or banana's produce, and Regrowth Time waits for a restart");
            return;
        }
        Content.OnReady(_ =>
        {
            if (items.Count > 0)
            {
                SetRefillItems(items);
            }
            RefillWaitsReady();
        });
    }

    public override void OnUnload()
    {
        Context.Tick.Pre -= OnTick;
        _pending.Clear();
        _queuedAt.Clear();
        _hitPending.Clear();
        _hitAt.Clear();
        _terrainJobs.Clear();
        _wildWatch.Clear();
        StopReplanting();
        ForgetReplants();
        StopAreaPlanting();
        _windowKey?.Dispose();
        _windowKey = null;
    }

    // ---- refill produce ------------------------------------------------------------------------------------------------------

    /// <summary>Points each refill slot of the patched crops at the crop's own produce (the copies came from the hazelnut bush or the banana plant).</summary>
    private void SetRefillItems(List<ItemRecord> items)
    {
        int set = 0;
        var failures = new List<string>();
        foreach (ItemRecord item in items)
        {
            try
            {
                GameDataEntry? template = Content.Templates.Get(item.Template);
                if (template == null)
                {
                    failures.Add($"{item.TemplateName}: not found");
                    continue;
                }
                template.Set($"InteractionLootRefill.items[{item.Slot}].lootableItemRef", item.Item);
                set++;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or KilnUnavailableException)
            {
                failures.Add($"{item.TemplateName} slot {item.Slot}: {e.Message}");
            }
        }
        if (failures.Count == 0)
        {
            Log.Info($"refill produce set on {set} slots of {items.Select(i => i.Template).Distinct().Count()} crops");
        }
        else
        {
            Log.Error($"refill produce set on {set} of {items.Count} slots; these refill the hazelnut's or banana's produce instead: {string.Join("; ", failures)}");
        }
    }

    // ---- area harvest --------------------------------------------------------------------------------------------------------

    private void StartAreaHarvest()
    {
        Context.Tick.Pre += OnTick;
    }

    /// <summary>Whether area harvest can run in the world being hosted. Asked at hand harvests, not at load: a both-sides mod loads in the main
    /// menu, where the server-side services (crops in an area) are not up yet (1.0.1 asked there and never ran).</summary>
    private bool HarvestReady()
    {
        if (_harvestReady is bool known)
        {
            return known;
        }
        var missing = new List<string>();
        if (!Capabilities.Is("kiln.spawn"))
        {
            missing.Add("kiln.spawn (crop names)");
        }
        if (!Capabilities.Is("queries.overlap_origins"))
        {
            missing.Add("queries.overlap_origins (crops in an area)");
        }
        if (!Ecs.Available || !Ecs.Supports<Ecs.InteractionOfferRuntime>())
        {
            missing.Add("InteractionOfferRuntime (" + (Ecs.Available ? Ecs.WhyNot<Ecs.InteractionOfferRuntime>() : "kiln.world is off") + ")");
        }
        if (missing.Count > 0)
        {
            // Asked again at the next hand harvest: a service may come up later. Said once per hosted world.
            if (!_missingLogged)
            {
                _missingLogged = true;
                Log.Warn($"area harvest can't run yet: {string.Join(", ", missing)} not available");
            }
            return false;
        }
        _harvestReady = _perennialStages.Count > 0;
        Log.Info($"area harvest ready: {_perennialStages.Count} perennial crop kinds");
        return _harvestReady.Value;
    }

    /// <summary>The server's crop settings reached this game: the ones that differ from this game's wait for a restart (they are [RequiresRestart]).</summary>
    [Subscribe]
    private void OnConfigChanged(ConfigChangedEvent e)
    {
        if (e.Source == ConfigChangeSource.Server && ReferenceEquals(e.Config, _crops) && e.Config.ServerValues.Count > 0)
        {
            _serverCropsSeen = true;
            _serverCropsDiffer = e.PendingRestart.Count > 0;
        }
    }

    /// <summary>Follows every apply of the server's values: one that changed nothing here raised no ConfigChangedEvent, so the crops match; leaving
    /// the server brings this game's own back.</summary>
    [Subscribe]
    private void OnConfigSynced(ConfigSyncedEvent e)
    {
        if (!ReferenceEquals(e.Config, _crops))
        {
            return;
        }
        if (e.Restored || !_serverCropsSeen)
        {
            _serverCropsDiffer = false;
        }
        _serverCropsSeen = false;
    }

    [Subscribe]
    private void OnLoot(LootEvent e)
    {
        // A harvest the mod makes again for the player after a seedling check: it counts as the player's own (area harvest included).
        bool reinjected = e.Host.Value != 0 && _reinjected.Remove(e.Host.Value);
        bool injected = (e.Injected || e.BypassInteraction) && !reinjected;
        if (Lifecycle.IsServerRunning && !reinjected)
        {
            // The Unripe Warning asks about growing stages and the Seedling Warning about ripe ones, so one press meets at most one of them.
            if (ProtectsGrowing(e) || !injected && e.ByPlayer && (HoldsUnripe(e) || HoldsForSeedlings(e)))
            {
                // Refused before anything happens: another mod's loot of a growing crop, or a harvest waiting for the player's confirmation.
                e.Cancel();
                return;
            }
        }
        // Every loot counts for wild plants, injected ones too: Kiln Auto Loot and other area harvest mods loot through Gameplay.Inject, and in 1.2.1
        // those wild plants were left regrowing.
        // Hold to Harvest Once in Regrow mode (1.7.6): the held crop and what its area harvest sends are removed after the loot.
        bool removeHeld = Lifecycle.IsServerRunning && RemovesHeld(e.Host);
        bool wildLoot = Lifecycle.IsServerRunning && WatchWild(e.Host, e.Injected || e.BypassInteraction ? "injected loot" : "loot", accepted: false,
            removePlanted: removeHeld);
        // Hold to Harvest Once (1.6.5): in Replant mode the held crop and what its area harvest sends are not replanted.
        bool skipTrigger = IsSkipTrigger(e.Host);
        bool skipReplant = Lifecycle.IsServerRunning && TakeSkipMark(e.Host, e.Guest);
        if (Lifecycle.IsServerRunning && !skipReplant)
        {
            // Every loot of a planted ripe crop, hand or injected (area harvest, Kiln Auto Loot): replanted once the game removed it.
            WatchReplant(e.Host, e.Guest);
        }
        if (Lifecycle.IsServerRunning)
        {
            DiagnoseOffer(e.Injected || e.BypassInteraction ? "injected loot" : "loot", e.Host, e.OfferId, e.Kind.ToString());
        }
        if (injected)
        {
            // Our own requests (and other mods') coming through: that crop is taken care of.
            _queuedAt.Remove(e.Host.Value);
            return;
        }
        if (!Lifecycle.IsServerRunning || !e.ByPlayer || e.Guest.Value == 0 || e.Host.Value == 0)
        {
            return;
        }
        if ((wildLoot || _madeStages.Count == 0) && Planted(e.Host) == false)
        {
            // A wild plant sharing a ripe stage area harvest takes (made perennial, or left one-shot with Crops Regrow off): no area harvest from it.
            return;
        }
        HarvestSettings? settings = _harvest?.Value;
        if (settings == null || !settings.AreaHarvest || !HarvestReady())
        {
            return;
        }
        EntityInfo? crop = Spawn.Inspect(e.Host);
        if (crop == null)
        {
            return;
        }
        if (crop.TemplateName == null)
        {
            if (!_noNameLogged)
            {
                _noNameLogged = true;
                Log.Warn("Kiln gives no template name for harvested entities here, so no crop is recognized");
            }
            return;
        }
        if (!_perennialStages.Contains(crop.TemplateName))
        {
            return;
        }
        QueueAround(e.Guest, e.Host, crop, settings, e.LootAll, skipTrigger);
        SendPending();
    }

    [Subscribe]
    private void OnResult(InteractionResultEvent e)
    {
        if (_wildWatch.TryGetValue(e.Host.Value, out WildWatch? watch))
        {
            if (e.Accepted)
            {
                watch.AcceptedAt ??= Environment.TickCount64;
            }
            else if (watch.AcceptedAt == null)
            {
                _wildWatch.Remove(e.Host.Value);
                WildLine(watch, "loot declined by the game: left alone");
            }
        }
        if (!_queuedAt.Remove(e.Host.Value) || e.Accepted || _declineLines >= MaxDiagnosticLines)
        {
            return;
        }
        _declineLines++;
        Log.Info($"the game declined harvesting {Spawn.Inspect(e.Host)?.TemplateName ?? "entity " + e.Host.Value} for player {e.Guest.Value} (offer {e.OfferId})");
    }

    [Subscribe]
    private void OnStarted(ServerStartedEvent _)
    {
        _harvestReady = null;
        _missingLogged = false;
        _hitReady = null;
        _hitMissingLogged = false;
        _cropsReady = null;
        _cropsMissingLogged = false;
        _verbReady = null;
        _verbMissingLogged = false;
        _verbMissingSince = null;
        Forget();
    }

    [Subscribe]
    private void OnWorldLoaded(WorldLoadedEvent _)
    {
        Forget();
    }

    private void Forget()
    {
        _pending.Clear();
        _queuedAt.Clear();
        _hitPending.Clear();
        _hitAt.Clear();
        _terrainJobs.Clear();
        _wildWatch.Clear();
        _wildLines = 0;
        _verbSettled.Clear();
        _verbNextScan = 0;
        _verbLines = 0;
        _verbWritten = 0;
        _offerLines = 0;
        ForgetReplants();
        ForgetAreaPlanting();
    }

    private void OnTick(in TickInfo _)
    {
        StepTerrainJobs();
        StepFileCrops();
        SendPending();
        SendHits();
        StepWildWatch();
        StepUnseenHarvests();
        StepRefillWaits();
        ScanWildVerbs();
        StepReplant();
        StepAreaPlanting();
    }

    private void QueueAround(EntityId player, EntityId trigger, EntityInfo triggerCrop, HarvestSettings settings, bool lootAll, bool skipReplant = false)
    {
        long now = Environment.TickCount64;
        foreach (uint id in _queuedAt.Where(entry => now - entry.Value > QueuedForgetMilliseconds).Select(entry => entry.Key).ToList())
        {
            _queuedAt.Remove(id);
        }
        List<(EntityId Crop, uint Offer, Point3 At)> found = FindAround(trigger, triggerCrop, settings, out int regrowing, out int notOffered);
        foreach ((EntityId crop, uint _, Point3 _) in found)
        {
            // Claimed while Stop at Other Terrain reads the ground, so another harvest close by doesn't send them twice.
            _queuedAt[crop.Value] = now;
        }
        WithinTerrain(settings, triggerCrop.Position, found.Select(f => f.At).ToList(), HarvestTerrain.CropLinkMeters, kept =>
        {
            long at = Environment.TickCount64;
            var keep = kept == null ? null : new HashSet<int>(kept);
            int queued = 0;
            for (int i = 0; i < found.Count; i++)
            {
                (EntityId crop, uint offer, Point3 _) = found[i];
                if (keep != null && !keep.Contains(i))
                {
                    _queuedAt.Remove(crop.Value);
                    continue;
                }
                queued++;
                _queuedAt[crop.Value] = at;
                if (skipReplant)
                {
                    _skipReplant[crop.Value] = at;
                }
                _pending.Enqueue((player, crop, offer, lootAll));
            }
            int beyond = found.Count - queued;
            if (_harvestLines < MaxDiagnosticLines && (queued > 0 || regrowing > 0 || notOffered > 0 || beyond > 0))
            {
                _harvestLines++;
                string which = settings.HarvestAnyCrop ? "ripe crop(s)" : "ripe crop(s) of the same kind";
                double areaMeters = HarvestRules.AreaMeters(settings.AreaSizeMeters);
                Log.Info($"player {player.Value} harvested {triggerCrop.TemplateName}: {queued} more {which} in the {areaMeters:0.#} m square sent for harvest ({regrowing} regrowing, {notOffered} with no harvest offered, {beyond} beyond other terrain)");
            }
            SendPending();
        });
    }

    /// <summary>The ripe planted crops around a harvested one that area harvest takes (not already queued), with their loot offers. Changes
    /// nothing: Seedling Warning counts them before the harvest happens.</summary>
    private List<(EntityId Crop, uint Offer, Point3 At)> FindAround(EntityId trigger, EntityInfo triggerCrop, HarvestSettings settings, out int regrowing, out int notOffered)
    {
        var takes = new List<(EntityId Crop, uint Offer, Point3 At)>();
        regrowing = 0;
        notOffered = 0;
        double areaMeters = HarvestRules.AreaMeters(settings.AreaSizeMeters);
        WorldPosition center = triggerCrop.Position;
        double half = areaMeters / 2.0;
        EntityQueryResult found = Queries.EntitiesInBox(center, new WorldPosition(half, 1_000_000_000.0, half), trigger, Queries.MaxEntities);
        if (!found.Ok)
        {
            return takes;
        }
        // More entities in the box than one query returns: look at every entity with an interaction instead.
        IEnumerable<EntityId> candidates = found.Truncated ? Ecs.All<Ecs.InteractionOfferRuntime>() : found.Entities;
        bool knowsWild = CropsReady();
        foreach (EntityId candidate in candidates)
        {
            if (candidate.Value == 0 || candidate == trigger || _queuedAt.ContainsKey(candidate.Value))
            {
                continue;
            }
            EntityInfo? crop = Spawn.Inspect(candidate);
            if (crop == null || !HarvestRules.Takes(triggerCrop.TemplateName, crop.TemplateName, _perennialStages, settings.HarvestAnyCrop)
                || !HarvestRules.InSquare(center.X, center.Z, crop.Position.X, crop.Position.Z, areaMeters)
                || knowsWild && !HarvestRules.AreaTakes(Planted(candidate)))
            {
                continue;
            }
            if (!Ecs.TryGet(candidate, out Ecs.InteractionOfferRuntime offer) || offer.isDisabled)
            {
                notOffered++;
                continue;
            }
            if (Ecs.TryGet(candidate, out Ecs.InventoryEmptyState inventory) && inventory.isEmpty)
            {
                regrowing++;
                continue;
            }
            takes.Add((candidate, offer.offerId, ToPoint(crop.Position)));
        }
        return takes;
    }

    // ---- Stop at Other Terrain (1.7.0) ----------------------------------------------------------------------------------------

    // How many steps area harvest may wait for the ground query's budget before it takes the whole square, as before the setting.
    private const int TerrainSteps = 60;

    private sealed class TerrainJob(Point3 origin, IReadOnlyList<Point3> crops, double link, Action<IReadOnlyList<int>?> done)
    {
        public Point3 Origin { get; } = origin;
        public IReadOnlyList<Point3> Crops { get; } = crops;
        public double Link { get; } = link;
        public Action<IReadOnlyList<int>?> Done { get; } = done;
        public int Steps { get; set; }
    }

    private readonly List<TerrainJob> _terrainJobs = new List<TerrainJob>();

    private static Point3 ToPoint(WorldPosition p) => new Point3(p.X, p.Y, p.Z);

    /// <summary>Calls <paramref name="done"/> with the indexes of <paramref name="crops"/> reached from <paramref name="origin"/> without crossing
    /// other terrain, now or over the next steps (the ground query has a budget per step); with null (every crop) when Stop at Other Terrain is
    /// off, the ground can't be read, or it isn't read in time.</summary>
    private void WithinTerrain(HarvestSettings settings, WorldPosition origin, IReadOnlyList<Point3> crops, double link, Action<IReadOnlyList<int>?> done)
    {
        if (!settings.StopAtOtherTerrain || crops.Count == 0 || !Capabilities.Is("queries.ground"))
        {
            done(null);
            return;
        }
        var job = new TerrainJob(ToPoint(origin), crops, link, done);
        if (!StepTerrain(job))
        {
            _terrainJobs.Add(job);
        }
    }

    /// <summary>True once the job is done (its callback called).</summary>
    private bool StepTerrain(TerrainJob job)
    {
        TerrainAnswer answer = HarvestTerrain.Reachable(job.Origin, job.Crops, job.Link, new ServerPlantingWorld(this, ""));
        if (answer.Pending && ++job.Steps < TerrainSteps)
        {
            return false;
        }
        if (answer.Pending)
        {
            Log.Info($"area harvest: the ground wasn't read in time, so stop at other terrain didn't apply ({job.Crops.Count} crop(s) around)");
        }
        job.Done(answer.Pending || answer.Unjudged ? null : answer.Reached);
        return true;
    }

    private void StepTerrainJobs()
    {
        if (_terrainJobs.Count > 0)
        {
            _terrainJobs.RemoveAll(StepTerrain);
        }
    }

    private void SendPending()
    {
        while (_pending.TryPeek(out (EntityId Player, EntityId Crop, uint Offer, bool LootAll) next))
        {
            try
            {
                Gameplay.Inject.Loot(next.Player, next.Crop, next.Offer, next.LootAll, bypassInteraction: true);
            }
            catch (InvalidOperationException error) when (error.Message == TooManyPending)
            {
                // The step's request arena is full: the rest go out next step.
                break;
            }
            catch (Exception error) when (error is InvalidOperationException || error is KilnUnavailableException || error is ArgumentException)
            {
                _queuedAt.Remove(next.Crop.Value);
                Log.Warn($"could not send the harvest of entity {next.Crop.Value}: {error.Message}");
            }
            _pending.Dequeue();
        }
    }

    // ---- wild plants of the shared ripe stages ------------------------------------------------------------------------------

    /// <summary>Whether Kiln can tell planted crops from wild plants in the world being hosted (Kiln.Queries' Crops: a server world, Kiln
    /// 0.2.0-dev.32.28 or newer). Without it, wild plants of the shared ripe stages refill like planted ones, as in 1.2.0; said once per world.</summary>
    private bool CropsReady()
    {
        if (_cropsReady == true)
        {
            return true;
        }
        if (Capabilities.Is(CropsCapability) && Capabilities.Is("kiln.spawn"))
        {
            _cropsReady = true;
            Log.Info(_madeStages.Count > 0
                ? $"wild plants: removed once looted for the {_madeStages.Count} ripe stages this mod made perennial; planted crops refill"
                : "wild plants: area harvest leaves them alone");
            return true;
        }
        if (!_cropsMissingLogged)
        {
            _cropsMissingLogged = true;
            Log.Warn($"wild plants of the crops this mod changed refill like planted ones here: {CropsCapability} (Kiln's crops, a hosted world) or kiln.spawn not available");
        }
        return false;
    }

    /// <summary>Kiln's answer for an entity: true planted, false wild, null when Kiln can't tell (or the call fails), which leaves it alone.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool? Planted(EntityId entity)
    {
        try
        {
            return Crops.IsPlanted(entity);
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Starts watching a looted entity when its template is a ripe stage this mod made perennial (true when it is watched).</summary>
    private bool WatchWild(EntityId entity, string via, bool accepted, bool removePlanted = false)
    {
        if (entity.Value == 0 || _madeStages.Count == 0 && _earlyStages.Count == 0)
        {
            return false;
        }
        if (_wildWatch.TryGetValue(entity.Value, out WildWatch? known))
        {
            if (accepted)
            {
                known.AcceptedAt ??= Environment.TickCount64;
            }
            known.RemovePlanted |= removePlanted;
            return true;
        }
        if (!CropsReady())
        {
            return false;
        }
        string? template = Spawn.Inspect(entity)?.TemplateName;
        if (template == null || !_madeStages.Contains(template) && !_earlyStages.Contains(template))
        {
            return false;
        }
        long now = Environment.TickCount64;
        // The Mode at the loot decides (1.7.1): a planted crop looted in Replant or Off is removed as a one-shot crop. An early harvest (1.8.2)
        // keeps the crop growing in Replant too, so its ripe harvest replants as usual: only Off removes it.
        bool removes = _earlyStages.Contains(template) ? RemovesEarlyHarvest : RemovesAfterHarvest;
        _wildWatch[entity.Value] = new WildWatch(entity, template, via, now) { AcceptedAt = accepted ? now : null, RemovePlanted = removes || removePlanted };
        return true;
    }

    /// <summary>Each step: asks Kiln whether each watched plant is planted or wild, and removes a looted wild one once its produce has left.</summary>
    private void StepWildWatch()
    {
        if (_wildWatch.Count == 0)
        {
            return;
        }
        long now = Environment.TickCount64;
        foreach (WildWatch watch in _wildWatch.Values.ToList())
        {
            bool gone = Spawn.Inspect(watch.Plant) == null;
            bool? planted = gone ? null : Planted(watch.Plant);
            if (planted != null)
            {
                watch.LastAnswer = planted;
            }
            bool empty = !gone && Ecs.Available && Ecs.TryGet(watch.Plant, out Ecs.InventoryEmptyState inventory) && inventory.isEmpty;
            WildDecision decision = HarvestRules.DecideWild(gone, planted, empty, now - watch.Since, watch.AcceptedAt is long at ? now - at : (long?)null,
                watch.RemovePlanted);
            if (decision == WildDecision.Wait)
            {
                continue;
            }
            _wildWatch.Remove(watch.Plant.Value);
            double seconds = (now - watch.Since) / 1000.0;
            switch (decision)
            {
                case WildDecision.Planted:
                    // Every planted harvest lands here (area harvest sends dozens): Debug only.
                    Log.Debug($"{watch.Template} {watch.Plant.Value} ({watch.Via}): planted: refills");
                    break;
                case WildDecision.Gone:
                    WildLine(watch, $"gone after {seconds:0.0} s (Kiln said {Answer(watch.LastAnswer)})");
                    break;
                case WildDecision.Unknown:
                    WildLine(watch, $"Kiln couldn't tell planted from wild for {seconds:0.0} s: left alone (it refills)", warn: true);
                    break;
                case WildDecision.NotLooted:
                    WildLine(watch, $"{(watch.LastAnswer == true ? "planted" : "wild")}, but its produce never left in {seconds:0.0} s: left alone");
                    break;
                case WildDecision.Remove when watch.LastAnswer == true:
                    RemoveHarvested(watch, empty, seconds);
                    break;
                case WildDecision.Remove:
                    try
                    {
                        bool removed = Spawn.Destroy(watch.Plant);
                        WildLine(watch, removed ? $"wild: removed ({(empty ? "emptied" : "loot accepted")}, {seconds:0.0} s)" : "wild: already gone");
                    }
                    catch (Exception error) when (error is InvalidOperationException || error is KilnUnavailableException || error is ArgumentException)
                    {
                        WildLine(watch, $"wild, but not removed (it will regrow): {error.Message}", warn: true);
                    }
                    break;
            }
        }
    }

    private static string Answer(bool? planted) => planted switch { true => "planted", false => "wild", null => "nothing yet" };

    /// <summary>One line per decision at Debug; a failure at Warn (the first ones of a world).</summary>
    private void WildLine(WildWatch watch, string what, bool warn = false)
    {
        string line = $"{watch.Template} {watch.Plant.Value} ({watch.Via}): {what}";
        if (!warn || _wildLines >= WildInfoLines)
        {
            Log.Debug(line);
            return;
        }
        _wildLines++;
        Log.Warn(line);
    }

    // ---- wild plants' verb ----------------------------------------------------------------------------------------------------

    /// <summary>Whether wild plants' verb can be put back here: Kiln's tracked writes (the manifest's "writes"), the world's components and the
    /// players' positions. Said once per world when not.</summary>
    private bool VerbWriteReady()
    {
        if (_verbReady is bool known)
        {
            return known;
        }
        var missing = new List<string>();
        if (!World.Available || !Capabilities.Is("world.tracked_writes"))
        {
            missing.Add("world.tracked_writes");
        }
        if (!Ecs.Available || !Ecs.Supports<Ecs.InteractionOfferRuntime>())
        {
            missing.Add("InteractionOfferRuntime reads");
        }
        if (!Players.Available)
        {
            missing.Add("kiln.players");
        }
        if (!Capabilities.Is("queries.overlap_origins"))
        {
            missing.Add("queries.overlap_origins");
        }
        if (missing.Count > 0)
        {
            // Kiln's world services come up a few seconds after the world: said once, and only when still missing after a minute.
            long now = Environment.TickCount64;
            _verbMissingSince ??= now;
            if (!_verbMissingLogged && now - _verbMissingSince.Value >= VerbMissingWarnMilliseconds)
            {
                _verbMissingLogged = true;
                Log.Warn($"wild plants keep the Repot prompt here: {string.Join(", ", missing)} not available");
            }
            return false;
        }
        _verbReady = true;
        Log.Info($"wild plants: no Repot on wild plants of {_ownVerbs.Count} ripe stages, put back as players come near; planted crops keep it");
        return true;
    }

    /// <summary>About once a second: around each player, a wild plant of a made perennial stage that still carries the copied verb (Repot) gets
    /// its crop's own verb back through a tracked write. The game neither saves nor sends that component (seen in game: saved False, replicated
    /// False), so it is done again in each session, and a joined player's game may still show Repot. Planted crops keep Repot.</summary>
    private void ScanWildVerbs()
    {
        if (_ownVerbs.Count == 0 || !Lifecycle.IsServerRunning)
        {
            return;
        }
        long now = Environment.TickCount64;
        if (now < _verbNextScan)
        {
            return;
        }
        _verbNextScan = now + VerbScanMilliseconds;
        if (!CropsReady() || !VerbWriteReady())
        {
            return;
        }
        int started = 0;
        foreach (Player player in Players.All)
        {
            if (Players.PositionOf(player.Entity) is not WorldPosition center)
            {
                continue;
            }
            EntityQueryResult found = Queries.EntitiesInBox(center, new WorldPosition(VerbScanHalfMeters, VerbScanHalfMeters, VerbScanHalfMeters),
                player.Entity, Queries.MaxEntities);
            if (!found.Ok)
            {
                continue;
            }
            foreach (EntityId plant in found.Entities)
            {
                if (started >= VerbWritesPerScan)
                {
                    return;
                }
                if (plant.Value == 0 || _verbSettled.Contains(plant.Value))
                {
                    continue;
                }
                string? template = Spawn.Inspect(plant)?.TemplateName;
                if (template == null || !_ownVerbs.TryGetValue(template, out uint own) || !Ecs.TryGet(plant, out Ecs.InteractionOfferRuntime offer))
                {
                    _verbSettled.Add(plant.Value);
                    continue;
                }
                uint current = offer.defaultVerbId.value;
                bool? planted = current == own ? null : Planted(plant);
                if (current == own || planted == true)
                {
                    _verbSettled.Add(plant.Value);
                    continue;
                }
                if (planted == null)
                {
                    // Kiln can't tell yet: asked again at the next look.
                    continue;
                }
                _verbSettled.Add(plant.Value);
                started++;
                _ = RewriteVerb(plant, template, current, own);
            }
        }
    }

    private async System.Threading.Tasks.Task RewriteVerb(EntityId plant, string template, uint from, uint own)
    {
        string head = $"wild {template} {plant.Value}: verb {from} -> {own} (the crop's own)";
        try
        {
            WorldWriteResult result = await World.WriteField(plant, OfferComponent, "defaultVerbId.value", own);
            string line = $"{head}: {result.Status}, kept {result.Kept}, replicated {result.ReplicationTracked}, saved {result.SaveTracked}, " +
                          $"game writers {result.GameWriterCount}{(result.GameWriterCount > 0 ? " (" + string.Join(", ", result.GameWriters) + ")" : "")}" +
                          $"{(string.IsNullOrEmpty(result.Reason) ? "" : ": " + result.Reason)}";
            bool failed = !result.Ok || result.Kept == false;
            VerbLine(line, failed);
            if (!failed && ++_verbWritten == 1)
            {
                Log.Info($"wild plants: Repot taken off the first one ({template}); more go as you come near them");
            }
        }
        catch (Exception error) when (error is ArgumentException || error is KilnUnavailableException || error is InvalidOperationException)
        {
            VerbLine($"{head}: not written: {error.Message}", true);
        }
    }

    /// <summary>Each rewrite at Debug; a failed or overwritten one at Warn (the first ones of a world).</summary>
    private void VerbLine(string line, bool warn)
    {
        if (!warn || _verbLines >= WildInfoLines)
        {
            Log.Debug(line);
            return;
        }
        _verbLines++;
        Log.Warn(line);
    }

    /// <summary>Diagnostics for the Repot prompt (Debug): which event a harvest or a repot of a changed crop arrives as, with its offer and verb.</summary>
    [Subscribe]
    private void OnInteract(InteractEvent e)
    {
        if (Lifecycle.IsServerRunning)
        {
            DiagnoseOffer("interact", e.Host, e.OfferId, e.Kind.ToString());
        }
    }

    private void DiagnoseOffer(string what, EntityId host, uint offerId, string kind)
    {
        if (host.Value == 0 || _offerLines >= WildInfoLines || _ownVerbs.Count == 0 && _perennialStages.Count == 0 || !Capabilities.Is("kiln.spawn"))
        {
            return;
        }
        string? template = Spawn.Inspect(host)?.TemplateName;
        if (template == null || !_ownVerbs.ContainsKey(template) && !_perennialStages.Contains(template))
        {
            return;
        }
        _offerLines++;
        string verb = Ecs.Available && Ecs.TryGet(host, out Ecs.InteractionOfferRuntime offer) ? offer.defaultVerbId.value.ToString() : "?";
        string planted = _cropsReady == true ? Answer(Planted(host)) : "not asked";
        Log.Debug($"offer check: {what} on {template} {host.Value}: offer {offerId}, kind {kind}, verb {verb}, Kiln says {planted}");
    }

    private sealed record WildWatch(EntityId Plant, string Template, string Via, long Since)
    {
        public long? AcceptedAt { get; set; }

        public bool? LastAnswer { get; set; }

        /// <summary>Looted in Replant or Off mode (1.7.1): a planted one is removed too.</summary>
        public bool RemovePlanted { get; set; }
    }

    // ---- area harvest of plants harvested with a hit -----------------------------------------------------------------------

    /// <summary>Whether hit harvest can run in the world being hosted (asked at a harvest, as for <see cref="HarvestReady"/>).</summary>
    private bool HitReady()
    {
        if (_hitReady is bool known)
        {
            return known;
        }
        var missing = new List<string>();
        if (!Capabilities.Is("kiln.spawn"))
        {
            missing.Add("kiln.spawn (plant names)");
        }
        if (!Capabilities.Is("queries.overlap_origins"))
        {
            missing.Add("queries.overlap_origins (plants in an area)");
        }
        if (!Capabilities.Is(Harvesting.Capability))
        {
            missing.Add(Harvesting.Capability + " (harvesting hits)");
        }
        if (missing.Count > 0)
        {
            if (!_hitMissingLogged)
            {
                _hitMissingLogged = true;
                Log.Warn($"hit harvest can't run yet: {string.Join(", ", missing)} not available");
            }
            return false;
        }
        _hitReady = _hitStages.Count > 0;
        Log.Info($"hit harvest ready: {_hitStages.Count(s => !s.Value)} plant and {_hitStages.Count(s => s.Value)} tree kinds");
        return _hitReady.Value;
    }

    /// <summary>A harvest's drops arrived with a player: when they came from a planted plant harvested with a hit, hit the ripe ones around it.</summary>
    [Subscribe]
    private void OnPickup(ItemPickupEvent e)
    {
        if (Lifecycle.IsServerRunning)
        {
            // Produce arrived from a plant: it was looted, whatever looted it (a mod moving the items itself posts no loot request).
            WatchWild(e.Source, "pickup", accepted: true);
        }
        HitHarvested(e.Receiver, e.Source, "pickup");
    }

    /// <summary>A player's hit took a plant's or tree's last health (1.7.3): the felling or cutting itself, seen before any drop. In 1.7.2 the
    /// pickup of the drops was the only trigger, and it never fired in game: a felled tree's logs and a cut bamboo's drops don't arrive as a
    /// pickup from the planted stage.</summary>
    [Subscribe]
    private void OnDamaged(EntityDamagedEvent e)
    {
        if (!e.KillingBlow || e.IsWeakSpot || e.IsPlayer || e.Target.Value == 0 || !Lifecycle.IsServerRunning)
        {
            return;
        }
        EntityId player = e.OwnerPlayer.Value != 0 ? e.OwnerPlayer : e.Attacker;
        HitHarvested(player, e.Target, "felling hit");
    }

    /// <summary>A planted plant or tree of a hit stage was harvested by <paramref name="player"/>: hits the ripe ones of the same kind around it.</summary>
    private void HitHarvested(EntityId player, EntityId harvested, string via)
    {
        HarvestSettings? settings = _harvest?.Value;
        if (settings == null || !settings.AreaHarvest || !settings.HitPlants && !settings.FellTrees || !Lifecycle.IsServerRunning
            || harvested.Value == 0 || player.Value == 0 || _hitStages.Count == 0)
        {
            return;
        }
        long now = Environment.TickCount64;
        Expire(_hitAt, now);
        if (_hitAt.ContainsKey(harvested.Value))
        {
            return;
        }
        EntityInfo? source = Spawn.Inspect(harvested);
        if (source?.TemplateName == null || !_hitStages.TryGetValue(source.TemplateName, out bool tree) || (tree ? !settings.FellTrees : !settings.HitPlants)
            || !Players.IsPlayer(player) || !HitReady())
        {
            return;
        }
        _hitAt[harvested.Value] = now;
        QueueHitsAround(player, harvested, source, settings, now, via);
    }

    private void QueueHitsAround(EntityId player, EntityId harvested, EntityInfo harvestedInfo, HarvestSettings settings, long now, string via)
    {
        double areaMeters = HarvestRules.AreaMeters(settings.AreaSizeMeters);
        WorldPosition center = harvestedInfo.Position;
        double half = areaMeters / 2.0;
        EntityQueryResult found = Queries.EntitiesInBox(center, new WorldPosition(half, 1_000_000_000.0, half), harvested, Queries.MaxEntities);
        if (!found.Ok)
        {
            HitSeenLine($"{via} of {harvestedInfo.TemplateName} {harvested.Value} by player {player.Value}: the area query failed");
            return;
        }
        var plants = new List<(EntityId Root, Point3 At)>();
        // Kiln's crop answer for the stage itself: after the killing blow its root may no longer offer a hit, so TargetOf alone missed it.
        bool? plantedAnswer = Planted(harvested);
        bool planted = plantedAnswer == true;
        foreach (EntityId candidate in found.Entities)
        {
            EntityInfo? info = candidate.Value == 0 ? null : Spawn.Inspect(candidate);
            if (info?.TemplateName == null || !_hitRoots.TryGetValue(info.TemplateName, out string? stage)
                || !HarvestRules.InSquare(center.X, center.Z, info.Position.X, info.Position.Z, areaMeters))
            {
                continue;
            }
            HarvestResult target = Harvesting.TargetOf(candidate);
            if (target.Target == harvested)
            {
                planted = true;
                continue;
            }
            if (!target.Ok || !target.Planted)
            {
                continue;
            }
            // Only the ripe stage: an earlier one gives fewer drops (a young tree, a small Aloe).
            if (target.TemplateName == stage && !_hitAt.ContainsKey(target.Target.Value)
                && HarvestRules.TakesHit(harvestedInfo.TemplateName, stage, _hitStages, settings.HarvestAnyCrop, settings.FellTrees))
            {
                plants.Add((candidate, ToPoint(info.Position)));
            }
        }
        if (!planted)
        {
            // A wild plant of the same kind: area harvest is for planted ones only.
            if (plantedAnswer == null)
            {
                HitSeenLine($"{via} of {harvestedInfo.TemplateName} {harvested.Value} by player {player.Value}: Kiln couldn't tell whether it was planted, nothing else hit");
            }
            return;
        }
        double link = _hitStages.TryGetValue(harvestedInfo.TemplateName!, out bool tree) && tree ? HarvestTerrain.TreeLinkMeters : HarvestTerrain.CropLinkMeters;
        WithinTerrain(settings, center, plants.Select(p => p.At).ToList(), link, kept =>
        {
            var keep = kept == null ? null : new HashSet<int>(kept);
            int sent = 0;
            for (int i = 0; i < plants.Count; i++)
            {
                if (keep == null || keep.Contains(i))
                {
                    sent++;
                    _hitPending.Enqueue((player, plants[i].Root));
                }
            }
            if (_hitLines < MaxDiagnosticLines)
            {
                _hitLines++;
                string which = settings.HarvestAnyCrop ? "ripe planted plant(s)" : "ripe planted plant(s) of the same kind";
                Log.Info($"player {player.Value} harvested {harvestedInfo.TemplateName} ({via}): {sent} more {which} in the {areaMeters:0.#} m square sent for a harvesting hit ({plants.Count - sent} beyond other terrain)");
            }
        });
    }

    /// <summary>Why a hit harvest of a hit stage went no further: the first lines of a world at Info, then Debug.</summary>
    private void HitSeenLine(string line)
    {
        if (_hitLines++ < MaxDiagnosticLines)
        {
            Log.Info("hit harvest: " + line);
        }
        else
        {
            Log.Debug("hit harvest: " + line);
        }
    }

    private void SendHits()
    {
        int sent = 0;
        long now = Environment.TickCount64;
        while (sent < HitsPerStep && _hitPending.TryDequeue(out (EntityId Player, EntityId Plant) next))
        {
            HarvestResult result;
            try
            {
                result = Harvesting.Hit(next.Plant, next.Player);
            }
            catch (Exception error) when (error is InvalidOperationException || error is KilnUnavailableException)
            {
                if (_hitFailLines < MaxDiagnosticLines)
                {
                    _hitFailLines++;
                    Log.Warn($"could not send the harvesting hit on entity {next.Plant.Value}: {error.Message}");
                }
                continue;
            }
            if (result.Ok)
            {
                // Its drops come back as pickups from that plant: they set off nothing more.
                _hitAt[result.Target.Value] = now;
                sent++;
            }
            else if (_hitFailLines < MaxDiagnosticLines)
            {
                _hitFailLines++;
                Log.Info($"no harvesting hit on {result.DisplayName} ({next.Plant.Value}): {result.Status} {result.Reason}");
            }
        }
    }

    private static void Expire(Dictionary<uint, long> stamps, long now)
    {
        if (stamps.Count == 0)
        {
            return;
        }
        foreach (uint id in stamps.Where(entry => now - entry.Value > QueuedForgetMilliseconds).Select(entry => entry.Key).ToList())
        {
            stamps.Remove(id);
        }
    }

    // ---- settings window -----------------------------------------------------------------------------------------------------

    private void OpenWindowOnKey()
    {
        if (!Ui.Available)
        {
            return;
        }
        // Laid out for Kiln's game look (mod API 0.2.35+: the game's UI scale and 21-unit text): Kiln's compact widgets, a size in UI units
        // that fits every row at the default text size, and Kiln remembering where the player left it and how big.
        _window = Ui.Window(Context.Info.Name, DrawWindow, new UiWindowOptions
        {
            Interactive = true,
            StartOpen = false,
            Width = WindowWidth,
            Height = WindowHeight,
            PlacementId = WindowPlacementId,
            RememberPlacement = true,
            ClassicLook = false,
        });
        _windowKey = KeyBindings.Register(WindowBindingId, WindowDefaultKey, () => _window?.Toggle(), "Open Perennial Crops Settings", Context.Info.Name);
    }

    // Two columns since 1.4.6, each as wide as the one-column window the player had sized (483.5 x 991.5), with the gap between them (1.4.6); since 1.4.8 the size Fuzen gave the two-column window (1027.5 x 1043.5); a new
    // placement id so the size remembered for the one-column window doesn't squeeze this one.
    private const float WindowWidth = 1027.5f;
    private const float WindowHeight = 1043.5f;
    private const float ColumnGap = 24f;
    private const string WindowPlacementId = "settings-columns";
    private static readonly UiWidgetOptions Compact = new() { Compact = true };
    private static readonly UiWidgetOptions CompactDisabled = new() { Compact = true, Disabled = true };

    // An entry that holds the server's value can't be changed while connected: drawn disabled.
    private static UiWidgetOptions OptionsFor(ConfigFile? file, string key) => file?.IsFromServer(key) == true ? CompactDisabled : Compact;

    private static void ServerNote(UiDraw ui)
    {
        ui.TextDisabled("Set By The Server");
        ui.Tooltip("You joined a server: its settings apply and can't be changed here. They come back to yours when you leave.");
    }
    private static readonly UiSliderScale TimeScale = UiSliderScale.Log(CropSettings.MinSeconds, CropSettings.MaxSeconds);

    // Slider values shown while dragged or on their way to the config (render thread only).
    private readonly Dictionary<string, float> _shownValues = new();

    /// <summary>Runs on the render thread: reads the settings' current values and posts every change to the tick thread, which writes the file.
    /// Every setting of Kiln's settings page shows here; one that doesn't apply with the current choices is greyed, under its group's muted "Applies" line.</summary>
    private void DrawWindow(UiDraw ui)
    {
        if (ui.KeyPressed(UiKey.Escape, claim: true))
        {
            _window?.Hide();
            return;
        }
        // The file's values: a [RequiresRestart] setting keeps its running value until the next start, so the window showed the old one (1.7.0).
        CropSettings? crops = _fileCrops ?? _crops?.Value;
        HarvestSettings? harvest = _harvest?.Value;
        if (crops == null || harvest == null)
        {
            return;
        }
        if (!UiWidgets.Available)
        {
            ui.TextWrapped("Kiln's widgets are not available here. The same settings are in the Kiln menu.");
            return;
        }

        // A crop change waiting for a restart, at the top of the window over both columns (1.7.0). Kiln can't change a mod window's title
        // while it is open (UiWindow.Retitle is Kiln's own), which would have been the place.
        bool differs = _bootCrops != null && !SameCrops(_bootCrops, crops, _modeLive);
        if (_crops?.ServerValues.Count > 0 && (_serverCropsDiffer || differs))
        {
            ui.Text(new Color(255, 190, 80, 255), "Server Uses Other Crop Settings");
            ui.Tooltip("The server started with other crop settings than this game, which shows the ones it started with. Crops can look or regrow wrongly here. Leave the server, set the same crop settings as the server's, then restart the game.");
        }
        else if (differs)
        {
            ui.Text(new Color(255, 190, 80, 255), "Restart the Game to Apply Some Changes");
            ui.Tooltip(_modeLive
                ? "Sync Growth Time, Growth Time and Hide While Regrowing apply at the next start of the game."
                : "Mode to or from Regrow, Sync Growth Time, Growth Time, Regrowth Time and Hide While Regrowing apply at the next start of the game.");
        }

        // Two columns since 1.4.6: the crop, harvest and replanting settings on the left, Area Planting on the right. Each column scrolls on its
        // own when the window is made smaller.
        UiCursor start = ui.Cursor;
        float gap = ColumnGap * ui.Scale;
        float columnWidth = Math.Max(200f * ui.Scale, (start.AvailWidth - gap) / 2f);
        float columnHeight = Math.Max(120f * ui.Scale, start.AvailHeight);
        if (ui.BeginChild("left", columnWidth, columnHeight))
        {
            DrawCropsAndHarvest(ui, crops, harvest);
        }
        ui.EndChild();
        ui.SameLine(0f, gap);
        if (ui.BeginChild("right", columnWidth, columnHeight))
        {
            if (_planting?.Value is PlantingSettings planting)
            {
                DrawPlanting(ui, planting);
            }
        }
        ui.EndChild();
    }

    private void DrawCropsAndHarvest(UiDraw ui, CropSettings crops, HarvestSettings harvest)
    {
        // Joined to a Kiln server: its crop and harvest settings run here and can't be changed (they are [Synced]).
        bool serverCrops = _crops?.ServerValues.Count > 0;
        bool serverHarvest = _harvest?.ServerValues.Count > 0;
        _sliderLabelWidth = WidestLabel(ui, "Regrowth Time", "Confirm Window", "Growth Time", "Harvest Area Size");
        ui.SectionDivider("Crops");
        if (serverCrops)
        {
            ServerNote(ui);
        }
        // Mod Enabled is left to Kiln's menu (1.6.3): turning the mod off there does the same.
        int cropMode = Choice(ui, _crops, "mode", null, (int)crops.Mode, CropModeLabels,
            "What happens to a planted crop when you harvest it.\nRegrow: it stays and produces again after Regrowth Time. No seedling used.\n"
            + "Replant: it is used up, and one of its seedlings is planted in its spot for you.\nOff: it is used up, as in the game.\n"
            + "Switching applies at once. Area harvest works in every mode.");
        if (cropMode != (int)crops.Mode)
        {
            Change(_crops, "mode", (CropMode)cropMode);
        }
        bool regrow = (CropMode)cropMode == CropMode.Regrow;
        bool replant = (CropMode)cropMode == CropMode.Replant;
        // Settings for every Mode first, then each group that only applies sometimes, led by its "Applies" line and greyed while it
        // doesn't apply (1.7.0): with the line under the group, Seedling Warning read as a Regrow setting.
        bool sync = crops.SyncGrowthTime;
        Toggle(ui, _crops, "syncGrowthTime", "Sync Growth Time", sync, "Every planted crop and tree takes Growth Time to ripen. Off: each keeps the game's own growth time.");
        Hint(ui, "Applies with Sync Growth Time On");
        TimeSlider(ui, _crops, "growthSeconds", "Growth Time", crops.GrowthSeconds, "From planting to ripe, before soil and world growth speed.", inactive: !sync);
        Hint(ui, "Applies in Regrow and Replant Modes");
        if (_planting?.Value is PlantingSettings heldPlanting)
        {
            Toggle(ui, _planting, "holdToSkipReplant", "Hold to Harvest Once", heldPlanting.HoldToSkipReplant,
                "Hold Interact on a ripe crop to harvest it, and the ones Area Harvest takes, one last time.\nRegrow: they are removed instead of regrowing.\n"
                + "Replant: they are not replanted.", inactive: !regrow && !replant);
        }
        Hint(ui, "Applies in Regrow Mode");
        TimeSlider(ui, _crops, "regrowthSeconds", "Regrowth Time", crops.RegrowthSeconds, "How long a harvested crop takes to produce again.", inactive: !regrow);
        Toggle(ui, _crops, "hideWhileRegrowing", "Hide While Regrowing", crops.HideWhileRegrowing, "A harvested crop hides its ripe model until it has produce again.", inactive: !regrow);
        Hint(ui, "Applies in Every Mode");
        Toggle(ui, _harvest, "unripeWarning", "Unripe Warning", harvest.UnripeWarning, "Harvesting a crop by hand before it is fully grown is refused once with a warning. Harvest it again to go ahead.");
        Hint(ui, "Applies in Replant Mode");
        Toggle(ui, _harvest, "seedlingWarning", "Seedling Warning", harvest.SeedlingWarning, "Harvesting a crop by hand when you lack the seedlings to replant all it would take (area harvest included) is refused once with a warning. Harvest it again to go ahead.", inactive: !replant);
        Hint(ui, "Applies with a Warning On");
        Slider(ui, _harvest, "confirmSeconds", "Confirm Window", harvest.ConfirmSeconds, HarvestSettings.MinConfirmSeconds, HarvestSettings.MaxConfirmSeconds, 1f, "%.0f s",
            v => (int)Math.Round(v), "How long after a warning harvesting the same crop again goes ahead.", inactive: !harvest.UnripeWarning && (!replant || !harvest.SeedlingWarning));
        ui.SectionDivider("Area Harvest");
        if (serverHarvest)
        {
            ServerNote(ui);
        }
        // One control for Area Harvest and Harvest Any Crop (1.6.2): both keys stay in the file, Off keeps Harvest Any Crop as it was.
        int areaHarvest = !harvest.AreaHarvest ? 0 : harvest.HarvestAnyCrop ? 2 : 1;
        int pickedHarvest = Choice(ui, _harvest, "areaHarvest", null, areaHarvest, AreaHarvestLabels,
            "Harvesting a planted crop by hand also harvests the ripe ones around it.\nSame Kind: only crops of the kind you harvested.\nAny Crop: every ripe planted crop around.");
        if (pickedHarvest != areaHarvest)
        {
            Change(_harvest, "areaHarvest", pickedHarvest != 0);
            if (pickedHarvest != 0)
            {
                Change(_harvest, "harvestAnyCrop", pickedHarvest == 2);
            }
        }
        Toggle(ui, _harvest, "hitPlants", "Hit Plants (Experimental)", harvest.HitPlants, "Harvesting a planted Aloe, cactus, yucca, bush or bamboo with a hit also hits the ripe ones around it.");
        Toggle(ui, _harvest, "fellTrees", "Fell Trees (Experimental)", harvest.FellTrees, "Felling a planted tree also fells the grown planted trees around it.");
        Toggle(ui, _harvest, "protectGrowingCrops", "Protect Growing Crops", harvest.ProtectGrowingCrops, "Other mods (Kiln Auto Loot, area harvest mods) can't harvest a planted crop before it is ripe, which would destroy it. Your own hand harvest still can.");
        Toggle(ui, _harvest, "stopAtOtherTerrain", "Stop at Other Terrain", harvest.StopAtOtherTerrain, "Area harvest stops where the ground changes (other soil, rock, a drop), so only the field you harvest in is taken, not one beyond it.", inactive: !harvest.AreaHarvest);
        Slider(ui, _harvest, "areaSizeMeters", "Harvest Area Size", (float)HarvestRules.AreaMeters(harvest.AreaSizeMeters),
            (float)HarvestRules.MinAreaMeters, (float)HarvestRules.MaxAreaMeters, 1f, "%.0f m", v => (double)v, "Side length of the square around the crop you harvest.");

        ui.SectionDivider("Debug");
        Toggle(ui, _harvest, "debugMode", "Debug Mode", harvest.DebugMode, "Writes the seedling counts behind each Seedling Toast and Area Planting payment to kiln.log.");
    }

    // The caption of a group that applies only with some choices: always shown, so the layout doesn't move; the greyed rows say it doesn't apply.
    private static void Hint(UiDraw ui, string text)
    {
        ui.Spacing();
        ui.TextDisabled(text);
    }

    private static readonly string[] CropModeLabels = { "Regrow", "Replant", "Off" };
    private static readonly string[] AreaHarvestLabels = { "Off", "Same Kind", "Any Crop" };
    private static readonly string[] AreaPlantingLabels = { "Off", "Grid", "Row", "Fill Plot" };
    private static readonly string[] SeedlingSourceLabels = { "Off", "Base Storage", "Linked Chests" };

    private static readonly string[] PlantingModeLabels = { "Grid", "Row", "Fill Plot" };

    /// <summary>Area Planting: the player's own settings (each player's game keeps its own).</summary>
    private void DrawPlanting(UiDraw ui, PlantingSettings planting)
    {
        _sliderLabelWidth = WidestLabel(ui, "Grid Width", "Grid Length", "Row Length", "Max Plants", "Crop Spacing", "Tree Spacing");
        ui.SectionDivider("Area Planting");
        if (PlantingConflict() is string other)
        {
            // 1.7.2: another grid-planting mod is loaded, so Area Planting stays off whatever is picked below.
            ui.Text(new Color(255, 190, 80, 255), PlantingConflicts.Label(other));
            ui.Tooltip($"{other} plants its own patterns through the game's placement, which would set off Area Planting at every spot it plants. Area Planting stays off while it is loaded.");
        }
        // One control for Area Planting and its Mode (1.6.2): both keys stay in the file, so Off keeps the pattern and Toggle Area Planting brings it back.
        int mode = Math.Clamp((int)planting.PlantingMode, 0, PlantingModeLabels.Length - 1);
        int areaPlanting = planting.AreaPlanting ? mode + 1 : 0;
        int pickedPlanting = Choice(ui, _planting, "areaPlanting", null, areaPlanting, AreaPlantingLabels,
            "Planting a seedling by hand also plants the spots around it.\nGrid: Grid Width x Grid Length around the seedling.\nRow: Row Length the way you look.\n"
            + "Fill Plot: the connected spots of the same soil, up to Max Plants.");
        if (pickedPlanting != areaPlanting)
        {
            Change(_planting, "areaPlanting", pickedPlanting != 0);
            if (pickedPlanting != 0)
            {
                mode = pickedPlanting - 1;
                Change(_planting, "plantingMode", (PlantingMode)mode);
            }
        }
        PlantingMode current = (PlantingMode)mode;
        bool plantingOn = pickedPlanting != 0;
        // Settings for every pattern first, then each pattern's own, led by its "Applies" line and greyed while it doesn't apply (1.7.0).
        Slider(ui, _planting, "cropSpacing", "Crop Spacing", (float)AreaPlanner.ClampSpacing(planting.CropSpacing), (float)AreaPlanner.MinSpacing,
            (float)AreaPlanner.MaxSpacing, (float)AreaPlanner.SpacingStep, "%.2f m", v => AreaPlanner.ClampSpacing(v), "Distance between planted crops.");
        Slider(ui, _planting, "treeSpacing", "Tree Spacing", (float)AreaPlanner.ClampSpacing(planting.TreeSpacing), (float)AreaPlanner.MinSpacing,
            (float)AreaPlanner.MaxSpacing, (float)AreaPlanner.SpacingStep, "%.2f m", v => AreaPlanner.ClampSpacing(v), "Distance between planted tree saplings.");
        Toggle(ui, _planting, "allowCloserThanVanilla", "Allow Closer Than Vanilla", planting.AllowCloserThanVanilla, "Spacing goes down to 0.5 m and crops are planted closer to each other than the game lets you plant by hand. Off: no closer than 0.75 m to a crop.");
        if (!planting.AllowCloserThanVanilla && (AreaPlanner.ClampSpacing(planting.CropSpacing) < AreaPlanner.CropClearance
                                                  || AreaPlanner.ClampSpacing(planting.TreeSpacing) < AreaPlanner.CropClearance))
        {
            ui.TextDisabled("Spacing Below 0.75 m Uses 0.75 m");
        }
        if (!planting.AllowCloserThanVanilla && HeldSeedlingNeeds(planting) is double needs)
        {
            // 1.7.2: the held seedling needs more room than its spacing (its placement blocker), so its spacing is that.
            ui.TextDisabled(string.Create(CultureInfo.InvariantCulture, $"Held Seedling Needs {needs:0.##} m"));
            ui.Tooltip("The game keeps this much room around this seedling, so Area Planting spaces it at least this far apart.");
        }
        Toggle(ui, _planting, "sameSoilOnly", "Same Soil Only", planting.SameSoilOnly, "Plants only on the soil the seedling you planted stands on.");
        Toggle(ui, _planting, "snapToRows", "Snap To Rows", planting.SnapToRows, "Aiming next to a planted crop lines the pattern, and the seedling you plant, up with its rows.");
        Toggle(ui, _planting, "naturalPlanting", "Natural Planting", planting.NaturalPlanting, "Each plant is nudged a little off the grid, like planting by hand. The rows stay roughly aligned.");
        Toggle(ui, _planting, "showPreview", "Show Preview", planting.ShowPreview, "Marks the spots on the ground while you hold a seedling: green planted, yellow beyond your seedlings, red blocked.");
        bool grid = plantingOn && current == PlantingMode.Grid;
        bool row = plantingOn && current == PlantingMode.Row;
        bool fill = plantingOn && current == PlantingMode.FillPlot;
        Hint(ui, "Applies in Grid Mode");
        Slider(ui, _planting, "gridWidth", "Grid Width", planting.GridWidth, AreaPlanner.MinSide, AreaPlanner.MaxSide, 1f, "%.0f",
            v => (int)Math.Round(v), "Spots across, the planted seedling in the middle.", inactive: !grid);
        Slider(ui, _planting, "gridLength", "Grid Length", planting.GridLength, AreaPlanner.MinSide, AreaPlanner.MaxSide, 1f, "%.0f",
            v => (int)Math.Round(v), "Spots along the way you look, the planted seedling in the middle.", inactive: !grid);
        Hint(ui, "Applies in Row Mode");
        Slider(ui, _planting, "rowLength", "Row Length", planting.RowLength, AreaPlanner.MinRow, AreaPlanner.MaxRow, 1f, "%.0f",
            v => (int)Math.Round(v), "Spots in the row, the planted seedling first.", inactive: !row);
        Hint(ui, "Applies in Grid and Row Modes");
        Toggle(ui, _planting, "stopAtOtherTerrain", "Stop at Other Terrain", planting.StopAtOtherTerrain, "Grid and Row stop where the ground changes (other soil, rock, a drop), so only the field you aim at is planted, not one beyond it.", inactive: !grid && !row);
        Hint(ui, "Applies in Fill Plot Mode");
        Slider(ui, _planting, "maxPlants", "Max Plants", planting.MaxPlants, AreaPlanner.MinPlants, AreaPlanner.MaxPlantsLimit, 1f, "%.0f",
            v => (int)Math.Round(v), "The most seedlings Fill Plot plants at once.", inactive: !fill);

        // Each player's own seedling sources, for Auto Replant and Area Planting alike (1.5.4: they had a pair each).
        ui.SectionDivider("Seedlings");
        ui.TextDisabled("Sources After Your Backpack");
        // One control for both sources (1.6.2): Linked Chests includes Base Storage.
        int sources = planting.PlantFromLinkedChests ? 2 : planting.PlantFromBaseStorage ? 1 : 0;
        int pickedSources = Choice(ui, _planting, "plantFromLinkedChests", null, sources, SeedlingSourceLabels,
            "Where Replant mode and Area Planting look for seedlings once your backpack runs out.\nOff: your backpack only.\n"
            + "Base Storage: then the storage of the base you harvest or plant in.\nLinked Chests: then your Streamlined Logistics linked chests, then base storage.");
        if (pickedSources != sources)
        {
            Change(_planting, "plantFromLinkedChests", pickedSources == 2);
            Change(_planting, "plantFromBaseStorage", pickedSources != 0);
        }
        Toggle(ui, _planting, "seedlingToasts", "Seedling Toasts", planting.SeedlingToasts, "After Replant mode or Area Planting uses your seedlings, a notification says which, how many, and how many you have left.");
    }

    /// <summary>The room the held seedling needs, when it is more than the spacing set for it (crop or tree) and the game's clearance; else null.</summary>
    private double? HeldSeedlingNeeds(PlantingSettings planting)
    {
        if (!GameInput.Available || GameInput.HeldItem is not ItemId held || NameOf(held) is not string name || !AreaPlanner.IsSeedling(name))
        {
            return null;
        }
        double footprint = FootprintOf(held);
        double spacing = AreaPlanner.ClampSpacing(AreaPlanner.IsTree(name) ? planting.TreeSpacing : planting.CropSpacing);
        return footprint > Math.Max(spacing, AreaPlanner.CropClearance) ? footprint : null;
    }

    private void Toggle(UiDraw ui, ConfigFile? file, string key, string label, bool current, string tip, bool inactive = false)
    {
        bool on = current;
        if (ui.Toggle(label, ref on, inactive ? CompactDisabled : OptionsFor(file, key)))
        {
            Change(file, key, on);
        }
        ui.Tooltip(tip);
    }

    /// <summary>A multi-state switch: every choice in view as a row of buttons, the chosen one in the game's gold-trimmed stone, then the label.
    /// Returns the index picked this frame, else <paramref name="current"/>; the caller writes the keys behind it.</summary>
    private static int Choice(UiDraw ui, ConfigFile? file, string key, string? label, int current, string[] labels, string tip)
    {
        bool disabled = file?.IsFromServer(key) == true;
        int picked = current;
        float scale = Math.Max(ui.Scale, 0.01f);
        for (int i = 0; i < labels.Length; i++)
        {
            if (i > 0)
            {
                ui.SameLine(0f, 4f * scale);
            }
            // Each button fits its word (Width in UI units; 0 would make it at least 170).
            float width = ui.MeasureText(labels[i], 0f).Width / scale + ChoicePadding;
            var options = new UiWidgetOptions { Compact = true, Disabled = disabled, Width = width, Selected = i == current };
            if (ui.ActionButton($"{labels[i]}##{key}.{i}", i == current ? UiButtonKind.Primary : UiButtonKind.Secondary, options) && i != current)
            {
                picked = i;
            }
            ui.Tooltip(tip);
        }
        // No label where the section's header already says what the choice is (1.6.3).
        if (!string.IsNullOrEmpty(label))
        {
            ui.SameLine(0f, 10f * scale);
            ui.Text(label);
            ui.Tooltip(tip);
        }
        return picked;
    }

    private const float ChoicePadding = 36f;

    private void TimeSlider(UiDraw ui, ConfigFile? file, string key, string label, int current, string tip, bool inactive = false)
    {
        SliderLabel(ui, label, tip);
        float value = Shown(key, current);
        bool changed = ui.ValueSlider($"##{key}", ref value, TimeScale, 1f, "%.0f s", SliderOptionsFor(file, key, inactive));
        Commit(ui, file, key, changed, value, v => (int)Math.Round(v));
        ui.Tooltip(tip);
    }

    private void Slider(UiDraw ui, ConfigFile? file, string key, string label, float current, float min, float max, float step, string format,
        Func<float, object> convert, string tip, bool inactive = false)
    {
        SliderLabel(ui, label, tip);
        float value = Shown(key, current);
        bool changed = ui.ValueSlider($"##{key}", ref value, min, max, step, format, SliderOptionsFor(file, key, inactive));
        Commit(ui, file, key, changed, value, convert);
        ui.Tooltip(tip);
    }

    // Sliders have their name on the left again (1.7.0; 1.6.3 put it after the value), padded to the column's widest slider name so every
    // track starts and every value ends at the same x. The width (UI units) covers the slider and its value: Kiln gives the track what the
    // padding and the widest value text ("86400 s", about 71 units) leave. Harvest Area Size (about 153 units) + the gap + 215 fits the
    // left column at the default window size; wider pushes its value past the column's edge.
    private const float SliderWidth = 215f;
    private const float SliderLabelGap = 14f;
    private static readonly UiWidgetOptions SliderCompact = new() { Compact = true, Width = SliderWidth };
    private static readonly UiWidgetOptions SliderCompactDisabled = new() { Compact = true, Disabled = true, Width = SliderWidth };

    // The widest slider name of the column being drawn, in pixels; set at the start of each column.
    private float _sliderLabelWidth;

    private static float WidestLabel(UiDraw ui, params string[] labels)
    {
        float widest = 0f;
        foreach (string label in labels)
        {
            widest = Math.Max(widest, ui.MeasureText(label, 0f).Width);
        }
        return widest;
    }

    private static UiWidgetOptions SliderOptionsFor(ConfigFile? file, string key, bool inactive) =>
        inactive || file?.IsFromServer(key) == true ? SliderCompactDisabled : SliderCompact;

    private void SliderLabel(UiDraw ui, string label, string tip)
    {
        ui.Text(label);
        ui.Tooltip(tip);
        float padding = Math.Max(0f, _sliderLabelWidth - ui.MeasureText(label, 0f).Width);
        ui.SameLine(0f, padding + SliderLabelGap * Math.Max(ui.Scale, 0.01f));
    }

    // The value shown: the one being dragged or sent, until the config holds it.
    private float Shown(string key, float current)
    {
        if (_shownValues.TryGetValue(key, out float shown))
        {
            if (Math.Abs(shown - current) < 0.5f)
            {
                _shownValues.Remove(key);
            }
            return shown;
        }
        return current;
    }

    // A drag is written once, when it ends; a click, a key or a typed value at once.
    private void Commit(UiDraw ui, ConfigFile? file, string key, bool changed, float value, Func<float, object> convert)
    {
        UiWidgetState state = ui.LastWidget;
        if (changed)
        {
            _shownValues[key] = value;
        }
        if (state.Committed || state.GestureEnd || (changed && !state.Active))
        {
            float sent = _shownValues.TryGetValue(key, out float held) ? held : value;
            Change(file, key, convert(sent));
        }
    }

    /// <summary>1.5.4 merged Replant From Linked Chests and Replant From Base Storage (server) into the player's own From Linked Chests and From
    /// Base Storage. Once per game: a replant source the server file had off switches this game's own source off too, so storage that was not
    /// used is not used now. Kiln keeps the old keys in the file, so a marker in the data folder says it was done.</summary>
    private void MigrateReplantSources()
    {
        string marker = Path.Combine(Context.DataDirectory, "seedling-sources-merged");
        if (_harvest == null || _planting == null || File.Exists(marker))
        {
            return;
        }
        try
        {
            if (File.Exists(_harvest.FilePath))
            {
                var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
                using JsonDocument old = JsonDocument.Parse(File.ReadAllText(_harvest.FilePath), options);
                var switchedOff = new List<string>();
                foreach ((string oldKey, string newKey, string label) in new[]
                {
                    ("replantFromLinkedChests", "plantFromLinkedChests", "From Linked Chests"),
                    ("replantFromBaseStorage", "plantFromBaseStorage", "From Base Storage"),
                })
                {
                    if (old.RootElement.TryGetProperty(oldKey, out JsonElement value) && value.ValueKind == JsonValueKind.False
                        && _planting.Get(newKey) is true)
                    {
                        Change(_planting, newKey, false);
                        switchedOff.Add(label);
                    }
                }
                if (switchedOff.Count > 0)
                {
                    Log.Info($"seedling sources merged (1.5.4): {string.Join(" and ", switchedOff)} switched off, as its Replant From setting was");
                }
            }
            Directory.CreateDirectory(Context.DataDirectory);
            File.WriteAllText(marker, "1.5.4");
        }
        catch (Exception error) when (error is IOException || error is JsonException || error is UnauthorizedAccessException)
        {
            Log.Warn($"the old replant sources could not be read ({error.Message}): Seedlings' From Linked Chests and From Base Storage kept as they are");
        }
    }

    private const string ModeMarker = "mode-merged";

    /// <summary>1.6.2 replaced Crops Regrow (perennial-crops.json) and Auto Replant (perennial-crops-server.json) with Mode. Until it is migrated
    /// (marker in the data folder), the mode the old keys give: Crops Regrow on (or missing) = Regrow, else Auto Replant on = Replant, else Off.
    /// Kiln keeps the old keys in the files. Null once migrated, or when there is nothing to read.</summary>
    private CropMode? OldMode(ConfigFile crops, ConfigFile harvest)
    {
        if (File.Exists(Path.Combine(Context.DataDirectory, ModeMarker)))
        {
            return null;
        }
        try
        {
            bool? regrow = ReadOldBool(crops.FilePath, "cropsRegrow");
            if (regrow == null)
            {
                // A new install (no old key): the default Mode stays.
                return null;
            }
            return regrow.Value ? CropMode.Regrow : ReadOldBool(harvest.FilePath, "autoReplant") == true ? CropMode.Replant : CropMode.Off;
        }
        catch (Exception error) when (error is IOException || error is JsonException || error is UnauthorizedAccessException)
        {
            Log.Warn($"the old Crops Regrow and Auto Replant could not be read ({error.Message}): Mode kept as it is");
            return null;
        }
    }

    private static bool? ReadOldBool(string path, string key)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        using JsonDocument file = JsonDocument.Parse(File.ReadAllText(path), options);
        return file.RootElement.TryGetProperty(key, out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean() : null;
    }

    /// <summary>Once per game: writes the Mode the old settings give (OnBoot already used it) and the marker.</summary>
    private void MigrateMode()
    {
        if (_crops == null || _harvest == null)
        {
            return;
        }
        CropMode? old = OldMode(_crops, _harvest);
        if (old is CropMode mode && _crops.Value.Mode != mode)
        {
            if (!_crops.TrySet("mode", mode, out string? error))
            {
                Log.Warn($"Mode not migrated: {error}");
                return;
            }
            Log.Info($"Crops Regrow and Auto Replant merged into Mode (1.6.2): Mode {mode}");
        }
        try
        {
            Directory.CreateDirectory(Context.DataDirectory);
            File.WriteAllText(Path.Combine(Context.DataDirectory, ModeMarker), "1.6.2");
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            Log.Warn($"the Mode migration marker could not be written ({error.Message})");
        }
    }

    private void Change(ConfigFile? file, string key, object value)
    {
        if (file == null || file.IsFromServer(key))
        {
            return;
        }
        Context.Scheduler.Post(() =>
        {
            if (!file.TrySet(key, value, out string? error))
            {
                Log.Warn($"{key} not saved: {error}");
            }
            if (ReferenceEquals(file, _crops))
            {
                RefreshFileCrops();
            }
        });
    }

    // The crop settings as the file holds them, for the window (tick thread writes, render thread reads): a [RequiresRestart] setting keeps
    // its running value until the next start, so _crops.Value still had the old one, the window showed it, and Sync Growth Time's
    // change raised no restart notice (1.7.0).
    private volatile CropSettings? _fileCrops;
    private long _fileCropsAt;
    private const long FileCropsMilliseconds = 250;

    private void RefreshFileCrops()
    {
        if (_crops == null)
        {
            return;
        }
        CropSettings shown = Copy(_crops.Value);
        try
        {
            foreach (ConfigEntry entry in _crops.Entries)
            {
                if (!entry.PendingRestart)
                {
                    continue;
                }
                string? text = Convert.ToString(entry.FileValue, CultureInfo.InvariantCulture);
                switch (entry.Path)
                {
                    case "enabled" when bool.TryParse(text, out bool enabled):
                        shown.Enabled = enabled;
                        break;
                    case "syncGrowthTime" when bool.TryParse(text, out bool sync):
                        shown.SyncGrowthTime = sync;
                        break;
                    case "growthSeconds" when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double growth):
                        shown.GrowthSeconds = (int)Math.Round(growth);
                        break;
                    case "regrowthSeconds" when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double regrowth):
                        shown.RegrowthSeconds = (int)Math.Round(regrowth);
                        break;
                    case "hideWhileRegrowing" when bool.TryParse(text, out bool hide):
                        shown.HideWhileRegrowing = hide;
                        break;
                }
            }
        }
        catch (Exception error) when (error is InvalidOperationException || error is KilnUnavailableException)
        {
            // The running values, as before.
        }
        _fileCrops = shown;
    }

    /// <summary>Each step while the window is open: follows edits made elsewhere (Kiln's menu, the file).</summary>
    private void StepFileCrops()
    {
        long now = Environment.TickCount64;
        if (_window?.Open == true && now - _fileCropsAt >= FileCropsMilliseconds)
        {
            _fileCropsAt = now;
            RefreshFileCrops();
        }
    }

    /// <summary>Same crop changes in the game. <paramref name="modeLive"/> (a 1.7.1 plan): Mode and Regrowth Time switch while playing, and Hide
    /// While Regrowing applies in every Mode. Otherwise (a plan from before 1.7.1, still running after a reload): Replant and Off share one
    /// (crops used up), only Regrow differs.</summary>
    private static bool SameCrops(CropSettings a, CropSettings b, bool modeLive)
    {
        bool same = a.Enabled == b.Enabled && a.SyncGrowthTime == b.SyncGrowthTime && (!a.SyncGrowthTime || a.GrowthSeconds == b.GrowthSeconds);
        if (modeLive)
        {
            return same && a.HideWhileRegrowing == b.HideWhileRegrowing;
        }
        bool regrow = a.Mode == CropMode.Regrow;
        return same && regrow == (b.Mode == CropMode.Regrow)
            && (!regrow || a.RegrowthSeconds == b.RegrowthSeconds && a.HideWhileRegrowing == b.HideWhileRegrowing);
    }

    private static CropSettings Copy(CropSettings s) => new CropSettings
    {
        Enabled = s.Enabled,
        Mode = s.Mode,
        SyncGrowthTime = s.SyncGrowthTime,
        GrowthSeconds = s.GrowthSeconds,
        RegrowthSeconds = s.RegrowthSeconds,
        HideWhileRegrowing = s.HideWhileRegrowing,
    };

    private static GameRecord? Read(BootContext boot, string query, out string? reason)
    {
        BootDataResult result = boot.GameData.Read(query);
        reason = result.Ok ? null : result.Reason;
        return result.Ok && result.Data != null ? new GameRecord(result.Data.ResourceId, result.Data.Value) : null;
    }

    private sealed record ItemRecord(Guid Template, string TemplateName, int Slot, Guid Item);

    private sealed record PlanRecord(CropSettings Settings, List<ItemRecord> Items, List<string> PerennialStages)
    {
        /// <summary>Planted plants harvested with a hit: growth root to ripe stage (null in a plan from 1.0.3 or older).</summary>
        public Dictionary<string, string>? HitRoots { get; init; }

        /// <summary>Their ripe stages: true for a tree.</summary>
        public Dictionary<string, bool>? HitStages { get; init; }

        /// <summary>The ripe stages this mod made perennial, which wild plants may share (null in a plan from 1.2.0 or older).</summary>
        public List<string>? MadePerennialStages { get; init; }

        /// <summary>1.8.1: growing stages whose early harvest no longer destroys them (null in an older plan).</summary>
        public List<string>? EarlyStages { get; init; }

        /// <summary>1.8.2: growing stages that offer the ripe harvest, for the Unripe Warning (null in an older plan).</summary>
        public List<string>? UnripeStages { get; init; }

        /// <summary>With Crops Regrow off: each growth root's seedling item, for Auto Replant (null in a plan from 1.4.0 or older).</summary>
        public Dictionary<string, string>? Seedlings { get; init; }

        /// <summary>Area Planting: each seedling item to the growth root it plants (null in a plan from 1.4.4 or older).</summary>
        public Dictionary<string, string>? PlantedBy { get; init; }

        /// <summary>Their own verbs before the copy (null in a plan from 1.2.2 or older).</summary>
        public Dictionary<string, uint>? OwnVerbs { get; init; }

        /// <summary>1.7.1: the crops were made perennial whatever Mode said, so Mode switches while playing (false in an older plan).</summary>
        public bool AlwaysPerennial { get; init; }

        /// <summary>1.7.1: the refilling ripe stages, for Regrowth Time while playing (null in an older plan).</summary>
        public List<RefillWait>? RefillWaits { get; init; }
    }
}
