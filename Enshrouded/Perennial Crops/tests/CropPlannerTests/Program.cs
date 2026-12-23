using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using PerennialCrops;

// Runs the planner on Kiln's offline snapshot of the game's data (the records Mod.OnBoot reads), through snapshot_reader.py, and checks what it would
// change. Usage: CropPlannerTests [game folder]. The snapshot is the one Kiln's launcher made in <game>\kiln\data\boot-gamedata.
string game = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal)) ?? @"D:\SteamLibrary\steamapps\common\Enshrouded";
string snapshots = Path.Combine(game, "kiln", "data", "boot-gamedata");
DirectoryInfo? snapshot = Directory.Exists(snapshots)
    ? new DirectoryInfo(snapshots).GetDirectories().Where(d => File.Exists(Path.Combine(d.FullName, "index.json"))).OrderByDescending(d => d.LastWriteTimeUtc).FirstOrDefault()
    : null;
if (snapshot == null)
{
    Console.WriteLine($"FAIL: no boot snapshot in {snapshots} (start the game once through Kiln's launcher with a boot mod enabled)");
    return 1;
}

int failures = 0;
void Check(bool condition, string what)
{
    if (!condition)
    {
        failures++;
        Console.WriteLine("FAIL: " + what);
    }
}

var start = new ProcessStartInfo("py", new[] { "-3.14", "-I", Path.Combine(AppContext.BaseDirectory, "snapshot_reader.py"), snapshot.FullName })
{
    RedirectStandardInput = true,
    RedirectStandardOutput = true,
    UseShellExecute = false,
};
using Process reader = Process.Start(start) ?? throw new InvalidOperationException("py could not start");
// A hard ceiling: a reader that stops answering fails the run instead of hanging it.
var watchdog = Task.Delay(TimeSpan.FromMinutes(3)).ContinueWith(_ =>
{
    if (!reader.HasExited)
    {
        Console.WriteLine("FAIL: the snapshot reader took longer than 3 minutes");
        reader.Kill(entireProcessTree: true);
        Environment.Exit(1);
    }
});

var cache = new Dictionary<string, GameRecord?>(StringComparer.Ordinal);
GameRecord? Read(string query)
{
    if (cache.TryGetValue(query, out GameRecord? known))
    {
        return known;
    }
    reader.StandardInput.WriteLine(query);
    string line = reader.StandardOutput.ReadLine() ?? throw new InvalidOperationException("the snapshot reader stopped");
    JsonElement answer = JsonDocument.Parse(line).RootElement.Clone();
    GameRecord? record = answer.GetProperty("ok").GetBoolean()
        ? new GameRecord(answer.GetProperty("resourceId").ValueKind == JsonValueKind.String ? Guid.Parse(answer.GetProperty("resourceId").GetString()!) : Guid.Empty,
            answer.GetProperty("value"))
        : null;
    cache[query] = record;
    return record;
}

Guid TemplateGuid(string name) => Read("template:" + name)?.ResourceId ?? Guid.Empty;
Guid hazelnut = TemplateGuid(CropPlanner.HazelnutDonor);
Guid banana = TemplateGuid(CropPlanner.BananaDonor);
Guid chest = TemplateGuid(CropPlanner.ChestDonor);
Guid chandelier = TemplateGuid(CropPlanner.InvertToggleDonor);
Check(hazelnut != Guid.Empty && banana != Guid.Empty && chest != Guid.Empty && chandelier != Guid.Empty, "the donor templates are in the snapshot");

CropPlan plan = CropPlanner.Plan(Read, 600, 600, true);
Console.WriteLine(plan.Summary);

// Eternal Harvest 0.3.0's report on the same game build: 64 plants, 44 refill plants of which 5 native, 20 growth only.
Check(plan.GrowthRoots == 64, $"64 planted growth roots (got {plan.GrowthRoots})");
Check(plan.MadePerennial == 39, $"39 crops made perennial (got {plan.MadePerennial})");
Check(plan.AlreadyPerennial == 5, $"5 already perennial: banana, coconut, coffee, date palm, hazelnut (got {plan.AlreadyPerennial})");
Check(plan.GrowthOnly == 20, $"20 growth only: 19 felled or chopped, artichoke's random drops (got {plan.GrowthOnly})");
Check(plan.Skipped == 0, $"nothing skipped (got {plan.Skipped}): " + string.Join(" | ", plan.Report.Where(l => l.StartsWith("SKIPPED", StringComparison.Ordinal))));
Check(plan.Report.Any(l => l.Contains("T7_Plant_Growth_Artichoke", StringComparison.Ordinal) && l.Contains("stays one-shot", StringComparison.Ordinal)), "artichoke stays one-shot");

// Ripe stages this mod made perennial: what the running mod removes when a wild plant of that template is looted. Never the game's own perennials.
var made = new HashSet<string>(plan.MadePerennialStages, StringComparer.Ordinal);
Check(made.Count == 39, $"39 ripe stages made perennial (got {made.Count})");
Check(made.IsSubsetOf(plan.PerennialStages), "the made perennial stages are perennial stages");
Check(!made.Any(n => n.Contains("PlayerPlanted", StringComparison.OrdinalIgnoreCase)), "no game perennial (PlayerPlanted_Refill) among them");
int sharedWithWild = made.Count(n => n.StartsWith("Scatter_Loot_", StringComparison.Ordinal));
Console.WriteLine($"{sharedWithWild} made perennial ripe stages are Scatter_Loot_ templates wild plants share");
Check(sharedWithWild == 14, $"14 of them Scatter_Loot_ templates wild plants share (got {sharedWithWild})");
Check(made.Contains("Scatter_Loot_AncientLand_Plant_Cabbage_01_d") && made.Contains("T1_Plant_Growth_Tomato_Seedling_2_harvest"), "cabbage and tomato among them");
// The crops' own verbs, put back on wild plants (the copied hazelnut offer carries the planted perennials' Repot verb).
Console.WriteLine($"own verbs: {plan.OwnVerbs.Count} stages, verbs {string.Join(", ", plan.OwnVerbs.Values.Distinct())}");
Check(plan.OwnVerbs.Count == 39, $"every made perennial stage has its own verb recorded (got {plan.OwnVerbs.Count})");
Check(plan.OwnVerbs.Keys.All(made.Contains), "own verbs only for made perennial stages");
Check(plan.OwnVerbs.GetValueOrDefault("T6_Plant_Growth_Rice_01_d_Harvest") == 1577711826u, "rice: its own harvest verb 1577711826");
Check(!plan.OwnVerbs.Values.Contains(2799584360u), "never the planted perennials' Repot verb");
Check(plan.OwnVerbs.GetValueOrDefault("Scatter_Loot_AncientLand_Plant_Cabbage_01_d") == CropPlanner.HarvestVerb, "cabbage (no offer of its own): the one-shot crops' harvest verb");
Check(plan.OwnVerbs.GetValueOrDefault("Scatter_Loot_coldheights_Pumpkin_01c") == 48836331u, "pumpkin: its own verb 48836331");

