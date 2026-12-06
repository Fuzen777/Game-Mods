# Farm Tweaks

> [!abstract]
> BepInEx plugin for Mirthwood: no spawner regrowth on the farm, a larger watering can area, a wider sickle and bulk queueing in processors. Built against the 15 November 2026 game update.

## Build and Deploy

- Build with `dotnet build -c Release -o build` (references the game at `D:\Games\Mirthwood`, override with `-p:GameDirectory=...`).
- Copy `build\FarmTweaks.dll` to `D:\Games\Mirthwood\BepInEx\plugins\FarmTweaks\`.

## How It Works

- Regrowth - Herbs, trees and stones come from `Spawner` areas, never regrow in place, and are re-rolled each season. Every spawn position goes through `Spawner.IsValidLocation`, so a postfix rejects positions inside the farm.
- Farm Area - The game has no farm area in its spawn code. The mod uses the colliders of `PlacementAllowedTrigger` (the area where building is allowed), re-scanned every 5 seconds, plus a 1 m margin. Each change of the found zones is logged.
- Watering Can - A postfix on `WateringPot.WateringHalfSize` adds tiles in each direction. The preview is scaled relative to the level-1 area, so it is corrected once per preview in the `UseWateringPot` coroutine.
- Sickle - The crop radius is the tool's `useRadius`, widened during `Scythe.Use` only. Grass uses a fixed 1.25 radius passed to `GrassManager`, scaled by a prefix.
- Processors - A postfix on `RefinerUIWindow.OnRecipeSelected` replays vanilla's single-batch step until it stops queueing (queue full, ingredients or fuel gone) or the per-click cap is reached, so every vanilla check, fuel cost and UI refresh still applies.
- Tool collider buffers are raised from 50 to 256 so larger areas don't miss targets.

## 1.0.0

- First Nexus release.

## 0.2.0

- Processors - One click on a recipe queues as many batches as possible (Max per Click, default 100, 1 is vanilla).

## 0.1.0

- First version.
