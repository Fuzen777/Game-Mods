using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PerennialCrops;

/// <summary>One record of the game's data: what Mod.OnBoot's boot.GameData.Read answers (the resource and its value as camelCase JSON).</summary>
public sealed record GameRecord(Guid ResourceId, JsonElement Value);

/// <summary>The changes to one game template, as a Kiln resource patch makes them: components removed, components copied whole from another template,
/// then numbers, bools and enum names set (on the template's own components or on the copies).</summary>
public sealed class TemplatePatch
{
    public TemplatePatch(string key, Guid resource, string templateName)
    {
        Key = key;
        Resource = resource;
        TemplateName = templateName;
    }

    /// <summary>The name the patch is staged under: lower case, as Kiln's boot definitions want.</summary>
    public string Key { get; }

    public Guid Resource { get; }

    public string TemplateName { get; }

    public List<string> RemoveComponents { get; } = new List<string>();

    public Dictionary<string, Guid> CopyComponents { get; } = new Dictionary<string, Guid>(StringComparer.Ordinal);

    /// <summary>Path to value: a long, a double, a bool or an enum member's name.</summary>
    public Dictionary<string, object> Set { get; } = new Dictionary<string, object>(StringComparer.Ordinal);
}

/// <summary>Which item a refill slot of a ripe crop gives. Resource patches cannot set a reference, so the mod sets these through Kiln's game data
/// once the world's content is ready.</summary>
public sealed record ItemAssignment(Guid Template, string TemplateName, int Slot, Guid Item);

/// <summary>A ripe stage that refills, for the running mod's Regrowth Time (1.7.1: set through Kiln's game data, so it applies at once).
/// <paramref name="GameSeconds"/>: the game's own regrowth of one of its perennials (kept outside Regrow mode); null for a crop this mod made
/// perennial.</summary>
public sealed record RefillWait(Guid Template, string TemplateName, double? GameSeconds);

/// <summary>Everything the mod changes, and a line per growth root saying what and why.</summary>
public sealed class CropPlan
{
    public List<TemplatePatch> Patches { get; } = new List<TemplatePatch>();

    public List<ItemAssignment> Items { get; } = new List<ItemAssignment>();

    /// <summary>Every refilling ripe stage the plan changed, with the game's own regrowth for its perennials (Regrow plans only).</summary>
    public List<RefillWait> RefillWaits { get; } = new List<RefillWait>();

    public List<string> Report { get; } = new List<string>();

    /// <summary>The ripe stages that refill (made perennial or already perennial), by template name: what area harvest takes. With Crops Regrow off,
    /// the ripe stages that would have been made perennial, left one-shot.</summary>
    public List<string> PerennialStages { get; } = new List<string>();

    /// <summary>The ripe stages this mod made perennial (not the game's own perennials), by template name. Many are the template wild plants use
    /// too (a `Scatter_Loot_*` cattail): the running mod removes a wild one when it is looted, as the game's DestroyOnLoot did.</summary>
    public List<string> MadePerennialStages { get; } = new List<string>();

    /// <summary>1.8.1: growing stages of the crops made perennial that offer an early harvest, by template name: no longer destroyed when looted
    /// (outside Regrow mode, and for wild plants, the running mod removes them after the loot).</summary>
    public List<string> EarlyStages { get; } = new List<string>();

    /// <summary>1.8.2: the growing stages of every planted growth root that offer the ripe harvest, by template name (the early stages above,
    /// and those of the game's perennials, trees and bushes, which a loot still destroys): what the Unripe Warning asks about.</summary>
    public List<string> UnripeStages { get; } = new List<string>();

    /// <summary>The interaction verb each made perennial stage had before the copy from the hazelnut bush (template name to the verb's id). The
    /// hazelnut's verb is the planted perennials' Repot; the running mod puts the crop's own verb back on wild plants of those stages.</summary>
    public SortedDictionary<string, uint> OwnVerbs { get; } = new SortedDictionary<string, uint>(StringComparer.Ordinal);

    /// <summary>The planted plants harvested with a hit (trees, bushes, Aloe, cactus): growth root name to the ripe stage's template name, what area
    /// harvest hits with Kiln's Harvesting.Hit.</summary>
    public SortedDictionary<string, string> HitRoots { get; } = new SortedDictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The ripe stages of <see cref="HitRoots"/>, by template name: true for a tree (felled), false for a plant or bush.</summary>
    public SortedDictionary<string, bool> HitStages { get; } = new SortedDictionary<string, bool>(StringComparer.Ordinal);