// Watching a looted plant of a made perennial stage (hand loot, another mod's injected loot, an auto loot's pickup), one step at a time.
Check(HarvestRules.DecideWild(false, false, true, 0, null) == WildDecision.Remove, "wild and emptied: removed at once, even with no loot answer (an auto loot)");
Check(HarvestRules.DecideWild(false, false, false, 100, 100) == WildDecision.Wait, "wild, loot accepted 0.1 s ago, produce not gone yet: wait");
Check(HarvestRules.DecideWild(false, false, false, 1_600, 1_500) == WildDecision.Remove, "wild, loot accepted 1.5 s ago (no empty state to read): removed");
Check(HarvestRules.DecideWild(false, false, false, 9_000, null) == WildDecision.Wait, "wild, no answer and still full after 9 s: wait");
Check(HarvestRules.DecideWild(false, false, false, 10_000, null) == WildDecision.NotLooted, "wild, still full after 10 s: the loot didn't happen, left alone");
// 1.7.3: a ripe stage emptied with no loot seen (Kiln Auto Loot takes in place) counts as a harvest only after it was seen with produce.
Check(HarvestRules.EmptiedUnseen(wasFull: true, emptyNow: true), "unseen take: seen full, now empty: a harvest");
Check(!HarvestRules.EmptiedUnseen(wasFull: false, emptyNow: true), "unseen take: empty at the first read (regrowing from before): left alone");
Check(!HarvestRules.EmptiedUnseen(wasFull: true, emptyNow: false), "unseen take: still full: nothing");
Check(HarvestRules.DecideWild(false, true, true, 0, 0, removePlanted: true) == WildDecision.Remove, "unseen take in Replant mode: a planted, emptied crop is removed at once");
Check(HarvestRules.DecideWild(false, true, true, 0, 0) == WildDecision.Planted, "planted and emptied: refills, never removed");
Check(HarvestRules.DecideWild(false, null, true, 4_900, 4_900) == WildDecision.Wait, "Kiln can't tell yet (its pass hasn't seen the plant): asked again, not left alone at once");
Check(HarvestRules.DecideWild(false, null, true, 5_000, 5_000) == WildDecision.Unknown, "Kiln still can't tell after 5 s: left alone");
Check(HarvestRules.DecideWild(false, null, false, 300, null) == WildDecision.Wait && HarvestRules.DecideWild(false, false, true, 300, null) == WildDecision.Remove,
    "unknown on the first step, wild on the next: removed");
Check(HarvestRules.DecideWild(true, null, false, 0, null) == WildDecision.Gone, "gone already: nothing to do");
Check(HarvestRules.DecideWild(false, true, true, 0, 0, removePlanted: true) == WildDecision.Remove, "1.7.1: planted and emptied in Replant or Off: removed");
Check(HarvestRules.DecideWild(false, true, false, 100, 100, removePlanted: true) == WildDecision.Wait, "1.7.1: planted, produce not gone yet: wait");
Check(HarvestRules.DecideWild(false, true, false, 10_000, null, removePlanted: true) == WildDecision.NotLooted, "1.7.1: planted, still full after 10 s: left alone");
Check(!HarvestRules.AreaTakes(false) && HarvestRules.AreaTakes(true) && HarvestRules.AreaTakes(null), "area harvest: never a wild plant, planted or unknown taken");

// Plants harvested with a hit: the 19 felled or chopped, 13 of them trees. Never the perennials (their ripe stage has a MiningNode next to the refill).
Check(plan.HitRoots.Count == 19, $"19 planted plants harvested with a hit (got {plan.HitRoots.Count}): {string.Join(", ", plan.HitRoots.Keys)}");
Check(plan.HitStages.Count(s => s.Value) == 13, $"13 of them trees (got {plan.HitStages.Count(s => s.Value)})");
Check(plan.HitRoots.GetValueOrDefault("T4_Plant_Growth_Aloe") == "Scatter_Loot_Steppes_Above_Aloe_01_c_harvest" && !plan.HitStages["Scatter_Loot_Steppes_Above_Aloe_01_c_harvest"],
    "aloe: hit at its ripe stage, not a tree");
Check(plan.HitStages.GetValueOrDefault("Scatter_Loot_Grassland_Above_Tree_01_d"), "greenhill tree 01: a tree");
Check(!plan.HitStages.Keys.Any(plan.PerennialStages.Contains), "no perennial ripe stage is hit");
Check(!plan.HitRoots.ContainsKey("T7_Plant_Growth_Artichoke") && !plan.HitRoots.ContainsKey("T7_Plant_Growth_Cabbage"), "artichoke and cabbage are never hit");
var hitStages = new Dictionary<string, bool> { ["aloe"] = false, ["tree"] = true, ["cactus"] = false };
Check(HarvestRules.TakesHit("aloe", "aloe", hitStages, false, false), "hit: same kind taken");
Check(!HarvestRules.TakesHit("aloe", "cactus", hitStages, false, false) && HarvestRules.TakesHit("aloe", "cactus", hitStages, true, false), "hit: another kind only with Harvest Any Crop");
Check(!HarvestRules.TakesHit("tree", "tree", hitStages, false, false) && HarvestRules.TakesHit("tree", "tree", hitStages, false, true), "hit: trees only with Fell Trees");
Check(!HarvestRules.TakesHit("aloe", "tree", hitStages, true, false), "hit: Harvest Any Crop takes no tree without Fell Trees");
Check(!HarvestRules.TakesHit("aloe", "tomato", hitStages, true, true), "hit: a crop picked with E is never hit");

TemplatePatch Stage(string name) => plan.Patches.Single(p => p.TemplateName == name);
List<ItemAssignment> ItemsOf(string name) => plan.Items.Where(i => i.TemplateName == name).OrderBy(i => i.Slot).ToList();

// Tomato: its default inventory gives 2 tomatoes; the refill parts come from the hazelnut bush.
TemplatePatch tomato = Stage("T1_Plant_Growth_Tomato_Seedling_2_harvest");
Check(tomato.RemoveComponents.Contains("DestroyOnLoot"), "tomato: DestroyOnLoot removed");
Check(CropPlanner.RefillParts.All(p => tomato.CopyComponents.GetValueOrDefault(p) == hazelnut), "tomato: refill parts copied from the hazelnut bush");
Check(tomato.CopyComponents.GetValueOrDefault("InteractionLootRefill") == hazelnut, "tomato: one produce, refill copied from the hazelnut bush");
Check(Equals(tomato.Set.GetValueOrDefault("InteractionLootRefill.items[0].maxCount"), 2L), "tomato: 2 per regrowth");
Check(Equals(tomato.Set.GetValueOrDefault("InteractionLootRefill.waitTime.value"), 600_000_000_000L), "tomato: regrowth 600 s in nanoseconds");
Check(ItemsOf(tomato.TemplateName).Select(i => i.Item).SequenceEqual(new[] { Guid.Parse("50f6d8b9-5b07-4f5b-b35c-d54bd2a315d2") }), "tomato: refills tomatoes");
Check(tomato.CopyComponents.GetValueOrDefault("ModelRenderHint") == chandelier && tomato.CopyComponents.GetValueOrDefault("ClientToggle") == chest,
    "tomato: hides while regrowing (the chest's empty toggle, the chandelier's inverted model)");
Check(Equals(tomato.Set.GetValueOrDefault("InventoryEmptyState.toggleVFX"), false), "tomato: no chest VFX on the empty toggle");

// Wheat gives two kinds of produce: the banana plant's refill has two slots.
TemplatePatch wheat = Stage("Plant_Wheat_Grown_Step03_Harvest");
Check(wheat.CopyComponents.GetValueOrDefault("InteractionLootRefill") == banana, "wheat: two produce, refill copied from the banana plant");
Check(ItemsOf(wheat.TemplateName).Count == 2 && wheat.Set.ContainsKey("InteractionLootRefill.items[1].maxCount"), "wheat: both slots set");
Check(Equals(wheat.Set.GetValueOrDefault("InventorySetup.availableSlotCount"), 2L), "wheat: room for 2 stacks");

// Cabbage has no inventory, one pickup drop of 2, dropped 5 times; its item comes from the pickup's template.
TemplatePatch cabbage = Stage("Scatter_Loot_AncientLand_Plant_Cabbage_01_d");
Check(Equals(cabbage.Set.GetValueOrDefault("InteractionLootRefill.items[0].maxCount"), 10L), "cabbage: 10 per regrowth");
Check(ItemsOf(cabbage.TemplateName).Count == 1 && ItemsOf(cabbage.TemplateName)[0].Item != Guid.Empty, "cabbage: its produce found through the pickup");

// Red mushrooms give 1 to 2: the refill gives the highest.
Check(Equals(Stage("T1_Plant_Growth_Mushroom_2_harvest").Set.GetValueOrDefault("InteractionLootRefill.items[0].maxCount"), 2L), "red mushrooms: 2 per regrowth");

