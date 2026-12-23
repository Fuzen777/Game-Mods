using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Kiln;

namespace PerennialCrops;

/// <summary>
/// Auto Replant (Mode Replant): a planted crop's ripe stage is destroyed when it is looted (by hand, by area harvest, by Kiln Auto Loot or any
/// other injected loot): by the game for a one-shot crop, whose growth program then removes the crop's root on its own schedule (0.4 to 4 s seen),
/// and since 1.7.1 by this mod for a crop it made perennial (stage and root, LiveMode.cs). Kiln's
/// CropStageEvent says when a crop ripens: the mod notes its ripe stage, root, template, place and facing then, so a loot whose stage is already
/// gone still finds them. At the loot it notes who looted and takes one of the crop's seedlings at once: from that player's backpack, else (Replant
/// From Linked Chests) from Streamlined Logistics' linked chests. As soon as the ripe stage is gone it removes the root itself instead of waiting
/// for the game, and spawns the root again where it stood: the game grows it from its first stage, as Kiln's crops lab saw with a spawned cattail
/// root. No seedling: the spot stays empty, as in the game. A loot that leaves the ripe stage (declined, partial) gives the seedling back.
///
/// Seedling Warning: a hand harvest of a planted ripe crop that would take more crops (itself and its area harvest) than the player has seedlings
/// for (backpack, then linked chests through Streamlined Logistics' count-item) is refused once, with a notice on the player's screen; the same
/// crop harvested again within Confirm Window goes ahead. Protect Growing Crops: an injected loot (another mod's) of a planted crop's growing stage
/// is refused, since every stage of crops like chanterelle and algae can be looted and the loot destroys the crop.
/// </summary>
public sealed partial class PerennialCropsMod
{
    private const string LogisticsId = "streamlined-logistics";
    private const string TakeItemMethod = "take-item";
    private const string TakeItemResultMethod = "take-item-result";
    private const string CountItemMethod = "count-item";
    private const string CountItemResultMethod = "count-item-result";
    private const string NoticesCapability = "ui.notices";
    private const string DestroyCapability = "spawn.destroy";
    private const string ReplantTag = "perennial-crops-replant";
    // How long a looted crop's ripe stage may stay before the watch is dropped (a partial loot, a declined loot, a game perennial that stays).
    private const long ReplantStageWaitMilliseconds = 10_000;
    // After the ripe stage is gone: how long the root may stay when the mod can't remove it itself (the game's growth program removes it).
    private const long ReplantRootWaitMilliseconds = 10_000;
    // How long Streamlined Logistics may take to answer.
    private const long ReplantLogisticsWaitMilliseconds = 5_000;
    // How long a Seedling Warning waits for Streamlined Logistics' count before it warns with the backpack's alone.
    private const long CountWaitMilliseconds = 1_000;
    private const int ReplantInfoLines = 40;
    private const int ProtectInfoLines = 8;

    private Dictionary<string, string> _seedlings = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly Dictionary<uint, ReplantWatch> _replantWatch = new Dictionary<uint, ReplantWatch>();
    private readonly Dictionary<string, ReplantWatch> _replantAsked = new Dictionary<string, ReplantWatch>(StringComparer.Ordinal);
    private IDisposable? _takeItemResult;
    private IDisposable? _countItemResult;
    // Ripe stages of planted crops that have a seedling (stage id to its crop), from CropStageEvent while Auto Replant can run.
    private readonly Dictionary<uint, RipeCrop> _ripe = new Dictionary<uint, RipeCrop>();
    private IDisposable? _cropWatch;
    private bool _cropWatchFailed;
    // Seedling Warning: (player, crop) the player was warned about, until when a second harvest goes ahead.
    private readonly Dictionary<ulong, long> _confirmUntil = new Dictionary<ulong, long>();
    // Unripe Warning (1.8.2): the same, kept apart so one warning's confirm never lets the other through. A growing stage is a new entity at each
    // stage, so a crop that ripens between the presses meets the ripe rules.
    private readonly Dictionary<ulong, long> _unripeConfirmUntil = new Dictionary<ulong, long>();
    private int _unripeLines;
    // Seedling checks waiting for Streamlined Logistics' count, by request id.
    private readonly Dictionary<string, SeedlingCheck> _seedlingChecks = new Dictionary<string, SeedlingCheck>(StringComparer.Ordinal);
    // Crops the mod harvests again for the player after a check found enough seedlings: their injected loot counts as the player's hand harvest.
    private readonly Dictionary<uint, long> _reinjected = new Dictionary<uint, long>();
    private int _protectLines;
    private int _warnLines;

    private sealed record RipeCrop(EntityId Root, string Template, WorldPosition Position, float Yaw);
    private int _replantLines;
    private int _replanted;
    // Diagnostics of the replant path (1.5.1): each loot of a planted ripe crop and each seedling payment step, Info for the first lines of a world.
    private const int TraceInfoLines = 80;
    private int _traceLines;
    // The crop watch's last state as logged ("on", or why it is off), so a change is logged once.
    private string? _cropWatchState;

