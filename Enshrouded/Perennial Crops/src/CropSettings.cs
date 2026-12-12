using Kiln;

namespace PerennialCrops;

/// <summary>The crop settings: kiln config perennial-crops.json in the profile's config folder. They shape the game's data before it starts, so a
/// change applies at the next start of the game. A player who joins needs the server's values: they are [Synced], so a joined Kiln game sees them
/// (read-only), and the settings window warns when they differ from the ones this game started with.</summary>
public sealed class CropSettings
{
    public const int MinSeconds = 1;
    public const int MaxSeconds = 86400;
    public const int DefaultSeconds = 600;

    [Synced]
    [ConfigKey("enabled")]
    [Comment("Mod Enabled. Planted crops keep producing after harvest. Off: every crop is the game's own again and area harvest is off. Applies at the next start of the game.")]
    [RequiresRestart]
    public bool Enabled { get; set; } = true;

    [Synced]
    [ConfigKey("cropsRegrow")]
    [Comment("Crops Regrow. Planted crops keep producing after harvest. Off: crops are used up when harvested and need replanting, as in the game, and area harvest still works. Applies at the next start of the game.")]
    [RequiresRestart]
    public bool CropsRegrow { get; set; } = true;

    [Synced]
    [ConfigKey("syncGrowthTime")]
    [Comment("Sync Growth Time. Every planted crop and tree takes Growth Time to ripen. Off: each keeps the game's own growth time. Applies at the next start of the game.")]
    [RequiresRestart]
    public bool SyncGrowthTime { get; set; } = false;

    [Synced]
    [ConfigKey("growthSeconds")]
    [Comment("Growth Time (s). With Sync Growth Time on, how long a planted crop or tree takes from planting to ripe, before soil and world growth speed. Applies at the next start of the game.")]
    [Range(MinSeconds, MaxSeconds)]
    [RequiresRestart]
    public int GrowthSeconds { get; set; } = DefaultSeconds;

    [Synced]
    [ConfigKey("regrowthSeconds")]
    [Comment("Regrowth Time (s). How long a harvested crop takes to produce again. Applies at the next start of the game.")]
    [Range(MinSeconds, MaxSeconds)]
    [RequiresRestart]
    public int RegrowthSeconds { get; set; } = DefaultSeconds;

    [Synced]
    [ConfigKey("hideWhileRegrowing")]
    [Comment("Hide While Regrowing. A harvested crop hides its ripe model until it has produce again. Applies at the next start of the game.")]
    [RequiresRestart]
    public bool HideWhileRegrowing { get; set; } = true;
}

/// <summary>Area Planting: each player's own choices (kiln config perennial-crops-client.json). A joined player's game sends them to the server,
/// which plants.</summary>
public sealed class PlantingSettings
{
    [ConfigKey("areaPlanting")]
    [Comment("Area Planting. Planting a seedling by hand also plants the spots around it, with seedlings from your backpack.")]
    public bool AreaPlanting { get; set; } = true;

    [ConfigKey("plantingMode")]
    [Comment("Mode. Grid: Grid Width x Grid Length around the seedling. Row: Row Length in a line the way you look. Fill Plot: the connected spots of the same soil, up to Max Plants.")]
    public PlantingMode PlantingMode { get; set; } = PlantingMode.Grid;

    [ConfigKey("gridWidth")]
    [Comment("Grid Width. Spots across, the planted seedling in the middle.")]
    [Range(AreaPlanner.MinSide, AreaPlanner.MaxSide)]
    public int GridWidth { get; set; } = AreaPlanner.DefaultSide;

    [ConfigKey("gridLength")]
    [Comment("Grid Length. Spots along the way you look, the planted seedling in the middle.")]
    [Range(AreaPlanner.MinSide, AreaPlanner.MaxSide)]
    public int GridLength { get; set; } = AreaPlanner.DefaultSide;

    [ConfigKey("rowLength")]
    [Comment("Row Length. Spots in the row, the planted seedling first.")]
    [Range(AreaPlanner.MinRow, AreaPlanner.MaxRow)]
    public int RowLength { get; set; } = AreaPlanner.DefaultRow;

    [ConfigKey("maxPlants")]
    [Comment("Max Plants. The most seedlings Fill Plot plants at once.")]
    [Range(AreaPlanner.MinPlants, AreaPlanner.MaxPlantsLimit)]
    public int MaxPlants { get; set; } = AreaPlanner.DefaultMaxPlants;

    [ConfigKey("cropSpacing")]
    [Comment("Crop Spacing (m). Distance between planted crops.")]
    [Range(AreaPlanner.MinSpacing, AreaPlanner.MaxSpacing, AreaPlanner.SpacingStep)]
    public double CropSpacing { get; set; } = AreaPlanner.DefaultCropSpacing;

    [ConfigKey("treeSpacing")]
    [Comment("Tree Spacing (m). Distance between planted tree saplings.")]
    [Range(AreaPlanner.MinSpacing, AreaPlanner.MaxSpacing, AreaPlanner.SpacingStep)]
    public double TreeSpacing { get; set; } = AreaPlanner.DefaultTreeSpacing;

    [ConfigKey("sameSoilOnly")]
    [Comment("Same Soil Only. Plants only on the soil the seedling you planted stands on.")]
    public bool SameSoilOnly { get; set; } = true;