// 1.7.5: the game's own perennials get no boot patch (no hiding, no wait time): Mode is live, so a boot patch applied in Replant and Off too.
string[] gamePerennials =
{
    "Scatter_Loot_Wetland_Coffeetree_d_fruits_harvest_Playerplanted_Refill", "Scatter_Loot_Wetland_Above_Bananaplant_01_e_fruits_harvest_PlayerPlanted_Refill",
    "Scatter_Loot_Wetland_Above_Coconutpalm_01_e_fruits_harvest_PlayerPlanted_Refill", "Scatter_Loot_Desert_Above_Datepalm_01_e_fruits_harvest_PlayerPlanted_Refill",
    "Scatter_Loot_DeepWoods_Hazelnut_d_nuts_harvest_Playerplanted_Refill",
};
Check(gamePerennials.All(name => plan.Patches.All(p => p.TemplateName != name)), "the game's perennials: no template patch");
Check(gamePerennials.All(name => plan.PerennialStages.Contains(name) && plan.RefillWaits.Any(w => w.TemplateName == name)),
    "the game's perennials: still taken by area harvest, regrowth time set while playing");
Check(ItemsOf(gamePerennials[0]).Count == 0, "coffee: its produce untouched");

// 1.8.1: growing stages that already offer the ripe harvest keep the crop growing when looted (a Rooibos harvested early was destroyed).
var early = new HashSet<string>(plan.EarlyStages, StringComparer.Ordinal);
Console.WriteLine($"early harvest stages: {early.Count}: {string.Join(", ", early.OrderBy(n => n))}");
Check(early.Contains("T3_Plant_Growth_Rooibos_Seedling_1_harvest") && early.Contains("T3_Plant_Growth_SugarCane_Seedling_1_harvest")
    && early.Contains("T2_Plant_Growth_Nettle_Seedling_1_harvest"), "rooibos, sugar cane and nettle's early harvest stages found");
Check(!early.Overlaps(plan.PerennialStages) && !early.Any(n => n.Contains("PlayerPlanted", StringComparison.OrdinalIgnoreCase) || n.Contains("InstantLoot", StringComparison.Ordinal)),
    "no ripe stage, and none of the game's perennials, among them");
Check(!early.Contains("T1_Plant_Growth_Tomato_Seedling_1"), "an ordinary growing stage (tomato, dig-up verb) is left alone");
TemplatePatch rooibosEarly = plan.Patches.Single(p => p.TemplateName == "T3_Plant_Growth_Rooibos_Seedling_1_harvest");
Check(rooibosEarly.RemoveComponents.SequenceEqual(new[] { "DestroyOnLoot" }) && rooibosEarly.CopyComponents.Count == 0 && rooibosEarly.Set.Count == 0,
    "rooibos's early stage only loses DestroyOnLoot");
// 1.8.2: the Unripe Warning asks about every planted crop's growing stages that offer the ripe harvest, never a ripe stage.
var unripe = new HashSet<string>(plan.UnripeStages, StringComparer.Ordinal);
Console.WriteLine($"unripe warning stages: {unripe.Count}");
Check(early.IsSubsetOf(unripe), "every early harvest stage is an unripe warning stage");
Check(unripe.Contains("Scatter_Loot_DeepWoods_Hazelnut_a_noharvest_InstantLoot") && unripe.Contains("Scatter_Loot_Steppes_Bush_02_Twigs_a"),
    "the game's perennials and hit bushes with a harvestable growing stage are warned about too");
Check(!unripe.Overlaps(plan.PerennialStages) && !unripe.Overlaps(plan.HitStages.Keys), "no ripe stage among the unripe warning stages");
Check(!unripe.Contains("T1_Plant_Growth_Tomato_Seedling_1"), "no dig-up growing stage among them");
// Growth: strawberry has three stages of factor 1, so 600 s is 200 s per stage, with no random stretch.
TemplatePatch strawberry = plan.Patches.Single(p => p.TemplateName == "T2_Plant_Growth_Strawberry");
Check(Equals(strawberry.Set.GetValueOrDefault("Growth.minDuration.value"), 200_000_000_000L), "strawberry: 200 s per stage");
Check(Equals(strawberry.Set.GetValueOrDefault("Growth.randomDurationScale.max"), 1.0), "strawberry: no random stretch");
Check(plan.Patches.Count(p => p.Key.StartsWith("growth-", StringComparison.Ordinal)) == 64, "every growth root gets the growth time");

// What Kiln accepts: staged names, one patch per template, the 4,096 changes of a start.
var keyPattern = new Regex("^[a-z][a-z0-9_.-]{0,95}$");
Check(plan.Patches.All(p => keyPattern.IsMatch(p.Key) && !p.Key.Contains("..", StringComparison.Ordinal)), "every staged name is one Kiln accepts");
Check(plan.Patches.Select(p => p.Key).Distinct().Count() == plan.Patches.Count, "staged names are unique");
Check(plan.Patches.Select(p => p.Resource).Distinct().Count() == plan.Patches.Count, "one patch per template");
int changes = plan.Patches.Sum(p => p.RemoveComponents.Count + p.CopyComponents.Count + p.Set.Count);
Console.WriteLine($"{plan.Patches.Count} templates, {changes} changes, {plan.Items.Count} refill items");
Check(changes <= 4096, $"at most 4,096 changes in one start (got {changes})");
Check(plan.Patches.All(p => p.Set.Keys.All(path => !path.Contains("lootableItemRef", StringComparison.Ordinal))), "no reference is set by a resource patch");

// Hiding off: nothing of the toggle is copied or set.
CropPlan shown = CropPlanner.Plan(Read, 600, 600, false);
Check(shown.Patches.All(p => !p.CopyComponents.ContainsKey("ModelRenderHint") && !p.Set.Keys.Any(k => k.StartsWith("ClientToggle", StringComparison.Ordinal))),
    "Hide While Regrowing off: crops stay visible");
Check(shown.MadePerennial == plan.MadePerennial, "Hide While Regrowing changes no crop's refill");

// Other times reach the patches.
CropPlan fast = CropPlanner.Plan(Read, 30, 45, true);
Check(Equals(fast.Patches.Single(p => p.TemplateName == "T2_Plant_Growth_Strawberry").Set["Growth.minDuration.value"], 10_000_000_000L), "growth 30 s: 10 s per strawberry stage");
Check(Equals(fast.Patches.Single(p => p.TemplateName == tomato.TemplateName).Set["InteractionLootRefill.waitTime.value"], 45_000_000_000L), "regrowth 45 s");

bool refused = false;
try
{
    CropPlanner.Plan(Read, 0, 600, true);
}
catch (ArgumentOutOfRangeException)
{
    refused = true;
}
Check(refused, "a growth time under 1 s is refused");

// Sync Growth Time off: no growth root is touched, the crops change as before.
CropPlan native = CropPlanner.Plan(Read, null, 600, true);
Check(native.Patches.All(p => !p.Key.StartsWith("growth-", StringComparison.Ordinal)), "Sync Growth Time off: every plant keeps the game's growth time");
Check(native.MadePerennial == 39 && native.AlreadyPerennial == 5, "Sync Growth Time off: the same crops made perennial");
Check(native.Report.Any(l => l.Contains("T2_Plant_Growth_Strawberry:", StringComparison.Ordinal) && l.Contains("growth 2700 s (the game's)", StringComparison.Ordinal)),
    "Sync Growth Time off: the report gives the game's growth time");

// Area harvest: the 44 refilling ripe stages, the same kind unless Harvest Any Crop is on.
var stages = new HashSet<string>(plan.PerennialStages, StringComparer.Ordinal);
Check(stages.Count == 44, $"44 perennial ripe stages for area harvest (got {stages.Count})");
Check(stages.Contains("T1_Plant_Growth_Tomato_Seedling_2_harvest") && stages.Contains("Scatter_Loot_Wetland_Above_Bananaplant_01_e_fruits_harvest_PlayerPlanted_Refill"),
    "area harvest takes made and native perennials");
