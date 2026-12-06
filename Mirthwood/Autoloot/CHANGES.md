# Autoloot

> [!abstract]
> BepInEx plugin for Mirthwood: Take All when opening loot containers, auto-looting of bodies in range, and auto-collecting of pickups in range. Built against the 15 November 2026 game update.

## Build and Deploy

- Build with `dotnet build -c Release -o build` (references the game at `D:\Games\Mirthwood`, override with `-p:GameDirectory=...`).
- Copy `build\Autoloot.dll` to `D:\Games\Mirthwood\BepInEx\plugins\Autoloot\`.

## How It Works

- Loot containers (`LootContainer`) are chests, barrels and bodies. Take All is a prefix on `LootContainer.Interact` that moves every item that fits before vanilla runs; vanilla then gives the gold and effects, and shows the loot window only for leftovers.
- Bodies are containers whose object carries `AIDeer`, `NPCController` or `CharacterBase`. A deer loses `AIDeer` on death, so containers are classified on first sight and remembered by instance id. Each container name's verdict is logged once, to check the classification in game.
- A body is auto-looted only once every item fits, so a full inventory never pops the loot window open.
- Pickups (`ItemPickup`) are collected through their own `Interact`, so gathering events, multipliers (EasyLife) and refresh timers apply. Tool-required nodes (`ItemPickupToolRequired`) are a different class and are never touched.
- A crop is a pickup with a `Growable` the player planted (`isPlayers`); Include Crops (off by default) decides whether those are harvested.
- Containers and pickups are rescanned every 2 s; range checks run every 0.25 s and pause while the game is paused.

## 1.0.0

- First Nexus release.

## 0.1.1

- Chests - New Auto-Loot Chests setting (on) and Chest Radius (3): chests, barrels, sacks and wild loot bags in range are looted automatically.
- Stealing - Never auto-looted: a container or pickup is stealing when its interaction is labelled "Steal" (the game draws it in red) or its loot effect lowers morality (`ModifyMoralityRenownEffect` with negative morality, found by walking nested effects). Pickups were not checked in 0.1.0.
- Bodies - Spawned loot bags (`lootBag …(Clone)`, dropped by enemies, wolves, bears) now count as bodies; 0.1.0 classified them as chests and never auto-looted them.
- The classification log shows each container's label, once per kind of container.

## 0.1.0

- First version.