    /// <summary>The seedling item that plants each growth root used up when harvested in Replant mode (root template name to the item's name): the
    /// crops left one-shot, and since 1.7.1 the crops made perennial too, which the running mod removes after a harvest outside Regrow mode.
    /// Found through the items' placedEntity, among the items whose name holds "Seedling".</summary>
    public SortedDictionary<string, string> Seedlings { get; } = new SortedDictionary<string, string>(StringComparer.Ordinal);

    /// <summary>For Area Planting: each seedling item's name to the growth root template it plants (the reverse of <see cref="SeedlingItems"/>),
    /// whatever Crops Regrow says.</summary>
    public SortedDictionary<string, string> PlantedBy { get; } = new SortedDictionary<string, string>(StringComparer.Ordinal);

    public int GrowthRoots { get; set; }

    public int MadePerennial { get; set; }

    public int AlreadyPerennial { get; set; }

    public int GrowthOnly { get; set; }

    /// <summary>With Crops Regrow off: one-shot crops left as the game's own, which area harvest still takes.</summary>
    public int LeftOneShot { get; set; }

    public int Skipped { get; set; }

    public string Summary =>
        $"{GrowthRoots} planted growth roots: {MadePerennial} crops made perennial, {LeftOneShot} left one-shot (Crops Regrow off), " +
        $"{AlreadyPerennial} already perennial, {GrowthOnly} with growth time only, {Skipped} skipped";
}

/// <summary>
/// Works out how to make every planted crop perennial from the game's data, as the game's own perennials (banana, coconut, coffee, date palm, hazelnut)
/// are made: their ripe stage keeps its inventory and refills it on a timer (InteractionLootRefill and the inventory and interaction parts it works
/// with) instead of being destroyed when looted. No Kiln types: the tests run it on Kiln's offline snapshot of the game's data.
/// </summary>
public static class CropPlanner
{
    /// <summary>The interaction verb of the game's one-shot crops (tomato, rice, corn...): the plain harvest prompt.</summary>
    public const uint HarvestVerb = 1577711826;

    public const string HazelnutDonor = "Scatter_Loot_DeepWoods_Hazelnut_d_nuts_harvest_Playerplanted_Refill";
    public const string BananaDonor = "Scatter_Loot_Wetland_Above_Bananaplant_01_e_fruits_harvest_PlayerPlanted_Refill";
    public const string ChestDonor = "Base_Chest_Player_Storage";
    public const string InvertToggleDonor = "Prop_Wetland_Lighting_Chandelier_01_trigger";

    private const string TemplateType = "keen::ecs::TemplateResource";
    private const string InventoryType = "keen::ecs::DefaultInventoryResource";
    private const string ItemType = "keen::ItemInfo";
    private const string Refill = "InteractionLootRefill";
    private const long NanosecondsPerSecond = 1_000_000_000L;

    /// <summary>The parts a perennial's ripe stage has and a one-shot crop's hasn't, besides the refill itself (copied from the hazelnut bush).</summary>
    public static readonly string[] RefillParts =
    {
        "InteractionLock", "InteractionOfferRuntime", "ClientInteractionOffer",
        "InventorySetup", "InventorySetupInit", "InventorySetupOverwrite", "InventoryCraftingStock",
    };

    /// <summary>Refill parts copied only when the hazelnut bush still has them: Patch #2 (game 1.0.2.0) dropped ClientInteractionLock from the perennials.</summary>
    public static readonly string[] OptionalRefillParts = { "ClientInteractionLock" };

    /// <summary>What destroys a one-shot crop when it is looted.</summary>
    public static readonly string[] DestroyParts =
    {
        "DestroyOnLoot", "DestroyOnLootActivated", "DestroyEntityOnLoot", "RemoveInteractionOnEmptyInventory",
    };

    /// <summary>The game's chest toggle that shows an inventory's empty state: copied with the chest's values (reason LootUi).</summary>
    public static readonly string[] EmptyToggleParts = { "ClientToggle", "ClientToggleState", "InventoryEmptyState" };