Check(!stages.Contains("Scatter_Loot_AncientLand_Artichoke_01_d"), "area harvest leaves artichoke (one-shot)");
const string Tomato = "T1_Plant_Growth_Tomato_Seedling_2_harvest";
const string Flax = "T3_Plant_Growth_Flax_Seedling_2_harvest";
Check(HarvestRules.Takes(Tomato, Tomato, stages, false), "a tomato takes the tomatoes around it");
Check(!HarvestRules.Takes(Tomato, Flax, stages, false), "a tomato leaves the flax around it");
Check(HarvestRules.Takes(Tomato, Flax, stages, true), "Harvest Any Crop: a tomato takes the flax too");
Check(!HarvestRules.Takes(Tomato, "T1_Plant_Growth_Tomato_Seedling_1", stages, true), "a growing tomato is never taken");
Check(!HarvestRules.Takes(Tomato, null, stages, true) && !HarvestRules.Takes(null, Tomato, stages, true), "no name: nothing taken");
Check(HarvestRules.AreaMeters(0) == 1 && HarvestRules.AreaMeters(500) == 100 && HarvestRules.AreaMeters(double.NaN) == 30, "area size held to 1 to 100 m, 30 m by default");
Check(HarvestRules.InSquare(0, 0, 15, -15, 30) && !HarvestRules.InSquare(0, 0, 15.01, 0, 30), "the square's edges count, outside doesn't");

// Crops Regrow off: no ripe stage is changed, area harvest still takes the same 44 stages, growth times still apply.
CropPlan oneShot = CropPlanner.Plan(Read, 600, 600, true, regrow: false);
Console.WriteLine(oneShot.Summary);
Check(oneShot.MadePerennial == 0 && oneShot.LeftOneShot == 39 && oneShot.AlreadyPerennial == 5, $"Crops Regrow off: 39 left one-shot, 5 game perennials (got {oneShot.LeftOneShot}, {oneShot.AlreadyPerennial})");
Check(oneShot.Patches.All(p => p.Key.StartsWith("growth-", StringComparison.Ordinal)), "Crops Regrow off: only growth roots are patched");
Check(oneShot.Patches.Count == plan.Patches.Count(p => p.Key.StartsWith("growth-", StringComparison.Ordinal)), "Crops Regrow off: every growth root still gets Growth Time");
Check(oneShot.Items.Count == 0 && oneShot.MadePerennialStages.Count == 0 && oneShot.OwnVerbs.Count == 0, "Crops Regrow off: no refill items, no wild removal, no verbs");
Check(new HashSet<string>(oneShot.PerennialStages, StringComparer.Ordinal).SetEquals(stages), "Crops Regrow off: area harvest takes the same 44 ripe stages");
Check(oneShot.HitStages.Count == plan.HitStages.Count, "Crops Regrow off: the same hit plants and trees");
Console.WriteLine($"auto replant: {oneShot.Seedlings.Count} seedlings, e.g. corn {oneShot.Seedlings.GetValueOrDefault("T1_Plant_Growth_Corn")}");
Check(oneShot.Seedlings.Count == 40, $"Crops Regrow off: a seedling for the 39 one-shot crops and the artichoke, the crops used up when harvested (got {oneShot.Seedlings.Count})");
Check(!oneShot.Seedlings.ContainsKey("T6_Plant_Growth_Banana") && !oneShot.Seedlings.Keys.Any(k => k.Contains("Tree", StringComparison.Ordinal)),
    "no replant seedling for game perennials (banana) or trees: their roots stay");
Check(oneShot.Seedlings.ContainsKey("T7_Plant_Growth_Artichoke"), "the artichoke (one-shot, random harvest) is replanted");
Check(oneShot.Seedlings.GetValueOrDefault("T1_Plant_Growth_Corn") == "T1_Seedling_Grain_Corn", "corn is planted by T1_Seedling_Grain_Corn");
Check(oneShot.Seedlings.Values.All(i => i.Contains("Seedling", StringComparison.Ordinal)), "every replant item is a seedling");
// 1.7.1: the Regrow plan is the plan of every Mode, so it lists the same seedlings (the made perennials and the artichoke), and the refilling
// ripe stages for Regrowth Time while playing.
Check(plan.Seedlings.Count == 40 && plan.Seedlings.All(s => oneShot.Seedlings.GetValueOrDefault(s.Key) == s.Value),
    $"1.7.1: the Regrow plan lists the same 40 replant seedlings (got {plan.Seedlings.Count})");
Check(!plan.Seedlings.ContainsKey("T6_Plant_Growth_Banana"), "1.7.1: no replant seedling for a game perennial in the Regrow plan");
Check(plan.RefillWaits.Count == plan.MadePerennial + plan.AlreadyPerennial, $"1.7.1: a wait time for every refilling ripe stage (got {plan.RefillWaits.Count})");
Check(plan.RefillWaits.Count(w => w.GameSeconds is double g && g > 0) == plan.AlreadyPerennial, "1.7.1: the game's perennials keep their own regrowth for Replant and Off");
Check(plan.RefillWaits.Where(w => w.GameSeconds == null).Select(w => w.TemplateName).OrderBy(n => n).SequenceEqual(plan.MadePerennialStages.OrderBy(n => n)),
    "1.7.1: the made perennials have no game regrowth");
CropPlan untouched = CropPlanner.Plan(Read, null, 600, true, regrow: false);
Check(untouched.Patches.Count == 0, $"Crops Regrow and Sync Growth Time off: no template patched (got {untouched.Patches.Count})");

// Area Planting: every seedling item knows the growth root it plants, whatever Crops Regrow says.
Check(plan.PlantedBy.GetValueOrDefault("T1_Seedling_Vegetable_Tomato") == "T1_Plant_Growth_Tomato", "the tomato seedling plants T1_Plant_Growth_Tomato (Crops Regrow on)");
Check(oneShot.PlantedBy.Count == plan.PlantedBy.Count && plan.PlantedBy.Count >= 60, $"area planting: a root for (nearly) every seedling, either way (got {plan.PlantedBy.Count})");
Check(AreaPlanner.IsTree("T1_Seedling_Greenhillzone_Tree_01") && AreaPlanner.IsTree("T5_Seedling_Pine") && AreaPlanner.IsTree("T6_Seedling_Coconut_Palm"), "saplings are trees");
Check(!AreaPlanner.IsTree("T1_Seedling_Vegetable_Tomato") && !AreaPlanner.IsTree("T6_Seedling_Banana"), "crops are not trees");
Check(AreaPlanner.IsSeedling("T1_Seedling_Vegetable_Tomato") && !AreaPlanner.IsSeedling("Material_T1_Wood_Logs") && !AreaPlanner.IsSeedling(null), "seedling names");
Check(AreaPlanner.Forward(0) == (0, 1) && AreaPlanner.Forward(80) == (1, 0) && AreaPlanner.Forward(200) == (0, -1) && AreaPlanner.Forward(-60) == (-1, 0), "headings snap to 90 degrees");
Check(AreaPlanner.ClampSpacing(1.1) == 1.0 && AreaPlanner.ClampSpacing(0) == 0.5 && AreaPlanner.ClampSpacing(50) == 10, "spacing in 0.25 steps, 0.5 to 10 m");
Check(AreaPlanner.EffectiveSpacing(0.5, false) == 0.75 && AreaPlanner.EffectiveSpacing(0.5, true) == 0.5 && AreaPlanner.EffectiveSpacing(1.0, false) == 1.0,
    "spacing below 0.75 m only with Allow Closer Than Vanilla");
var betweenRows = new FakeWorld(_ => 50, _ => 41u, new Point3(99.75, 50, 200.25), new Point3(99.75, 50, 201.25), new Point3(100.75, 50, 200.25), new Point3(100.75, 50, 201.25));
PlantingPlan squeezed = AreaPlanner.Plan(new Point3(100.3, 50, 200.3), new PlantingPattern(PlantingMode.Row, 3, 3, 3, 25, 0.5, true, false), new PlantingContext(0, null, null, null), betweenRows);
Check(squeezed.HandOccupied && squeezed.ToPlant.All(s => betweenRows.CropsNear(s.Position, 0.74).Count == 0) && squeezed.Spots.Take(1).All(s => s.State == SpotState.Occupied),
    $"a row 0.5 m from crops on each side: the planted spot and the spots beside crops are taken, as the game refuses them (got {string.Join(", ", squeezed.Spots.Select(s => s.State))})");
PlantingPlan closer = AreaPlanner.Plan(new Point3(100.3, 50, 200.3), new PlantingPattern(PlantingMode.Row, 3, 3, 3, 25, 0.5, true, false) { AllowCloserThanVanilla = true },
    new PlantingContext(0, null, null, null), betweenRows);