    private sealed class ReplantWatch
    {
        public ReplantWatch(EntityId root, EntityId stage, string template, string seedling, WorldPosition position, float yaw, EntityId player, long lootedAt)
        {
            Root = root;
            Stage = stage;
            Template = template;
            Seedling = seedling;
            Position = position;
            Yaw = yaw;
            Player = player;
            LootedAt = lootedAt;
        }

        public EntityId Root { get; }
        public EntityId Stage { get; }
        public string Template { get; }
        public string Seedling { get; }
        public WorldPosition Position { get; }
        public float Yaw { get; }
        public EntityId Player { get; }
        public long LootedAt { get; }
        // When the ripe stage was first seen gone (0 while it stands).
        public long StageGoneAt { get; set; }
        public Task<ItemsResult>? Payment { get; set; }
        public string? AskedId { get; set; }
        public long AskedAt { get; set; }
        // Where the seedling came from once it is paid ("backpack", "linked chest", "base storage").
        public string? PaidFrom { get; set; }
        // Where the payment in flight takes it from (null: the backpack).
        public string? PayingFrom { get; set; }
        // The base storage container the seedling came from: a seedling given back goes back there.
        public EntityId PaidChest { get; set; }
    }

    private sealed class SeedlingCheck
    {
        public SeedlingCheck(EntityId player, EntityId crop, uint offer, bool lootAll, List<SeedlingNeed> needs, long since)
        {
            Player = player;
            Crop = crop;
            Offer = offer;
            LootAll = lootAll;
            Needs = needs;
            Since = since;
        }

        public EntityId Player { get; }
        public EntityId Crop { get; }
        public uint Offer { get; }
        public bool LootAll { get; }
        public List<SeedlingNeed> Needs { get; }
        public long Since { get; }
    }

    private sealed class SeedlingNeed
    {
        public SeedlingNeed(ItemInfo item, int needed, int have, List<(EntityId Chest, int Count)> baseStock)
        {
            Item = item;
            Needed = needed;
            Have = have;
            BaseStock = baseStock;
        }

        public ItemInfo Item { get; }
        public int Needed { get; }
        // Backpack and base storage; the linked chests are added when Streamlined Logistics answers.
        public int Have { get; set; }
        public List<(EntityId Chest, int Count)> BaseStock { get; }
    }

