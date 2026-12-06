# Passive Skill Cards

> [!abstract]
> BepInEx plugin for Mirthwood. Every unlocked skill card grants its bonus passively, and an equipped card grants it a second time. Built against the 15 November 2026 game update.

## Build and Deploy

- Build with `dotnet build -c Release -o build` (references the game at `D:\Games\Mirthwood`, override with `-p:GameDirectory=...`).
- Copy `build\PassiveSkillCards.dll` to `D:\Games\Mirthwood\BepInEx\plugins\PassiveSkillCards\`.

## How It Works

- A card is a single stat modifier (`Skill.statModifier`); the hand only decides which ones vanilla applies.
- The mod replaces vanilla's card stat handling: on load (`ApplySkillCardModifiers`), on equip and unequip (`SetHandSkill`) and after an unlock screen (`SkillsMenuController.UnlockCards`), it removes and re-applies every card bonus.
- Each card has its own passive source and each hand slot its own source, so removal is exact. This also fixes two vanilla bugs: card bonuses loaded from a save shared the skill-level source (a skill level-up could wipe them), and unequipping a card loaded from a save did not remove its bonus.
- A card counts once the unlock screen has revealed it (`unlockedSkillIds`).
- On load, the log lists every passive and equipped card with its stat.

## 1.0.0

- First Nexus release.

## 0.1.6

- Card Text - Short stat names on the value line (e.g. "Gem Yield" instead of "Resource Yield Amount Gems Chance"), so long lines no longer squeeze the card text. Stats without a short name drop their category prefix and "Mult" suffix.

## 0.1.5

- Card Text - Value color changed to a light green (`#B4F0A0`); the darker green was unreadable on the mid-tone card backgrounds.

## 0.1.4

- Card Text - The value on each card is green (`#2E9E4F`).
- Live potency changes confirmed working; the per-change log line moved to debug level, since a slider drag writes one line per step.

## 0.1.3

- Card Text - Rich text is turned on for the card description box (prefix on `SkillPreviewData.DisplaySkill`), so the value line renders bold instead of showing raw tags.
- Diagnostics - Each potency change made in Configuration Manager is logged with how many players were refreshed. Live changes did not apply in 0.1.2, and this shows whether the refresh runs at all.

## 0.1.2

- Card Text - Each card's in-game description gets a line with its live, potency-scaled value, e.g. "+25% Crop Growth Speed (x2)" (postfix on `Skill.DescriptionLocalized`). A card already on screen updates the next time it is displayed.

## 0.1.1

- Card Potency - A Global Potency setting and one potency setting per card (sections per skill, 0 to 10, default 1). The final multiplier is global × card, applied to both the passive and the equipped bonus, live when changed in Configuration Manager.
- Card entries appear after a save has loaded once, since the card catalog only exists in game.
- Fixed - Card bonuses are now built fresh per application. `ModifierData` caches its first modifier with the source it was first asked for, which made the per-card and per-slot sources unreliable.
- The load log shows each card's scaled value and multiplier.

## 0.1.0

- First version.