Check(!closer.HandOccupied && closer.HandState == SpotState.Plant && closer.ToPlant.Count() == 2 && Math.Abs(closer.Spacing - 0.5) < 1e-9,
    $"Allow Closer Than Vanilla: a row 0.5 m from crops on each side is planted at 0.5 m (got {string.Join(", ", closer.Spots.Select(s => s.State))})");

// Spots stand on the world's voxel grid (0.5 m voxels): an aimed point off a voxel's centre plants at the centre.
var hand = new Point3(100.25, 50, 200.25);
var pattern = new PlantingPattern(PlantingMode.Grid, 3, 3, 5, 25, 1.0, true, true);
var open = new PlantingContext(0, null, null, null);
var flat = new FakeWorld(_ => 50, _ => 41u);
Check(AreaPlanner.Plan(new Point3(100.1, 50, 200.4), pattern, open, flat).Hand is { X: 100.25, Z: 200.25 }, "the planted spot moves to its voxel's centre");
PlantingPlan grid = AreaPlanner.Plan(hand, pattern, open, flat);
Check(grid.Spots.Count == 8 && grid.ToPlant.Count() == 8, $"3x3 grid: 8 spots around the planted one (got {grid.Spots.Count})");
Check(grid.Spots.All(s => Math.Abs(s.Position.X - hand.X) <= 1.0001 && Math.Abs(s.Position.Z - hand.Z) <= 1.0001), "3x3 grid: within a metre");
Check(Math.Abs(grid.Spots[0].Position.HorizontalDistance(hand) - 1.0) < 1e-9, "nearest spots first");
PlantingPlan row = AreaPlanner.Plan(hand, pattern with { Mode = PlantingMode.Row }, open with { HeadingDegrees = 90 }, flat);
Check(row.Spots.Count == 4 && row.Spots.All(s => s.Position.Z == hand.Z && s.Position.X > hand.X), "row of 5 looking east: 4 spots east");
PlantingPlan skew = AreaPlanner.Plan(hand, pattern, open with { HeadingDegrees = 37 }, flat);
Check(skew.Spots.All(s => Math.Abs((s.Position.X - hand.X) % 1.0) < 1e-9 && Math.Abs((s.Position.Z - hand.Z) % 1.0) < 1e-9), "looking 37 degrees: rows still along the world's axes");
PlantingPlan trees = AreaPlanner.Plan(hand, pattern with { Spacing = 4 }, open, flat);
Check(trees.Spots.Any(s => Math.Abs(s.Position.X - (hand.X + 4)) < 1e-9), "tree spacing: 4 m apart");

var slope = new FakeWorld(p => p.X > 100.75 ? 51.5 : 50, p => p.Z > 200.75 ? 12u : 41u);
PlantingPlan uneven = AreaPlanner.Plan(hand, pattern, open, slope);
Check(uneven.Spots.Count(s => s.State == SpotState.TooSteep) == 3, "a bed 1.5 m higher is too steep");
Check(uneven.Spots.Count(s => s.State == SpotState.WrongSoil) == 2, "other soil is left with Same Soil Only");
Check(AreaPlanner.Plan(hand, pattern with { SameSoilOnly = false }, open, slope).Spots.Count(s => s.State == SpotState.WrongSoil) == 0, "any soil without Same Soil Only");
Check(AreaPlanner.Plan(hand, pattern with { SameSoilOnly = false }, open with { AllowedSoil = new uint[] { 41 } }, slope).Spots.Count(s => s.State == SpotState.WrongSoil) == 2,
    "a soil the seedling doesn't take is left");
var bumpy = new FakeWorld(p => 50 + (p.X - 100.25) * 0.4, _ => 41u);
Check(AreaPlanner.Plan(hand, pattern, open, bumpy).Spots.All(s => s.State == SpotState.Plant && Math.Abs(s.Position.Y - (50 + (s.Position.X - 100.25) * 0.4)) < 1e-9),
    "each plant sits on the ground at its own spot");

var crowded = new FakeWorld(_ => 50, _ => 41u, new Point3(101, 50, 200), new Point3(98.2, 50, 201.6));
PlantingPlan snapped = AreaPlanner.Plan(new Point3(99.8, 50, 200.3), pattern, open, crowded);
Check(snapped.Snapped && Math.Abs(snapped.Hand.X - 100) < 1e-9 && Math.Abs(snapped.Hand.Z - 200) < 1e-9, $"snap to rows: the aimed spot moves onto the crop's rows (got {snapped.Hand})");
Check(snapped.Spots.Count(s => s.State == SpotState.Occupied) == 1, "a spot with a crop is occupied");
Check(!AreaPlanner.Plan(new Point3(99.8, 50, 200.3), pattern with { SnapToRows = false }, open, crowded).Snapped, "no snapping when off");
PlantingPlan free = AreaPlanner.Plan(new Point3(99.8, 50, 200.3), pattern, open with { GridSnapping = false }, crowded);
Check(!free.Snapped && free.Hand is { X: 99.8, Z: 200.3 }, "the game's snapping off: no row snapping and no voxel centring, the pattern runs from the exact spot");
Check(free.Spots.All(s => Math.Abs((s.Position.X - 99.8) % 1.0) < 1e-9 || Math.Abs(Math.Abs((s.Position.X - 99.8) % 1.0) - 1.0) < 1e-9), "the game's snapping off: spacing kept from the exact spot");
Check(AreaPlanner.Plan(hand, pattern, open with { MaxDistance = 1.2 }, flat).Spots.Count(s => s.State == SpotState.OutOfReach) == 4, "too far from the planted spot");
Check(AreaPlanner.Plan(hand, pattern, open with { Available = 6 }, flat).Spots.Count(s => s.State == SpotState.Short) == 3, "6 seedlings: one for the planted spot, 5 around it, the other 3 short");
var planted = new FakeWorld(_ => 50, _ => 41u, new Point3(100.25, 50, 200.25));
PlantingPlan onCrop = AreaPlanner.Plan(new Point3(100.3, 50, 200.2), pattern, open with { Available = 6 }, planted);
Check(onCrop.HandOccupied && onCrop.ToPlant.Count() == 6 && onCrop.Spots.Count(s => s.State == SpotState.Short) == 2,
    "aimed at a planted crop: the planted spot is taken, every seedling goes around it");
Check(!grid.HandOccupied, "a free planted spot is not taken");
var firstRow = new FakeWorld(_ => 50, _ => 41u, new Point3(100.25, 50, 200.25), new Point3(100.25, 50, 201.25), new Point3(100.25, 50, 202.25));
PlantingPlan nextRow = AreaPlanner.Plan(new Point3(101.3, 50, 200.2), pattern with { Mode = PlantingMode.Row, RowLength = 5 }, open, firstRow);
Check(nextRow.Snapped && nextRow.HandState == SpotState.Plant && !nextRow.HandOccupied && Math.Abs(nextRow.Hand.X - 101.25) < 1e-9,
    $"a second row 1 m from the first, crop spacing 1 m: the snapped spot is plantable (got {nextRow.HandState} at {nextRow.Hand})");
Check(nextRow.ToPlant.Count() == 4, $"a second row 1 m from the first: the whole row is planted (got {string.Join(", ", nextRow.Spots.Select(s => s.State))})");
Check(onCrop.HandState == SpotState.Occupied, "the planted spot on a crop judges occupied");
Check(AreaPlanner.Plan(hand, pattern, open with { AllowedSoil = new uint[] { 41 } }, new FakeWorld(_ => 50, _ => 3u)).HandState == SpotState.WrongSoil,
    "the planted spot on soil the seedling doesn't take judges wrong soil");

var twoFields = new FakeWorld(_ => 50, p => p.Z > 203.0 && p.Z < 205.0 ? 3u : 41u);
var longRow = pattern with { Mode = PlantingMode.Row, RowLength = 10 };
PlantingPlan acrossRock = AreaPlanner.Plan(hand, longRow, open, twoFields);
Check(acrossRock.ToPlant.Count() == 7, $"stop at other terrain off: a row plants both fields across the rock (got {acrossRock.ToPlant.Count()})");
PlantingPlan stopped = AreaPlanner.Plan(hand, longRow with { StopAtOtherTerrain = true }, open, twoFields);
Check(stopped.ToPlant.Count() == 2 && stopped.Spots.Count == 3 && stopped.Spots.Last().State == SpotState.WrongSoil,
    $"stop at other terrain: the row stops at the rock, which shows as the edge (got {string.Join(", ", stopped.Spots.Select(s => s.State))})");
