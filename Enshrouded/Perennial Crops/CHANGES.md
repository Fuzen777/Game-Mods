# Perennial Crops

A Kiln mod (id `perennial-crops`, C#, `src\`) that makes every planted crop keep producing after harvest, the way the game makes its own perennials. It replaces Eternal Harvest 0.3.0 (a Shroudforge asset mod) with Kiln's own tools.

`Scripts\Build.ps1` runs the planner tests, builds against Kiln's assemblies in `<game>\kiln\host` and puts the mod in `dist\perennial-crops`; `-Install` also packs it as `Dist\Install\<Mod Name> <version>.zip` for the Kiln Launcher (`My Mods\Scripts\InstallZip.ps1`).

## How The Game Makes A Perennial

There is no perennial flag. A planted crop is a growth root (`T<tier>_Plant_...`, with `Growth` and `Upgrade`) whose last `Upgrade` level points at the ripe stage's template. The game's five perennials (banana, coconut, coffee, date palm, hazelnut) ripen into a `..._PlayerPlanted_Refill` template whose components differ from a one-shot crop's ripe stage:

| Perennial Ripe Stage Has | One-Shot Ripe Stage Has |
|---|---|
| `InteractionLootRefill` (wait time, verb, sequence, items with refill and max counts) | `DestroyOnLoot` |
| `InteractionLock`, `ClientInteractionLock` (until Patch #2), `InventorySetup`, `InventorySetupInit`, `InventorySetupOverwrite`, `InventoryCraftingStock` | `DefaultInventory` or a single `ResourceNodePickupDrops` drop |

The 64 planted growth roots of game build 26430625: 5 perennials, 40 one-shot crops, 19 trees and bushes that are felled or chopped. 17 of the one-shot crops ripen into a `Scatter_Loot_...` template that wild plants share (cattails, reed, pumpkin, yellow fog mushroom, the wetland and Albaneve crops).

---

## 1.0.0

- Every one-shot planted crop with a fixed harvest (39 of 40) becomes perennial: its ripe stage loses `DestroyOnLoot` and gets the hazelnut bush's refill parts, copied whole (Kiln resource patches, `copyComponents`), with the banana plant's refill for the three crops with two kinds of produce (plant fibre, wheat, algae). Each regrowth gives the crop's full harvest (the highest count where it varies). The crop keeps its own inventory for the first harvest.
- Artichoke stays one-shot: its harvest is four weighted random drops, which a fixed refill can't repeat.
- The game's five perennials get the regrowth time too.
- Settings (kiln config `perennial-crops.json`, read before the game starts, so a change applies at the next start): Mod Enabled (on), Growth Time (600 s, for all 64 growth roots, trees included, with the game's random stretch removed), Regrowth Time (600 s), Hide While Regrowing (on: the ripe model hides until the crop has produce again, through the chest's empty-inventory toggle and an inverted model toggle copied from the game's templates).
- The refill's produce is a reference, which resource patches cannot set: the patches copy the hazelnut's or banana's slots, and the running mod points each slot at the crop's own produce through Kiln's game data when the world's content is ready.
- Changed in place: the ripe stages that wild plants share are changed too, so wild crops of those kinds refill instead of disappearing. A private copy per planted crop needs Kiln to copy components onto a template clone, which it can't yet (requested).
- `tests\CropPlannerTests` runs the planner on Kiln's offline snapshot of the game's data (`snapshot_reader.py` answers the same queries `OnBoot` makes) and checks the counts against Eternal Harvest's report on the same build (64 roots, 44 refilling, 20 growth only), the tomato, wheat, cabbage, red mushroom and coffee changes, growth per stage, Kiln's limits (staged names, one patch per template, 4,096 changes) and both settings of Hide While Regrowing.

> [!note]
> First start in game on 24 Nov 2026: the boot generation committed the mod (108 templates patched, 0 issues) and the running mod set the produce on 42 slots of 39 crops at each world load. Ripe Eternal Harvest crops in the save came back as the game's own crops.

---

## 1.0.1

- Sync Growth Time (new, off by default): off, every plant keeps the game's own growth time; on, all 64 growth roots take Growth Time, as 1.0.0 always did.
- Area harvest, merged from Area Harvest for Eternal Harvest (retired; its crop rule only knew Eternal Harvest's copies, which no longer exist): while a world is hosted, harvesting a perennial crop by hand also harvests the ripe ones of the same kind (the same ripe stage template) in a square around it, through the game's own loot request for that player (`Gameplay.Inject.Loot`). Harvest Any Crop takes every ripe perennial crop in the square instead. Regrowing crops (empty inventory) and crops with no harvest offered are skipped. The perennial ripe stages come from the plan OnBoot writes (44 of them; artichoke stays out). Its settings are in `perennial-crops-server.json`: Area Harvest (on), Harvest Any Crop (off), Harvest Area Size (30 m, 1 to 100).
- A settings window, Shift+F6 (a Kiln key binding, so it can be changed on Kiln's Keys page): the crop settings (marked Restart The Game To Apply when they differ from the ones this start was made with) and the area harvest settings, which apply at once.
- The plan in the mod's data folder is now `plan.json`: the settings OnBoot used, the refill produce and the perennial ripe stages.
- Tests: Sync Growth Time off (no growth root patched, the same 39 + 5 crops), the 44 area harvest stages, same kind against Harvest Any Crop, growing stages never taken, the area limits and the square's edges.

> [!note]
> In game on 24 Nov 2026, area harvest never ran: `area harvest can't run here: queries.overlap_origins (crops in an area) not available`. The mod checked Kiln's services in `OnLoad`, which for a both-sides mod runs in the main menu, before the hosted world's services are up.

---

## 1.0.2

- Area harvest checks Kiln's services at a hand harvest in a hosted world instead of at load, asks again at the next harvest while one is missing (saying so once per world), and logs `area harvest ready: 44 perennial crop kinds` once it can run.

---

## 1.0.3

- Works again after Enshrouded Patch #2 (game 1.0.2.0, client 27063612, Kiln 0.2.0-dev.32.10). The patch removed `ClientInteractionLock` from the five perennials' ripe stages (and from locked doors), so 1.0.2 stopped at boot (`the game's perennial Scatter_Loot_DeepWoods_Hazelnut_d_nuts_harvest_Playerplanted_Refill has no ClientInteractionLock any more`) and Kiln skipped the mod. `ClientInteractionLock` is now copied from the hazelnut bush only when the hazelnut still has it (older game builds); the other refill parts are still required. Patch #2 also replaced the cabbage pickup's `PickupItem` with `RuntimePickupItem` (a numeric `itemId`), which made cabbage stay one-shot; the planner now resolves that id to the item (FNV-1a-32 of each item's GUID, from Kiln's `names:resources/keen::ItemInfo` list).

---

## 1.0.4 (not uploaded)

- **Hit Plants and Fell Trees** (Kiln's `Harvesting.Hit`, since 0.2.0-dev.32.17): harvesting a planted plant with a hit (Aloe, cactus, yucca, bush, bamboo: 6 plants and bushes) also hits the ripe planted ones of the same kind in the area harvest square, and with **Fell Trees** (off by default) felling a planted tree also fells the grown planted trees around it (13 trees). The mod spots the harvest from the pickup of its drops (`ItemPickupEvent` from a planted ripe stage), then sends up to 8 hits per step; the drops of its own hits set off nothing more. Settings `hitPlants` (on) and `fellTrees` (off) in `perennial-crops-server.json` and the Shift+F6 window. 1.0.4-dev.1 carried a probe that logged players' hits and pickups.

---

## 1.1.0

- **First Nexus upload** (asked 6 Dec 2026): 1.0.4 without the probe logging (and the Kiln.Combat reference it needed). The user tested the mod in game; Hit Plants and Fell Trees were not (kiln.log shows neither ran), so by the user's choice they are labelled **(Experimental)** in the window and the config comments, and the Nexus page says so. `Changelog.mdbbcode` and `Nexus Page.mdbbcode` are new, symlinked into `Dist`.

---

## 1.1.1 (not uploaded)

- **No boot failure when the game's data can't be read** (user report, Kiln 0.2.0-dev.32.25, game 27093864): with ShroudForge mods in Kiln mode (`kiln.json` `"shroudforge.backend": "kiln"`, opt-in), `OnBoot` reads come from kiln-eml's committed archive generation, which answers no `template:`/`item:` name (its production startup builds no named index, `ArchiveBacking::with_named_index` is only called by tests) and no `names:` list. The first read, the hazelnut donor, failed, `OnBoot` threw and Kiln kept the whole mod out (`RestartRequiredBoot ... ExcludedCallback`). A planning failure is now logged as an error with Kiln's reason (plus a line saying to switch ShroudForge back to the default when the reason names the archive generation), an empty plan is written and the mod loads with every crop the game's own. Skipping only the unreadable template would not help: every template read fails in that mode. A refused patch after planning still keeps the mod out, as before (no half-changed crops).

---

## 1.2.0

- **Nexus upload of 1.1.1** (asked 7 Dec 2026): no code change; the version moved and the mod icon ships. `Changelog.mdbbcode` covers 1.1.1 (no boot failure with ShroudForge in Kiln mode) and the icon; the Nexus page's Compatibility says crops stay vanilla in that mode.

---

## 1.2.1 (not uploaded)

- **Wild plants are the game's own again** (asked 8 Dec 2026, Kiln 0.2.0-dev.32.28's `Kiln.Queries.Crops`, kiln#199). 14 of the ripe stages made perennial are `Scatter_Loot_*` templates that wild plants share (cattails, reed, pumpkin, yellow fog mushroom, algae, papyrus, shiitake, the Albaneve crops...), so since 1.0.0 wild cattails, reeds, pumpkins and the like refilled too. The patches still change the shared template (a private clone still can't take copied components), but in a hosted world a hand loot of an entity whose template is one this mod made perennial (`MadePerennialStages`, 39, new in `plan.json`) is checked with `Crops.IsPlanted`: when Kiln says wild (`false`), the mod waits for the game to accept the loot (`InteractionResultEvent`), then removes the entity with `Spawn.Destroy` once its inventory is empty (`InventoryEmptyState`) or 1.5 s after, as the game's `DestroyOnLoot` did. Kiln's "can't tell" (`null`) leaves it alone. Wild plants looted before this version stay until looted again. Not reproduced: `DestroyOnLoot`'s own sound and effect on removal.
- **Area harvest takes planted crops only**: a wild one never starts it and is never taken. Rules in `HarvestRules.RemovesWhenLooted` and `AreaTakes`.
- **Fallback**: without `queries.crops` (a joined client, or Kiln's crops not up) kiln.log says once per world that wild plants refill like planted ones, and 1.2.0's behaviour stays.
- **Kiln-mode boot**: Kiln 32.28 answers `template:`/`item:`/`names:` reads in a kiln-mode `OnBoot` (kiln#200), so the "switch ShroudForge back to the default" line is gone; a planning failure still logs Kiln's reason.
- **Kiln floor**: `apiVersion` 0.2.50 and `"kiln": ">=0.2.0-dev.32.28"` (Crops is mod API 0.2.50).
- **What's new notes**: the manifest's `changelog` (Kiln 0.2.0-dev.32.28 shows it as "What's new" after an update; older Kilns ignore the key), generated from `Changelog.mdbbcode` by `Game Mods\-- Dev\Scripts\Sync-KilnChangelog.ps1`, plus this patch's own entry.
- Tests: 39 made-perennial stages, 14 of them `Scatter_Loot_*`, none of the game's perennials, and the wild-removal and area rules.

> [!warning]
> Not yet seen in game: what `Spawn.Destroy` does to a world-placed wild plant across a save (whether it comes back as after the game's own loot).

---

## 1.2.2 (not uploaded)

- **Wild plants still regrowing sometimes** (the user, 8 Dec 2026, on 1.2.1, no pattern seen). kiln.log of that session: only two wild removals all session (`wild T6_Plant_Growth_Rice_01_d_Harvest looted: removed`, 01:32:41), while Kiln Auto Loot 0.2.31 ran with `plants` and `crops` on (its plant and crop harvests look like Gameplay.Inject loots: its DLL counts `kiln: injects=` and does "loot-all like a harvest") and XHL Area Harvest 0.1.2 harvested "via stock loot events" (01:34:57). 1.2.1 skipped every injected `LootEvent` (`e.Injected || e.BypassInteraction` returned before the wild check, as for area harvest), so a wild plant harvested by those mods kept the refill and showed as regrowing. Second gap: a wild check that Kiln answered "can't tell" (`Crops.IsPlanted` null, e.g. before its pass has seen a plant that just loaded in) left the plant alone at once.
- Fix: every loot of a made-perennial stage starts a watch, injected ones included, and so does produce arriving from one (`ItemPickupEvent.Source`, for a mod that moves the items itself). Each step the watch asks `Crops.IsPlanted` again and decides (`HarvestRules.DecideWild`): planted, stop; wild, remove (`Spawn.Destroy`) once the inventory is empty or 1.5 s after the game accepted the loot; unknown, ask again for up to 5 s before leaving it alone; wild but still full after 10 s (a declined or never-run loot), leave it. A declined loot ends the watch.
- Logging: one line per decision (`<template> <entity> (<loot | injected loot | pickup>): wild: removed (emptied, 0.2 s)`, `Kiln couldn't tell ... left alone`, `... produce never left ...`), the first 40 of a world at Info, then Debug; planted crops at Debug only (area harvest sends dozens).
- Tests: `RemovesWhenLooted` replaced by `DecideWild`'s cases (removed when emptied without a loot answer, the 1.5 s, 5 s and 10 s limits, unknown then wild, planted never removed).

> [!warning]
> Not yet seen in game. Open question from the 1.2.1 log: the two removed rice plants (`T6_Plant_Growth_Rice_01_d_Harvest`, Kiln said wild) should be wild rice; if they were planted, Kiln's crop answer is wrong for rice.

---

## 1.2.3 (not uploaded)

- **Repot on wild plants** (the user, 8 Dec 2026: wild rice offered Repot, which normally only planted crops do; planted tomatoes show Repot and it works, so the user chose to keep it on planted crops). Cause: since 1.0.0 the refill parts copied from the hazelnut bush include its `InteractionOfferRuntime`, whose `defaultVerbId` 2799584360 only the game's 5 planted perennials have (every one-shot crop has 1577711826, the mushrooms and pumpkin 48836331), so all 39 made-perennial stages offered Repot, wild ones included.
- Fix: OnBoot records each made stage's own verb (`OwnVerbs` in `plan.json`; cabbage, which has no offer of its own, gets 1577711826). About once a second, around each player (30 m box), a plant of those stages still carrying another verb is asked `Crops.IsPlanted`: planted keeps Repot; wild gets its own verb back by a tracked write (`World.WriteField(plant, "InteractionOfferRuntime", "defaultVerbId.value", own)`, manifest `"writes": ["InteractionOfferRuntime"]`), which the game saves and replicates; unknown is asked again at the next look. At most 16 writes per look; each entity is settled once per world.
- Diagnostics for the one game test: each rewrite logs its `Status`, `Kept`, `ReplicationTracked`, `SaveTracked` and the game's own writers (first 40 at Info); `offer check:` lines (first 40) log every loot (hand or injected) and `InteractEvent` on a changed or game perennial crop with its offer id, kind, current verb and Kiln's planted answer, to judge the fallback (cancel the repot's `InteractEvent` on wild plants) if the verb doesn't stick.
- Tests: 39 own verbs recorded, rice 1577711826, pumpkin 48836331, cabbage the harvest verb, never 2799584360.

> [!warning]
> Not yet seen in game. Unknowns: that `defaultVerbId` is what shows Repot (it is the only offer difference from vanilla, but the game's texts can't be read offline), that the game's programs don't write it back (`Kept`), and that harvesting a wild plant still works with its own verb on the copied offer.

---

## 1.3.0

- **Nexus upload of 1.2.3** (the user tested it in game and asked to package it, 8 Dec 2026). Wild plants vanish after any loot, Repot only on planted crops, verified in a quick test. `Changelog.mdbbcode` covers 1.2.1 to 1.2.3; the hand entries for those patches drop out of the manifest's `changelog` (Sync-KilnChangelog.ps1). Nexus page: wild plants stay vanilla, the co-op Repot limitation, Kiln 0.2.0-dev.32.28, the Kiln-mode paragraph and the shared-stage limitation removed.
- **Diagnostics turned down**: `offer check:` lines, wild-plant decisions and each verb rewrite go to Debug; warnings stay (a failed or overwritten rewrite, Kiln still unable to tell); one Info line at the first rewrite of a world. A missing service is now only warned about after a minute (the test log showed `world.tracked_writes not available` 5 s before it came up).
- **Seen in the 1.2.3 test**: the rewrites answered `Written, kept True, replicated False, saved False` with 13 game writers of `InteractionOfferRuntime` (`interaction_loot_refill` among them) not writing it back: the game neither saves nor sends the change, so it is done again each session, and a joined player may still see Repot (not tested). Harvest events on the changed crops arrive as `InteractEvent` and then `LootEvent` (kind Container).

---

## 1.4.0

- **Crops Regrow** (new crop setting `cropsRegrow`, on; a Nexus user asked for area harvest without regrowth, 8 Dec 2026): off, OnBoot stages no ripe-stage patch (no refill, no hide toggle, no Repot copy), so the 39 one-shot crops keep `DestroyOnLoot` and the 5 game perennials keep their own regrowth; Sync Growth Time still patches the growth roots. The plan still lists the same 44 ripe stages for area harvest (`LeftOneShot` counts the 39) and the hit plants and trees; no refill items, made stages or own verbs, so the wild-plant watch and verb scan stay idle. A wild trigger crop starts no area harvest (asked `Crops.IsPlanted` when no stage was made perennial). Like the other crop settings it applies at the next start. The window hides Regrowth Time and Hide While Regrowing while it is off.
- **1.3.0 folded in**: its GitHub release went out but it never reached Nexus, so its changelog lines ship under 1.4.0.
- Tests: Crops Regrow off leaves only growth patches (none with Sync Growth Time off), 39 left one-shot, 5 game perennials, the same 44 area harvest stages.

> [!warning]
> Not yet seen in game. Unverified: that an area harvest (`Gameplay.Inject.Loot`) of a one-shot crop destroys it as a hand harvest does.

---

## 1.4.1 (not uploaded)

- **Auto Replant** (server setting `autoReplant`, off; Fuzen 8 Dec 2026: keep the seedling economy instead of regrowth): only with Crops Regrow off. OnBoot maps each growth root to its seedling item (`Seedlings` in `plan.json`: items named `*Seedling*` whose `equipment.placedEntity` is the root's template; 63 of 64 roots, `T3_Plant_Growth_Steppes_bush_02` has none). In a hosted world the mod follows `CropStageEvent` (Kiln's crop watch, a walk every 8 steps, only while Auto Replant can run) and notes each ripe stage's root, template, position and yaw. Any `LootEvent` on such a stage (hand, area harvest, Kiln Auto Loot, other injected loots; `Crops.Of` as fallback) starts a watch; once the game's growth program has removed the root, one seedling is taken from the looting player (`Items.Take`), else asked of Streamlined Logistics (IMC `take-item` "id;item;count;player", answer `take-item-result` "id;1|0"; Replant From Linked Chests, on), and the root template is spawned again at the same place and yaw (`Spawn.TryEntity`, tag `perennial-crops-replant`, tracked). A refused spawn gives the seedling back. A root still there after 10 s (partial or declined loot) is dropped; no seedling = not replanted. Lines `auto replant:` in kiln.log (first 40 at Info).
- Tests: Crops Regrow off maps at least 60 roots to a seedling, corn to `T1_Seedling_Grain_Corn`; Crops Regrow on does no lookup.

> [!warning]
> Not yet seen in game. Unknowns: whether a Kiln-spawned root is saved by the game and comes back after a restart (Kiln's lab world kept nothing Kiln spawned, docs/re/spawn.md); whether a spawned root differs from a hand-planted one (base ownership); `LootEvent` arriving before the root is gone.

## 1.4.2 (not uploaded)

- Settings window shows every setting Kiln's settings page shows (Fuzen 10 Dec 2026: Auto Replant was missing). Auto Replant and Replant From Linked Chests were drawn only while Crops Regrow was off; Growth Time only with Sync Growth Time on; Regrowth Time and Hide While Regrowing only with Crops Regrow on. All now always show, with a muted line under those that don't apply ("Applies With ...", or "Replanting Starts After A Restart" when Crops Regrow was switched off since the game started, as the seedling map is built at boot).
- Window refit for Kiln's game look (Fuzen chose "keep the new look, refit windows", 10 Dec 2026): the window was 460x480 fixed pixels and too narrow at the game look's 21-unit text. Now 560x760 UI units, PlacementId "settings" + RememberPlacement, ClassicLook = false on purpose; sections Crops / Harvest / Replanting; Kiln's compact Toggle and ValueSlider (times on a log scale 1 s to 24 h, so the slider covers the config's full range; a drag saves once when it ends); Escape closes. The "Ctrl+Click A Slider" hint is gone (click the value to type it).

## 1.4.3 (not uploaded)

- Default window height 760 -> 900 UI units (Fuzen 10 Dec 2026: too short by default; he resized it to 471x873, ui-placement.json). Width stays 560.

## 1.4.4 (not uploaded)

Fuzen 10 Dec 2026: warn before an area harvest that lacks seedlings, make the replant quicker, and a report that Kiln Auto Loot took chanterelles in the base without a replant.

- **Quicker replant**: kiln.log showed 0.4 to 3.7 s between the harvest and the replant, nearly all of it waiting for the game's growth program to remove the root after the ripe stage's `DestroyOnLoot` (it gets to each root on its own schedule); payment and spawn took ~50 ms. Now the seedling is taken at the loot itself (backpack, then SL), the watch follows the ripe stage, and the step it is gone the mod removes the root itself (`Spawn.Destroy`, capability `spawn.destroy`; without it, waits for the game as before) and spawns the new root. A ripe stage still there after 10 s (declined or partial loot) gives the paid seedling back to the backpack. The `replanted` line says how many ms after the harvest.
- **Protect Growing Crops** (server setting `protectGrowingCrops`, on): the chanterelle case. Every stage of chanterelle (`T5_Plant_YellowFogMushroom`: `Seedling_0`, then `Scatter_Loot_coldheights_yellow_fog_mushroom_01a/b/c`, c ripe) and algae has a loot offer and `DestroyOnLoot`, and the growing ones share the wild plants' templates, so Kiln Auto Loot took growing planted chanterelles: the stage went, the game removed 34 roots, and Auto Replant (ripe stages only) did nothing. Now an injected loot (`Injected` or `BypassInteraction`) of a planted crop's growing stage (`Crops.Of`: `Stage`, not last) is canceled in `LootEvent` (Pre: the game's DeclinedInteraction, nothing moves). The player's own E is never refused. Lines `protect growing crops:` (first 8 at Info).
- **Seedling Warning** (server settings `seedlingWarning`, on, and `confirmSeconds`, 5, 1 to 30): at a player's own loot of a planted ripe crop with Auto Replant on, the mod counts the seedlings it would need (the crop plus what area harvest would send, `FindAround`, now shared with `QueueAround`) and the player's backpack (`Items.Read(...).Count`). Short: with Replant From Linked Chests it asks SL (IMC `count-item` "id;item,item,...;player", answer `count-item-result` "id;count,count,...") and cancels the loot while it waits (1 s at most); enough with the chests and the mod loots the crop again for the player (`Gameplay.Inject.Loot`, counted as their hand harvest so area harvest runs). Still short: the loot is canceled and a notice shows in the game's HUD line (`Notices.ShowAt`, `GameLine`): "Not enough seedlings to replant: 12/20 Wheat Seeds / Harvest again to confirm". The same player looting the same crop within Confirm Window goes ahead. Never refuses when `ui.notices` is off or the player can't be shown notices. Kiln Auto Loot can't be asked, so it is never held.
- Settings window: Protect Growing Crops under Harvest, Seedling Warning and Confirm Window under Replanting; default height 900 -> 1060 UI units.

> [!warning]
> Not yet seen in game: removing a game root ourselves (`Spawn.Destroy`) right before the new spawn; the notice in the HUD line; the re-loot after SL's count.

## 1.4.5 (not uploaded)

Fuzen 10 Dec 2026: area planting like Planting QoL (Nexus 349) and XHL Planting Assistant (Nexus 128), with Planting QoL's wider spacing for saplings as two settings (crops 1 m, trees 4 m), and Snap To Rows. Probed first with `Reverse Engineering\Area Planting Probe` (Kiln.Client `BuildingInput.Place` per spot): every press was dispatched, but the game places at most one prop per ~200-250 ms and drops the rest silently, and Kiln clears the cursor's "area occupied" bit, so a press on a planted spot plants a second seedling. Fuzen then confirmed that roots Auto Replant spawns survive a world reload, so Area Planting spawns on the server instead of pressing.

- **Area Planting** (client settings `perennial-crops-client.json`, each player's own; `AreaPlanting.cs`, pure rules in `AreaPlanner.cs`): at the game's own `BuildEvent` (PlaceProp, Done) of a seedling item, the server plans the pattern around the event's position, takes one seedling per spot (`Items.Take` from the backpack, then one SL `take-item` per missing seedling with Plant From Linked Chests), and spawns the crop's growth root at each paid spot, nearest first, 25 per step (`Spawn.TryEntity`, tag `perennial-crops-area-plant`, random yaw like the game's `addRandomYawAngleOffset`; the spawn is now `SpawnRoot`, shared with Auto Replant). A failed spawn gives its seedling back; a short payment ends with a toast "Out Of Seedlings: N Of M Planted". One job per player at a time.
- Seedling to root: the boot plan now always keeps `PlantedBy` (seedling item name to growth root, the reverse of `SeedlingItems`), whatever Crops Regrow says.
- Spots (`AreaPlanner.Plan`): Grid (Grid Width x Grid Length, 3 x 3, hand spot in the middle), Row (Row Length 5, from the hand spot), Fill Plot (lattice flood fill over plantable or planted spots of the same soil, up to Max Plants 25; needs the world, so nothing on a joined game's preview). Axes follow the player's facing snapped to 90 degrees (the joined game sends its quarter on change, `PlantingFacingMessage`; else the character's yaw). Spacing: Tree Spacing (4 m) when the seedling's name holds Tree, Pine or Palm (`IsTree`: every sapling item is named so), else Crop Spacing (1 m), 0.5 to 10 m in 0.25 steps. Each spot: `Queries.GroundBelow` from 1.5 m above the hand spot, 3 m down; refused with no ground or more than 1 m up or down (the seedlings' `min/maxVerticalRelativeHeight`); soil: the ground hit's material against the hand spot's (Same Soil Only) and against the item's `equipment.cursorConfig.allowedVoxels` (`Content.ItemData`, ignored when the hand spot's own material isn't in it, in case the ids differ); a planted crop (`Crops.All`) within min(0.75 m, 0.75 x spacing); `Build.CheckPlacement` (no-build zones, playable area); reach `equipment.maxHorizontalDistance` (8 m) from the player.
- **Snap To Rows**: the aimed spot moves onto the nearest crop's lattice (its position plus whole spacings along x and z) when a crop is within 1.5 spacings. The player's game points Kiln's `BuildCursor` at the snapped spot while a seedling is held, so the hand-planted one lands there too (session ended when no seedling is held).
- **Show Preview**: `Render.CreateFaces`, a 0.4 m square per spot (green plant, yellow short, red blocked, grey the hand spot), depth-tested where the frame has depth, replanned 10 times a second. In a hosted world the plan runs on the tick thread with the world (count: backpack plus SL `count-item` every 2 s); a joined game plans without the world (reach only, no yellow, no snapping).
- Network: channel `perennial-crops:planting` v1, not required: `PlantingPrefsMessage` (sent on change and after `ServerReady`) and `PlantingFacingMessage`. A joined player without the channel gets the defaults.
- Keys (unbound): Toggle Area Planting, Next Planting Mode, each with a Kiln toast (`Hud.Toast`). Settings window: new Planting section (Planting Mode as a drop-down); default height 1060 -> 1640.
- **Seedling Warning**: now a Kiln toast (`Notices.Show`, Warning) instead of the HUD line (`Notices.ShowAt` `GameLine`), asked by Fuzen.
- Tests: `PlantedBy` (tomato), tree names, heading quarters, spacing steps, the grid, row and tree spacing, uneven ground, soil, snapping, occupied spots, reach, seedlings short, Fill Plot on a made-up world.
- TODO: the linked chests only count through SL's IMC, so a joined player's preview shows no yellow; Fill Plot and Snap To Rows on a joined game's preview need the server's view.

> [!warning]
> Not yet seen in game: the world faces and the building cursor (both "not checked in a real game yet" in Kiln's docs), whether `GroundBelow`'s material numbers match `allowedVoxels`' `soilMaterialId`, and planting as a joined player.

## 1.4.6 (not uploaded)

- Settings window in two columns (Fuzen 10 Dec 2026: Planting alone takes a whole column), as Kindle 1.2.2 does: `BeginChild` "left" (Crops, Harvest, Replanting) and "right" (Planting), a 24-unit gap, each column scrolling on its own. Default 992 x 992 UI units: twice Fuzen's saved one-column width (483.5) plus the gap, and his saved height (991.5). New placement id `settings-columns`, so the remembered one-column size doesn't apply to it.

## 1.4.7 (not uploaded)

Fuzen 10 Dec 2026, Fill Plot on a 1.4.6 test (hosted world, tomato, game snapping on): the bed's corners stayed empty in the preview and when planting, some squares spilled onto the stone border, the rows looked skewed, and the Snap To Rows ghost lagged and glided between spots.

- **Corners**: kiln.log had `a ground query found nothing to read (BudgetExceeded)`. `Queries.GroundBelow` has a ray budget per step; Fill Plot asks one ray per lattice point, so past the budget every answer was unknown, counted as no ground, and the flood fill stopped there: the farthest spots (the corners) were never reached. Now an unknown answer is `SpotState.Pending` (`GroundProbe.Known` false), not followed; the plan is `Pending` and the server plans the request again each step (up to 60 steps, `PlantRequest`) with the answers kept in a 5 s ground cache, then plants. The preview converges the same way (replanned every 50 ms). The 8 m reach from the player (the seedling's `maxHorizontalDistance`) also cut the far end of a bed: dropped, since the crops are spawned; no spot farther than 32 m from the planted one.
- **Voxel grid**: the lattice runs through the centre of the voxel (0.5 m) the planted spot stands on, unless Snap To Rows moved it onto a crop's rows, so every spot is sampled at a voxel's centre and lines up with the game's own snapping. The axes were already the world's (heading snapped to 90 degrees); a test now checks it at 37 degrees.
- **Max Plants**: Fill Plot walks the whole plot (up to 200 plantable spots past the cap) and marks those past Max Plants `Capped` (blue in the preview) instead of stopping there.
- **Ghost**: the snapped cursor came from the preview plan, made on the tick thread every 100 ms and cleared when it was late, so the ghost lagged and fell back to the game's own position between plans. Now each client step snaps the freshest crosshair onto the crops the last plan saw (`PlantingPlan.Crops`) and sets the `BuildCursor` target from that.
- **Border**: not reproduced in the code (a stone voxel border is other soil with Same Soil Only). The planting line now lists the soils read (`soils <material> x<count>`), and a debug line per preview change gives the counts by state, so the next test shows what the border reads as (a prop on soil reads as the soil under it).
- Tests: voxel centring, world axes at 37 degrees, too far from the planted spot, capped spots, and a 12 x 8 bed with a stone border filled whole (corners, nothing on the border) with an unlimited ground budget and with 20 rays a step.

## 1.4.8 (not uploaded)

- Default window size 992 x 992 -> 1027.5 x 1043.5 UI units, the size Fuzen gave the two-column window (`settings-columns` in Kiln's ui-placement.json, 11 Dec 2026); the placement id stays, so his saved place and size are kept.
- "Planting Mode" relabelled "Mode" in the window, the setting's comment and the Nexus page (asked by Fuzen, to gain width). The key binding keeps its name, Next Planting Mode, since the Keys tab lists it among other mods' keys.
- Mode is now Kiln's game-look `Dropdown` (Compact) instead of ImGui's `Combo`, so its label sits on the left and the drop-down on the right like the toggles and sliders (asked by Fuzen).

## 1.4.9 (not uploaded)

Fuzen 11 Dec 2026: with the game's snapping on (Use Snapping) the ghost now behaves; with it off, the mod still moved the ghost and the pattern onto the 0.5 m grid, so the seedling couldn't be fine-tuned.

- The game's snapping is read from the player state `InVoxelGridSnappingMode` (`keen::ecs::PlayerFlags` bit 10 in `PlayerState.playerStateMask`, `PlayerStates.Check` in Kiln.Players): the server reads it for the planting player at the `BuildEvent`, the player's game for its own player for the preview and the cursor (about 20 times a second). Unknown (Kiln can't read it): treated as on, as before, logged once. The planting line says `game snapping on/off`. **Assumed** to be the Use Snapping toggle (the other flag, `InBlueprintSnappingMode`, belongs to building blueprints): to be confirmed in game.
- Off: no `BuildCursor` target (the game's free cursor), no Snap To Rows, and the pattern runs from the exact planted spot (rows still along the world's axes, spacing kept). `PlantingContext.GridSnapping`.
- Squares on a stone border (1.4.7): Fuzen found the game itself treats the very edge of a farmable plot as plantable; the mod samples each spot's centre, so it matches. Left as is.
- Tests: snapping off keeps the exact spot, no row snapping, spacing from that spot.

## 1.4.10 (not uploaded)

Fuzen 11 Dec 2026: take seedlings from the base's storage when the linked chests have none or Streamlined Logistics isn't installed.

- `BaseStorage.cs`: `BaseStockAt(player, position, item)` lists the containers of the crafting stock of the base at that position (`Bases.At`, `Bases.Storage`: the chests the game crafts from, Kiln.Blocks' stations) holding the item, with their counts (`Items.Read`); `TakeFromBase` takes chest by chest (`Items.Take` on the container). Only for the host's own player, or a player `Bases.MayBuild` allows (the user group's base right, plus the base's members where a mod keeps them); not readable or not allowed: nothing. Order everywhere: backpack, SL linked chests (when on and installed), base storage.
- Area Planting (client setting `plantFromBaseStorage`, on, sent last in `PlantingPrefsMessage` so the channel stays v1; an older game's message reads as on): once the backpack and the SL answers are in, the rest of the spots are paid from the storage of the base the seedling was planted in, then planted. The planting line says how many came from each. The preview's count (yellow) adds the base's count where you aim, refreshed every 2 s.
- Auto Replant (server setting `replantFromBaseStorage`, on): after the backpack and SL (SL said none, or isn't loaded), one seedling from the crop's base storage (`ReplantWatch.PayingFrom`). A seedling given back (the harvest didn't happen) goes to the player's backpack, wherever it came from.
- Seedling Warning counts the crop's base storage with the backpack before asking SL.
- Settings window: Replant From Base Storage under Replanting, Plant From Base Storage under Planting. Nexus page: Area Planting's source list; also commits Fuzen's own Streamlined Logistics note under the header.
- No new planner tests: the base reads are Kiln's (not in the offline test). Not yet seen in game.

## 1.4.11 (not uploaded)

Fuzen 11 Dec 2026 (screenshot): the cursor on a planted crop, the game refused the seedling ("Not enough free space"), so no `BuildEvent` Done came and nothing was planted around it, although the preview showed green spots.

- Two triggers for a refused seedling, both waiting `PlantAroundDelayMilliseconds` (400 ms) so the game's own planting is seen first: a `BuildEvent` PlaceProp with `RefusedByGame`, if the game posts one for this (not known), and the player's own press: the player's game sends `PlantAroundMessage` (item, the building cursor's target, else the crosshair) at each place press with a seedling (`GameInput.WasPressed(PrimaryAttack)`, at most every 250 ms); the host's goes straight to the tick thread. `PlantAround` then looks for a planted crop within 0.75 m (`Crops.All`) and, when there is one, plants the pattern around that crop's position, as if it had just been planted there. A press the game did plant (its trigger in `_lastTrigger` within 1.5 s and 2 m) or one refused for another reason (no crop there) does nothing.
- `PlantingPlan.HandOccupied`: a crop on the planted spot. The preview draws that square red, and the seedling count no longer saves one seedling for it (`PlantingContext.Available` now includes the one in hand; the planner sets it aside only when the spot is free).
- Channel still v1: `PlantAroundMessage` is a new type on it (a 1.4.10 server ignores it).
- Tests: a planted crop on the aimed spot (snapped onto it): `HandOccupied`, all 6 seedlings go around it; 6 seedlings on a free spot: one for the spot, 5 around.

## 1.4.12 (not uploaded)

- Fuzen 11 Dec 2026: no preview while the seedling is aimed at unsuited ground. `AimSuitsSeedling` each client step: the crosshair's `VoxelMaterial` (the game's soil id, the probe saw 41 for a tomato on farm soil) against the seedling's `allowedVoxels` (read once per item on the tick thread, `FactsOf`, kept in `_allowedSoils`); no voxel material and no entity (a prop, a building piece): unsuited; an entity (a crop, for 1.4.11's planting around it) and a list not known yet: suited. Unsuited: the squares hidden and the snapped cursor target cleared.
- The game's own placement ghost can't be hidden through Kiln: `BuildCursor` only moves the cursor's target (no hide or suppress option, client-build-cursor.md), and pointing it elsewhere would move the ghost rather than hide it. Left as the game shows it.
- **Seedling Toasts** (Fuzen 11 Dec 2026; client setting `seedlingToasts`, on, sent last in `PlantingPrefsMessage`): `SeedlingToasts.cs`. Auto Replant's replants (`Replant`) and Area Planting's finished jobs (`Finish`) note the seedlings used per player; a second after the last use, what is left is counted (backpack, base storage where they were used, then SL's `count-item` for the linked chests, waiting 1 s at most) and one `Notices.Show` toast lists each kind: "Tomato Seedling: 6 Used, 34 Left" (the item's display name).

## 1.4.13 (not uploaded)

- Fuzen asked whether the toasts are logged: Seedling Warning already was (`seedling warning: player N lacks seedlings (...)`, Info for the first 40 of a world, then Debug); Seedling Toasts weren't. Now `seedling toast for player N: Tomato Seedling: 6 Used, 34 Left` at Info for every toast shown.

## 1.4.14 (not uploaded)

Fuzen 11 Dec 2026: the toast's numbers don't add up; log the seedlings found before, the toast, and what is left after.

- **Cause found**: Area Planting's "Used" left out the seedling planted by hand (the game takes it before the `BuildEvent`), so "Used + Left" was one short of what the player had. Now counted (`PlantRequest/PlantJob.HandPlanted`; not for 1.4.11's planting around a crop, where the game took none).
- **Possible second cause, not fixed**: a container that is both an SL linked chest and in the base's storage is counted twice in "Left" (once in SL's `count-item` total, once in `Bases.Storage`). SL's answer has totals only, so PC can't tell which chests overlap; deduping needs SL to send its linked chests' ids (an SL change). The log below shows whether it happens.
- **Logs**: at each Area Planting job, `N <seedling> to pay; found before: X in the backpack (the planted one already taken), Y in base storage`; at each toast, one line per kind: the toast's text, used by source (backpack, linked chests, base storage, planted by hand), left after by source (recounted a second after the last use, SL answered or 1 s passed), and found before by source (left + used). A seedling given back after a failed spawn is back in the backpack and not counted as used.

## 1.4.15 (not uploaded)

Fuzen 11 Dec 2026: does it work on a dedicated server? Two client-side gaps, fixed here; SL's linked chests stay host-only for now.

- **Joined players' Area Planting**: `NameOf` used `Items.Get`, whose world catalog is empty in a game that joined another's world (dedicated server, co-op guest), so the held item was never seen as a seedling and the client tick returned before the facing message, the preview, the snapped cursor and the `PlantAroundMessage` press. It now falls back to `GameItemCatalog.Get(id).DebugName` (Kiln 0.2.0-dev.32.24, KILNX033, any side); a null is not cached. `AimSuitsSeedling` reads the soils by id (`FactsOf(itemId, name)`, `Content.ItemData`) when `Items.Get` has nothing; unreadable stays "any soil". The server side is unchanged.
- **Server settings**: every entry of `CropSettings` (Common) and `HarvestSettings` (Server) is now `[Synced]`, so a joined Kiln game runs the server's harvest values and Kiln's config screen marks both `[server]`. Before, a joined player's Shift+F6 edited their own file and changed nothing. The Shift+F6 window draws server-held entries disabled (`UiWidgetOptions.Disabled`) with "Set By The Server" under Crops, Harvest and Replanting, and refuses to post a change for them.
- **Crop mismatch**: crop entries are `[RequiresRestart]`, so the server's values only wait as pending and Kiln exposes no public read of them. `ConfigChangedEvent` (Source Server) on the crop config with `PendingRestart` non-empty means the server's differ from what this game runs; `ConfigSyncedEvent` clears it on leave and after an apply that raised nothing. The window then shows "Server Uses Other Crop Settings" (tooltip: leave, set the same values, restart) instead of "Restart The Game To Apply". Which values differ can't be shown.
- Area Harvest's tooltip no longer says "in a world you host". Nexus page: a dedicated-server line under Compatibility.
- Not seen in game; no dedicated server tested.

## 1.5.0

- **Nexus package of 1.4.15** (asked 11 Dec 2026): no code change; only the version moved. `Changelog.mdbbcode` covers 1.4.1 to 1.4.15, everything since the last upload, as the end result only: patches that changed or fixed another unreleased patch are folded into the change they fixed (asked 11 Dec 2026). Not uploaded or released yet: still to be tested.

### 1.5.0, folded in after packaging (11 Dec 2026)

- **Doubled "Left"** (Fuzen's kiln.log: "Corn Seedling: 64 Used, 1864 Left" for 932 left; chest 1252 is both an SL linked chest and in the base's storage, and each source counted it): SL 1.6.0's `count-item` answer names the linked chests it counted (third part `chest,chest,...`); PC leaves those out of its base storage count (`SeedlingCount.ParseIds`, `SeedlingCount.Outside`, in `AreaPlanner.cs` for the tests) for the toast's Left, Seedling Warning's count and the preview's yellow count. An older SL (two parts) keeps the old count, logged once. Payment never takes a seedling twice: the base storage is read after SL's takes, so it holds only what is really left.
- **Banana seedlings in the hotbar** (Fuzen: gathering bananas puts seedlings in the hotbar a few seconds later): ours. With Crops Regrow off, `Seedlings` mapped every growth root to its seedling, game perennials included; Auto Replant took a seedling from the linked chest at each banana loot, the ripe stage stayed (it refills), and after 10 s the watch gave the seedling back to the player's backpack. Now `Seedlings` holds only roots whose ripe stage is destroyed when looted (the 39 left one-shot and the artichoke, 40), so bananas, the other game perennials and felled trees are never paid for. A seedling given back now goes back to the base storage container it came from; one from a linked chest still comes back to the backpack (SL takes no deposit for another mod).
- Tests: 40 replant seedlings, none for the banana or a tree, the artichoke kept; count-item's ids, the base count without the linked chests, an older SL.
- **Toast timing and Debug Mode** (Fuzen: the toast shows 1-2 s after the harvest; keep the count log behind a debug toggle). The delay was the toast's own 1 s gathering window (an area harvest's replants come over a few steps), plus the wait for SL's count (it answers within a step; 1 s at most). Now the window is 250 ms and the SL wait 500 ms at most: the toast shows about a quarter second after the last replant (each replant itself ~125 ms after the harvest, kiln.log) or the Area Planting batch. "Left" is still recounted at that point, since SL's answer is that quick. The count lines (`found before ...` at each Area Planting payment, the per-source line of each toast) are written only with the new server setting **Debug Mode** (`debugMode`, off), in a Debug section at the end of the window's left column.

---

## 1.5.1 (not uploaded)

A player on 1.5.0 (12 Dec 2026): with Auto Replant on, auto-replanted and area-harvested crops never use a seedling (backpack, or a Seedbed that isn't base storage), no Seedling Toast, no Seedling Warning; Area Planting does use them. Fuzen asked for logging rather than a guess.

- **Reading of the code**: every one of those symptoms is what Crops Regrow on looks like (its default): the plan then lists no seedling (`Seedlings` is filled only with Crops Regrow off), so Auto Replant, the toasts and the warning never run, and the crops regrow in place, which reads as a replant. Not confirmed: a Crops Regrow off start would have logged `auto replant can run: N crops have a seedling`.
- **Logs** (Info for the first 80 lines of a world, then Debug; not behind Debug Mode, so a player's kiln.log has them): at load, why Auto Replant can't run when the plan has no seedling (Crops Regrow on at start, or none found); each time the crop watch starts or stops in a hosted world, its state with Auto Replant, both replant sources, Seedling Warning, Crops Regrow at start and the seedling count; at each loot of a planted ripe crop, `replant trace:` lines with why no seedling is used (Crops Regrow on, Auto Replant off, a missing Kiln service, not in the seedling list, already being replanted) or the seedling looked for and the sources in order, then the backpack's count before the take, each take's status (Kiln's `ItemsResult` status, done of requested, message), Streamlined Logistics asked and answered or not loaded, and the base storage's count around the crop. The existing `auto replant:` lines still give the final replant or drop.

## 1.5.2 (not uploaded)

A player on 1.5.0 (12 Dec 2026, Row mode, Crop Spacing 1.00, game snapping on): a second row 1 m from the first was refused with the game's "Terrain material unsuited" on pure farm soil; at spacing 0.50 the same 1 m worked, and every spacing refused rows at or under the spacing; snapping off planted closer.

- **Cause**: Snap To Rows, not the spacing check (the planner's occupied radius is min(0.75 m, 0.75 x spacing), so 1 m passes). Within 1.5 spacings of a planted crop the player's game points Kiln's `BuildCursor` at the snapped spot, and Kiln writes **material 0** into the cursor query's result with a target (client-build-cursor.md, "The hovered material"; `client_build_cursor.cpp` writes `material = 0`). The game's cursor copies it into `cursorInput.hoveredVoxelMaterialId`, and the seedling's `allowedVoxels` check refuses it. So every hand seedling placed through the snapped cursor was refused; the first row worked because no crop was near, and 1.4.11's press fallback found no crop at the spot, so nothing was planted. The preview and the planting already share one plan, so the pips matched what was judged.
- **Fix**: `PlantAroundMessage` gains `Snapped` (appended, channel still v1: an older game's message reads as not snapped), set when the press used the snapped cursor's target; the host's press passes it straight on. When such a press is refused and no crop stands there, the server plans from that spot with `PlantHand`: `PlantingPlan.HandState` (new) judges the planted spot itself like a pattern spot (ground, soil, a crop on it, `Build.CheckPlacement`, no reach or hand-distance rule); plantable, the spot goes first in the job's spots and is paid and spawned like the others (`HandPlanted` false, so the toast counts it once); else nothing is planted and the reason is logged. The player must stand within 8 m + one spacing of the spot. A press the game did plant (its `BuildEvent`) still wins through `_lastTrigger`.
- Kiln request (tracker, Unsent): `BuildCursor` should write the voxel material under the target, so the game's own verdict works and the server-side plant becomes a fallback.
- Tests: a second row 1 m from the first at spacing 1 m (snapped spot plantable, the whole row planted), the planted spot on a crop judges occupied, on soil the seedling doesn't take judges wrong soil.
- Not seen in game yet.

## 1.5.3 (not uploaded)

Fuzen 12 Dec 2026: longer rows and grids, the linked-chests toggle after the base-storage one, and a way to keep a long row on the field aimed at.

- **Stop at Other Terrain** (`stopAtOtherTerrain`, on, under Same Soil Only; Grid and Row only, Fill Plot already stops there): `PlantingPattern.StopAtOtherTerrain` keeps only the spots reached from the planted spot through 4-way lattice neighbours that are not other terrain (`AreaPlanner.IsOtherTerrain`: WrongSoil, NoGround, TooSteep, OutOfReach; a crop, a refused or a pending spot is crossed), plus the first spot of other terrain met (shown red as the edge). So a 50-spot row over two fields split by rock stops at the rock. `PlantingPrefsMessage` gains it last (channel still v1, an older game's message reads as on).
- **50 spots**: `MaxSide` 9 -> 50 and `MaxRow` 20 -> 50 (sliders, config ranges, the prefs message's bytes). `MaxDistanceFromHand` 32 -> 64 m, so a 50-spot row at 1 m stays in reach (also Fill Plot's search radius, still capped by its 2,000 visits). A 50 x 50 grid is 2,499 spots: the ground query's budget may need more than the 60 steps a plan waits, after which it plants what it knows.
- **Settings window**: Plant From Linked Chests moved after Plant From Base Storage. The payment order is unchanged (backpack, linked chests, base storage).
- Tests: a row across rock with the setting off and on, a grid kept to its field, 50-spot rows and grids.
- Not seen in game yet. The Nexus page's settings list doesn't mention the new setting or the 50 limits yet.

---

## 1.5.4 (not uploaded)

Fuzen 12 Dec 2026, after turning off the Area Planting pair and seeing Auto Replant still take from a linked chest: two pairs for the same thing are confusing, whoever wants one wants the other. Merged, per player (Fuzen's choice over a server-wide pair).

- **Seedlings section** (the player's own settings, `PlantingSettings`): From Base Storage and From Linked Chests (keys `plantFromBaseStorage`, `plantFromLinkedChests`, unchanged, so Area Planting choices carry over) and Seedling Toasts, moved out of Planting into their own section. Auto Replant and Seedling Warning now read the harvesting player's pair through `PlantingPrefsOf` (the host's own settings, or the `PlantingPrefsMessage` each joined game already sends; defaults, both on, for a player who sent none).
- **Removed**: `replantFromLinkedChests` and `replantFromBaseStorage` from `HarvestSettings` and the Replanting section.
- **Migration**: once per game (marker `seedling-sources-merged` in the mod's data folder, since Kiln keeps unknown keys in the file), an old replant key that is false in this game's server config switches the matching Seedlings setting off, logged. A dedicated server's old keys reach nobody: its players' own settings apply.
- Not seen in game.

## 1.5.5 (not uploaded)

Fuzen 12 Dec 2026 (screenshot, Crop Spacing 0.5): the game's ghost is red ("Not enough free space") between two rows 0.5 m apart, but the preview is green there. Fuzen chose to follow the game's rule rather than plant closer than vanilla.

- **Clearance**: `AreaPlanner.CropClearance` 0.75 m, now `OccupiedRadius` whatever the spacing (was min(0.75, 0.75 x spacing), 0.375 m at 0.5). From the templates: a ripe flax's Interaction sphere is 0.504 m, its seedling stage's 0.25 m, so the game refuses a seedling within about 0.75 m of a crop. Pattern spots and the hand spot (`HandOccupied`, red) within it are taken; a spot exactly 0.75 m away is allowed. Not read per crop: the game's own occupancy test is a collider overlap that Kiln doesn't expose (`Build.CheckPlacement` leaves out "what occupies the spot").
- **Spacing**: `MinSpacing` 0.5 -> 0.75 (= `CropClearance`), for crops and trees; a saved 0.5 reads as 0.75 (`ClampSpacing`).
- **Refused press next to a crop** (1.4.11's fallback): the pattern is now planned around the pressed spot (snapped or voxel-centred like the preview) instead of the crop's own position, so a press half a metre from a crop plants what the preview showed. The crop within 0.75 m still has to be there (it is why the game refused).
- Tests: spacing from 0.75, a row 0.5 m from crops on both sides is taken.
- Not seen in game yet.

## 1.5.6 (not uploaded)

Fuzen 12 Dec 2026, right after 1.5.5: keep the game's clearance by default, but offer the tighter planting as a setting (option 3 of the choice).

- **Allow Closer Than Vanilla** (`allowCloserThanVanilla`, off, after Tree Spacing): `PlantingPattern.AllowCloserThanVanilla`. On: `AreaPlanner.EffectiveSpacing` takes the setting as is (0.5 m and up again, `MinSpacing` back to 0.5) and `OccupiedRadius` is 1.5.4's min(0.75, 0.75 x spacing). Off: spacing at least `CropClearance` (0.75 m) and clearance 0.75 m, as 1.5.5. The window says "Spacing Below 0.75 m Uses 0.75 m" when a spacing is below it with the setting off. `PlantingPrefsMessage` gains it last (an older game's message reads as off).
- **The refused seedling**: with the setting on, a press the game refuses next to a crop (within 0.75 m) is planned with `PlantHand`, so the server plants that seedling itself when our looser rule finds the spot free, as 1.5.2 does at the Snap To Rows spot. `PlantHand` no longer cancels everything when the spot is taken by a crop: the pattern is planted around it (a spot of other terrain still plants nothing).
- Tests: `EffectiveSpacing`, a row 0.5 m from crops on both sides planted at 0.5 m with the setting on.
- Not seen in game yet.

## 1.5.7 (not uploaded)

Fuzen 12 Dec 2026: Max Plants up to 500.

- `MaxPlantsLimit` 100 -> 500 (slider, config range). `PlantingPrefsMessage.MaxPlants` is a byte on the wire, so 1.5.7 appends `MaxPlantsWide` (UInt32, the full value; the byte still carries up to 255 for an older server); `MaxPlantsValue` reads the wide one when present (channel still v1).
- Fill Plot's search: `MaxFillVisits` 2,000 -> 4,000 lattice points (500 plants plus up to 200 shown as capped, with their edges). Reach is still 64 m from the planted spot.
- Cost: the server's ground query has a per-step budget, and a plan waits at most 60 steps for its answers (then plants what it knows), so a 500-spot plot may come out short on its first press; pressing again plants the rest. Spawning is 25 per step (500 in 20 steps). With linked chests, each seedling past the backpack is one Streamlined Logistics request.
- Tests: Fill Plot plants 500 on a 30 x 30 m field.
- Not seen in game yet.

## 1.6.0

- **Nexus package of 1.5.7** (asked 12 Dec 2026): no code change; only the version moved. `kiln.mod.json`'s changelog and `Changelog.mdbbcode` replace the entries of 1.5.1 to 1.5.7 with one 1.6.0 entry, as the end result only: 1.5.5's 0.75 m spacing floor and 1.5.6's setting read as one change, 1.5.3's move of Plant From Linked Chests is gone with 1.5.4's single Seedlings pair, and the 50 and 500 limits share a line. Not uploaded or released yet: still to be tested.

## 1.6.1 (not uploaded)

- **Snap To Rows tells the cursor the soil** (Kiln 0.2.0-dev.32.38, kiln#263, our report r50; asked by Fuzen 13 Dec 2026). `SnapCursorTo` now passes the crosshair's voxel material to `BuildCursorSession.SetTargetWithMaterial`, so the game checks the seedling's allowed soils at the snapped spot instead of refusing it as "Terrain material unsuited" (the spot is at most half a spacing from the crosshair, on the same field). Bound in a no-inline method: on an older Kiln it logs once and falls back to `SetTarget`. With the crosshair on a crop (no voxel) the target still carries no soil. The server's plant at a refused press (1.5.2) stays as the backstop. Not seen in game yet.

## 1.6.2 (not uploaded)

Fuzen 13 Dec 2026, after a Nexus player found Crops Regrow and Auto Replant confusing (Auto Replant only works with Crops Regrow off).

- **Mode** (`mode`, `CropMode` Regrow | Replant | Off, default Regrow) in `perennial-crops.json`, [Synced], replaces `cropsRegrow` (common) and `autoReplant` (server). Not `[RequiresRestart]`: the boot plan only cares whether it is Regrow, so `SameCrops` compares Regrow-or-not and the window's "Restart The Game To Apply" shows only for a switch to or from Regrow; Replant <-> Off applies at once (`ReplantMode` reads the running value). A joined Kiln game sees the server's Mode; a Regrow mismatch shows as before through `SameCrops` (Kiln's `PendingRestart` no longer lists it).
- **Migration** (marker `mode-merged` in the data folder): until it exists, `OldMode` reads the old keys Kiln keeps in the files: `cropsRegrow` true = Regrow; false with `autoReplant` true = Replant; false otherwise = Off; no `cropsRegrow` key (new install) = default. `OnBoot` plans with that value (it can't write), `OnLoad` writes it with `TrySet` and the marker.
- **Window**: Mode replaces the Crops Regrow switch (tooltip lists the three modes); Seedling Warning and Confirm Window moved under Regrowth Time / Hide While Regrowing ("Applies In Regrow Mode" / "Applies In Replant Mode"); the Replanting section is gone. Seedlings tooltips and config comments say "Replant mode" instead of Auto Replant.
- **Multi-state switches** (Fuzen, same day): `Choice` draws every option as a row of Kiln `ActionButton`s (chosen = Primary, others Secondary, each sized to its word) with the label after, like `Toggle`. Used for Mode, Area Harvest (Off | Same Kind | Any Crop over `areaHarvest` + `harvestAnyCrop`), Area Planting (Off | Grid | Row | Fill Plot over `areaPlanting` + `plantingMode`) and Seedlings' Sources (Off | Base Storage | Linked Chests over `plantFromBaseStorage` + `plantFromLinkedChests`). Those three keep their keys (no migration; Off leaves the second key as it was, so Toggle Area Planting and Next Planting Mode still work).
- **Linked Chests includes Base Storage**: `PlantingPrefsMessage.From` sends FromBaseStorage = base || linked.
- Left out: Growth Time with a "Game Default" step and Seedling Warning with an "Off" step on Confirm Window. Kiln's `ValueSlider` always shows a number (format needs one float conversion), so the lowest step would read "0 s".
- Not seen in game yet.

## 1.6.3 (not uploaded)

Fuzen 13 Dec 2026, window review of 1.6.2 (labels after the button rows overflowed the column).

- `Choice` takes a null label: Mode, Area Harvest, Area Planting and Sources draw no label; the sections are now Crops, Area Harvest, Area Planting, Seedlings, and Sources gets a muted "Sources After Your Backpack" line under it.
- Mod Enabled left out of the window (still a config key and in Kiln's menu).
- Crops order: Mode, then the Regrow rows (Regrowth Time, Hide While Regrowing, hint), the Replant rows (Seedling Warning, Confirm Window, hint), then Sync Growth Time and Growth Time.
- Sliders (`TimeSlider`, `Slider`) draw an id-only label (`##key`) at `SliderWidth` (225 UI units, the whole slider: Kiln fits the track to what padding and the widest value text leave, about 125 units for "86400 s"), then the name after it like the switches, so tracks and names line up. 300 would push Harvest Area Size (about 162 units) past the column edge. `Commit` still reads `ui.LastWidget` right after the slider.
- Kept "Stop at Other Terrain" and "Applies In Grid and Row Modes": the shared DESIGN.md keeps minor words (at, and) lowercase.
- Not seen in game yet.

## 1.6.4 (not uploaded)

Fuzen 13 Dec 2026, after a player asked for a key to toggle Auto Replant.

- **Toggle Auto Replant** (`perennial-crops.auto-replant`) and **Toggle Area Harvest** (`perennial-crops.area-harvest`), unbound (`none`), registered with Toggle Area Planting and Next Planting Mode (client with UI only). Each shows a `Hud.Toast` like those two.
- Toggle Auto Replant switches `mode` Replant <-> Off. In Regrow it changes nothing ("Auto Replant: Mode Is Regrow"): leaving Regrow needs a restart, so the key never does it. When the game started in Regrow (`_bootCrops`) and Mode was already moved to Replant or Off, it still toggles and the toast adds " (After A Restart)".
- Toggle Area Harvest switches `areaHarvest`, keeping `harvestAnyCrop`; the toast says Same Kind, Any Crop or Off.
- A key whose value comes from the server changes nothing and says "<Name>: Set By The Server".
- Nexus page: both keys added to the Area Planting paragraph's list of unbound keys.
- Not seen in game yet.

## 1.6.5 (not uploaded)

Fuzen 13 Dec 2026: a way to harvest without replanting in Replant mode. Fuzen checked in the game that holding Interact (E, Y on a pad) on a crop harvests nothing (the harvest is on a tap), so the hold is free; the fallback was "hold Sneak while harvesting".

- **Hold to Skip Replant** (`holdToSkipReplant`, player's own, `perennial-crops-client.json`, on): `src/HoldToSkip.cs`. The player's game times `GameInput.IsHeld(GameAction.Interact)` on its client tick (`HoldToSkipMilliseconds` 500, once per hold, re-armed on release; only with Mode Replant as the game sees it) and sends `Crosshair`'s hit: the host's own straight to the tick thread, a joined game a `SkipReplantMessage` (entity, x, y, z) on `perennial-crops:planting`, registered last (ids unchanged, channel still v1). The server ignores a joined game's entity id (its client world's) and finds the nearest planted ripe stage with a seedling and produce within 1 m of the point (the host's crosshair entity first); it must be within 6 m of the player. It then harvests it as the player's own hand harvest (`_reinjected` + `Gameplay.Inject.Loot`, the Seedling Warning re-inject path, so Seedling Warning is not asked and area harvest runs), with a skip mark on that crop and, from its loot, on every crop its area harvest queues. A marked loot skips `WatchReplant`; marks expire after 10 s. The held crop's loot shows a "Harvested Without Replanting" notice (`Notices.Show`, Info, 3 s).
- The server needs nothing from the player's settings: a game with the setting off never sends. A server older than 1.6.5 doesn't know the message, so a joined player's hold does nothing there.
- Window: "Hold to Skip Replant" under Confirm Window, before "Applies in Replant Mode"; "Applies with Seedling Warning On" now sits right under Confirm Window. Hints lowercase "in" and "with" per DESIGN.md ("Applies in Regrow Mode", "Applies with Sync Growth Time On", ...).
- Not seen in game yet.

## 1.7.0

- **Nexus package of 1.6.5** (asked 13 Dec 2026, after Fuzen saw Hold to Skip Replant work in game): no code change; only the version moved. `Changelog.mdbbcode` and `kiln.mod.json`'s changelog replace the entries of 1.6.1 to 1.6.5 with one 1.7.0 entry, as the end result only (1.6.2's labels after the button rows and its Replanting section are gone with 1.6.3).
- **Window fixes** (asked 13 Dec 2026, from Fuzen's in-game screenshot of the packaged 1.7.0):
  - Slider names are back on the left (1.6.3's names after the value read worse). Each name is padded to the widest slider name of its column (measured each frame: Regrowth Time, Confirm Window, Growth Time, Harvest Area Size on the left; Grid Width, Grid Length, Row Length, Max Plants, Crop Spacing, Tree Spacing on the right) plus 14 units, so every track starts and every value ends at the same x. `SliderWidth` goes from 225 to 215 units so Harvest Area Size's row still fits the left column at the default window size.
  - Crops: the group of the Mode not picked is greyed (Disabled), its "Applies in … Mode" line under it, and the Regrow group (Regrowth Time, Hide While Regrowing), the Replant group (Seedling Warning, Confirm Window, Hold to Skip Replant) and Sync Growth Time are set apart by a spacing. With Replant picked, the "Applies in Regrow Mode" line sat right above Seedling Warning and made it read as a Regrow setting. Off greys both groups.
  - Layout (asked the same day): every "Applies …" line now sits above the group it captions, always shown so the window doesn't move, and the group's rows are greyed while it doesn't apply, in every section. Each section has its buttons, then the settings that apply in every mode, then the mode-specific groups. Crops: Sync Growth Time; Growth Time (with Sync Growth Time On); Regrowth Time, Hide While Regrowing (Regrow); Hold to Skip Replant, Seedling Warning (Replant); Confirm Window (with Seedling Warning On, greyed outside Replant too). Area Planting: Crop Spacing, Tree Spacing, Allow Closer Than Vanilla (and its 0.75 m note), Same Soil Only, Snap To Rows, Show Preview; then Grid Width, Grid Length (Grid); Row Length (Row); Stop at Other Terrain (Grid and Row); Max Plants (Fill Plot); Off greys all four groups. Seedlings: "Sources After Your Backpack" above the buttons.
- **Stop at Other Terrain for area harvest** (asked 13 Dec 2026, while Fuzen tested 1.7.0): new `stopAtOtherTerrain` in `perennial-crops-server.json` ([Synced], on by default), in the window's Area Harvest section after Protect Growing Crops, greyed when Area Harvest is Off. `HarvestTerrain.Reachable` (no Kiln, tested offline) links each candidate crop of the square to the crops within 3 m of it (10.5 m for trees, the widest Area Planting spacing) and floods from the harvested crop; a link holds when the ground at every voxel along it (the server's ground query, looked for from half-metre heights so the answers repeat and Area Planting's 5 s ground cache serves them) is the harvested crop's soil with no step of more than 1 m. A path of other ground between two crops, rock or a drop ends the field; an empty stretch of the same soil wider than 3 m does too, since crops are the only links.
  - Applies to hand area harvest (Hold to Skip Replant included: its marks go on the crops kept) and to Hit Plants and Fell Trees. The square's crops are claimed (`_queuedAt`) at once and sent once the ground is read, which may take a few steps (the ground query's budget per step); after 60 steps without every answer, or without ground under the harvested crop, or without `queries.ground`, the whole square is taken as before. Seedling Warning counts with what the ground query answers at once, and counts the whole square when an answer is missing (a warning too many rather than one missed).
  - Planner tests: two fields split by a 2 m rock strip (only the harvested field, also at 20 rays a step), a 1.5 m step, a gentle slope (one field), no ground under the harvested crop (every crop).
- **Restart notice fixes** (asked 13 Dec 2026, from Fuzen's test of 1.7.0):
  - Toggling Sync Growth Time showed no "Restart The Game To Apply". Cause: the restart-only crop settings are `[RequiresRestart]`, and Kiln keeps such an entry's running value (`ModConfig.Value`) until the next start, writing the change to the file only; the window read `_crops.Value`, so it compared the boot settings with themselves (`SameCrops` was right) and also kept showing the old value of the toggle or slider. Only Mode, which is not `[RequiresRestart]`, ever raised the notice. The window now reads `_fileCrops`: a copy of the running values with each entry Kiln reports `PendingRestart` replaced by its `FileValue` (Enabled, Sync Growth Time, Growth Time, Regrowth Time, Hide While Regrowing), refreshed on the tick thread after each change the window makes and every 250 ms while the window is open (edits from Kiln's menu or the file). `SameCrops` has no offline test: it sits with Kiln's types in `PerennialCropsMod`, and the bug was in what it was given.
  - Title: Kiln can't retitle a mod window. `UiWindow.Title` has no public setter and `UiWindow.Retitle` (which keeps the ImGui id, so place and size stay) is internal, for Kiln's own windows; making a new window would lose nothing remembered (same `PlacementId`) but close and reopen it. So the notice stays in the body, now at the very top above both columns, as "Restart the Game to Apply Some Changes" (tooltip: which settings wait for a restart), or "Server Uses Other Crop Settings" when joined. Kiln request to file: a public `UiWindow.Retitle` (or a settable `Title`) for mod windows.

## 1.7.1 (test, not uploaded)

Fuzen 13 Dec 2026: Mode and Regrowth Time switch while playing, without a restart.

- **Every Mode boots perennial**: `OnBoot` always plans with `regrow: true`, so the planted crops' ripe stages refill whatever Mode says. The plan's `Seedlings` are produced for every plan: the crops made perennial plus those the game keeps one-shot (artichoke), never the game's own perennials or trees. Sync Growth Time, Growth Time and Hide While Regrowing stay boot settings.
- **Off and Replant remove a harvested crop** (`src/LiveMode.cs`): a loot of a planted crop of a stage this mod made perennial (`MadePerennialStages`), by any path (hand, area harvest, Hold to Skip Replant, Kiln Auto Loot, other injected loot), joins the wild-plant watch with `RemovePlanted` set from the Mode at the loot. `HarvestRules.DecideWild(..., removePlanted)` then removes a planted one like a wild one, once its produce has left (empty inventory, or 1.5 s after the game accepted the loot). `RemoveHarvested` asks Kiln for the crop's root while the stage stands, destroys the stage, then the root (`Spawn.Destroy`). Info line per removal for the first 40 of a world. Replant's watch then sees stage and root gone and replants as before; Hold to Skip Replant's mark still skips the replant (the crop is removed all the same). The game's own perennials and the artichoke are left to the game; hit-harvested plants (aloe, cactus, bushes, trees) are not looted and keep what they do.
- **Mode is no longer restart-bound**: `SameCrops` ignores Mode and Regrowth Time with a 1.7.1 plan (`PlanRecord.AlwaysPerennial`) and compares Hide While Regrowing in every Mode; the window's Mode tooltip and restart tooltip, the config comment and Toggle Auto Replant's "(After A Restart)" follow. A plan from before 1.7.1 (only possible after a reload without a restart) keeps 1.7.0's behaviour: no removal, a switch to or from Regrow waits for a restart.
- **Live Regrowth Time**: `InteractionLootRefill` is a template-only component (each crop keeps only its `DynamicInteractionLootRefill.refillTimer`), so its `waitTime` is set through Kiln's game data (`Content.Templates.Get(guid).Set("InteractionLootRefill.waitTime", TimeSpan)`, a `keen::Time` leaf in seconds) on every refilling ripe stage (`PlanRecord.RefillWaits`: the 39 made perennials and the 5 game perennials with their own regrowth). Applied at Content ready and on every Mode or Regrowth Time change (`StepRefillWaits`, one Info line per set): Regrowth Time in Regrow mode; outside it the game's perennials go back to their own regrowth (as 1.7.0 left them) and the made perennials keep Regrowth Time (they are removed anyway). `regrowthSeconds` is no longer `[RequiresRestart]`. The boot patch still sets the same wait, so a Kiln without game data keeps the boot value.
- **Changed for the game's perennials in Replant and Off**: Hide While Regrowing (on by default) now hides them while they regrow, since the empty-state toggle is a boot patch and is now staged in every Mode.
- Unverified: whether a crop already counting down picks up a new Regrowth Time (the refill timer may hold the old wait until its next harvest); whether destroying the stage and root leaves no visual leftover on joined players; the removal timing with Kiln Auto Loot. Not seen in game yet.
- Tests: the Regrow plan lists the same 40 replant seedlings as the one-shot plan, a wait time for each of the 44 refilling stages (game regrowth on the 5 perennials only), `DecideWild` removing a planted crop with `removePlanted`.

## 1.7.2 (not uploaded)

Fuzen 13 Dec 2026: three Area Planting changes inspired by Embervale Cultivation (MIT); written from scratch, none of its code.

- **Conflict check** (`src/PlantingConflicts.cs`, the one list to extend): Embervale Cultivation (`embervale-cultivation`) and Multi Planter / Planting QoL (`multi-planter`) place each seedling through the game's placement, which fires the BuildEvent PlaceProp that starts Area Planting, so both on would plant a pattern around every seedling they place. While either is `ModState.Loaded` (Kiln `Mods.Get`, read at most once a second): the server's `CanPlantAround` refuses (also the refused-press path), the player's game shows no preview and no Snap To Rows, and a joined game with the conflict sends its prefs with Enabled off. Told once: kiln.log `area planting off: ...`, a toast `Area Planting Off: <Mod> Loaded` the first time a seedling is held, a notice to a joined player the first time the server refuses one of theirs (once per world), and the same line in amber under the window's Area Planting divider.
- **Spacing per seedling** (`src/PlantingFootprint.cs`): `FactsOf` reads `equipment.placementColliders` from Kiln's item data and keeps the farthest horizontal reach (radius, box half-size or capsule radius, plus the offset's horizontal length) of the colliders flagged PlacementBlocker, of every collider when there is none, rounded up to 0.25 m; no collider: `Build.CheckPlacement` bounds (empty for every seedling, so 0). With Allow Closer Than Vanilla off, `EffectiveSpacing` is max(setting, footprint, 0.75) and `OccupiedRadius` max(0.75, footprint); on, the setting as is. Preview (host and joined), Fill Plot and the server's planting all go through `AreaPlanner.Plan` with `PlantingPattern.Footprint`. The window shows `Held Seedling Needs N m` when the held seedling's footprint is above its spacing. Logged per seedling with its soils.
- **The footprint is the blocker's reach, not twice it**: in the dump (build 26430625) every seedling has one PlacementBlocker sphere and a Combat/Interaction capsule. Blocker radius: 0.75 m for most crops (equal to the 0.75 m clearance the game enforces between crops, 1.5.5), 0.6 m beets and brown mushroom, 0.595 m (0.32 m up) aloe and date palm, 1 m berry bush, elderberry, hazelnut (0.54 m up), wheat, sugar cane, rooibos, tentacle seed, 1.5 m greenhill trees 01-02 and cactus, 2 m the other trees and yucca (1 m up); pine, palms, mangrove, licuala, papyrus 0.75 m. Bamboo has no blocker (capsules 0.69 m, 0.65 m, 0.15 m). Twice the radius would make the tomato's spacing 1.5 m against the 0.75 m the game allows by hand.
- **Slope check**: no numeric slope limit in the data (`cursorConfig.attachAngleConfig.floorAngle` "Wide", an enum; `maxTiltAngle` 20, marked deprecated; `checkSurfaceTopology` false), so `AreaPlanner.SlopeRise` 0.16 m over `SlopeProbe` 0.22 m (about 36 degrees). A non-hand spot that found ground, passed soil and occupancy, probes the ground 0.22 m east and north; a probe that rises or falls more than that, or finds no ground, makes it TooSteep; one not answered yet makes it Pending (the same ray budget and cache). `PlanSteps` 60 -> 120 for the two extra rays per spot.
- Tests: the slope check (a 63 degree bank, a 31 degree slope kept, a probe with no ground, the planted spot never checked, 4 rays a step giving the same plan), the footprint from Kiln's and the dump's JSON (bare number and `{radius}`, offsets, a disabled blocker, a box, rounding, placement box), the spacing and clearance math, a 1 m bush at crop spacing 0.75, a crop 0.9 m away, and the conflict list.
- Nexus page: steep spots, plants that need more room, the conflict in Compatibility.
- Not seen in game: whether Kiln's `GetJson` of `placementColliders` gives the flags as names (if not, every collider counts, which changes only mangrove 0.75 -> 1 m and pumpkin, coconut stay as they are); whether the game's slope limit is near 36 degrees; the conflict check with either mod installed.

## 1.7.3 (not uploaded)

Fuzen 13 Dec 2026, in Replant mode: planting sugar cane left a mix of crops that were removed and replanted and crops that kept regrowing; tomatoes worked. Fell Trees on planted bamboo and Hardwood Ash with a Celestium Axe did nothing.

- **Diagnosis, sugar cane** (kiln.log of that session, Kiln Auto Loot 0.2.35 loaded with `plants` and `crops` on): 63 sugar canes planted by Fill Plot at 21:17:09. The hand harvest at 21:20:22 found `26 more ripe crop(s) ... (37 regrowing, ...)`, and kiln.spawn logged 27 stages and roots destroyed and 27 `T3_Plant_Growth_SugarCane` spawned: the hand and area harvest path worked. The 37 "regrowing" had been emptied between 21:19:10 and 21:20:22 with no loot line, no destroy and no replant: nothing the mod sees. Kiln Auto Loot takes a plant's produce in place (`takeInPlace`), which raises neither a `LootEvent` nor an `ItemPickupEvent` from the plant, so the 1.7.1 removal never started and those crops refilled. Tomatoes were harvested by hand as soon as they ripened, before Auto Loot reached them. The harvest at 21:21:30 was a Hold to Skip Replant (17 removed, none replanted, as meant). The 40-line caps on the removal and replant lines (both reached by the beets and tomatoes) hid the sugar cane lines, so kiln.spawn's own lines were the evidence.
- **Fix, unseen harvests** (`src/LiveMode.cs`, `StepUnseenHarvests`): outside Regrow mode, every 6 steps up to 128 of the ripe stages the crop watch knows (`_ripe`, from Kiln's CropStageEvent; the watch now also runs in Off mode with a live Mode) have their `InventoryEmptyState` read. A stage seen with produce and then empty, not already watched (`HarvestRules.EmptiedUnseen`), is handled as a harvest by the nearest player within 60 m: it joins the wild-plant watch (`unseen take`, removed as in 1.7.1) and, in Replant mode, a replant watch paid with that player's seedling (a Hold to Skip mark still skips it). No player that close: left as it is. A stage first read empty (regrowing from before, or a world switched from Regrow) is never touched. Info line per case, the first 16 of a world. Seedling Warning can't apply to such a harvest (nothing to refuse).
- **Diagnosis, Fell Trees and Hit Plants**: no `hit harvest ready` line in either log of the day, so `HitReady()` was never reached: the only trigger was an `ItemPickupEvent` whose source is the planted ripe stage, and a felled tree's or cut bamboo's drops don't arrive that way. Unrelated to the setting itself (`fellTrees` was true in `perennial-crops-server.json`).
- **Fix, hit trigger** (`OnDamaged`): Kiln.Combat's `EntityDamagedEvent` with `KillingBlow` (not a weak spot or a player) on a stage of `HitStages`, credited to `OwnerPlayer` (else `Attacker`), now starts the hit harvest, as the pickup still does (`HitHarvested`). The harvested stage counts as planted from `Crops.IsPlanted` too, since after the killing blow its root may no longer offer a hit and `Harvesting.TargetOf` alone missed it. The mod's own hits are skipped by `_hitAt` as before. A hit stage Kiln can't place as planted or wild logs `hit harvest: ...` (first 16 of a world). New reference: Kiln.Combat.
- Not seen in game yet: whether resource nodes raise `EntityDamagedEvent` with `KillingBlow` (Kiln's `Harvesting.Hit` is the game's own damage, so they have health); whether Auto Loot's in-place take empties `InventoryEmptyState` the same way a loot does. Bamboo and the Hardwood Ash planted at 21:17 and 21:18 may not have been grown yet when they were tried.
- Tests: `EmptiedUnseen` (seen full then empty, empty at the first read, still full) and `DecideWild` removing a planted emptied crop at once with `removePlanted`.

## 1.7.4 (not uploaded)

Fuzen 13 Dec 2026: a Natural Planting toggle, each crop on the grid at a random offset, roughly aligned but with the small mistakes of planting by hand.

- **Natural Planting** (`naturalPlanting`, a player's planting setting, off; window toggle after Snap To Rows; `PlantingPrefsMessage` gains it last, so the channel stays v1 and an older game's message reads as off): `AreaPlanner.Plan` moves each lattice point, never the planted spot, by `NaturalOffset` before judging it, so ground, soil, slope, occupancy and the game's checks run on the spot that gets planted. Grid, Row and Fill Plot alike.
- **How far**: uniform in a disc of radius `NaturalOffsetLimit` = min(20% of the effective spacing, (spacing - clearance) / 2), where clearance is `OccupiedRadius` (0.75 m, or the seedling's footprint, or Allow Closer Than Vanilla's own): two neighbours moved toward each other still keep the clearance. 0 at the minimum spacing (0.75 m crops, a 1 m bush at 1 m), 0.125 m at 1 m, 0.8 m for trees at 4 m.
- **Deterministic**: the offset comes from a SplitMix64 hash of the lattice point rounded to the centimetre, no random state and nothing sent over the network, so a joined player's preview and the server's planting move the same spots the same way, and the preview holds still while the aim stays on one voxel. With the game's snapping off the lattice follows the exact aim, so the offsets change as the aim moves.
- **Yaw**: unchanged, every area-planted crop already spawns at a random yaw (as the game's own `addRandomYawAngleOffset`).
- **Snap To Rows** snaps to the nearest crop's actual position, so next to naturally planted crops the new lattice runs through that crop's offset spot (the lattice of a planted crop can't be read back).
- Tests: same spots for the same lattice (two aims in one voxel), off leaves the lattice unchanged, the limit math, every spot within its limit and nearly all moved, no two plants closer than 0.75 m in a 7 x 7 grid, trees at 4 m, no movement at the minimum spacing or for a 1 m bush at 1 m, the planted spot never moves, Fill Plot judges moved spots where they land.
- Nexus page: a Natural Planting line in Area Planting.
- Not seen in game yet.

## 1.7.5

Fuzen 14 Dec 2026: in live Mode (1.7.1 and later), harvesting the game's own perennial trees (banana, coconut and the like) made them look like they regrow instead of just being harvested as in the game.

- **Cause**: since 1.7.1 `OnBoot` plans with `regrow: true` in every Mode, so the boot patch on the game's 5 perennial ripe stages (`..._PlayerPlanted_Refill`: 4 components copied for Hide While Regrowing, plus `InteractionLootRefill.waitTime` = Regrowth Time) was staged in Replant and Off too (1.7.1 noted it as a known change). A harvested banana or coconut tree then hid its ripe model, the whole tree, until it refilled, and came back as if it had regrown. kiln.log of 14 Dec, Mode Replant: the hazelnut, date palm, banana, coconut and coffee stages each patched with the empty toggle and a 600 s wait; the mod never removed or replanted one (no remove line for them), so the hiding was the only change left.
- **Fix** (`CropPlanner.Plan`): a ripe stage that already has its own `InteractionLootRefill` gets no template patch at all, in any Mode. It stays in `PerennialStages` (area harvest takes it, as before) and in `RefillWaits`, so `StepRefillWaits` still sets Regrowth Time on it while playing in Regrow mode and the game's own regrowth in Replant and Off.
- **Changed in Regrow mode**: the game's perennials no longer hide while regrowing (the hide toggle is a boot patch and can't follow a live Mode). Hide While Regrowing applies to the 39 crops this mod makes perennial; its config comment says so.
- 108 boot templates become 103.
- Tests: no patch on any of the 5 game perennials, each still in `PerennialStages` and `RefillWaits`.

## 1.7.6 (not uploaded)

Fuzen 19 Dec 2026: in Regrow mode, holding harvest on a regrowing crop should harvest it and then destroy it, while a quick press keeps it regrowing.

- **Hold to Harvest Once** (was Hold to Skip Replant; config key `holdToSkipReplant` and default on unchanged): the client now times the hold (`GameInput.IsHeld(Interact)`, 0.5 s) in Regrow mode too and sends the crosshair spot as before (`SkipReplantMessage`, channel unchanged).
- **Server, Regrow mode** (`HoldToSkip.cs`): `SkipReplantHarvest` accepts Regrow when the plan has made-perennial stages; `SkippableCrop` then wants a planted ripe stage of `_madeStages` with produce (no seedling needed). The game's own perennials (banana, coconut, coffee, date palm, hazelnut), artichoke and hit plants are left to the game, as in Off mode. The harvest is injected as the player's own, and its area harvest marks what it sends, as in Replant.
- **Removal** (`OnLoot`): a loot of a marked crop in Regrow mode (`RemovesHeld`) joins the wild-plant watch with `RemovePlanted`, so `StepWildWatch` removes it through `RemoveHarvested` (ripe stage, then growth root) once its produce has left, exactly as Off mode does. `WildWatch.RemovePlanted` is now settable so a crop already watched picks the mark up.
- **Notice**: "Harvested and Removed" in Regrow, "Harvested Without Replanting" in Replant.
- **Window**: the toggle moved out of the Replant group to its own "Applies in Regrow and Replant Modes" hint after Growth Time, greyed in Off.
- Nexus page: the line now covers Regrow.
- Not seen in game yet in Regrow mode. The hold itself works: Fuzen's 13 Dec session logged a Hold to Skip Replant in Replant mode (17 removed, none replanted).

## 1.8.0

Nexus upload of 1.7.6 (same code), packaged 19 Dec 2026 after Fuzen tested 1.7.1 to 1.7.6 in game. The 1.7.1-1.7.6 changelog entries are merged into one 1.8.0 entry in kiln.mod.json and Changelog.mdbbcode.

## 1.8.1 (not uploaded)

User report, 23 Dec 2026: "Rooibos doesn't regrow - harvests once and is gone."

- **Cause**: Rooibos's growth root (`T3_Plant_Growth_Rooibos`) has 3 levels, and level 2 (`T3_Plant_Growth_Rooibos_Seedling_1_harvest`, 3.2 m) already offers the ripe harvest verb (`HarvestVerb` 1577711826), with 1 Rooibos and `DestroyOnLoot`. The planner only changes the last level (`Rooibos_Seedling_2_harvest`, made perennial as before), so a press of E at level 2 looted it, the game destroyed the stage and the growth program then removed the root. Ordinary growing stages (tomato) offer the dig-up verb (2247557214) instead.
- **Fix** (`CropPlanner.AddEarlyStages`, called for each crop made perennial): every non-final level whose stage has `DestroyOnLoot` and the harvest verb loses `DestroyOnLoot` (and `DestroyOnLootActivated` / `DestroyEntityOnLoot` if present), patch key `early-<stage>`. Found by data: 28 stages of 13 crops in build 26430625 (rooibos, sugar cane, nettle, plant fibre, berry bush, cattails, reed, algae, ginger, daylily, papyrus, shiitake, taro), 20 of them `Scatter_Loot_` templates wild plants share. None of the game's perennials (their `InstantLoot` middle stages) or hit plants.
- **Regrow mode only**: the plan's new `EarlyStages` (plan.json `EarlyStages`) join the wild-plant watch (`WatchWild`), so outside Regrow a looted planted one is removed by `RemoveHarvested` (stage destroyed; `AskRipe` needs the last stage, so the root is left to the growth program, which removes a root whose stage is gone, docs/re/spawn.md), and a looted wild one is removed in every mode, as for the ripe stages made perennial. Replant does not replant an early harvest (as before: `WatchReplant` only follows ripe stages).
- 103 boot templates become 131. Tests: rooibos, sugar cane and nettle found, no ripe stage or game perennial among them, tomato's growing stage left alone, rooibos's early stage only loses `DestroyOnLoot`.
- **Known**: in Regrow mode an emptied early stage stays until the crop grows on; whether it still shows Harvest with nothing in it isn't seen yet. Stages are not saved, so after a reload the stage is spawned again with its early yield.
- Not seen in game yet.

## 1.8.2 (not uploaded)

Fuzen 23 Dec 2026: an early harvest should keep the crop in Replant mode too ("users would probably think it's a bug if their crop isn't replanted"), and players should be warned before harvesting a crop that isn't fully grown, without clashing with the Seedling Warning.

- **Early harvest in Replant** (`WatchWild`, `RemovesEarlyHarvest`): a looted planted early stage is now removed only in Off mode; in Regrow and Replant it keeps growing. Nothing else had to change: Auto Replant, the Seedling Warning and Hold to Harvest Once only follow the last stage (`AskRipe` needs `IsLastStage`), the emptied-crop scan only reads ripe stages of `_madeStages`, and area harvest only sends `PerennialStages`. So an early harvest spends no seedling and triggers no replant, and the later ripe harvest replants as usual. The Mode at the loot decides, as since 1.7.1. Wild plants of those templates are still removed after a loot in every mode.
- **Unripe Warning** (`unripeWarning`, synced, on by default; window: "Unripe Warning" under a new "Applies in Every Mode" hint just before Seedling Warning; Confirm Window now applies with either warning on): `HoldsUnripe` in `OnLoot`, before `HoldsForSeedlings`, for a player's own non-injected loot only (Kiln Auto Loot, our area harvest and the Seedling Warning's re-inject never reach it; Protect Growing Crops is unchanged and refuses another mod's loot first). It refuses once, with the notice "Not Fully Grown, Press Again to Harvest" for Confirm Window, a loot of a planted growing stage (`Crops.Of`: Stage, not the last, with a root) whose template is in the plan's new `UnripeStages`: every growth root's non-final stage with `DestroyOnLoot` and the harvest verb, 34 in build 26430625 (the 28 early stages plus the game perennials' hazelnut and coffee `InstantLoot` stages and the steppes bush twigs, which a loot still destroys in every mode). Not dig-up stages (tomato).
- **No overlap**: the two warnings ask about disjoint stages (growing vs last), area harvest never sends a growing stage, and each keeps its own confirm per (player, entity) (`_unripeConfirmUntil` apart from `_confirmUntil`). A stage is a new entity at each level, so a crop that ripens between the two presses meets the ripe rules (Seedling Warning) on the second.
- Joined players and dedicated servers: the check runs on the server and shows the notice to the looter with `Notices.Show`, as the Seedling Warning does; no notice possible means no refusal.
- Tests: the early stages are among the unripe ones, hazelnut's and the steppes bush's growing stages are too, no ripe or hit stage, no tomato growing stage.
- **Known**: in Regrow and Replant an emptied early stage that is looted again warns again (its inventory state isn't read). Not seen in game yet.

## 1.9.0

Nexus upload of 1.8.2 (same code), packaged 24 Dec 2026 at Fuzen's request. The 1.8.1 and 1.8.2 changelog entries are merged into one 1.9.0 entry in kiln.mod.json and Changelog.mdbbcode, which says the changes haven't been tested in game yet. Nexus page: new Unripe Warning line, and a line on early harvests (kept in Regrow and Replant, used up in Off; hazelnut, coffee and the steppes bush still destroyed). Not seen in game yet.