    private void StartReplanting(Dictionary<string, string>? seedlings)
    {
        _seedlings = new Dictionary<string, string>(seedlings ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        // Streamlined Logistics' answers: Auto Replant's and Area Planting's.
        _takeItemResult = Context.Messages.On(TakeItemResultMethod, OnTakeItemResult);
        _countItemResult = Context.Messages.On(CountItemResultMethod, OnCountItemResult);
        if (_seedlings.Count == 0)
        {
            Log.Info(!_modeLive && (_bootCrops == null || _bootCrops.Mode == CropMode.Regrow)
                ? "auto replant can't run: Mode was Regrow when the game started (crop plan from before 1.7.1), so harvested crops regrow and no seedling is used"
                : "auto replant can't run: the crop plan lists no crop with a seedling");
            return;
        }
        Log.Info($"auto replant can run: {_seedlings.Count} crops have a seedling (Mode {_bootCrops?.Mode} at start)");
    }

    private void StopReplanting()
    {
        _takeItemResult?.Dispose();
        _takeItemResult = null;
        _countItemResult?.Dispose();
        _countItemResult = null;
        StopCropWatch();
    }

    private void StopCropWatch()
    {
        _cropWatch?.Dispose();
        _cropWatch = null;
        _ripe.Clear();
        ForgetUnseenHarvests();
    }

    /// <summary>Follows ripening crops (Kiln's CropStageEvent) while Auto Replant can run in a hosted world; the watch costs a walk every 8 steps.</summary>
    private void SyncCropWatch()
    {
        bool wanted = _seedlings.Count > 0 && (ReplantMode || RemovesAfterHarvest) && Lifecycle.IsServerRunning && Capabilities.Is(CropsCapability)
            && !_cropWatchFailed;
        if (Lifecycle.IsServerRunning)
        {
            string state = wanted ? "on" : CropWatchOffReason();
            if (state != _cropWatchState)
            {
                _cropWatchState = state;
                HarvestSettings? s = _harvest?.Value;
                Log.Info($"auto replant crop watch: {state}; Mode {_crops?.Value.Mode}, seedling sources per player (Seedlings), "
                    + $"Seedling Warning {OnOff(s?.SeedlingWarning)}; Mode at start "
                    + $"{_bootCrops?.Mode}, {_seedlings.Count} crops with a seedling");
            }
        }
        if (!wanted)
        {
            if (_cropWatch != null)
            {
                StopCropWatch();
            }
            return;
        }
        if (_cropWatch != null)
        {
            return;
        }
        try
        {
            _cropWatch = Events.On<CropStageEvent>(OnCropStage);
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException)
        {
            _cropWatchFailed = true;
            Log.Warn($"auto replant can't follow crops here: {error.Message}");
        }
    }

    private string CropWatchOffReason()
    {
        if (_seedlings.Count == 0)
        {
            return "off (no crop with a seedling in the crop plan)";
        }
        if (!ReplantMode && !RemovesAfterHarvest)
        {
            return $"off (Mode is {_crops?.Value.Mode})";
        }
        if (!Capabilities.Is(CropsCapability))
        {
            return $"off (Kiln's {CropsCapability} is not available)";
        }
        return _cropWatchFailed ? "off (Kiln's crop events failed)" : "off";
    }

    /// <summary>Mode is Replant now (the running value: a switch between Replant and Off applies at once).</summary>
    private bool ReplantMode => _crops?.Value.Mode == CropMode.Replant;

    private static string OnOff(bool? value) => value == null ? "unknown" : value.Value ? "on" : "off";

    private void Trace(string line)
    {
        if (_traceLines++ < TraceInfoLines)
        {
            Log.Info("replant trace: " + line);
        }
        else
        {
            Log.Debug("replant trace: " + line);
        }
    }

    private void OnCropStage(CropStageEvent e)
    {
        string? template = e.Info.CropTemplateName;
        if (!e.Info.IsLastStage || e.Stage.Value == 0 || template == null || !_seedlings.ContainsKey(template))
        {
            return;
        }
        EntityInfo? root = Spawn.Inspect(e.Crop);
        if (root == null)
        {
            return;
        }
        if (_ripe.Count >= 8192)
        {
            foreach (uint gone in _ripe.Keys.Where(id => Spawn.Inspect(new EntityId(id)) == null).ToList())
            {
                _ripe.Remove(gone);
            }
        }
        _ripe[e.Stage.Value] = new RipeCrop(e.Crop, template, root.Position, root.YawDegrees);
    }

    private void ForgetReplants()
    {
        _cropWatchFailed = false;
        StopCropWatch();
        _replantWatch.Clear();
        _replantAsked.Clear();
        _confirmUntil.Clear();
        _seedlingChecks.Clear();
        _reinjected.Clear();
        ForgetSkipMarks();
        _replantLines = 0;
        _replanted = 0;
        _traceLines = 0;
        _cropWatchState = null;
        _protectLines = 0;
        _warnLines = 0;
    }

    // ---- Protect Growing Crops -------------------------------------------------------------------------------------------------

    /// <summary>True when an injected loot (another mod's) is about to take a planted crop's growing stage: the loot is refused.</summary>
    private bool ProtectsGrowing(LootEvent e)
    {
        if (!(e.Injected || e.BypassInteraction) || e.Host.Value == 0 || _reinjected.ContainsKey(e.Host.Value)
            || _harvest?.Value.ProtectGrowingCrops != true || !Capabilities.Is(CropsCapability))
        {
            return false;
        }
        CropResult crop;
        try
        {
            crop = Crops.Of(e.Host);
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            return false;
        }
        if (crop.Part != CropPart.Stage || crop.IsLastStage)
        {
            return false;
        }
        string line = $"protect growing crops: refused an injected loot of growing {crop.CropTemplateName ?? "crop"} (stage {crop.StageLevel}) for entity {e.Guest.Value}";
        if (_protectLines++ < ProtectInfoLines)
        {
            Log.Info(line);
        }
        else
        {
            Log.Debug(line);
        }
        return true;
    }

    // ---- Seedling Warning ------------------------------------------------------------------------------------------------------

    private static ulong ConfirmKey(EntityId player, EntityId crop) => ((ulong)player.Value << 32) | crop.Value;

    /// <summary>At a player's own harvest of a planted ripe crop (Pre, before it happens): true when the harvest is refused for now, because the
    /// player lacks seedlings for what it would take (a warning shows), or because Streamlined Logistics is being asked for its count.</summary>
    private bool HoldsForSeedlings(LootEvent e)
    {
        HarvestSettings? settings = _harvest?.Value;
        if (settings == null || !ReplantMode || !settings.SeedlingWarning || _seedlings.Count == 0 || e.Host.Value == 0
            || !Capabilities.Is(CropsCapability) || !Capabilities.Is("kiln.spawn") || !Capabilities.Is(NoticesCapability) || !Items.Available)
        {
            return false;
        }
        long now = Environment.TickCount64;
        ulong key = ConfirmKey(e.Guest, e.Host);
        if (_confirmUntil.Remove(key, out long until) && now <= until)
        {
            // The second harvest within the window: go ahead.
            return false;
        }
        if (_seedlingChecks.Values.Any(check => check.Crop == e.Host))
        {
            // Already being counted: this press waits for the answer too.
            return true;
        }
        RipeCrop? ripe = _ripe.TryGetValue(e.Host.Value, out RipeCrop? known) ? known : AskRipe(e.Host);
        if (ripe == null || !_seedlings.ContainsKey(ripe.Template))
        {
            return false;
        }
        bool canShow;
        try
        {
            canShow = Notices.CanShow(e.Guest);
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException)
        {
            canShow = false;
        }
        if (!canShow)
        {
            // Never refuse a harvest the player can't be told about.
            return false;
        }

        // What the harvest would take: the crop itself, then what area harvest would send for the same player.
        var needed = new Dictionary<string, int>(StringComparer.Ordinal) { [_seedlings[ripe.Template]] = 1 };
        foreach (EntityId other in AreaHarvestTargets(e.Host, settings))
        {
            string? template = _ripe.TryGetValue(other.Value, out RipeCrop? otherRipe) ? otherRipe.Template : AskRipe(other)?.Template;
            if (template != null && _seedlings.TryGetValue(template, out string? seedling))
            {
                needed[seedling] = needed.TryGetValue(seedling, out int n) ? n + 1 : 1;
            }
        }

        InventoryContents? bag = Items.Read(e.Guest);
        var needs = new List<SeedlingNeed>();
        PlantingPrefsMessage sources = PlantingPrefsOf(e.Guest);
        foreach (KeyValuePair<string, int> entry in needed)
        {
            ItemInfo? item = Items.Lookup(entry.Key);
            if (item != null)
            {
                // From Base Storage: what the crop's base holds counts too.
                List<(EntityId Chest, int Count)> baseStock = sources.FromBaseStorage ? BaseStockAt(e.Guest, ripe.Position, item.Id) : new();
                needs.Add(new SeedlingNeed(item, entry.Value, (bag?.Count(item.Id) ?? 0) + Total(baseStock), baseStock));
            }
        }
        if (needs.All(need => need.Have >= need.Needed))
        {
            return false;
        }
        if (sources.FromLinkedChests)
        {
            string id = Guid.NewGuid().ToString("N");
            string items = string.Join(",", needs.Select(need => need.Item.Id.Value.ToString(CultureInfo.InvariantCulture)));
            if (Mods.Send(LogisticsId, CountItemMethod, string.Create(CultureInfo.InvariantCulture, $"{id};{items};{e.Guest.Value}")))
            {
                _seedlingChecks[id] = new SeedlingCheck(e.Guest, e.Host, e.OfferId, e.LootAll, needs, now);
                return true;
            }
        }
        Warn(e.Guest, e.Host, needs, settings);
        return true;
    }

    /// <summary>
    /// Unripe Warning (1.8.2), at a player's own harvest (Pre, before it happens), in every Mode: true when the harvest is refused once because
    /// it is a planted crop's growing stage that offers the ripe harvest (rooibos, sugar cane, berry bush; the plan's UnripeStages). A warning
    /// shows, and the same stage harvested again within Confirm Window goes ahead. Wild plants, ripe stages and growing stages that offer dig-up
    /// are left alone. Area harvest never sends a growing stage, and injected loots (Kiln Auto Loot, our own area harvest) never come here.
    /// </summary>
    private bool HoldsUnripe(LootEvent e)
    {
        HarvestSettings? settings = _harvest?.Value;
        if (settings == null || !settings.UnripeWarning || _unripeStages.Count == 0 || e.Host.Value == 0
            || !Capabilities.Is(CropsCapability) || !Capabilities.Is(NoticesCapability))
        {
            return false;
        }
        if (Spawn.Inspect(e.Host)?.TemplateName is not string template || !_unripeStages.Contains(template))
        {
            return false;
        }
        long now = Environment.TickCount64;
        ulong key = ConfirmKey(e.Guest, e.Host);
        if (_unripeConfirmUntil.Remove(key, out long until) && now <= until)
        {
            // The second harvest within the window: go ahead.
            return false;
        }
        CropResult crop;
        try
        {
            crop = Crops.Of(e.Host);
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            return false;
        }
        // A planted crop's growing stage only: a wild plant of the same template has no root.
        if (crop.Part != CropPart.Stage || crop.IsLastStage || crop.Crop.Value == 0)
        {
            return false;
        }
        bool canShow;
        try
        {
            canShow = Notices.CanShow(e.Guest);
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException)
        {
            canShow = false;
        }
        if (!canShow)
        {
            // Never refuse a harvest the player can't be told about.
            return false;
        }
        int seconds = Math.Clamp(settings.ConfirmSeconds, HarvestSettings.MinConfirmSeconds, HarvestSettings.MaxConfirmSeconds);
        _unripeConfirmUntil[key] = now + seconds * 1000L;
        try
        {
            NoticeResult shown = Notices.Show(e.Guest, "Not Fully Grown, Press Again to Harvest", ToastKind.Warning, seconds);
            if (!shown.Ok)
            {
                Log.Info($"unripe warning for player {e.Guest.Value} not shown: {shown.Reason}");
            }
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            // Not told, but the window is open: the next harvest goes ahead.
            Log.Warn($"unripe warning could not be shown: {error.Message}");
        }
        string line = $"unripe warning: player {e.Guest.Value} harvested {template} (entity {e.Host.Value}, stage {crop.StageLevel} of {crop.CropTemplateName}) "
            + $"before it is fully grown; refused until confirmed ({_crops?.Value.Mode} mode)";
        if (_unripeLines++ < ReplantInfoLines)
        {
            Log.Info(line);
        }
        else
        {
            Log.Debug(line);
        }
        return true;
    }

    /// <summary>The ripe planted crops an area harvest from this one would send (none when it would not run).</summary>
    private IEnumerable<EntityId> AreaHarvestTargets(EntityId trigger, HarvestSettings settings)
    {
        if (!settings.AreaHarvest || !HarvestReady())
        {
            return Array.Empty<EntityId>();
        }
        EntityInfo? crop = Spawn.Inspect(trigger);
        if (crop?.TemplateName == null || !_perennialStages.Contains(crop.TemplateName))
        {
            return Array.Empty<EntityId>();
        }
        List<(EntityId Crop, uint Offer, Point3 At)> found = FindAround(trigger, crop, settings, out _, out _);
        if (!settings.StopAtOtherTerrain || found.Count == 0 || !Capabilities.Is("queries.ground"))
        {
            return found.Select(f => f.Crop);
        }
        // Counted now, before the harvest: what the ground query can't answer this step counts (a warning too many rather than one missed).
        TerrainAnswer answer = HarvestTerrain.Reachable(ToPoint(crop.Position), found.Select(f => f.At).ToList(), HarvestTerrain.CropLinkMeters,
            new ServerPlantingWorld(this, ""));
        return answer.Pending || answer.Unjudged ? found.Select(f => f.Crop) : answer.Reached.Select(i => found[i].Crop);
    }

    /// <summary>Streamlined Logistics' count: "id;count,count,..." (linked chests, in the order asked).</summary>
    private void OnCountItemResult(ImcMessage message)
    {
        string[] parts = (message.PayloadAs<string>() ?? "").Split(';');
        if (parts.Length < 2 || !_seedlingChecks.Remove(parts[0], out SeedlingCheck? check))
        {
            if (parts.Length >= 2 && !ToastCountAnswered(parts[0], parts[1], parts.Length > 2 ? parts[2] : null))
            {
                AreaCountAnswered(parts[0], parts[1], parts.Length > 2 ? parts[2] : null);
            }
            return;
        }
        string[] counts = parts[1].Split(',');
        HashSet<uint>? linked = SeedlingCount.ParseIds(parts.Length > 2 ? parts[2] : null);
        LinkedIdsMissing(linked);
        for (int i = 0; i < check.Needs.Count && i < counts.Length; i++)
        {
            if (int.TryParse(counts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int inChests))
            {
                // A base storage chest the linked chests counted too is counted once.
                SeedlingNeed need = check.Needs[i];
                need.Have += inChests - (Total(need.BaseStock) - SeedlingCount.Outside(Ids(need.BaseStock), linked));
            }
        }
        HarvestSettings? settings = _harvest?.Value;
        if (settings == null)
        {
            return;
        }
        if (check.Needs.All(need => need.Have >= need.Needed))
        {
            // Enough with the linked chests: harvest it for the player now, as their own harvest (area harvest included).
            _reinjected[check.Crop.Value] = Environment.TickCount64;
            _pending.Enqueue((check.Player, check.Crop, check.Offer, check.LootAll));
            SendPending();
            return;
        }
        Warn(check.Player, check.Crop, check.Needs, settings);
    }

    private void StepSeedlingChecks(long now)
    {
        if (_seedlingChecks.Count > 0)
        {
            HarvestSettings? settings = _harvest?.Value;
            foreach (KeyValuePair<string, SeedlingCheck> entry in _seedlingChecks.Where(entry => now - entry.Value.Since > CountWaitMilliseconds).ToList())
            {
                _seedlingChecks.Remove(entry.Key);
                if (settings != null)
                {
                    Warn(entry.Value.Player, entry.Value.Crop, entry.Value.Needs, settings);
                }
            }
        }
        foreach (Dictionary<ulong, long> confirms in new[] { _confirmUntil, _unripeConfirmUntil })
        {
            if (confirms.Count > 64)
            {
                foreach (ulong key in confirms.Where(entry => entry.Value < now).Select(entry => entry.Key).ToList())
                {
                    confirms.Remove(key);
                }
            }
        }
        if (_reinjected.Count > 0)
        {
            foreach (uint id in _reinjected.Where(entry => now - entry.Value > QueuedForgetMilliseconds).Select(entry => entry.Key).ToList())
            {
                _reinjected.Remove(id);
            }
        }
    }

    private void Warn(EntityId player, EntityId crop, List<SeedlingNeed> needs, HarvestSettings settings)
    {
        int seconds = Math.Clamp(settings.ConfirmSeconds, HarvestSettings.MinConfirmSeconds, HarvestSettings.MaxConfirmSeconds);
        _confirmUntil[ConfirmKey(player, crop)] = Environment.TickCount64 + seconds * 1000L;
        string missing = string.Join(", ", needs.Where(need => need.Have < need.Needed)
            .Select(need => $"{need.Have}/{need.Needed} {need.Item.DisplayName ?? need.Item.Name}"));
        string text = $"Not enough seedlings to replant: {missing}\nHarvest again to confirm";
        try
        {
            NoticeResult shown = Notices.Show(player, text, ToastKind.Warning, seconds);
            if (!shown.Ok)
            {
                Log.Info($"seedling warning for player {player.Value} not shown: {shown.Reason}");
            }
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            // Not told, but the window is open: the next harvest goes ahead.
            Log.Warn($"seedling warning could not be shown: {error.Message}");
        }
        string line = $"seedling warning: player {player.Value} lacks seedlings ({missing}); harvest of entity {crop.Value} refused until confirmed";
        if (_warnLines++ < ReplantInfoLines)
        {
            Log.Info(line);
        }
        else
        {
            Log.Debug(line);
        }
    }

    // ---- replanting ------------------------------------------------------------------------------------------------------------

    /// <summary>At a loot of anything (hand or injected): when it is a planted crop's ripe stage and its crop has a seedling, watches its root
    /// and takes the seedling at once.</summary>
    private void WatchReplant(EntityId host, EntityId player)
    {
        HarvestSettings? settings = _harvest?.Value;
        if (host.Value == 0)
        {
            return;
        }
        string? off = _seedlings.Count == 0 ? "no crop with a seedling in the crop plan"
            : settings == null ? "the harvest settings are not loaded"
            : !ReplantMode ? $"Mode is {_crops?.Value.Mode}"
            : player.Value == 0 ? "no player looted it"
            : !Capabilities.Is(CropsCapability) ? $"Kiln's {CropsCapability} is not available"
            : !Capabilities.Is("kiln.spawn") ? "Kiln's kiln.spawn is not available"
            : null;
        if (off != null)
        {
            // Only a planted ripe crop is worth a line (every chest and wild plant is looted too).
            if (_traceLines < TraceInfoLines && Capabilities.Is(CropsCapability) && AskRipe(host) is RipeCrop looted)
            {
                Trace($"loot of ripe {looted.Template} (entity {host.Value}) by player {player.Value}: no seedling used ({off})");
            }
            return;
        }
        bool seenRipening = _ripe.Remove(host.Value, out RipeCrop? ripe);
        if (!seenRipening)
        {
            // Not seen ripening (the watch started after it ripened and before Kiln reported it): ask Kiln now, while the stage is still there.
            ripe = AskRipe(host);
            if (ripe == null)
            {
                return;
            }
        }
        if (_replantWatch.ContainsKey(ripe!.Root.Value))
        {
            Trace($"loot of ripe {ripe.Template} (entity {host.Value}) by player {player.Value}: its root {ripe.Root.Value} is already being replanted");
            return;
        }
        if (!_seedlings.TryGetValue(ripe.Template, out string? seedling))
        {
            Trace($"loot of ripe {ripe.Template} (entity {host.Value}) by player {player.Value}: not in the seedling list (regrows or has no seedling), no seedling used");
            return;
        }
        Trace($"loot of ripe {ripe.Template} (entity {host.Value}, root {ripe.Root.Value}, {(seenRipening ? "seen ripening" : "asked at the loot")}) by player {player.Value}: "
            + $"looking for {seedling}; sources: backpack, then linked chests {OnOff(PlantingPrefsOf(player).FromLinkedChests)}, then base storage {OnOff(PlantingPrefsOf(player).FromBaseStorage)}");
        var watch = new ReplantWatch(ripe.Root, host, ripe.Template, seedling, ripe.Position, ripe.Yaw, player, Environment.TickCount64);
        _replantWatch[ripe.Root.Value] = watch;
        Pay(watch);
    }

    private static RipeCrop? AskRipe(EntityId host)
    {
        CropResult crop;
        try
        {
            crop = Crops.Of(host);
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            return null;
        }
        if (crop.Part != CropPart.Stage || !crop.IsLastStage || crop.Crop.Value == 0 || crop.CropTemplateName == null)
        {
            return null;
        }
        EntityInfo? root = Spawn.Inspect(crop.Crop);
        return root == null ? null : new RipeCrop(crop.Crop, crop.CropTemplateName, root.Position, root.YawDegrees);
    }

    /// <summary>Takes the seedling from the looter's backpack (answered in a later step).</summary>
    private void Pay(ReplantWatch watch)
    {
        ItemInfo? item = Items.Lookup(watch.Seedling);
        if (item == null)
        {
            Drop(watch, $"seedling {watch.Seedling} unknown to Kiln's items: not replanted");
            return;
        }
        try
        {
            InventoryContents? bag = Items.Read(watch.Player);
            Trace($"{watch.Template}: taking 1 {item.Name} (item {item.Id.Value}) from the backpack of player {watch.Player.Value}, which holds "
                + (bag == null ? "an unreadable inventory" : bag.Count(item.Id).ToString(CultureInfo.InvariantCulture)));
            watch.Payment = Items.Take(watch.Player, item.Id, 1);
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            Drop(watch, $"the seedling could not be taken ({error.Message}): not replanted", warn: true);
        }
    }

    /// <summary>Each step: follows each watched crop's payment and ripe stage, and replants once both are done.</summary>
    private void StepReplant()
    {
        SyncCropWatch();
        long now = Environment.TickCount64;
        StepSeedlingChecks(now);
        StepSkipMarks(now);
        if (_replantWatch.Count == 0)
        {
            return;
        }
        bool canDestroy = Capabilities.Is(DestroyCapability);
        foreach (ReplantWatch watch in _replantWatch.Values.ToList())
        {
            if (watch.Payment != null)
            {
                if (!watch.Payment.IsCompleted)
                {
                    continue;
                }
                Paid(watch);
                if (!_replantWatch.ContainsKey(watch.Root.Value))
                {
                    continue;
                }
            }
            if (watch.AskedId != null)
            {
                if (now - watch.AskedAt > ReplantLogisticsWaitMilliseconds)
                {
                    Drop(watch, "Streamlined Logistics did not answer: not replanted");
                }
                continue;
            }
            if (watch.StageGoneAt == 0)
            {
                if (Spawn.Inspect(watch.Stage) != null)
                {
                    if (now - watch.LootedAt > ReplantStageWaitMilliseconds)
                    {
                        // The ripe stage stayed (only part of it was taken, the loot was declined) or the crop regrows: nothing to replant.
                        GiveBack(watch, "the crop was not harvested");
                    }
                    continue;
                }
                watch.StageGoneAt = now;
            }
            if (watch.PaidFrom == null)
            {
                continue;
            }
            if (Spawn.Inspect(watch.Root) != null)
            {
                // The ripe stage is gone: the game would remove the root when its growth program gets to it. Remove it now.
                bool removed = false;
                if (canDestroy)
                {
                    try
                    {
                        removed = Spawn.Destroy(watch.Root);
                    }
                    catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
                    {
                        canDestroy = false;
                        Log.Debug($"auto replant: root {watch.Root.Value} left for the game ({error.Message})");
                    }
                }
                if (!removed)
                {
                    if (now - watch.StageGoneAt > ReplantRootWaitMilliseconds)
                    {
                        GiveBack(watch, "its root stayed");
                    }
                    continue;
                }
            }
            Replant(watch);
        }
    }

    private void Paid(ReplantWatch watch)
    {
        Task<ItemsResult> payment = watch.Payment!;
        watch.Payment = null;
        string source = watch.PayingFrom ?? "backpack";
        string outcome = payment.IsCompletedSuccessfully
            ? $"{payment.Result.Status}, {payment.Result.Done} of {payment.Result.Requested} taken{(string.IsNullOrEmpty(payment.Result.Message) ? "" : " (" + payment.Result.Message + ")")}"
            : payment.IsFaulted ? $"failed ({payment.Exception?.GetBaseException().Message})" : "cancelled";
        Trace($"{watch.Template}: take from the {source}" + (watch.PayingFrom != null && !watch.PaidChest.IsNone ? $" (container {watch.PaidChest.Value})" : "") + $": {outcome}");
        if (payment.IsCompletedSuccessfully && payment.Result.Ok)
        {
            watch.PaidFrom = source;
            return;
        }
        PlantingPrefsMessage sources = PlantingPrefsOf(watch.Player);
        ItemInfo? item = Items.Lookup(watch.Seedling);
        if (watch.PayingFrom != null)
        {
            // The base storage take failed (another player took it meanwhile).
            Drop(watch, "the seedling could not be taken from base storage: not replanted");
            return;
        }
        if (sources.FromLinkedChests && item != null)
        {
            string id = Guid.NewGuid().ToString("N");
            string payload = string.Create(CultureInfo.InvariantCulture, $"{id};{item.Id.Value};1;{watch.Player.Value}");
            if (Mods.Send(LogisticsId, TakeItemMethod, payload))
            {
                Trace($"{watch.Template}: asked Streamlined Logistics for 1 {item.Name} from the linked chests");
                watch.AskedId = id;
                watch.AskedAt = Environment.TickCount64;
                _replantAsked[id] = watch;
                return;
            }
            Trace($"{watch.Template}: Streamlined Logistics is not loaded, linked chests skipped");
        }
        if (PayFromBase(watch))
        {
            return;
        }
        Drop(watch, "no seedling in the backpack" + (sources.FromLinkedChests ? ", Streamlined Logistics is not loaded" : "")
            + (sources.FromBaseStorage ? " and none in base storage" : "") + ": not replanted");
    }

    /// <summary>From Base Storage: takes the seedling from the storage of the crop's base (true when the take is on its way).</summary>
    private bool PayFromBase(ReplantWatch watch)
    {
        if (!PlantingPrefsOf(watch.Player).FromBaseStorage || Items.Lookup(watch.Seedling) is not ItemInfo item)
        {
            return false;
        }
        List<(EntityId Chest, int Count)> stock = BaseStockAt(watch.Player, watch.Position, item.Id);
        Trace($"{watch.Template}: base storage around {watch.Position.X:0.#}, {watch.Position.Y:0.#}, {watch.Position.Z:0.#} holds {Total(stock)} {item.Name} in {stock.Count} containers");
        List<(Task<ItemsResult> Take, int Count)> takes = TakeFromBase(stock, item.Id, 1);
        if (takes.Count == 0)
        {
            return false;
        }
        watch.PayingFrom = "base storage";
        watch.PaidChest = stock[0].Chest;
        watch.Payment = takes[0].Take;
        return true;
    }

    /// <summary>Streamlined Logistics' answer: "id;taken" (1 when it took the seedling from a linked chest).</summary>
    private void OnTakeItemResult(ImcMessage message)
    {
        string[] parts = (message.PayloadAs<string>() ?? "").Split(';');
        if (parts.Length < 2 || !_replantAsked.Remove(parts[0], out ReplantWatch? watch))
        {
            if (parts.Length >= 2)
            {
                AreaTakeAnswered(parts[0], parts[1] == "1");
            }
            return;
        }
        watch.AskedId = null;
        Trace($"{watch.Template}: Streamlined Logistics answered {(parts[1] == "1" ? "taken" : "none taken")}");
        if (parts[1] == "1")
        {
            watch.PaidFrom = "linked chest";
        }
        else if (!PayFromBase(watch))
        {
            Drop(watch, "no seedling in the backpack, the linked chests" + (PlantingPrefsOf(watch.Player).FromBaseStorage ? " or base storage" : "") + ": not replanted");
        }
    }

    private void Replant(ReplantWatch watch)
    {
        _replantWatch.Remove(watch.Root.Value);
        string? why = SpawnRoot(watch.Template, watch.Position, watch.Yaw, ReplantTag);
        if (why != null)
        {
            GiveSeedling(watch);
            ReplantLine($"{watch.Template} could not be replanted ({why}); seedling given back", warn: true);
            return;
        }
        _replanted++;
        if (Items.Lookup(watch.Seedling) is ItemInfo used)
        {
            RecordSeedlingUse(watch.Player, used, watch.Position, watch.PaidFrom == "backpack" ? 1 : 0, watch.PaidFrom == "linked chest" ? 1 : 0,
                watch.PaidFrom == "base storage" ? 1 : 0, 0);
        }
        long ms = Environment.TickCount64 - watch.LootedAt;
        ReplantLine($"replanted {watch.Template} at {watch.Position.X:0.##}, {watch.Position.Y:0.##}, {watch.Position.Z:0.##} {ms} ms after the harvest, with a seedling from the {watch.PaidFrom} of player {watch.Player.Value} ({_replanted} this world)");
    }

    /// <summary>Ends a watch that will not replant; a seedling already paid goes back to the player's backpack.</summary>
    private void GiveBack(ReplantWatch watch, string why)
    {
        bool paid = watch.PaidFrom != null;
        _replantWatch.Remove(watch.Root.Value);
        if (watch.AskedId != null)
        {
            _replantAsked.Remove(watch.AskedId);
        }
        if (paid)
        {
            GiveSeedling(watch);
        }
        ReplantLine($"{watch.Template}: {why}: not replanted" + (paid ? "; seedling given back" : ""));
    }

    private void GiveSeedling(ReplantWatch watch)
    {
        ItemInfo? item = Items.Lookup(watch.Seedling);
        if (item != null)
        {
            try
            {
                // Back where it came from: a base storage container, else the backpack (Streamlined Logistics takes no deposit for another mod,
                // so a seedling from a linked chest comes back to the backpack).
                _ = Items.Give(watch.PaidFrom == "base storage" && !watch.PaidChest.IsNone ? watch.PaidChest : watch.Player, item.Id, 1);
            }
            catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
            {
                Log.Warn($"auto replant: could not give a {watch.Seedling} back to player {watch.Player.Value}: {error.Message}");
            }
        }
    }

    private void Drop(ReplantWatch watch, string why, bool warn = false)
    {
        _replantWatch.Remove(watch.Root.Value);
        if (watch.AskedId != null)
        {
            _replantAsked.Remove(watch.AskedId);
        }
        ReplantLine($"{watch.Template}: {why}", warn);
    }

    private void ReplantLine(string line, bool warn = false)
    {
        if (warn)
        {
            Log.Warn("auto replant: " + line);
        }
        else if (_replantLines++ < ReplantInfoLines)
        {
            Log.Info("auto replant: " + line);
        }
        else
        {
            Log.Debug("auto replant: " + line);
        }
    }
}