PlantingPlan stoppedGrid = AreaPlanner.Plan(hand, pattern with { GridWidth = 3, GridLength = 11, StopAtOtherTerrain = true }, open, twoFields);
Check(stoppedGrid.ToPlant.All(s => s.Position.Z < 203.0) && stoppedGrid.Spots.All(s => s.Position.Z < 205.0),
    "stop at other terrain: a grid keeps only the field aimed at, the rock row as its edge");
Check(AreaPlanner.PatternSteps(pattern with { Mode = PlantingMode.Row, RowLength = 50 }).Count == 49
    && AreaPlanner.PatternSteps(pattern with { GridWidth = 50, GridLength = 50 }).Count == 2499, "rows and grids go up to 50");

var plot = new FakeWorld(_ => 50, p => p.X >= 97.9 && p.X <= 103.5 && p.Z >= 198.9 && p.Z <= 201.5 ? 41u : 3u);
PlantingPlan fill = AreaPlanner.Plan(hand, pattern with { Mode = PlantingMode.FillPlot }, open, plot);
Check(fill.ToPlant.Count() == 17, $"fill plot: the 6 x 3 bed less the planted spot (got {fill.ToPlant.Count()})");
PlantingPlan capped = AreaPlanner.Plan(hand, pattern with { Mode = PlantingMode.FillPlot, MaxPlants = 5 }, open, plot);
Check(capped.ToPlant.Count() == 5 && capped.Spots.Count(s => s.State == SpotState.Capped) == 12, "fill plot plants Max Plants, the rest of the plot shows as capped");
Check(!AreaPlanner.Plan(hand, pattern with { Mode = PlantingMode.FillPlot }, open, UnknownWorld.Instance).Spots.Any(), "fill plot needs the world");
var bigField = new FakeWorld(_ => 50, p => Math.Abs(p.X - 100.25) < 15 && Math.Abs(p.Z - 200.25) < 15 ? 41u : 3u);
PlantingPlan big = AreaPlanner.Plan(hand, pattern with { Mode = PlantingMode.FillPlot, MaxPlants = 500 }, open, bigField);
Check(big.ToPlant.Count() == 500 && big.Spots.Count(s => s.State == SpotState.Capped) > 0, $"fill plot plants up to 500 (got {big.ToPlant.Count()})");
Check(AreaPlanner.Plan(hand, pattern, open, UnknownWorld.Instance).ToPlant.Count() == 8, "without the world: the pattern as asked");

// A 12 x 8 m bed with a 1 m stone border at the same height, grass around: Fill Plot takes the whole bed, corners included, and nothing of the
// border, also when the ground query answers only 20 spots a step (Kiln's ray budget, which left the far corners out in 1.4.5).
static bool InBed(Point3 p) => p.X >= 90 && p.X < 102 && p.Z >= 195 && p.Z < 203;
static bool InBorder(Point3 p) => p.X >= 89 && p.X < 103 && p.Z >= 194 && p.Z < 204;
var bedHand = new Point3(95.25, 50, 196.25);
var bedPattern = pattern with { Mode = PlantingMode.FillPlot, MaxPlants = 100 };
foreach (int budget in new[] { int.MaxValue, 20 })
{
    var bed = new FakeWorld(_ => 50, p => InBed(p) ? 41u : InBorder(p) ? 7u : 3u) { Budget = budget };
    PlantingPlan bedPlan;
    int steps = 0;
    do
    {
        bed.NextStep();
        bedPlan = AreaPlanner.Plan(bedHand, bedPattern, open, bed);
    }
    while (bedPlan.Pending && ++steps < 60);
    string how = budget == int.MaxValue ? "" : $" (20 rays a step, {steps + 1} steps)";
    Check(!bedPlan.Pending && bedPlan.ToPlant.Count() == 95, $"fill plot: the whole 12 x 8 bed less the planted spot{how} (got {bedPlan.ToPlant.Count()})");
    Check(new[] { (90.25, 195.25), (101.25, 195.25), (90.25, 202.25), (101.25, 202.25) }.All(c => bedPlan.ToPlant.Any(s => s.Position.X == c.Item1 && s.Position.Z == c.Item2)),
        $"fill plot: the four corners{how}");
    Check(bedPlan.Spots.All(s => InBed(s.Position)), $"fill plot: nothing on the stone border{how}");
}

// Stop at Other Terrain for area harvest: two fields of crops 1 m apart, split by a 2 m rock strip, then a field with a 1.5 m step; only the crops
// reached from the harvested one count, also when the ground query answers only 20 spots a step.
var harvested = new Point3(100.25, 50, 200.25);
List<Point3> FieldCrops(IEnumerable<double> xs, IEnumerable<double> zs, Func<double, double> height) =>
    xs.SelectMany(x => zs.Select(z => new Point3(x, height(x), z))).Where(c => c.X != harvested.X || c.Z != harvested.Z).ToList();
double[] fieldXs = { 98.25, 99.25, 100.25, 101.25, 102.25 };
var splitCrops = FieldCrops(fieldXs, new[] { 198.25, 199.25, 200.25, 201.25, 202.25, 205.25, 206.25, 207.25 }, _ => 50);
foreach (int budget in new[] { int.MaxValue, 20 })
{
    var rockStrip = new FakeWorld(_ => 50, p => p.Z > 203.0 && p.Z < 205.0 ? 3u : 41u) { Budget = budget };
    TerrainAnswer split;
    int steps = 0;
    do
    {
        rockStrip.NextStep();
        split = HarvestTerrain.Reachable(harvested, splitCrops, HarvestTerrain.CropLinkMeters, rockStrip);
    }
    while (split.Pending && ++steps < 200);
    string how = budget == int.MaxValue ? "" : $" (20 rays a step, {steps + 1} steps)";
    Check(!split.Pending && split.Reached.Count == 24 && split.Reached.All(i => splitCrops[i].Z < 203.0),
        $"harvest stop at other terrain: only the field harvested in, not the one beyond the rock{how} (got {split.Reached.Count})");
}
var stepCrops = FieldCrops(new[] { 98.25, 99.25, 100.25, 101.25, 102.25, 103.25, 104.25 }, new[] { 199.25, 200.25, 201.25 }, x => x > 103.0 ? 51.5 : 50);
TerrainAnswer stepped = HarvestTerrain.Reachable(harvested, stepCrops, HarvestTerrain.CropLinkMeters, new FakeWorld(p => p.X > 103.0 ? 51.5 : 50, _ => 41u));
Check(stepped.Reached.Count == 14 && stepped.Reached.All(i => stepCrops[i].X < 103.0), $"harvest stop at other terrain: a 1.5 m step ends the field (got {stepped.Reached.Count})");
var gentle = HarvestTerrain.Reachable(harvested, stepCrops, HarvestTerrain.CropLinkMeters, new FakeWorld(p => 50 + (p.X - 98) * 0.3, _ => 41u));
Check(gentle.Reached.Count == stepCrops.Count, "harvest stop at other terrain: a field on a slope stays one field");
var noGround = HarvestTerrain.Reachable(harvested, splitCrops, HarvestTerrain.CropLinkMeters, new FakeWorld(_ => 80, _ => 41u));
Check(noGround.Unjudged && noGround.Reached.Count == splitCrops.Count, "harvest stop at other terrain: no ground under the harvested crop, every crop counts");

// 1.7.2: the slope check. A spot that found ground within a metre is still too steep when the ground 0.22 m east or north of it rises or falls
// more than 0.16 m (about 36 degrees); a gentle slope stays plantable, and the probes wait for the ray budget like the spots.
var steepEdge = new FakeWorld(p => p.X > 101.3 ? 50 + (p.X - 101.3) * 2.0 : 50, _ => 41u);
PlantingPlan edged = AreaPlanner.Plan(hand, pattern with { GridWidth = 5 }, open, steepEdge);
Check(edged.Spots.Where(s => Math.Abs(s.Position.X - 101.25) < 1e-9).All(s => s.State == SpotState.TooSteep)
      && edged.Spots.Where(s => s.Position.X < 101).All(s => s.State == SpotState.Plant),
    $"slope check: the column at the foot of a 63 degree bank is too steep, the flat bed plantable (got {string.Join(", ", edged.Spots.Select(s => s.State))})");