    private static readonly Regex GrowthRootName = new Regex(@"^T\d+_Plant_", RegexOptions.CultureInvariant);
    private static readonly Regex TreeName = new Regex("Tree|Pine|Laurel|Licuala|Mangrove", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex KeyUnsafe = new Regex("[^a-z0-9_.-]+", RegexOptions.CultureInvariant);

    /// <param name="growthSeconds">The growth time of every planted growth root; null keeps the game's own growth times.</param>
    /// <param name="regrow">False (Crops Regrow off): no ripe stage is changed, crops stay one-shot and the game's perennials keep their own
    /// regrowth; the plan still lists the ripe stages area harvest takes, and growth times still apply.</param>
    public static CropPlan Plan(Func<string, GameRecord?> read, double? growthSeconds, double regrowthSeconds, bool hideWhileRegrowing, bool regrow = true)
    {
        hideWhileRegrowing &= regrow;
        if (growthSeconds is double wanted && !(wanted >= 1) || !(regrowthSeconds >= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(growthSeconds), "growth and regrowth times are at least 1 second");
        }
        var plan = new CropPlan();
        GameRecord hazelnut = Require(read, HazelnutDonor);
        GameRecord banana = Require(read, BananaDonor);
        foreach (string part in RefillParts.Append(Refill))
        {
            RequireComponent(hazelnut, HazelnutDonor, part);
        }
        RequireComponent(banana, BananaDonor, Refill);
        JsonElement hazelnutSetup = Component(hazelnut.Value, "InventorySetup")!.Value;

        GameRecord? chest = null;
        GameRecord? invertToggle = null;
        if (hideWhileRegrowing)
        {
            chest = read("template:" + ChestDonor);
            invertToggle = read("template:" + InvertToggleDonor);
            bool usable = chest != null && EmptyToggleParts.All(part => Component(chest.Value, part) != null)
                && invertToggle != null && Component(invertToggle.Value, "ModelRenderHint") is JsonElement hint
                && hint.TryGetProperty("toggleModifier", out JsonElement modifiers) && modifiers.ValueKind == JsonValueKind.Array
                && modifiers.EnumerateArray().Any(m => m.ValueKind == JsonValueKind.String && m.GetString() == "InvertToggle");
            if (!usable)
            {
                plan.Report.Add($"WARNING: {ChestDonor} or {InvertToggleDonor} no longer has the empty-inventory toggle: crops stay visible while they regrow");
                chest = null;
                invertToggle = null;
            }
        }

        GameRecord? names = read("names:templates");
        if (names == null || !names.Value.TryGetProperty("names", out JsonElement nameList))
        {
            throw new InvalidOperationException("the game's template names could not be read");
        }
        List<string> roots = nameList.EnumerateArray()
            .Select(n => n.GetString() ?? "")
            .Where(n => GrowthRootName.IsMatch(n) && n.IndexOf("DEPRECATED", StringComparison.Ordinal) < 0)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        var patchedStages = new HashSet<Guid>();
        var rootsByGuid = new Dictionary<Guid, string>();
        // Each growth root's ripe stage, and the ripe stages destroyed when looted (left one-shot): Auto Replant's seedlings are for those only.
        var ripeStageOf = new Dictionary<string, string>(StringComparer.Ordinal);
        var oneShotStages = new HashSet<string>(StringComparer.Ordinal);
        Func<uint, Guid?> itemsByRuntimeId = ItemsByRuntimeId(read);

        foreach (string rootName in roots)
        {
            GameRecord? root = read("template:" + rootName);
            if (root == null)
            {
                continue;
            }
            JsonElement? growth = Component(root.Value, "Growth");
            JsonElement? upgrade = Component(root.Value, "Upgrade");
            if (growth == null || upgrade == null || !upgrade.Value.TryGetProperty("levels", out JsonElement levels) || levels.GetArrayLength() == 0)
            {
                continue;
            }
            plan.GrowthRoots++;
            rootsByGuid[root.ResourceId] = rootName;

            // The growth time is the root's minDuration times the sum of the stages' growth factors: the whole time is spread over them.
            double factorSum = 0;
            JsonElement finalLevel = default;
            long finalLevelNumber = long.MinValue;
            foreach (JsonElement level in levels.EnumerateArray())
            {
                factorSum += level.TryGetProperty("growthFactor", out JsonElement factor) && factor.ValueKind == JsonValueKind.Number ? factor.GetDouble() : 1.0;
                long number = level.TryGetProperty("level", out JsonElement n) && n.ValueKind == JsonValueKind.Number ? n.GetInt64() : 0;
                if (number > finalLevelNumber)
                {
                    finalLevelNumber = number;
                    finalLevel = level;
                }
            }
            // 1.8.2: Unripe Warning, for every planted crop whose growing stages offer the ripe harvest (made perennial or not).
            foreach ((GameRecord _, string unripe) in EarlyHarvestStages(read, levels, finalLevel))
            {
                if (!plan.UnripeStages.Contains(unripe))
                {
                    plan.UnripeStages.Add(unripe);
                }
            }
            if (!(factorSum > 0))
            {
                plan.Skipped++;
                plan.Report.Add($"SKIPPED {rootName}: its growth stages have no growth factor");
                continue;
            }
            string nativeGrowth = Seconds(NativeSeconds(growth.Value, "minDuration") * factorSum);
            string timing = "growth " + nativeGrowth + " (the game's)";
            if (growthSeconds is double synced)
            {
                var rootPatch = new TemplatePatch(KeyFor("growth", rootName), root.ResourceId, rootName);
                rootPatch.Set["Growth.minDuration.value"] = (long)Math.Round(synced * NanosecondsPerSecond / factorSum);
                rootPatch.Set["Growth.randomDurationScale.min"] = 1.0;
                rootPatch.Set["Growth.randomDurationScale.max"] = 1.0;
                plan.Patches.Add(rootPatch);
                timing = $"growth {Seconds(synced)} (game: {nativeGrowth})";
            }

            Guid? stageGuid = Reference(finalLevel, "upgradeEntity");
            GameRecord? stage = stageGuid == null ? null : read($"resource:{stageGuid.Value:D}/{TemplateType}/0");
            if (stage == null)
            {
                plan.Skipped++;
                plan.Report.Add($"SKIPPED {rootName}: {timing}; its ripe stage could not be read");
                continue;
            }
            string stageName = stage.Value.TryGetProperty("name", out JsonElement sn) ? sn.GetString() ?? stageGuid.ToString()! : stageGuid.ToString()!;
            ripeStageOf[rootName] = stageName;
            if (!patchedStages.Add(stage.ResourceId))
            {
                if (plan.HitStages.ContainsKey(stageName))
                {
                    plan.HitRoots[rootName] = stageName;
                }
                plan.Report.Add($"PLANT {rootName}: {timing}; ripe stage {stageName} already changed for another plant");
                continue;
            }

            JsonElement? nativeRefill = Component(stage.Value, Refill);
            if (nativeRefill != null && !regrow)
            {
                plan.AlreadyPerennial++;
                plan.PerennialStages.Add(stageName);
                plan.Report.Add($"PLANT {rootName}: {timing}; already perennial ({stageName}), the game's regrowth {Seconds(NativeSeconds(nativeRefill.Value, "waitTime"))}");
                continue;
            }
            if (nativeRefill != null)
            {
                // 1.7.5: no boot patch on the game's own perennials. Mode is live since 1.7.1, so a boot patch applied in every Mode: Hide While
                // Regrowing hid a harvested banana or coconut tree in Replant and Off, which looked like the tree regrowing. Their regrowth time
                // is set while playing only (Regrowth Time in Regrow mode, the game's own otherwise), and they never hide.
                plan.RefillWaits.Add(new RefillWait(stage.ResourceId, stageName, NativeSeconds(nativeRefill.Value, "waitTime")));
                plan.AlreadyPerennial++;
                plan.PerennialStages.Add(stageName);
                plan.Report.Add($"PLANT {rootName}: {timing}; already perennial ({stageName}), left to the game; regrowth {Seconds(regrowthSeconds)} in Regrow mode, "
                    + $"the game's {Seconds(NativeSeconds(nativeRefill.Value, "waitTime"))} otherwise (set while playing)");
                continue;
            }
            if (Component(stage.Value, "DestroyOnLoot") == null)
            {
                plan.GrowthOnly++;
                string hit = "";
                if (IsHitStage(stage.Value))
                {
                    bool tree = IsTree(rootName);
                    plan.HitRoots[rootName] = stageName;
                    plan.HitStages[stageName] = tree;
                    hit = tree ? "; area harvest fells it (a tree)" : "; area harvest hits it";
                }
                plan.Report.Add($"PLANT {rootName}: {timing}; not looted (felled or chopped), growth time only{hit}");
                continue;
            }

            List<(Guid Item, long Count)> yield;
            try
            {
                yield = Harvest(read, stage.Value, itemsByRuntimeId);
            }
            catch (UnsupportedHarvestException unsupported)
            {
                // Destroyed when looted all the same (artichoke): Auto Replant replants it.
                oneShotStages.Add(stageName);
                plan.GrowthOnly++;
                plan.Report.Add($"PLANT {rootName}: {timing}; stays one-shot ({unsupported.Message})");
                continue;
            }
            if (!regrow)
            {
                oneShotStages.Add(stageName);
                plan.LeftOneShot++;
                plan.PerennialStages.Add(stageName);
                plan.Report.Add($"PLANT {rootName}: {timing}; stays one-shot ({stageName}, Crops Regrow off), area harvest takes it");
                continue;
            }
            GameRecord refillDonor = yield.Count == 1 ? hazelnut : banana;

            var patch = new TemplatePatch(KeyFor("refill", stageName), stage.ResourceId, stageName);
            foreach (string part in DestroyParts)
            {
                if (Component(stage.Value, part) != null)
                {
                    patch.RemoveComponents.Add(part);
                }
            }
            foreach (string part in RefillParts.Concat(OptionalRefillParts.Where(p => Component(hazelnut.Value, p) != null)))
            {
                patch.CopyComponents[part] = hazelnut.ResourceId;
            }
            patch.CopyComponents[Refill] = refillDonor.ResourceId;
            patch.Set["InteractionLootRefill.waitTime.value"] = Nanoseconds(regrowthSeconds);
            for (int slot = 0; slot < yield.Count; slot++)
            {
                patch.Set[$"InteractionLootRefill.items[{slot}].refillCount"] = yield[slot].Count;
                patch.Set[$"InteractionLootRefill.items[{slot}].maxCount"] = yield[slot].Count;
                plan.Items.Add(new ItemAssignment(stage.ResourceId, stageName, slot, yield[slot].Item));
            }
            patch.Set["InventorySetup.genericSlotCount"] = Math.Max(Int(hazelnutSetup, "genericSlotCount"), yield.Count);
            patch.Set["InventorySetup.availableSlotCount"] = Math.Max(Int(hazelnutSetup, "availableSlotCount"), yield.Count);
            AddEmptyToggle(patch, chest, invertToggle);
            plan.Patches.Add(patch);
            plan.MadePerennial++;
            plan.PerennialStages.Add(stageName);
            plan.MadePerennialStages.Add(stageName);
            plan.RefillWaits.Add(new RefillWait(stage.ResourceId, stageName, null));
            AddEarlyStages(plan, read, rootName, levels, finalLevel, patchedStages);
            // A stage with no offer of its own (cabbage: hit for its drops) gets the one-shot crops' harvest verb.
            uint ownVerb = VerbOf(stage.Value) is uint verb && verb != 0 ? verb : HarvestVerb;
            if (ownVerb != VerbOf(hazelnut.Value))
            {
                plan.OwnVerbs[stageName] = ownVerb;
            }
            string produce = string.Join(", ", yield.Select(y => $"{y.Count} x {ItemName(read, y.Item)}"));
            plan.Report.Add($"PLANT {rootName}: {timing}; made perennial ({stageName}): {produce} every {Seconds(regrowthSeconds)}");
        }
        SortedDictionary<string, string> seedlingItems = SeedlingItems(read, rootsByGuid);
        foreach (KeyValuePair<string, string> seedling in seedlingItems)
        {
            // Area Planting: every seedling item to the growth root it plants, whatever Crops Regrow says.
            plan.PlantedBy.TryAdd(seedling.Value, seedling.Key);
        }
        plan.Report.Add($"area planting: {plan.PlantedBy.Count} seedling items plant a growth root");
        // Since 1.7.1 for every plan: the crops made perennial are used up outside Regrow mode too (the running mod removes them).
        var madeStages = new HashSet<string>(plan.MadePerennialStages, StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> seedling in seedlingItems)
        {
            // Only crops used up when harvested: a game perennial (banana) or a felled tree keeps its root, so a seedling paid for it would
            // only come back to the backpack (1.5.0: harvested bananas sent their seedlings from the chests to the hotbar).
            if (ripeStageOf.TryGetValue(seedling.Key, out string? ripe) && (oneShotStages.Contains(ripe) || madeStages.Contains(ripe)))
            {
                plan.Seedlings[seedling.Key] = seedling.Value;
            }
        }
        plan.Report.Add($"auto replant: {plan.Seedlings.Count} of {plan.GrowthRoots} planted growth roots have a seedling item");
        return plan;
    }

    /// <summary>The destroy parts taken off a growing stage that offers an early harvest (its empty-inventory parts stay).</summary>
    public static readonly string[] EarlyDestroyParts = { "DestroyOnLoot", "DestroyOnLootActivated", "DestroyEntityOnLoot" };

    /// <summary>The growing stages of a growth root (every level but the last) that already offer the ripe harvest (the one-shot crops' harvest
    /// verb) and are destroyed when looted, with their template names. Growing stages that offer dig-up (tomato) are not among them.</summary>
    private static IEnumerable<(GameRecord Stage, string Name)> EarlyHarvestStages(Func<string, GameRecord?> read, JsonElement levels, JsonElement finalLevel)
    {
        Guid? ripeGuid = Reference(finalLevel, "upgradeEntity");
        foreach (JsonElement level in levels.EnumerateArray())
        {
            Guid? guid = Reference(level, "upgradeEntity");
            if (guid == null || guid == ripeGuid)
            {
                continue;
            }
            GameRecord? stage = read($"resource:{guid.Value:D}/{TemplateType}/0");
            if (stage == null || Component(stage.Value, "DestroyOnLoot") == null || VerbOf(stage.Value) != HarvestVerb)
            {
                continue;
            }
            yield return (stage, stage.Value.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? guid.ToString()! : guid.ToString()!);
        }
    }

    /// <summary>
    /// 1.8.1: the growing stages of a crop made perennial that already offer the ripe harvest (Rooibos, Sugar Cane, Nettle, Plant Fibre, Berry
    /// Bush, Cattails, Reed, Taro...). Looting one gave its small early yield and destroyed the crop, so it never reached its regrowing ripe stage.
    /// Their destroy parts are removed: the crop keeps growing. In Off mode (Replant too in 1.8.1 only) the running mod removes a looted planted one as
    /// before, and a looted wild one in every mode, as it does for the ripe stages it made perennial.
    /// </summary>
    private static void AddEarlyStages(CropPlan plan, Func<string, GameRecord?> read, string rootName, JsonElement levels, JsonElement finalLevel,
        HashSet<Guid> patchedStages)
    {
        foreach ((GameRecord found, string name) in EarlyHarvestStages(read, levels, finalLevel))
        {
            GameRecord stage = found;
            if (!patchedStages.Add(stage.ResourceId))
            {
                continue;
            }
            var patch = new TemplatePatch(KeyFor("early", name), stage.ResourceId, name);
            patch.RemoveComponents.AddRange(EarlyDestroyParts.Where(part => Component(stage.Value, part) != null));
            plan.Patches.Add(patch);
            plan.EarlyStages.Add(name);
            plan.Report.Add($"PLANT {rootName}: early harvest at {name} keeps the crop growing (Regrow and Replant modes)");
        }
    }

    /// <summary>A ripe stage a harvesting hit takes: one of the game's resource nodes (MiningNode) that is not gathered by hand with E. The game's
    /// perennials have a MiningNode too, next to their refill: a hit there would chop the plant, so they are never hit.</summary>
    public static bool IsHitStage(JsonElement stage)
    {
        return Component(stage, "MiningNode") != null && Component(stage, Refill) == null && Component(stage, "DestroyOnLoot") == null
            && Component(stage, "InteractionOfferRuntime") == null && Component(stage, "ClientInteractionOffer") == null;
    }

    /// <summary>Trees are felled by a hit (the tree falls): area harvest takes them only with Fell Trees on.</summary>
    public static bool IsTree(string rootName) => TreeName.IsMatch(rootName);

    /// <summary>What one harvest of a one-shot crop gives: its default inventory (every stack certain, the highest count), or its single pickup drop.</summary>
    public static List<(Guid Item, long Count)> Harvest(Func<string, GameRecord?> read, JsonElement stage, Func<uint, Guid?>? itemsByRuntimeId = null)
    {
        itemsByRuntimeId ??= ItemsByRuntimeId(read);
        var counts = new Dictionary<Guid, long>();
        var order = new List<Guid>();
        void Add(Guid item, long count)
        {
            if (count <= 0)
            {
                throw new UnsupportedHarvestException("an item count is not positive");
            }
            if (!counts.ContainsKey(item))
            {
                counts[item] = 0;
                order.Add(item);
            }
            counts[item] += count;
        }

        if (Component(stage, "DefaultInventory") is JsonElement inventoryPart)
        {
            Guid inventoryGuid = Reference(inventoryPart, "defaultInventory") ?? throw new UnsupportedHarvestException("its inventory has no contents");
            GameRecord inventory = read($"resource:{inventoryGuid:D}/{InventoryType}/0") ?? throw new UnsupportedHarvestException("its inventory could not be read");
            if (!inventory.Value.TryGetProperty("rootGroup", out JsonElement rootGroup))
            {
                throw new UnsupportedHarvestException("its inventory has no contents");
            }
            Collect(rootGroup, 0, Add);
        }
        else if (Component(stage, "ResourceNodePickupDrops") is JsonElement node)
        {
            JsonElement[] drops = node.TryGetProperty("drops", out JsonElement d) ? d.EnumerateArray().ToArray() : Array.Empty<JsonElement>();
            if (drops.Length != 1)
            {
                throw new UnsupportedHarvestException($"{drops.Length} weighted random drops");
            }
            Guid? item = Reference(drops[0], "item");
            if (item == null && Reference(drops[0], "entity") is Guid pickupGuid
                && read($"resource:{pickupGuid:D}/{TemplateType}/0") is GameRecord pickup)
            {
                if (Component(pickup.Value, "PickupItem") is JsonElement pickupItem)
                {
                    item = Reference(pickupItem, "item");
                }
                // Patch #2 (game 1.0.2.0) replaced the pickup's PickupItem with RuntimePickupItem, which names the item by its numeric id.
                if (item == null && Component(pickup.Value, "RuntimePickupItem") is JsonElement runtimePickup
                    && runtimePickup.TryGetProperty("data", out JsonElement pickupData) && Int(pickupData, "itemId") is long itemId && itemId != 0)
                {
                    item = itemsByRuntimeId((uint)itemId);
                }
            }
            long stack = Int(drops[0], "stackAmount");
            long times = Math.Max(1, Int(node, "numberOfDrops"));
            Add(item ?? throw new UnsupportedHarvestException("its drop's item could not be read"), stack * times);
        }
        else
        {
            throw new UnsupportedHarvestException("no inventory or pickup drop");
        }
        if (order.Count == 0)
        {
            throw new UnsupportedHarvestException("its harvest is empty");
        }
        if (order.Count > 2)
        {
            throw new UnsupportedHarvestException($"{order.Count} kinds of produce, at most 2 are supported");
        }
        return order.Select(item => (item, counts[item])).ToList();
    }

    private static void Collect(JsonElement group, int depth, Action<Guid, long> add)
    {
        if (depth > 12)
        {
            throw new UnsupportedHarvestException("its inventory is nested too deep");
        }
        if (group.TryGetProperty("isSelector", out JsonElement selector) && selector.ValueKind == JsonValueKind.True)
        {
            throw new UnsupportedHarvestException("its inventory picks at random");
        }
        if (group.TryGetProperty("lootLabels", out JsonElement labels)
            && (Count(labels, "labels") > 0 || Count(labels, "childGroups") > 0))
        {
            throw new UnsupportedHarvestException("its inventory uses loot labels");
        }
        if (group.TryGetProperty("stacks", out JsonElement stacks))
        {
            foreach (JsonElement stack in stacks.EnumerateArray())
            {
                Guid item = Reference(stack, "itemRef") ?? throw new UnsupportedHarvestException("a stack has no item");
                if (!stack.TryGetProperty("spawnProbability", out JsonElement probability) || probability.GetDouble() != 1.0)
                {
                    throw new UnsupportedHarvestException("a stack is not certain");
                }
                add(item, Math.Max(Int(stack, "countMin"), Int(stack, "countMax")));
            }
        }
        if (group.TryGetProperty("groups", out JsonElement groups))
        {
            foreach (JsonElement child in groups.EnumerateArray())
            {
                Collect(child, depth + 1, add);
            }
        }
    }

    /// <summary>Hides the ripe model while the inventory is empty: the chest's empty-state toggle, read inverted by the model.</summary>
    private static void AddEmptyToggle(TemplatePatch patch, GameRecord? chest, GameRecord? invertToggle)
    {
        if (chest == null || invertToggle == null)
        {
            return;
        }
        foreach (string part in EmptyToggleParts)
        {
            patch.CopyComponents[part] = chest.ResourceId;
        }
        patch.CopyComponents["ModelRenderHint"] = invertToggle.ResourceId;
        patch.Set["InventoryEmptyState.toggleVFX"] = false;
        patch.Set["InventoryEmptyState.isEmpty"] = false;
        patch.Set["ClientToggle.state"] = false;
        patch.Set["ClientToggleState.state"] = false;
    }

    public static JsonElement? Component(JsonElement template, string type)
    {
        if (!template.TryGetProperty("components", out JsonElement components) || components.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        foreach (JsonElement component in components.EnumerateArray())
        {
            if (component.TryGetProperty("$type", out JsonElement t) && t.GetString() == type)
            {
                return component;
            }
        }
        return null;
    }

    /// <summary>A template's interaction verb (InteractionOfferRuntime.defaultVerbId), or null.</summary>
    public static uint? VerbOf(JsonElement template)
    {
        JsonElement? offer = Component(template, "InteractionOfferRuntime");
        if (offer == null || !offer.Value.TryGetProperty("defaultVerbId", out JsonElement verb))
        {
            return null;
        }
        if (verb.ValueKind == JsonValueKind.Object && verb.TryGetProperty("value", out JsonElement inner))
        {
            verb = inner;
        }
        return verb.ValueKind == JsonValueKind.Number && verb.TryGetUInt32(out uint id) ? id : null;
    }

    /// <summary>A reference member as a GUID; null for none.</summary>
    public static Guid? Reference(JsonElement element, string member)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(member, out JsonElement value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        return Guid.TryParse(value.GetString(), out Guid guid) && guid != Guid.Empty ? guid : null;
    }

    /// <summary>The seedling item that plants each growth root: every item whose name holds "Seedling" and whose equipment's placedEntity is one of
    /// <paramref name="rootsByGuid"/> (root template GUID to name). Root name to item name; the first item by name wins when two plant one root.</summary>
    public static SortedDictionary<string, string> SeedlingItems(Func<string, GameRecord?> read, IReadOnlyDictionary<Guid, string> rootsByGuid)
    {
        var seedlings = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (read("names:resources/" + ItemType) is not GameRecord list
            || !list.Value.TryGetProperty("resources", out JsonElement resources) || resources.ValueKind != JsonValueKind.Array)
        {
            return seedlings;
        }
        foreach (JsonElement resource in resources.EnumerateArray())
        {
            string? name = resource.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            if (name == null || name.IndexOf("Seedling", StringComparison.Ordinal) < 0 || Reference(resource, "resourceId") is not Guid guid)
            {
                continue;
            }
            GameRecord? info = read($"resource:{guid:D}/{ItemType}/0");
            if (info == null || !info.Value.TryGetProperty("equipment", out JsonElement equipment)
                || Reference(equipment, "placedEntity") is not Guid placed || !rootsByGuid.TryGetValue(placed, out string? rootName))
            {
                continue;
            }
            seedlings.TryAdd(rootName, name);
        }
        return seedlings;
    }

    /// <summary>The staged name of a patch: Kiln wants ^[a-z][a-z0-9_.-]{0,95}$.</summary>
    public static string KeyFor(string kind, string templateName)
    {
        string key = kind + "-" + KeyUnsafe.Replace(templateName.ToLowerInvariant(), "-").Trim('-');
        return key.Length > 96 ? key.Substring(0, 96) : key;
    }

    /// <summary>An item's debug name for the log (Food_Tomato), else its GUID.</summary>
    public static string ItemName(Func<string, GameRecord?> read, Guid item)
    {
        GameRecord? info = read($"resource:{item:D}/{ItemType}/0");
        return info != null && info.Value.TryGetProperty("debugName", out JsonElement name) && name.GetString() is string text && text.Length > 0 ? text : item.ToString("D");
    }

    public static long Nanoseconds(double seconds) => (long)Math.Round(seconds * NanosecondsPerSecond);

    private static GameRecord Require(Func<string, GameRecord?> read, string templateName)
    {
        return read("template:" + templateName) ?? throw new InvalidOperationException($"the game's perennial {templateName} could not be read");
    }

    private static void RequireComponent(GameRecord record, string templateName, string type)
    {
        if (Component(record.Value, type) == null)
        {
            throw new InvalidOperationException($"the game's perennial {templateName} has no {type} any more");
        }
    }

    /// <summary>Finds an item by the game's numeric item id (FNV-1a-32 of its GUID's bytes). The list of every item is read once, at the first lookup.</summary>
    public static Func<uint, Guid?> ItemsByRuntimeId(Func<string, GameRecord?> read)
    {
        Dictionary<uint, Guid>? items = null;
        return itemId =>
        {
            if (items == null)
            {
                items = new Dictionary<uint, Guid>();
                if (read("names:resources/" + ItemType) is GameRecord list
                    && list.Value.TryGetProperty("resources", out JsonElement resources) && resources.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement resource in resources.EnumerateArray())
                    {
                        if (Reference(resource, "resourceId") is Guid guid)
                        {
                            items.TryAdd(RuntimeItemId(guid), guid);
                        }
                    }
                }
            }
            return items.TryGetValue(itemId, out Guid found) ? found : null;
        };
    }

    private static uint RuntimeItemId(Guid guid)
    {
        uint hash = 2166136261;
        foreach (byte b in guid.ToByteArray())
        {
            hash = unchecked((hash ^ b) * 16777619);
        }
        return hash;
    }

    private static long Int(JsonElement element, string member)
    {
        return element.TryGetProperty(member, out JsonElement value) && value.ValueKind == JsonValueKind.Number ? (long)Math.Round(value.GetDouble()) : 0;
    }

    private static int Count(JsonElement element, string member)
    {
        return element.TryGetProperty(member, out JsonElement value) && value.ValueKind == JsonValueKind.Array ? value.GetArrayLength() : 0;
    }

    /// <summary>A time member of the snapshot (seconds), or 0.</summary>
    private static double NativeSeconds(JsonElement element, string member)
    {
        return element.TryGetProperty(member, out JsonElement value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;
    }

    private static string Seconds(double seconds) => seconds.ToString("0.#", CultureInfo.InvariantCulture) + " s";
}

/// <summary>A crop whose harvest a fixed refill can't repeat (random drops, loot labels): it stays one-shot.</summary>
public sealed class UnsupportedHarvestException : Exception
{
    public UnsupportedHarvestException(string message) : base(message)
    {
    }
}