    [ConfigKey("stopAtOtherTerrain")]
    [Comment("Stop at Other Terrain. Grid and Row stop where the ground changes (other soil, rock, a drop), so only the field you aim at is planted, not one beyond it.")]
    public bool StopAtOtherTerrain { get; set; } = true;

    [ConfigKey("snapToRows")]
    [Comment("Snap To Rows. Aiming next to a planted crop lines the pattern, and the seedling you plant, up with its rows.")]
    public bool SnapToRows { get; set; } = true;

    [ConfigKey("showPreview")]
    [Comment("Show Preview. Marks the spots on the ground while you hold a seedling: green planted, yellow beyond your seedlings, red blocked.")]
    public bool ShowPreview { get; set; } = true;

    [ConfigKey("plantFromLinkedChests")]
    [Comment("Plant From Linked Chests. With Streamlined Logistics, Area Planting takes seedlings from your linked chests when your backpack runs out.")]
    public bool PlantFromLinkedChests { get; set; } = true;

    [ConfigKey("plantFromBaseStorage")]
    [Comment("Plant From Base Storage. Area Planting takes seedlings from the storage of the base you plant in when your backpack and linked chests run out.")]
    public bool PlantFromBaseStorage { get; set; } = true;

    [ConfigKey("seedlingToasts")]
    [Comment("Seedling Toasts. After Auto Replant or Area Planting uses your seedlings, a notification says which, how many, and how many you have left.")]
    public bool SeedlingToasts { get; set; } = true;
}

/// <summary>The area harvest settings: kiln config perennial-crops-server.json, used by the world's server (a dedicated server, or the game that
/// hosts) while playing. [Synced]: a joined Kiln game shows the server's values, read-only.</summary>
public sealed class HarvestSettings
{
    [Synced]
    [ConfigKey("areaHarvest")]
    [Comment("Area Harvest. Harvesting a planted crop by hand also harvests the ripe ones of the same kind around it.")]
    public bool AreaHarvest { get; set; } = true;

    [Synced]
    [ConfigKey("harvestAnyCrop")]
    [Comment("Harvest Any Crop. Area harvest takes every ripe planted crop around, whatever its kind.")]
    public bool HarvestAnyCrop { get; set; } = false;

    [Synced]
    [ConfigKey("hitPlants")]
    [Comment("Hit Plants (Experimental). Harvesting a planted Aloe, cactus, yucca, bush or bamboo with a hit also hits the ripe ones of the same kind around it.")]
    public bool HitPlants { get; set; } = true;

    [Synced]
    [ConfigKey("fellTrees")]
    [Comment("Fell Trees (Experimental). Felling a planted tree also fells the grown planted trees of the same kind around it.")]
    public bool FellTrees { get; set; } = false;

    [Synced]
    [ConfigKey("autoReplant")]
    [Comment("Auto Replant. With Crops Regrow off, a harvested planted crop is replanted in its spot with one of its seedlings, taken from the backpack of the player who harvested it. No seedling: the spot stays empty.")]
    public bool AutoReplant { get; set; } = false;

    [Synced]
    [ConfigKey("replantFromLinkedChests")]
    [Comment("Replant From Linked Chests. With Streamlined Logistics, Auto Replant takes the seedling from the linked chests when the backpack has none.")]
    public bool ReplantFromLinkedChests { get; set; } = true;

    [Synced]
    [ConfigKey("replantFromBaseStorage")]
    [Comment("Replant From Base Storage. Auto Replant takes the seedling from the storage of the crop's base when the backpack and the linked chests have none.")]
    public bool ReplantFromBaseStorage { get; set; } = true;

    [ConfigKey("debugMode")]
    [Comment("Debug Mode. Writes the seedling counts behind each Seedling Toast and Area Planting payment to kiln.log (found before, used and left, by source).")]
    public bool DebugMode { get; set; } = false;

    public const int MinConfirmSeconds = 1;
    public const int MaxConfirmSeconds = 30;
    public const int DefaultConfirmSeconds = 5;

    [Synced]
    [ConfigKey("seedlingWarning")]
    [Comment("Seedling Warning. With Auto Replant on, harvesting a planted crop by hand when you lack the seedlings to replant all it would take (area harvest included) is refused once with a warning; harvest it again within Confirm Window to go ahead.")]
    public bool SeedlingWarning { get; set; } = true;

    [Synced]
    [ConfigKey("confirmSeconds")]
    [Comment("Confirm Window (s). How long after a Seedling Warning harvesting the same crop again goes ahead.")]
    [Range(MinConfirmSeconds, MaxConfirmSeconds)]
    public int ConfirmSeconds { get; set; } = DefaultConfirmSeconds;

    [Synced]
    [ConfigKey("protectGrowingCrops")]
    [Comment("Protect Growing Crops. Other mods (Kiln Auto Loot, area harvest mods) can't harvest a planted crop before it is ripe, which would destroy it. Your own hand harvest still can.")]
    public bool ProtectGrowingCrops { get; set; } = true;

    [Synced]
    [ConfigKey("areaSizeMeters")]
    [Comment("Harvest Area Size (m). Side length of the square around the crop you harvest.")]
    [Range(HarvestRules.MinAreaMeters, HarvestRules.MaxAreaMeters, 1)]
    public double AreaSizeMeters { get; set; } = HarvestRules.DefaultAreaMeters;
}