var gentleBed = new FakeWorld(p => 50 + (p.X - 100.25) * 0.6, _ => 41u);
Check(AreaPlanner.Plan(hand, pattern, open, gentleBed).Spots.All(s => s.State == SpotState.Plant), "slope check: a 31 degree slope (0.13 m over 0.22 m) stays plantable");
var cliff = new FakeWorld(p => p.Z > 200.4 && p.Z < 200.6 ? 80 : 50, _ => 41u);
PlantingPlan nearCliff = AreaPlanner.Plan(hand, pattern, open, cliff);
Check(nearCliff.Spots.Where(s => Math.Abs(s.Position.Z - 200.25) < 1e-9).All(s => s.State == SpotState.TooSteep),
    "slope check: a probe that finds no ground (a drop or a wall) makes the spot too steep");
Check(!nearCliff.HandOccupied && nearCliff.HandState == SpotState.Plant, "slope check: never on the planted spot itself (the game placed it)");
var slopeBudget = new FakeWorld(p => p.X > 101.3 ? 50 + (p.X - 101.3) * 2.0 : 50, _ => 41u) { Budget = 4 };
PlantingPlan budgeted;
int slopeSteps = 0;
do
{
    slopeBudget.NextStep();
    budgeted = AreaPlanner.Plan(hand, pattern with { GridWidth = 5 }, open, slopeBudget);
}
while (budgeted.Pending && ++slopeSteps < 60);
Check(!budgeted.Pending && slopeSteps > 3 && budgeted.Spots.Select(s => s.State).SequenceEqual(edged.Spots.Select(s => s.State)),
    $"slope check: 4 rays a step, the probes wait like the spots and end with the same plan ({slopeSteps + 1} steps)");

// 1.7.2: spacing per seedling. The footprint is the placement blocker sphere's reach (radius plus horizontal offset), from Kiln's game data (a
// sphere's shape a bare number) or the dump's shape ({radius}), rounded up to 0.25 m; Allow Closer Than Vanilla keeps the setting as is.
JsonNode kilnBerry = JsonNode.Parse("""
{"path": "equipment.placementColliders", "type": "BlobArray", "value": [
  {"dataArray": []},
  {"dataArray": [
    {"flags": {"isA": ["PlacementBlocker"]}, "offset": {"x": 0, "y": 0, "z": 0}, "enabled": true, "shape": 1.0},
    {"flags": {"isA": ["Combat", "Interaction"]}, "offset": {"x": -0.0147, "y": 0.1027, "z": 0.014}, "enabled": true, "shape": {"radius": 0.55, "length": 0.9}}]}]}
""")!;
Check(PlantingFootprint.Of(PlantingFootprint.Read(kilnBerry)) == 1.0, "footprint: the berry bush's 1 m blocker sphere (Kiln's bare number), not its capsule");
JsonNode dumpTree = JsonNode.Parse("""
[{"dataArray": [
  {"$type": "keen::ecs::SphereColliderData", "value": {"flags": {"isA": ["PlacementBlocker"], "checkAgainst": []}, "offset": {"x": 0.3, "y": 1.0, "z": 0.4}, "enabled": true, "shape": {"radius": 1.5}}},
  {"$type": "keen::ecs::CapsuleColliderData", "value": {"flags": {"isA": ["Combat"], "checkAgainst": []}, "offset": {"x": 0, "y": 0.1, "z": 0}, "enabled": true, "shape": {"radius": 0.35, "length": 1.3}}}]}]
""")!;
List<ColliderReach> treeColliders = PlantingFootprint.Read(dumpTree);
Check(treeColliders.Count == 2 && treeColliders.Count(c => c.Blocker) == 1 && Math.Abs(treeColliders.First(c => c.Blocker).Reach - 2.0) < 1e-9,
    "footprint: the dump's form, a 1.5 m sphere 0.5 m off centre reaches 2 m (its height doesn't count)");
Check(PlantingFootprint.Of(treeColliders) == 2.0, "footprint: the tree sapling needs 2 m");
JsonNode bamboo = JsonNode.Parse("""
[{"dataArray": [
  {"flags": {"isA": ["Combat", "Sight"]}, "offset": {"x": 0, "z": 0}, "shape": {"radius": 0.69, "length": 30.2}},
  {"flags": {"isA": ["Solid", "Combat"]}, "offset": {"x": 0, "z": 0}, "shape": {"halfSize": {"x": 0.4, "y": 2.0, "z": 1.1}}},
  {"flags": {"isA": ["PlacementBlocker"]}, "offset": {"x": 0, "z": 0}, "enabled": false, "shape": 3.0}]}]
""")!;
Check(PlantingFootprint.Of(PlantingFootprint.Read(bamboo)) == 1.25, "footprint: no enabled blocker (bamboo): the largest collider counts, a box by its larger horizontal half");
Check(PlantingFootprint.Of(PlantingFootprint.Read(JsonNode.Parse("[]"))) == 0 && PlantingFootprint.Of(PlantingFootprint.Read(null)) == 0, "footprint: none without colliders");
Check(PlantingFootprint.Round(0.5953679084777832) == 0.75 && PlantingFootprint.Round(0.75) == 0.75 && PlantingFootprint.Round(2.01) == 2.25, "footprint: rounded up to 0.25 m");
Check(PlantingFootprint.OfBounds(-1.1, -0.5, 1.1, 0.5) == 1.25 && PlantingFootprint.OfBounds(0, 0, 0, 0) == 0, "footprint from the placement box: half its larger side");
Check(AreaPlanner.EffectiveSpacing(1.0, false, 2.25) == 2.25 && AreaPlanner.EffectiveSpacing(3.0, false, 2.25) == 3.0 && AreaPlanner.EffectiveSpacing(0.5, false, 0.5) == 0.75,
    "effective spacing: the largest of the setting, the footprint and the game's clearance");
Check(AreaPlanner.EffectiveSpacing(1.0, true, 2.25) == 1.0 && AreaPlanner.OccupiedRadius(1.0, true, 2.25) == 0.75, "Allow Closer Than Vanilla: the setting as is, footprint ignored");
Check(AreaPlanner.OccupiedRadius(1.0, false, 1.0) == 1.0 && AreaPlanner.OccupiedRadius(1.0, false, 0.5) == 0.75, "clearance: the footprint when larger than the game's");
PlantingPlan berryGrid = AreaPlanner.Plan(hand, pattern with { Spacing = 0.75, Footprint = 1.0 }, open, flat);
Check(Math.Abs(berryGrid.Spacing - 1.0) < 1e-9 && berryGrid.Spots.All(s => Math.Abs(Math.Abs(s.Position.X - hand.X) % 1.0) < 1e-9),
    $"a 1 m bush at crop spacing 0.75: planted 1 m apart (got {berryGrid.Spacing})");
var nextToBush = new FakeWorld(_ => 50, _ => 41u, new Point3(101.15, 50, 200.25));
Check(AreaPlanner.Plan(hand, pattern with { Footprint = 1.0, SnapToRows = false }, open, nextToBush).HandState == SpotState.Occupied
      && AreaPlanner.Plan(hand, pattern with { SnapToRows = false }, open, nextToBush).HandState == SpotState.Plant, "a crop 0.9 m away: taken for a 1 m bush, free for a 0.75 m crop");

// 1.7.2: other grid-planting mods turn Area Planting off while loaded; the first loaded one is named, by Kiln's name when it has one.
Check(PlantingConflicts.Find(_ => null) == null, "conflicts: none loaded");
Check(PlantingConflicts.Find(id => id == "multi-planter" ? "Planting QoL" : null) == "Planting QoL", "conflicts: Multi Planter loaded, Kiln's name shown");
Check(PlantingConflicts.Find(id => id == "embervale-cultivation" ? "" : null) == "Embervale Cultivation", "conflicts: Embervale Cultivation loaded without a name");
Check(PlantingConflicts.Mods.Select(m => m.Id).SequenceEqual(new[] { "embervale-cultivation", "multi-planter" }), "conflicts: the two known ids");
Check(PlantingConflicts.Label("Embervale Cultivation") == "Area Planting Off: Embervale Cultivation Loaded", "conflicts: the toast");

