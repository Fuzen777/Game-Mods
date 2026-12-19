# Streamlined Logistics Features

## Gem Forge

Show Linked Gems in Gem Forge is on by default and works independently of Craft From Linked Chests. Loose gems from linked chests appear in the forge’s Gems list for insertion, upgrading, or recycling. Recycled essence goes to your backpack.

With Craft From Linked Chests enabled and Kiln 0.2.0-dev.32.30 or newer, Archaic Essence in linked chests pays for inserting and upgrading, for your own gems and linked ones, at any Gem Forge (also one outside any base). Kiln uses the backpack and the current base’s Magic Chests first.

## Skill Resets

With Craft From Linked Chests enabled, a Flame Altar skill reset or an individual skill refund can spend runes from linked chests. Kiln uses the backpack and the current base’s Magic Chests first, then takes the shortfall from linked chests. This requires Kiln 0.2.0-dev.31.18 or newer.

On Kiln 0.2.0-dev.32.30 or newer, the Flame Altar’s own upgrade (Shroud Cores and other items) also takes the shortfall from linked chests.

## Station Auto Deposit

Off by default (Settings tab, under Quick Deposit). Every Station Deposit Interval (60 s by default), production stations in a world you host put their finished items, and anything left from an earlier recipe, into your linked chests by Quick Deposit's rules: matching stacks are topped up first, then a chest named for the item's category, else a chest already holding it. Items no linked chest takes stay in the station, and queued ingredients are never moved.

## Craft From Station Outputs

Off by default (Settings tab, under Linking). Finished items still sitting in a production station count for crafting and station fills in that station's own base, after your backpack and the chests. Queued ingredients and an earlier recipe's leftovers never count.

## Water Category

The refillable Water Pouch has its own category, Consumables > Water. A chest named Water takes it first; with none that has room, it goes to a chest named Potions, then to one named Consumables, as before.

## Potions and Utility

Consumables that aren't food are in two categories: Potions (health, mana and stamina potions, antidotes, flasks, elixirs and lotions) and Utility (bandages, scrolls, repair kits and the rest). They were one category, Potions & General Consumables, before 1.5.9: a chest still named that keeps taking both until you rename it, and Auto-Name Chests gives the new names.

## Auto-Name per Category

The Categories tab's Auto-Name column says, for each category and each group, whether Auto-Name Chests may name a chest for it. A category turned off gets no chest named for it, unless the category it falls back to is on (Water: Potions); a group turned off gets none for any of its items. Water starts off, so the pouch stays with the potions until you name a Water chest or turn it on.

Your Categories' Ignore Built-In keeps Auto-Name Chests to your own categories: the built-in ones never name a chest, while chests you name yourself keep working. The category file holds up to 128 categories, built-in ones included.

## Chest Sort

The Chest Sort setting replaces what a chest's Sort button does, in a world you host. Game keeps the game's own sort (tier, then name). Name Then Tier orders the stacks by item name, then tier, then level and rarity for gear. Category File orders them by category, in the order of chestsort_categories.json, then by each item's place in that category's items list, so reordering a category's list (by class, tier, piece or any mix) reorders the chest; items the file doesn't list go after, by name then tier.

The sort moves one stack at a time, so a big chest takes a moment. Partial stacks of the same item are merged on the way. It only runs where Streamlined Logistics runs the world: single-player or a world you host.

## Unknown Items

An item the built-in category table doesn't know (one from a newer game update, or a mod's item) is filed by its equipment slot: rings under Rings, shields under Shields, armor and vanity pieces under Armor and Cosmetics, backpacks, gliders, grappling hooks and bait under Tools, arrows under Ammo, spells under Spells. Items without such a slot go by the game's own category.
