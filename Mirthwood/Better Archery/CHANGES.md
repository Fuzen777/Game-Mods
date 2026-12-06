# Better Archery

> [!abstract]
> BepInEx plugin for Mirthwood. Player arrows land on the enemy the bow picks instead of flying over it, and they home in on moving targets. Works the same with mouse and gamepad. Built against the 15 November 2026 game update.

## Build and Deploy

- Build with `dotnet build -c Release -o build` (references the game at `D:\Games\Mirthwood`, override with `-p:GameDirectory=...`).
- Copy `build\BetterArchery.dll` to `D:\Games\Mirthwood\BepInEx\plugins\BetterArchery\`.

## Why Arrows Missed

- Aim is a direction only. Mouse: the cursor is projected onto the ground (camera tilt makes a cursor on an enemy's body point past it). Gamepad: the stick direction.
- `BowController.ShootTowardPreview` picks a target with a 4 m sphere cast along that direction. `Arrow.Fire` then ends the arc at 1.25× the target's distance, at foot height, so the arrow is usually still above the target when it reaches it.
- `Arrow.magnetism` (in-flight homing toward the target's collider center) is 0.1, which barely moves the arc.

## How It Works

- Postfix on `Arrow.Fire`: when a target was picked, the arc is recomputed to end at the target collider's center (same ballistic formula as vanilla).
- `magnetism` is set from Homing Strength.
- Player arrows only by default; Apply to Enemies extends it to enemy archers.

## 1.0.0

- First Nexus release.

## 0.1.0

- First version.