// 1.7.4: Natural Planting. Each spot but the planted one moves off the lattice by up to 20% of the spacing (less near the clearance), the same
// way every time for the same lattice point, before it is judged; off, the layout is unchanged.
var naturalPattern = pattern with { GridWidth = 7, GridLength = 7, NaturalPlanting = true };
PlantingPlan naturalA = AreaPlanner.Plan(hand, naturalPattern, open, flat);
PlantingPlan naturalB = AreaPlanner.Plan(new Point3(100.1, 50, 200.4), naturalPattern, open, new FakeWorld(_ => 50, _ => 41u));
Check(naturalA.Spots.Select(s => s.Position).SequenceEqual(naturalB.Spots.Select(s => s.Position)), "natural planting: the same spots for the same lattice (preview and server agree, no shimmer within a voxel)");
PlantingPlan latticeOnly = AreaPlanner.Plan(hand, naturalPattern with { NaturalPlanting = false }, open, flat);
Check(latticeOnly.Spots.Select(s => s.Position).SequenceEqual(AreaPlanner.Plan(hand, pattern with { GridWidth = 7, GridLength = 7 }, open, flat).Spots.Select(s => s.Position))
      && latticeOnly.Spots.All(s => Math.Abs((s.Position.X - hand.X) % 1.0) < 1e-9 && Math.Abs((s.Position.Z - hand.Z) % 1.0) < 1e-9), "natural planting off: the lattice as before");
double naturalLimit = AreaPlanner.NaturalOffsetLimit(1.0, 0.75);
Check(Math.Abs(naturalLimit - 0.125) < 1e-12 && AreaPlanner.NaturalOffsetLimit(4.0, 0.75) == 0.8 && AreaPlanner.NaturalOffsetLimit(0.75, 0.75) == 0
      && AreaPlanner.NaturalOffsetLimit(1.0, 2.0) == 0, "natural planting: 20% of the spacing, less near the clearance, none at it");
var latticeAll = latticeOnly.Spots.Select(s => s.Position).ToList();
var movedAll = naturalA.Spots.Select(s => s.Position).ToList();
Check(naturalA.Spots.Count == 48 && naturalA.ToPlant.Count() == 48, $"natural planting: every spot still planted on flat ground (got {naturalA.ToPlant.Count()})");
var naturalSet = naturalA.Spots.Select(s => s.Position).Append(naturalA.Hand).ToList();
double closest = naturalSet.SelectMany((p, i) => naturalSet.Skip(i + 1).Select(q => p.HorizontalDistance(q))).Min();
Check(closest >= 0.75 - 1e-9, $"natural planting: no two plants closer than the game's clearance (closest {closest:0.###} m)");
Check(naturalA.Spots.All(s => latticeAll.Any(l => l.HorizontalDistance(s.Position) <= naturalLimit + 1e-9)) && naturalA.Spots.Count(s => !latticeAll.Contains(s.Position)) > 40,
    "natural planting: each spot within its limit of a lattice point, nearly all moved");
PlantingPlan naturalTrees = AreaPlanner.Plan(hand, naturalPattern with { Spacing = 4.0 }, open, flat);
Check(naturalTrees.Spots.Any(s => Math.Abs(s.Position.X - hand.X) % 4.0 > 0.2) && naturalTrees.Spots.All(s => naturalTrees.Spots.All(o => o == s || o.Position.HorizontalDistance(s.Position) >= 4.0 * 0.6 - 1e-9)),
    "natural planting: trees move up to 0.8 m, never closer than 60% of their spacing");
Check(AreaPlanner.Plan(hand, naturalPattern with { Spacing = 0.75 }, open, flat).Spots.Select(s => s.Position).SequenceEqual(AreaPlanner.Plan(hand, pattern with { GridWidth = 7, GridLength = 7, Spacing = 0.75 }, open, flat).Spots.Select(s => s.Position)),
    "natural planting at the minimum spacing: no room, nothing moves");
PlantingPlan naturalBush = AreaPlanner.Plan(hand, naturalPattern with { Spacing = 1.0, Footprint = 1.0 }, open, flat);
Check(naturalBush.Spots.Select(s => s.Position).SequenceEqual(AreaPlanner.Plan(hand, pattern with { GridWidth = 7, GridLength = 7, Footprint = 1.0 }, open, flat).Spots.Select(s => s.Position)),
    "natural planting: a 1 m bush at 1 m spacing has no room to move");
Check(naturalA.Hand == latticeOnly.Hand && naturalA.HandState == SpotState.Plant, "natural planting: the seedling planted by hand never moves");
var naturalBed = new FakeWorld(_ => 50, p => InBed(p) ? 41u : InBorder(p) ? 7u : 3u);
PlantingPlan naturalFill = AreaPlanner.Plan(bedHand, bedPattern with { NaturalPlanting = true }, open, naturalBed);
Check(naturalFill.ToPlant.All(s => InBed(s.Position)) && naturalFill.ToPlant.Count() >= 85 && naturalFill.Spots.All(s => s.State != SpotState.Plant || InBed(s.Position)),
    $"natural planting with Fill Plot: moved spots are judged where they land, none on the border (got {naturalFill.ToPlant.Count()})");

// Seedling counts: a base storage chest Streamlined Logistics also counted as linked counts once.
var linkedIds = SeedlingCount.ParseIds("1252, 1300");
Check(linkedIds!.SetEquals(new uint[] { 1252, 1300 }) && SeedlingCount.ParseIds(null) == null && SeedlingCount.ParseIds("")!.Count == 0, "count-item's chest ids");
var stock = new (uint, int)[] { (1252, 932), (1400, 10) };
Check(SeedlingCount.Outside(stock, linkedIds) == 10, "a chest both linked and in base storage is left out of the base count");
Check(SeedlingCount.Outside(stock, null) == 942, "an older Streamlined Logistics (no ids): the base count as before");

reader.StandardInput.Close();
reader.WaitForExit(10_000);
if (args.Contains("--report"))
{
    plan.Report.ForEach(Console.WriteLine);
}
Console.WriteLine(failures == 0 ? "All crop planner checks passed." : $"{failures} check(s) failed.");
return failures == 0 ? 0 : 1;

/// <summary>A made-up world for Area Planting: ground height and soil by position, a few crops, no refusals.</summary>
internal sealed class FakeWorld : IPlantingWorld
{
    private readonly Func<Point3, double> _height;
    private readonly Func<Point3, uint> _soil;
    private readonly Point3[] _crops;

    public FakeWorld(Func<Point3, double> height, Func<Point3, uint> soil, params Point3[] crops)
    {
        _height = height;
        _soil = soil;
        _crops = crops;
    }

    public bool Knows => true;

    /// <summary>Ground answers a step, as Kiln's ray budget; answers already given are kept, as the mod's cache does.</summary>
    public int Budget { get; init; } = int.MaxValue;

    private int _left;
    private readonly Dictionary<(double, double), GroundProbe> _known = new();

    public void NextStep() => _left = Budget;

    public GroundProbe Ground(double x, double z, double fromY, double depth)
    {
        if (_known.TryGetValue((x, z), out GroundProbe known))
        {
            return known;
        }
        if (Budget != int.MaxValue && _left-- <= 0)
        {
            return GroundProbe.Unknown;
        }
        var at = new Point3(x, 0, z);
        double y = _height(at);
        GroundProbe probe = GroundProbe.Of(y <= fromY && y >= fromY - depth ? new GroundHit(y, _soil(at)) : null);
        _known[(x, z)] = probe;
        return probe;
    }

    public IReadOnlyList<Point3> CropsNear(Point3 center, double radius) => _crops.Where(c => c.HorizontalDistance(center) <= radius).ToList();

    public bool Refused(Point3 spot) => false;
}