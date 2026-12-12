using Kiln;

namespace FocusGain;

/// <summary>The player's settings: kiln config focus-gain.json in the profile's config folder, changed in the Kiln menu (Mods, Focus Tweaks)
/// or by saving the file. Every setting applies while playing: focus to the next hit, costs to the next special.
/// Focus (the game's SpecialAbility attribute) is what fills the special ability bar.</summary>
public sealed class FocusSettings
{
    // Focus per hit
    [ConfigKey("fellingAxeFocusMultiplier")]
    [Comment("Felling Axe Focus Multiplier. Felling axes give this many times their normal focus per hit (normally 3, so 6 at the default). 1 keeps the game's own value.")]
    [Range(FocusRules.MinMultiplier, FocusRules.MaxMultiplier, FocusRules.MultiplierStep)]
    public double FellingAxeFocusMultiplier { get; set; } = 2;

    [ConfigKey("pickaxeFocusMultiplier")]
    [Comment("Pickaxe Focus Multiplier. Pickaxes give this many times their normal focus per hit (normally 3, so 6 at the default). 1 keeps the game's own value.")]
    [Range(FocusRules.MinMultiplier, FocusRules.MaxMultiplier, FocusRules.MultiplierStep)]
    public double PickaxeFocusMultiplier { get; set; } = 2;

    [ConfigKey("meleeFocusMultiplier")]
    [Comment("Melee Focus Multiplier. Swords, axes, maces, hammers, greatswords and daggers give this many times their normal focus per hit (normally 3 to 5). 1 keeps the game's own values.")]
    [Range(FocusRules.MinMultiplier, FocusRules.MaxMultiplier, FocusRules.MultiplierStep)]
    public double MeleeFocusMultiplier { get; set; } = 2;

    [ConfigKey("bowFocusMultiplier")]
    [Comment("Bow Focus Multiplier. Bows give this many times their normal focus per hit. 1 keeps the game's own values.")]
    [Range(FocusRules.MinMultiplier, FocusRules.MaxMultiplier, FocusRules.MultiplierStep)]
    public double BowFocusMultiplier { get; set; } = 1;

    [ConfigKey("magicFocusMultiplier")]
    [Comment("Magic Focus Multiplier. Staffs and wands give this many times their normal focus per hit. 1 keeps the game's own values.")]
    [Range(FocusRules.MinMultiplier, FocusRules.MaxMultiplier, FocusRules.MultiplierStep)]
    public double MagicFocusMultiplier { get; set; } = 1;

    [ConfigKey("unarmedFocusMultiplier")]
    [Comment("Unarmed Focus Multiplier. Fists give this many times their normal focus per hit. 1 keeps the game's own value.")]
    [Range(FocusRules.MinMultiplier, FocusRules.MaxMultiplier, FocusRules.MultiplierStep)]
    public double UnarmedFocusMultiplier { get; set; } = 2;

    // Special abilities
    [ConfigKey("weaponSpecialCostMultiplier")]
    [Comment("Weapon Special Cost Multiplier. A weapon special costs this much of its normal focus (normally 100). 0.5 makes it ready at half the bar. 1 keeps the game's own cost.")]
    [Range(FocusRules.MinCost, FocusRules.MaxCost, FocusRules.CostStep)]
    public double WeaponSpecialCostMultiplier { get; set; } = 0.25;

    [ConfigKey("toolSpecialCostMultiplier")]
    [Comment("Tool Special Cost Multiplier. A felling axe or pickaxe special costs this much of its normal focus (normally 100). 1 keeps the game's own cost.")]
    [Range(FocusRules.MinCost, FocusRules.MaxCost, FocusRules.CostStep)]
    public double ToolSpecialCostMultiplier { get; set; } = 0.25;

    // Kills
    [ConfigKey("focusOnKill")]
    [Comment("Focus On Kill. Focus you get each time you kill an enemy or an animal, on top of the focus from the hits. 0 is off. Only in a world you host.")]
    [Range(0, FocusRules.MaxFocusOnKill, 1)]
    public int FocusOnKill { get; set; } = 40;

    // Ready signal (2.3.0)
    [ConfigKey("readySound")]
    [Comment("Ready Sound. While a Special Cost Multiplier is below 1, plays the game's focus-full sound when your focus reaches the cost of the special in your hand. The game only plays it at a full bar.")]
    public bool ReadySound { get; set; } = true;

    [ConfigKey("readyGlow")]
    [Comment("Ready Glow. While a Special Cost Multiplier is below 1, shows the game's charged glow on your character when your focus reaches the cost of the special in your hand. The game only shows it at a full bar.")]
    public bool ReadyGlow { get; set; } = true;

    // Focus bar ticks (2.3.1, Kiln 0.2.0-dev.32.37)
    [ConfigKey("focusBarTicks")]
    [Comment("Focus Bar Ticks. While a Special Cost Multiplier is below 1, draws the game's tick marks on your focus bar at every multiple of the cost of the special in your hand, so you see how many specials you can use. Needs Kiln 0.2.0-dev.32.37 or newer.")]
    public bool FocusBarTicks { get; set; } = true;

    // Debugging
    [ConfigKey("debugMode")]
    [Comment("Debug Mode. Each special you use writes a line to kiln.log (tag focus-gain): the special, your focus and its maximum, the cost, and the focus you had before paying. Only in a world you host.")]
    public bool DebugMode { get; set; } = false;
}
