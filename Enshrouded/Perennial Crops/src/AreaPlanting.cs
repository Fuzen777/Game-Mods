using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Kiln;

namespace PerennialCrops;

/// <summary>Player to server: the player's Area Planting settings (sent when they change and when the game joins a server).</summary>
internal sealed record PlantingPrefsMessage(bool Enabled, byte Mode, byte GridWidth, byte GridLength, byte RowLength, byte MaxPlants, float CropSpacing,
    float TreeSpacing, bool SameSoilOnly, bool SnapToRows, bool FromLinkedChests, bool FromBaseStorage = true, bool SeedlingToasts = true,
    bool StopAtOtherTerrain = true, bool AllowCloserThanVanilla = false, uint MaxPlantsWide = 0, bool NaturalPlanting = false) : INetMessage<PlantingPrefsMessage>
{
    public static readonly PlantingPrefsMessage Defaults = From(new PlantingSettings());

    public static PlantingPrefsMessage From(PlantingSettings s) => new(s.AreaPlanting, (byte)s.PlantingMode,
        (byte)Math.Clamp(s.GridWidth, AreaPlanner.MinSide, AreaPlanner.MaxSide), (byte)Math.Clamp(s.GridLength, AreaPlanner.MinSide, AreaPlanner.MaxSide),
        (byte)Math.Clamp(s.RowLength, AreaPlanner.MinRow, AreaPlanner.MaxRow), (byte)Math.Clamp(s.MaxPlants, AreaPlanner.MinPlants, byte.MaxValue),
        (float)AreaPlanner.ClampSpacing(s.CropSpacing), (float)AreaPlanner.ClampSpacing(s.TreeSpacing), s.SameSoilOnly, s.SnapToRows, s.PlantFromLinkedChests,
        // Seedling Sources (1.6.2): Linked Chests includes Base Storage.
        s.PlantFromBaseStorage || s.PlantFromLinkedChests, s.SeedlingToasts, s.StopAtOtherTerrain, s.AllowCloserThanVanilla,
        (uint)Math.Clamp(s.MaxPlants, AreaPlanner.MinPlants, AreaPlanner.MaxPlantsLimit), s.NaturalPlanting);

    /// <summary>Max Plants: the wide value (1.5.7, up to 500), else the byte an older game sent.</summary>
    public int MaxPlantsValue => MaxPlantsWide > 0 ? (int)Math.Min(MaxPlantsWide, (uint)AreaPlanner.MaxPlantsLimit) : MaxPlants;

    /// <summary>The pattern for a seedling, with the room it needs (<paramref name="footprint"/>, 0 when not known: 1.7.2).</summary>
    public PlantingPattern PatternFor(string seedling, double footprint = 0) => new(Enum.IsDefined((PlantingMode)Mode) ? (PlantingMode)Mode : PlantingMode.Grid, GridWidth,
        GridLength, RowLength, MaxPlantsValue, AreaPlanner.ClampSpacing(AreaPlanner.IsTree(seedling) ? TreeSpacing : CropSpacing), SameSoilOnly, SnapToRows)
    {
        StopAtOtherTerrain = StopAtOtherTerrain,
        AllowCloserThanVanilla = AllowCloserThanVanilla,
        Footprint = footprint,
        NaturalPlanting = NaturalPlanting,
    };

    public void Encode(NetWriter w) => w.Bool(Enabled).Byte(Mode).Byte(GridWidth).Byte(GridLength).Byte(RowLength).Byte(MaxPlants).Single(CropSpacing)
        .Single(TreeSpacing).Bool(SameSoilOnly).Bool(SnapToRows).Bool(FromLinkedChests).Bool(FromBaseStorage).Bool(SeedlingToasts).Bool(StopAtOtherTerrain).Bool(AllowCloserThanVanilla).UInt32(MaxPlantsWide)
        .Bool(NaturalPlanting);

    // 1.4.10 added FromBaseStorage, 1.4.12 SeedlingToasts, 1.5.3 StopAtOtherTerrain, 1.5.6 AllowCloserThanVanilla, 1.5.7 MaxPlantsWide (Max Plants past a byte), 1.7.4 NaturalPlanting,
    // each last, so the channel stays v1: an older game's message ends before it (on by default; AllowCloserThanVanilla and NaturalPlanting off).
    public static PlantingPrefsMessage Decode(ref NetReader r) => new(r.Bool(), r.Byte(), r.Byte(), r.Byte(), r.Byte(), r.Byte(), r.Single(), r.Single(),
        r.Bool(), r.Bool(), r.Bool(), r.End || r.Bool(), r.End || r.Bool(), r.End || r.Bool(), !r.End && r.Bool(), r.End ? 0u : r.UInt32(), !r.End && r.Bool());
}

/// <summary>Player to server: the player pressed place with a seedling at this spot (the building cursor's target, else the crosshair). The server
/// plants around a planted crop there when the game refused the seedling for it (1.4.11). <see cref="Snapped"/>: the spot is Snap To Rows' target
/// for the building cursor, where the game refuses every seedling (Kiln reports no soil under a moved cursor), so the server plants it (1.5.2).</summary>
internal sealed record PlantAroundMessage(uint Item, double X, double Y, double Z, bool Snapped = false) : INetMessage<PlantAroundMessage>
{
    public void Encode(NetWriter w) => w.UInt32(Item).Double(X).Double(Y).Double(Z).Bool(Snapped);

    // 1.5.2 added Snapped last, so the channel stays v1: an older game's message ends before it.
    public static PlantAroundMessage Decode(ref NetReader r) => new(r.UInt32(), r.Double(), r.Double(), r.Double(), !r.End && r.Bool());
}

/// <summary>Player to server: the compass quarter the player looks at while holding a seedling (0 north, 1 east, 2 south, 3 west).</summary>
internal sealed record PlantingFacingMessage(byte Quarter) : INetMessage<PlantingFacingMessage>
{
    public void Encode(NetWriter w) => w.Byte(Quarter);

    public static PlantingFacingMessage Decode(ref NetReader r) => new(r.Byte());
}

/// <summary>
/// Area Planting: a seedling planted by hand also plants the spots around it (a grid, a row, or the connected plot of the same soil). The server
/// half runs where the world runs (a hosted world or a dedicated server): at the game's own placement of a seedling (Kiln's BuildEvent) it
/// judges the pattern's spots (ground within a metre up or down, soil, crops already there, the game's no-build checks, reach), takes one seedling
/// per spot from the player's backpack, then from Streamlined Logistics' linked chests, and spawns each crop's growth root as Auto Replant does,
/// a few dozen per step. Each player's own settings and facing come from their game over the channel (the host's own directly). The player's
/// half shows the spots on the ground while a seedling is held, and with Snap To Rows moves the game's building cursor onto the rows of the crop
/// nearby (Kiln's BuildCursor), so the seedling planted by hand lines up too. TODO: linked chests count only through Streamlined Logistics' IMC,
/// so a joined player's preview shows no yellow spots.
/// The planting step sits behind <see cref="IPlanter"/>: spawning is the one used; a planter pressing the game's own place action per spot (paced,
/// for a server without the mod) would fit the same seam.
/// </summary>
public sealed partial class PerennialCropsMod
{
    private const string PlantTag = "perennial-crops-area-plant";
    private const string PlantingChannelName = "perennial-crops:planting";
    private const int SpawnsPerStep = 25;
    // How many steps a plan may wait for the ground query's budget before it plants what it knows (60 until 1.7.2, whose slope check asks
    // two more rays per spot).
    private const int PlanSteps = 120;
    private const long ConflictCheckMilliseconds = 1_000;
    // A refused seedling press: how long to wait for the game's own planting of it, how close a crop counts as the reason, and what counts as the
    // same press seen twice.
    private const long PlantAroundDelayMilliseconds = 400;
    private const double PlantAroundRadius = 0.75;
    // The seedlings' own reach (equipment.maxHorizontalDistance), for a seedling the server plants at the snapped spot.
    private const double SeedlingReachMeters = 8.0;
    private const long RecentTriggerMilliseconds = 1_500;
    private const double RecentTriggerMeters = 2.0;
    private const long PressResendMilliseconds = 250;
    private const long GroundCacheMilliseconds = 5_000;
    private const long PlantPayWaitMilliseconds = 5_000;
    private const long PlantAskedForgetMilliseconds = 30_000;
    private const long PreviewIntervalMilliseconds = 50;
    private const long PreviewStaleMilliseconds = 600;
    private const long ChestCountIntervalMilliseconds = 2_000;
    private const long CursorRetryMilliseconds = 1_000;
    private const int PlantInfoLines = 40;
    private const float MarkSize = 0.4f;

    private ModConfig<PlantingSettings>? _planting;
    private Dictionary<string, string> _plantedBy = new Dictionary<string, string>(StringComparer.Ordinal);
    private NetChannel? _plantingChannel;
    private IPlanter? _planter;

    // Server half (tick thread, except the channel's handlers, which take the gate).
    private readonly object _plantingGate = new object();
    private readonly Dictionary<EntityId, PlantingPrefsMessage> _plantingPrefs = new Dictionary<EntityId, PlantingPrefsMessage>();
    private readonly Dictionary<EntityId, int> _plantingFacing = new Dictionary<EntityId, int>();
    private readonly List<PlantJob> _plantJobs = new List<PlantJob>();
    private readonly List<PlantRequest> _plantsToPlan = new List<PlantRequest>();
    private readonly List<(EntityId Player, uint Item, Point3 At, bool Snapped, long Due)> _plantArounds = new List<(EntityId, uint, Point3, bool, long)>();
    private readonly Dictionary<EntityId, (Point3 At, long When)> _lastTrigger = new Dictionary<EntityId, (Point3, long)>();
    // Ground answers of the last few seconds (tick thread): the ground query has a budget per step, so a big plot is read over several steps.
    private readonly Dictionary<(long, long, long), (GroundProbe Probe, long At)> _groundCache = new Dictionary<(long, long, long), (GroundProbe, long)>();
    private readonly Dictionary<string, (PlantJob Job, long At)> _plantAsked = new Dictionary<string, (PlantJob, long)>(StringComparer.Ordinal);
    private readonly Dictionary<uint, SeedlingFacts> _seedlingFacts = new Dictionary<uint, SeedlingFacts>();
    private int _plantLines;
    private bool _plantMissingLogged;
    private bool _groundReasonLogged;
    private bool _soilListIgnoredLogged;
    private bool _snappingUnknownLogged;

    // Player's half (the game's main thread; the host's preview plans on the tick thread and hands its plan over).
    private KeyBinding? _plantingToggleKey;
    private KeyBinding? _plantingModeKey;
    private KeyBinding? _autoReplantKey;
    private KeyBinding? _areaHarvestKey;
    private WorldFaceBatch? _previewFaces;
    private PreviewPlan? _shownPreview;
    private volatile PreviewPlan? _previewPlan;
    private volatile bool _previewPending;
    private long _nextPreviewAt;
    private BuildCursorSession? _snapCursor;
    private long _cursorRetryAt;
    private bool _cursorLogged;
    private bool _facesLogged;
    private volatile int _localQuarter = -1;
    private int _sentQuarter = -1;
    private PlantingPrefsMessage? _sentPrefs;
    private string? _previewSummary;
    private volatile bool _localSnapping = true;
    private long _lastPressAt;
    // Each seedling's allowed soils for the aim check (null: not known), read on the tick thread; asked once per item.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, IReadOnlyCollection<uint>?> _allowedSoils = new();
    private readonly HashSet<uint> _soilsAsked = new HashSet<uint>();
    // Each seedling's footprint for the preview and the window (main thread reads, tick thread writes); missing: not read yet.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, double> _footprints = new();
    // A conflicting grid-planting mod (1.7.2): the name of the loaded one, checked at most once a second, told once per session.
    private volatile string? _conflict;
    private long _conflictCheckedAt = -ConflictCheckMilliseconds;
    private bool _conflictLogged;
    private bool _conflictToasted;
    private readonly HashSet<EntityId> _conflictNoticed = new HashSet<EntityId>();
    private readonly Dictionary<uint, string?> _itemNames = new Dictionary<uint, string?>();
    // Linked chests' count of the held seedling for the host's preview (tick thread).
    private string? _chestCountId;
    private uint _chestCountItem;
    private long _chestCountAt;
    private int _chestCount;
    private uint _baseCountItem;
    private long _baseCountAt;
    private List<(EntityId Chest, int Count)> _baseStock = new();
    private HashSet<uint>? _chestCountLinked;

    private sealed record PreviewPlan(PlantingPlan Plan, long At, uint Item);

    /// <summary>A seedling's allowed soils (null: any) and the room it needs around it (0: not known).</summary>
    private sealed record SeedlingFacts(IReadOnlyCollection<uint>? AllowedSoil, double Footprint = 0);

    /// <summary>A seedling planted by hand, waiting for the world to answer for every spot of its pattern.</summary>
    private sealed class PlantRequest
    {
        public PlantRequest(EntityId player, ItemInfo item, string root, Point3 at, PlantingPrefsMessage prefs, double heading)
        {
            Player = player;
            Item = item;
            Root = root;
            At = at;
            Prefs = prefs;
            Heading = heading;
        }

        public EntityId Player { get; }
        public ItemInfo Item { get; }
        public string Root { get; }
        public Point3 At { get; }
        public PlantingPrefsMessage Prefs { get; }
        public double Heading { get; }
        public bool GridSnapping { get; init; } = true;
        public int Steps { get; set; }
        // The game planted the seedling in hand (false: it refused it on a crop, 1.4.11): that seedling counts as used.
        public bool HandPlanted { get; init; } = true;
        // The game refused the seedling at Snap To Rows' spot: the server plants that spot too, when it judges plantable (1.5.2).
        public bool PlantHand { get; init; }
    }

    private sealed class PlantJob
    {
        public PlantJob(EntityId player, ItemInfo item, string root, List<PlannedSpot> spots, long startedAt)
        {
            Player = player;
            Item = item;
            Root = root;
            Spots = spots;
            StartedAt = startedAt;
        }

        public EntityId Player { get; }
        public ItemInfo Item { get; }
        public string Root { get; }
        public List<PlannedSpot> Spots { get; }
        public long StartedAt { get; }
        public Task<ItemsResult>? BagTake { get; set; }
        public int BagCount { get; set; }
        public int ChestAsked { get; set; }
        public int Paid { get; set; }
        public int Spawned { get; set; }
        public int Failed { get; set; }
        public int FromChests { get; set; }
        public bool PaymentDone { get; set; }
        // Base storage: where the seedling was planted, whether to look there, and the takes from its containers.
        public WorldPosition At { get; init; }
        public bool UseBase { get; init; }
        public bool BaseTried { get; set; }
        public List<(Task<ItemsResult> Take, int Count)> BaseTakes { get; } = new List<(Task<ItemsResult>, int)>();
        public int FromBase { get; set; }
        public bool HandPlanted { get; init; } = true;
        public bool Finished { get; set; }
    }

    /// <summary>Plants one spot. The server's spawn is the one used; another (pressing the game's place action) would fit here.</summary>
    private interface IPlanter
    {
        /// <summary>Null when planted, else why not.</summary>
        string? Plant(string root, Point3 spot, float yawDegrees);
    }

    /// <summary>Spawns the crop's growth root at the spot, as Auto Replant does: the game grows it from its first stage, and it is saved.</summary>
    private sealed class SpawnPlanter : IPlanter
    {
        public string? Plant(string root, Point3 spot, float yawDegrees) =>
            SpawnRoot(root, new WorldPosition(spot.X, spot.Y, spot.Z), yawDegrees, PlantTag);
    }

    /// <summary>Spawns a crop's growth root; null when it is there, else why not.</summary>
    private static string? SpawnRoot(string root, WorldPosition position, float yawDegrees, string tag)
    {
        try
        {
            SpawnResult made = Spawn.TryEntity(root, position, yawDegrees, new SpawnOptions { Tag = tag });
            return made.Ok ? null : made.Reason ?? "refused";
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            return error.Message;
        }
    }

    private void StartAreaPlanting(Dictionary<string, string>? plantedBy)
    {
        _plantedBy = new Dictionary<string, string>(plantedBy ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        _planter = new SpawnPlanter();
        try
        {
            // Not required: a player without the mod joins as before and plants as in the game.
            _plantingChannel = Network.Channel(PlantingChannelName, "1", required: false)
                .Register<PlantingPrefsMessage>(OnPlantingPrefs, NetDirection.ToServer)
                .Register<PlantingFacingMessage>(OnPlantingFacing, NetDirection.ToServer)
                .Register<PlantAroundMessage>(OnPlantAroundMessage, NetDirection.ToServer)
                // 1.6.5, registered last so the ids before it stay the same.
                .Register<SkipReplantMessage>(OnSkipReplantMessage, NetDirection.ToServer);
            Network.ServerReady += OnPlantingServerReady;
        }
        catch (Exception error) when (error is KilnUnavailableException or InvalidOperationException)
        {
            Log.Warn($"no channel {PlantingChannelName}: {error.Message}; Area Planting follows only the host's own settings");
        }
        if (Client.Available && Client.IsClient)
        {
            Client.Tick += OnPlantingClientTick;
            if (Ui.Available)
            {
                _plantingToggleKey = KeyBindings.Register("perennial-crops.area-planting", "none", ToggleAreaPlanting, "Toggle Area Planting", Context.Info.Name);
                _plantingModeKey = KeyBindings.Register("perennial-crops.planting-mode", "none", NextPlantingMode, "Next Planting Mode", Context.Info.Name);
                _autoReplantKey = KeyBindings.Register("perennial-crops.auto-replant", "none", ToggleAutoReplant, "Toggle Auto Replant", Context.Info.Name);
                _areaHarvestKey = KeyBindings.Register("perennial-crops.area-harvest", "none", ToggleAreaHarvest, "Toggle Area Harvest", Context.Info.Name);
            }
        }
        Log.Info($"area planting: {_plantedBy.Count} seedling items plant a growth root");
    }

    private void StopAreaPlanting()
    {
        if (Client.Available && Client.IsClient)
        {
            Client.Tick -= OnPlantingClientTick;
        }
        try
        {
            Network.ServerReady -= OnPlantingServerReady;
        }
        catch (Exception error) when (error is KilnUnavailableException or InvalidOperationException)
        {
            // The channel never came up.
        }
        _plantingToggleKey?.Dispose();
        _plantingToggleKey = null;
        _plantingModeKey?.Dispose();
        _plantingModeKey = null;
        _autoReplantKey?.Dispose();
        _autoReplantKey = null;
        _areaHarvestKey?.Dispose();
        _areaHarvestKey = null;
        EndSnapCursor();
        _previewFaces?.Dispose();
        _previewFaces = null;
        _plantJobs.Clear();
        _plantAsked.Clear();
    }

    private void ForgetAreaPlanting()
    {
        _plantJobs.Clear();
        _plantsToPlan.Clear();
        _plantArounds.Clear();
        _lastTrigger.Clear();
        _seedlingToasts.Clear();
        _groundCache.Clear();
        _conflictNoticed.Clear();
        _plantAsked.Clear();
        _plantLines = 0;
        _chestCountId = null;
        _chestCountLinked = null;
        lock (_plantingGate)
        {
            _plantingFacing.Clear();
        }
    }

    // ---- server half ---------------------------------------------------------------------------------------------------------

    /// <summary>True where the world runs: a dedicated server, or a game hosting its world (single player too).</summary>
    private static bool WorldHere => !Client.Available || !Client.IsClient || Client.IsHosting;

    private static bool IsLocalPlayer(EntityId player) => Client.Available && Client.IsClient && Client.IsHosting && !player.IsNone && player == Client.LocalPlayer;

    private void OnPlantingPrefs(PlantingPrefsMessage prefs, NetContext ctx)
    {
        if (ctx.Player.IsNone)
        {
            return;
        }
        lock (_plantingGate)
        {
            _plantingPrefs[ctx.Player] = prefs;
        }
        Log.Info($"area planting settings of {ctx.Sender.Name}: {(prefs.Enabled ? "on" : "off")}, {(PlantingMode)prefs.Mode}");
    }

    private void OnPlantingFacing(PlantingFacingMessage facing, NetContext ctx)
    {
        if (!ctx.Player.IsNone)
        {
            lock (_plantingGate)
            {
                _plantingFacing[ctx.Player] = facing.Quarter & 3;
            }
        }
    }

    private PlantingPrefsMessage PlantingPrefsOf(EntityId player)
    {
        if (IsLocalPlayer(player) && _planting?.Value is PlantingSettings own)
        {
            return PlantingPrefsMessage.From(own);
        }
        lock (_plantingGate)
        {
            return _plantingPrefs.TryGetValue(player, out PlantingPrefsMessage? prefs) ? prefs : PlantingPrefsMessage.Defaults;
        }
    }

    /// <summary>The compass heading the player plants toward: their game's quarter, else their character's facing.</summary>
    private double HeadingOf(EntityId player)
    {
        int quarter = -1;
        if (IsLocalPlayer(player))
        {
            quarter = _localQuarter;
        }
        else
        {
            lock (_plantingGate)
            {
                quarter = _plantingFacing.TryGetValue(player, out int q) ? q : -1;
            }
        }
        if (quarter >= 0)
        {
            return quarter * 90.0;
        }
        return Spawn.Inspect(player)?.YawDegrees ?? 0.0;
    }

    /// <summary>Whether the player has the game's own snapping on (its Use Snapping toggle, the player state InVoxelGridSnappingMode). On when
    /// Kiln can't tell, as before 1.4.9. Any player on the server; on a joined game only its own player.</summary>
    private bool GameSnapping(EntityId player)
    {
        bool? on = null;
        try
        {
            on = PlayerStates.Available ? PlayerStates.Check(player, PlayerStateId.InVoxelGridSnappingMode) : null;
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            on = null;
        }
        if (on == null && !_snappingUnknownLogged)
        {
            _snappingUnknownLogged = true;
            Log.Info("area planting: Kiln can't read whether the game's snapping is on here; spots stay on the voxel grid");
        }
        return on ?? true;
    }

    private bool PlantingReady()
    {
        var missing = new List<string>();
        if (!Capabilities.Is("queries.ground"))
        {
            missing.Add("queries.ground (ground heights)");
        }
        if (!Capabilities.Is(CropsCapability))
        {
            missing.Add(CropsCapability + " (crops already planted)");
        }
        if (!Capabilities.Is("kiln.spawn"))
        {
            missing.Add("kiln.spawn (planting)");
        }
        if (!Items.Available)
        {
            missing.Add("kiln.items (seedlings)");
        }
        if (missing.Count == 0)
        {
            return true;
        }
        if (!_plantMissingLogged)
        {
            _plantMissingLogged = true;
            Log.Warn($"area planting can't run here: {string.Join(", ", missing)} not available");
        }
        return false;
    }

    /// <summary>The soils the seedling takes, from the game's item data (tick thread); null when unreadable.</summary>
    private SeedlingFacts FactsOf(ItemInfo item) => FactsOf(item.Id.Value, item.Name);

    /// <summary>The soils the seedling takes, by item id: a joined game has no world items, only the game's data (tick thread).</summary>
    private SeedlingFacts FactsOf(uint itemId, string? name)
    {
        if (_seedlingFacts.TryGetValue(itemId, out SeedlingFacts? known))
        {
            return known;
        }
        List<uint>? soil = null;
        List<ColliderReach> colliders = new List<ColliderReach>();
        string footprintFrom = "no placement colliders";
        double footprint = 0;
        try
        {
            if (Content.GameDataAvailable && Content.ItemData.Get(itemId) is GameDataEntry data)
            {
                if (data.GetJson("equipment.cursorConfig.allowedVoxels") is JsonNode node && (node["value"] ?? node) is JsonArray array)
                {
                    soil = array.Select(v => v?["soilMaterialId"]?.GetValue<double>()).Where(v => v != null).Select(v => (uint)v!.Value).ToList();
                }
                // The room the seedling needs (1.7.2): its placement blocker's reach.
                colliders = PlantingFootprint.Read(data.GetJson("equipment.placementColliders"));
                footprint = PlantingFootprint.Of(colliders);
                footprintFrom = colliders.Count == 0 ? "no placement colliders"
                    : colliders.Any(c => c.Blocker) ? $"placement blocker reach {colliders.Where(c => c.Blocker).Max(c => c.Reach):0.##} m"
                    : $"no placement blocker among {colliders.Count} colliders{(colliders.Any(c => !c.FlagsKnown) ? ", flags not read" : "")}, largest reach {colliders.Max(c => c.Reach):0.##} m";
            }
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException
                                       || error is KeyNotFoundException || error is FormatException)
        {
            Log.Debug($"area planting: {name ?? itemId.ToString(CultureInfo.InvariantCulture)}'s placement data not read ({error.Message}); any soil");
        }
        if (colliders.Count == 0 && name != null && Build.PlacementAvailable)
        {
            // No colliders read: the game's placement box, where Kiln can check a placement (the world's side).
            try
            {
                PlacementCheck check = Build.CheckPlacement(name, new WorldPosition(0, 0, 0), Quaternion.Identity);
                footprint = PlantingFootprint.OfBounds(check.BoundsMin.X, check.BoundsMin.Z, check.BoundsMax.X, check.BoundsMax.Z);
                footprintFrom = $"no placement colliders, placement box {footprint:0.##} m";
            }
            catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException
                                           || error is BuildException)
            {
                footprintFrom = $"no placement colliders, no placement box ({error.Message})";
            }
        }
        var facts = new SeedlingFacts(soil is { Count: > 0 } ? soil : null, footprint);
        _seedlingFacts[itemId] = facts;
        _footprints[itemId] = footprint;
        Log.Info($"area planting: {name ?? itemId.ToString(CultureInfo.InvariantCulture)}: {(facts.AllowedSoil == null ? "soil not known" : facts.AllowedSoil.Count + " soils")}, " +
                 $"needs {(footprint > 0 ? footprint.ToString("0.##", CultureInfo.InvariantCulture) + " m" : "no more than the game's clearance")} ({footprintFrom})");
        return facts;
    }

    /// <summary>Plans the pattern around a seedling planted or aimed at in the world here (tick thread).</summary>
    private PlantingPlan PlanHere(ItemInfo item, Point3 at, PlantingPrefsMessage prefs, double heading, int? available, bool gridSnapping)
    {
        SeedlingFacts facts = FactsOf(item);
        var world = new ServerPlantingWorld(this, item.Name);
        IReadOnlyCollection<uint>? soil = facts.AllowedSoil;
        if (soil != null)
        {
            Point3 hand = AreaPlanner.VoxelCentre(at);
            GroundProbe probe = world.Ground(hand.X, hand.Z, at.Y + AreaPlanner.GroundAbove, AreaPlanner.GroundDepth);
            if (probe.Hit is GroundHit ground && !soil.Contains(ground.Material))
            {
                // The game planted (or would plant) on this voxel, so the list is not in the ground query's numbers: Same Soil Only still works.
                if (!_soilListIgnoredLogged)
                {
                    _soilListIgnoredLogged = true;
                    Log.Info($"area planting: {item.Name} stands on material {ground.Material}, not in its allowed soils: the soil list is not used");
                }
                soil = null;
            }
        }
        var context = new PlantingContext(heading, null, soil, available) { GridSnapping = gridSnapping };
        return AreaPlanner.Plan(at, prefs.PatternFor(item.Name, facts.Footprint), context, world);
    }

    /// <summary>The game placed a prop: a seedling planted by a player plants the spots around it. A seedling the game refused (its spot is
    /// taken) waits a moment for the crop under it to be found (<see cref="QueuePlantAround"/>).</summary>
    [Subscribe]
    private void OnBuildForPlanting(BuildEvent e)
    {
        if (e.Kind != BuildKind.PlaceProp || e.Player.IsNone || _plantedBy.Count == 0 || _planter == null || !Lifecycle.IsServerRunning)
        {
            return;
        }
        var at = new Point3(e.Position.X, e.Position.Y, e.Position.Z);
        if (e.Outcome == BuildOutcome.RefusedByGame)
        {
            QueuePlantAround(e.Player, e.ItemId, at);
            return;
        }
        if (e.Outcome != BuildOutcome.Done || !CanPlantAround(e.Player, e.ItemId, out ItemInfo? item, out string? root, out PlantingPrefsMessage? prefs))
        {
            return;
        }
        StartPlantRequest(e.Player, item, root, at, prefs);
    }

    /// <summary>Whether a seedling of this item planted by this player sets off Area Planting now (its settings, the services, no job running).</summary>
    private bool CanPlantAround(EntityId player, uint itemId, [NotNullWhen(true)] out ItemInfo? item, [NotNullWhen(true)] out string? root,
        [NotNullWhen(true)] out PlantingPrefsMessage? prefs)
    {
        root = null;
        prefs = null;
        item = Items.Available ? Items.Get(new ItemId(itemId)) : null;
        if (item?.Name == null || !_plantedBy.TryGetValue(item.Name, out root))
        {
            return false;
        }
        prefs = PlantingPrefsOf(player);
        if (!prefs.Enabled || !PlantingReady())
        {
            return false;
        }
        if (PlantingConflict() is string other)
        {
            // Another grid-planting mod places its seedlings through the game too (1.7.2): planting around them would double every spot.
            NoticeConflict(player, other);
            return false;
        }
        // Still planting the last one: a seedling planted meanwhile stays alone.
        return !_plantJobs.Any(job => job.Player == player && !job.Finished) && !_plantsToPlan.Any(p => p.Player == player);
    }

    private void StartPlantRequest(EntityId player, ItemInfo item, string root, Point3 at, PlantingPrefsMessage prefs, bool handPlanted = true,
        bool plantHand = false)
    {
        _lastTrigger[player] = (at, Environment.TickCount64);
        var request = new PlantRequest(player, item, root, at, prefs, HeadingOf(player))
        {
            GridSnapping = GameSnapping(player),
            HandPlanted = handPlanted,
            PlantHand = plantHand,
        };
        if (!TryPlan(request))
        {
            _plantsToPlan.Add(request);
        }
    }

    /// <summary>A place press with a seedling on a spot the game refused, from the game's own refusal or the player's game (it sends every
    /// seedling press, <see cref="PlantAroundMessage"/>): handled after <see cref="PlantAroundDelayMilliseconds"/>, so that a seedling the game
    /// did plant (its BuildEvent) is seen first.</summary>
    private void QueuePlantAround(EntityId player, uint item, Point3 at, bool snapped = false)
    {
        if (_plantArounds.Count < 64)
        {
            _plantArounds.Add((player, item, at, snapped, Environment.TickCount64 + PlantAroundDelayMilliseconds));
        }
    }

    /// <summary>A refused press: when a planted crop stands where the player aimed, the pattern is planted around that crop (it stays as it is).
    /// At Snap To Rows' spot without a crop, the server plants the seedling there itself, then the pattern: the game refuses every seedling placed
    /// through the moved building cursor, since Kiln reports no soil under it ("Terrain material unsuited", 1.5.2).</summary>
    private void PlantAround(EntityId player, uint itemId, Point3 at, bool snapped)
    {
        long now = Environment.TickCount64;
        if (_lastTrigger.TryGetValue(player, out (Point3 At, long When) last) && now - last.When < RecentTriggerMilliseconds
            && last.At.HorizontalDistance(at) < RecentTriggerMeters)
        {
            // The game planted it (or a refusal and the press both came): already handled.
            return;
        }
        if (!CanPlantAround(player, itemId, out ItemInfo? item, out string? root, out PlantingPrefsMessage? prefs))
        {
            return;
        }
        Point3? crop = null;
        try
        {
            foreach (CropResult found in Crops.All(new WorldPosition(at.X, at.Y, at.Z), PlantAroundRadius))
            {
                if (Spawn.Inspect(found.Crop) is EntityInfo info && Math.Abs(info.Position.Y - at.Y) <= AreaPlanner.HeightLimit * 2)
                {
                    crop = new Point3(info.Position.X, info.Position.Y, info.Position.Z);
                    break;
                }
            }
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            Log.Debug($"area planting: crops near a refused seedling not read: {error.Message}");
        }
        if (crop is not Point3 centre)
        {
            if (snapped && PlayerNear(player, at, prefs.PatternFor(item.Name).Spacing))
            {
                PlantLine($"player {player.Value}: {item.Name} refused at the snapped spot {at.X:0.##}, {at.Y:0.##}, {at.Z:0.##}: planting it and around it");
                StartPlantRequest(player, item, root, at, prefs, handPlanted: false, plantHand: true);
            }
            // Else refused for another reason (not soil, no room for another prop): nothing to plant around.
            return;
        }
        // Around the spot aimed at, as the preview showed it (the crop there only tells why the game refused it): centred on the crop, a press
        // half a metre from it planted a pattern the preview never showed (1.5.5). Closer than vanilla allowed: the server plants the refused
        // seedling itself too, unless the spot is taken by our own (looser) rule (1.5.6).
        bool closer = prefs.AllowCloserThanVanilla;
        PlantLine($"player {player.Value}: {item.Name} refused next to a planted crop at {centre.X:0.##}, {centre.Y:0.##}, {centre.Z:0.##}: planting around {at.X:0.##}, {at.Z:0.##}" +
                  (closer ? ", the seedling too where the spot is free (Allow Closer Than Vanilla)" : ""));
        StartPlantRequest(player, item, root, at, prefs, handPlanted: false, plantHand: closer && PlayerNear(player, at, prefs.PatternFor(item.Name).Spacing));
    }

    private void OnPlantAroundMessage(PlantAroundMessage message, NetContext ctx)
    {
        if (!ctx.Player.IsNone && double.IsFinite(message.X) && double.IsFinite(message.Y) && double.IsFinite(message.Z))
        {
            QueuePlantAround(ctx.Player, message.Item, new Point3(message.X, message.Y, message.Z), message.Snapped);
        }
    }

    /// <summary>Whether the player stands within the game's building reach of a spot the server plants for them (the snapped cursor moved it by
    /// up to about a spacing from where they aimed). True when the player's position can't be read.</summary>
    private static bool PlayerNear(EntityId player, Point3 spot, double spacing)
    {
        if (Spawn.Inspect(player) is not EntityInfo info)
        {
            return true;
        }
        return new Point3(info.Position.X, info.Position.Y, info.Position.Z).HorizontalDistance(spot) <= SeedlingReachMeters + spacing;
    }

    /// <summary>Plans a request and starts its job; false when the world couldn't answer for every spot yet (asked again next step, the answers
    /// so far kept), until <see cref="PlanSteps"/> steps have passed.</summary>
    private bool TryPlan(PlantRequest request)
    {
        PlantingPlan plan;
        try
        {
            plan = PlanHere(request.Item, request.At, request.Prefs, request.Heading, null, request.GridSnapping);
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            Log.Warn($"area planting around {request.Item.Name} failed: {error.Message}");
            return true;
        }
        if (plan.Pending && ++request.Steps < PlanSteps)
        {
            return false;
        }
        StartPlantJob(request, plan);
        return true;
    }

    private void StartPlantJob(PlantRequest request, PlantingPlan plan)
    {
        EntityId player = request.Player;
        ItemInfo item = request.Item;
        List<PlannedSpot> spots = plan.ToPlant.ToList();
        if (request.PlantHand)
        {
            if (plan.HandOccupied)
            {
                // A crop stands on it: the pattern goes around it, as for a press on a crop.
                PlantLine($"player {player.Value}: the refused spot for {item.Name} is taken by a crop: planting around it");
            }
            else if (plan.HandState != SpotState.Plant)
            {
                PlantLine($"player {player.Value}: the refused spot for {item.Name} is {plan.HandState}: nothing planted");
                return;
            }
            else
            {
                // The seedling the game refused, planted and paid like the others (the first, nearest).
                spots.Insert(0, new PlannedSpot(plan.Hand, SpotState.Plant));
            }
        }
        PlantLine($"player {player.Value} planted {item.Name} at {request.At.X:0.##}, {request.At.Y:0.##}, {request.At.Z:0.##}: {(PlantingMode)request.Prefs.Mode}, " +
                  $"{spots.Count} spots to plant after {request.Steps + 1} step(s), game snapping {(request.GridSnapping ? "on" : "off")} ({Summary(plan)}; soils {Soils(plan)})");
        if (spots.Count == 0)
        {
            return;
        }
        var job = new PlantJob(player, item, request.Root, spots, Environment.TickCount64)
        {
            At = new WorldPosition(request.At.X, request.At.Y, request.At.Z),
            UseBase = request.Prefs.FromBaseStorage,
            HandPlanted = request.HandPlanted,
        };
        int have = Items.Read(player)?.Count(item.Id) ?? 0;
        int baseBefore = request.Prefs.FromBaseStorage && _harvest?.Value.DebugMode == true ? Total(BaseStockAt(player, job.At, item.Id)) : 0;
        if (_harvest?.Value.DebugMode == true)
        PlantLine($"player {player.Value}: {spots.Count} {item.Name} to pay; found before: {have} in the backpack (the planted one already taken), " +
                  $"{baseBefore} in base storage{(request.Prefs.FromBaseStorage ? "" : " (off)")}, linked chests asked when the backpack runs out");
        int fromBag = Math.Min(spots.Count, have);
        if (fromBag > 0)
        {
            try
            {
                job.BagTake = Items.Take(player, item.Id, fromBag);
                job.BagCount = fromBag;
            }
            catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
            {
                Log.Warn($"area planting: the seedlings could not be taken ({error.Message})");
            }
        }
        int rest = spots.Count - job.BagCount;
        if (rest > 0 && request.Prefs.FromLinkedChests)
        {
            for (int i = 0; i < rest; i++)
            {
                string id = Guid.NewGuid().ToString("N");
                if (!Mods.Send(LogisticsId, TakeItemMethod, string.Create(CultureInfo.InvariantCulture, $"{id};{item.Id.Value};1;{player.Value}")))
                {
                    break;
                }
                _plantAsked[id] = (job, job.StartedAt);
                job.ChestAsked++;
            }
        }
        _plantJobs.Add(job);
    }

    private static string Summary(PlantingPlan plan) =>
        string.Join(", ", plan.Spots.GroupBy(s => s.State).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key}")) + (plan.Snapped ? ", snapped" : "");

    private static string Soils(PlantingPlan plan) =>
        plan.Soils.Count == 0 ? "none read" : string.Join(", ", plan.Soils.OrderByDescending(s => s.Value).Select(s => $"{s.Key} x{s.Value}"));

    /// <summary>Streamlined Logistics' answer to one seedling asked for a plant job.</summary>
    private void AreaTakeAnswered(string id, bool taken)
    {
        if (!_plantAsked.Remove(id, out (PlantJob Job, long At) asked))
        {
            return;
        }
        PlantJob job = asked.Job;
        job.ChestAsked = Math.Max(0, job.ChestAsked - 1);
        if (!taken)
        {
            return;
        }
        if (job.Finished || job.PaymentDone)
        {
            // Too late for that job: the seedling goes back to the player.
            GiveSeedlings(job.Player, job.Item, 1);
            return;
        }
        job.Paid++;
        job.FromChests++;
    }

    /// <summary>Streamlined Logistics' count of the held seedling in the linked chests, for the host's preview.</summary>
    private void AreaCountAnswered(string id, string counts, string? chests)
    {
        if (id != _chestCountId)
        {
            return;
        }
        _chestCountId = null;
        _chestCountLinked = SeedlingCount.ParseIds(chests);
        _chestCount = int.TryParse(counts.Split(',')[0], NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;
    }

    /// <summary>Each step: follows each plant job's payment, then spawns the paid spots, nearest first.</summary>
    private void StepAreaPlanting()
    {
        if (_groundCache.Count > 4096)
        {
            long old = Environment.TickCount64 - GroundCacheMilliseconds;
            foreach ((long, long, long) key in _groundCache.Where(entry => entry.Value.At < old).Select(entry => entry.Key).ToList())
            {
                _groundCache.Remove(key);
            }
        }
        StepSeedlingToasts();
        if (_plantArounds.Count > 0)
        {
            long due = Environment.TickCount64;
            foreach ((EntityId Player, uint Item, Point3 At, bool Snapped, long Due) press in _plantArounds.Where(p => p.Due <= due).ToList())
            {
                _plantArounds.Remove(press);
                PlantAround(press.Player, press.Item, press.At, press.Snapped);
            }
        }
        foreach (PlantRequest request in _plantsToPlan.ToList())
        {
            if (TryPlan(request))
            {
                _plantsToPlan.Remove(request);
            }
        }
        if (_plantJobs.Count == 0)
        {
            return;
        }
        long now = Environment.TickCount64;
        int spawned = 0;
        foreach (PlantJob job in _plantJobs.ToList())
        {
            if (job.BagTake is Task<ItemsResult> take && take.IsCompleted)
            {
                job.BagTake = null;
                if (take.IsCompletedSuccessfully && take.Result.Ok)
                {
                    job.Paid += job.BagCount;
                }
                else
                {
                    PlantLine($"the {job.BagCount} {job.Item.Name} from player {job.Player.Value}'s backpack could not be taken: " +
                              (take.IsCompletedSuccessfully ? take.Result.Reason : take.Exception?.GetBaseException().Message), warn: true);
                }
            }
            foreach ((Task<ItemsResult> Take, int Count) baseTake in job.BaseTakes.Where(t => t.Take.IsCompleted).ToList())
            {
                job.BaseTakes.Remove(baseTake);
                if (baseTake.Take.IsCompletedSuccessfully && baseTake.Take.Result.Ok)
                {
                    job.Paid += baseTake.Count;
                    job.FromBase += baseTake.Count;
                }
            }
            if (!job.PaymentDone && job.BagTake == null && (job.ChestAsked == 0 || now - job.StartedAt > PlantPayWaitMilliseconds))
            {
                // Backpack and linked chests done: the rest from the storage of the base the seedling was planted in (Plant From Base Storage).
                if (job.UseBase && !job.BaseTried && job.Paid < job.Spots.Count)
                {
                    job.BaseTried = true;
                    job.BaseTakes.AddRange(TakeFromBase(BaseStockAt(job.Player, job.At, job.Item.Id), job.Item.Id, job.Spots.Count - job.Paid));
                }
                if (job.BaseTakes.Count == 0)
                {
                    job.PaymentDone = true;
                }
            }
            while (job.Spawned < Math.Min(job.Paid, job.Spots.Count) && spawned < SpawnsPerStep)
            {
                PlannedSpot spot = job.Spots[job.Spawned++];
                spawned++;
                string? why = _planter!.Plant(job.Root, spot.Position, (float)(Random.Shared.NextDouble() * 360.0));
                if (why != null)
                {
                    job.Failed++;
                    GiveSeedlings(job.Player, job.Item, 1);
                    PlantLine($"{job.Root} not planted at {spot.Position.X:0.##}, {spot.Position.Y:0.##}, {spot.Position.Z:0.##} ({why}); seedling given back", warn: true);
                }
            }
            if (job.PaymentDone && job.Spawned >= Math.Min(job.Paid, job.Spots.Count))
            {
                Finish(job);
            }
        }
        if (_plantAsked.Count > 0)
        {
            foreach (string id in _plantAsked.Where(entry => now - entry.Value.At > PlantAskedForgetMilliseconds).Select(entry => entry.Key).ToList())
            {
                _plantAsked.Remove(id);
            }
        }
    }

    private void Finish(PlantJob job)
    {
        job.Finished = true;
        _plantJobs.Remove(job);
        if (job.Paid > job.Spots.Count)
        {
            // More came from the chests than spots left (should not happen): the rest goes back.
            GiveSeedlings(job.Player, job.Item, job.Paid - job.Spots.Count);
        }
        int planted = job.Spawned - job.Failed;
        int fromBag = Math.Max(0, job.Paid - job.FromChests - job.FromBase);
        RecordSeedlingUse(job.Player, job.Item, job.At, fromBag - job.Failed, job.FromChests, job.FromBase, job.HandPlanted ? 1 : 0);
        PlantLine($"player {job.Player.Value}: planted {planted} of {job.Spots.Count} {job.Root} ({job.Paid - job.FromChests - job.FromBase} from the backpack, {job.FromChests} from linked chests, {job.FromBase} from base storage)");
        if (job.Paid < job.Spots.Count)
        {
            string text = $"Out Of Seedlings: {planted} Of {job.Spots.Count} Planted";
            try
            {
                NoticeResult shown = Notices.Show(job.Player, text, ToastKind.Warning, 4);
                if (!shown.Ok)
                {
                    Log.Debug($"area planting notice for player {job.Player.Value} not shown: {shown.Reason}");
                }
            }
            catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
            {
                Log.Debug($"area planting notice not shown: {error.Message}");
            }
        }
    }

    private void GiveSeedlings(EntityId player, ItemInfo item, int count)
    {
        if (count <= 0)
        {
            return;
        }
        try
        {
            _ = Items.Give(player, item.Id, count);
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            Log.Warn($"area planting: could not give {count} {item.Name} back to player {player.Value}: {error.Message}");
        }
    }

    private void PlantLine(string line, bool warn = false)
    {
        if (warn)
        {
            Log.Warn("area planting: " + line);
        }
        else if (_plantLines++ < PlantInfoLines)
        {
            Log.Info("area planting: " + line);
        }
        else
        {
            Log.Debug("area planting: " + line);
        }
    }

    /// <summary>The name of a loaded mod that plants grid patterns through the game's own placement (<see cref="PlantingConflicts"/>), or null;
    /// read from Kiln at most once a second, logged once.</summary>
    private string? PlantingConflict()
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _conflictCheckedAt) >= ConflictCheckMilliseconds)
        {
            Interlocked.Exchange(ref _conflictCheckedAt, now);
            string? found = null;
            try
            {
                found = PlantingConflicts.Find(id => Mods.Get(id) is { State: ModState.Loaded } entry ? entry.Name ?? "" : null);
            }
            catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException)
            {
                found = null;
            }
            _conflict = found;
            if (found != null && !_conflictLogged)
            {
                _conflictLogged = true;
                Log.Info($"area planting off: {found} is loaded and plants its own patterns through the game's placement, which would set off Area Planting at every spot it plants");
            }
        }
        return _conflict;
    }

    /// <summary>Tells a joined player once a session that the server's Area Planting is off for a conflicting mod (the host's own game shows its
    /// toast itself).</summary>
    private void NoticeConflict(EntityId player, string mod)
    {
        if (IsLocalPlayer(player) || !_conflictNoticed.Add(player))
        {
            return;
        }
        try
        {
            Notices.Show(player, PlantingConflicts.Label(mod), ToastKind.Warning, 4);
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            Log.Debug($"area planting conflict notice not shown: {error.Message}");
        }
    }

    private void GroundUnknown(string? reason)
    {
        if (!_groundReasonLogged)
        {
            _groundReasonLogged = true;
            Log.Info($"area planting: a ground query couldn't answer ({reason}); the plan waits for it over the next steps");
        }
    }

    /// <summary>The world as the server sees it (tick thread): Kiln's ground query, Kiln's crops and the game's own placement check.</summary>
    private sealed class ServerPlantingWorld : IPlantingWorld
    {
        private readonly PerennialCropsMod _mod;
        private readonly string _item;

        public ServerPlantingWorld(PerennialCropsMod mod, string item)
        {
            _mod = mod;
            _item = item;
        }

        public bool Knows => true;

        public GroundProbe Ground(double x, double z, double fromY, double depth)
        {
            long now = Environment.TickCount64;
            var key = ((long)Math.Round(x * 8), (long)Math.Round(z * 8), (long)Math.Round(fromY * 8));
            if (_mod._groundCache.TryGetValue(key, out (GroundProbe Probe, long At) cached) && now - cached.At < GroundCacheMilliseconds)
            {
                return cached.Probe;
            }
            GroundProbe probe;
            try
            {
                VoxelRayResult result = Queries.GroundBelow(new WorldPosition(x, fromY, z), depth);
                if (!result.Ok)
                {
                    // BudgetExceeded (this step's rays are used up), NotLoaded: asked again next step.
                    _mod.GroundUnknown(result.Reason);
                    return GroundProbe.Unknown;
                }
                probe = GroundProbe.Of(result.Hit is VoxelRayHit hit ? new GroundHit(hit.Position.Y, hit.Material) : null);
            }
            catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
            {
                _mod.GroundUnknown(error.Message);
                return GroundProbe.Unknown;
            }
            _mod._groundCache[key] = (probe, now);
            return probe;
        }

        public IReadOnlyList<Point3> CropsNear(Point3 center, double radius)
        {
            var crops = new List<Point3>();
            foreach (CropResult crop in Crops.All(new WorldPosition(center.X, center.Y, center.Z), radius))
            {
                if (Spawn.Inspect(crop.Crop) is EntityInfo root)
                {
                    crops.Add(new Point3(root.Position.X, root.Position.Y, root.Position.Z));
                }
            }
            return crops;
        }

        public bool Refused(Point3 spot)
        {
            if (!Build.PlacementAvailable)
            {
                return false;
            }
            try
            {
                return !Build.CheckPlacement(_item, new WorldPosition(spot.X, spot.Y, spot.Z), Quaternion.Identity).Ok;
            }
            catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException
                                           || error is BuildException)
            {
                return false;
            }
        }
    }

    // ---- player's half -------------------------------------------------------------------------------------------------------

    private void OnPlantingServerReady(NetPeer server)
    {
        _sentPrefs = null;
        _sentQuarter = -1;
    }

    private bool ServerPlants => _plantingChannel != null && Network.ServerHasKiln && Network.Server?.HasChannel(PlantingChannelName) == true;

    private void ToggleAreaPlanting()
    {
        if (_planting?.Value is not PlantingSettings settings)
        {
            return;
        }
        bool on = !settings.AreaPlanting;
        Change(_planting, "areaPlanting", on);
        Hud.Toast(on ? "Area Planting On" : "Area Planting Off", ToastKind.Info, 2);
    }

    private void NextPlantingMode()
    {
        if (_planting?.Value is not PlantingSettings settings)
        {
            return;
        }
        PlantingMode next = (PlantingMode)(((int)settings.PlantingMode + 1) % 3);
        Change(_planting, "plantingMode", next);
        Hud.Toast($"Planting Mode: {ModeLabel(next)}", ToastKind.Info, 2);
    }

    /// <summary>Toggle Auto Replant (1.6.4): Mode Replant &lt;-&gt; Off. Never from or to Regrow, which the key isn't about.</summary>
    private void ToggleAutoReplant()
    {
        if (_crops?.Value is not CropSettings settings)
        {
            return;
        }
        if (_crops.IsFromServer("mode"))
        {
            Hud.Toast("Auto Replant: Set By The Server", ToastKind.Info, 2);
            return;
        }
        if (settings.Mode == CropMode.Regrow)
        {
            Hud.Toast("Auto Replant: Mode Is Regrow", ToastKind.Info, 2);
            return;
        }
        CropMode next = settings.Mode == CropMode.Replant ? CropMode.Off : CropMode.Replant;
        Change(_crops, "mode", next);
        // A crop plan from before 1.7.1 that started in Regrow: crops stay perennial until a restart.
        string restart = !_modeLive && _bootCrops?.Mode == CropMode.Regrow ? " (After A Restart)" : "";
        Hud.Toast($"Auto Replant: {(next == CropMode.Replant ? "Replant" : "Off")}{restart}", ToastKind.Info, 2);
    }

    /// <summary>Toggle Area Harvest (1.6.4): on &lt;-&gt; off, keeping Same Kind or Any Crop.</summary>
    private void ToggleAreaHarvest()
    {
        if (_harvest?.Value is not HarvestSettings settings)
        {
            return;
        }
        if (_harvest.IsFromServer("areaHarvest"))
        {
            Hud.Toast("Area Harvest: Set By The Server", ToastKind.Info, 2);
            return;
        }
        bool on = !settings.AreaHarvest;
        Change(_harvest, "areaHarvest", on);
        Hud.Toast(!on ? "Area Harvest: Off" : settings.HarvestAnyCrop ? "Area Harvest: Any Crop" : "Area Harvest: Same Kind", ToastKind.Info, 2);
    }

    private static string ModeLabel(PlantingMode mode) => mode switch
    {
        PlantingMode.Row => "Row",
        PlantingMode.FillPlot => "Fill Plot",
        _ => "Grid",
    };

    private string? NameOf(ItemId id)
    {
        if (_itemNames.TryGetValue(id.Value, out string? known))
        {
            return known;
        }
        string? name = null;
        try
        {
            name = Items.Available ? Items.Get(id)?.Name : null;
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException)
        {
            name = null;
        }
        // A game that joined another's world (a dedicated server, a co-op host) has no world items: Items.Get answers null there, which hid
        // the preview, Snap To Rows and the plant-around press until 1.4.15. The game's own catalog knows every item on any side.
        name ??= GameItemCatalog.Get(id)?.DebugName;
        if (name != null)
        {
            // Not known yet (the world's items load a few seconds in, the catalog once the game's data is read): asked again next time.
            _itemNames[id.Value] = name;
        }
        return name;
    }

    /// <summary>Each client step: sends a joined game's settings and facing, and draws the preview and the snapped cursor while a seedling is held.</summary>
    private void OnPlantingClientTick(in TickInfo _)
    {
        PlantingSettings? settings = _planting?.Value;
        if (settings == null)
        {
            return;
        }
        bool joined = !WorldHere;
        if (joined && ServerPlants)
        {
            PlantingPrefsMessage prefs = PlantingPrefsMessage.From(settings);
            if (PlantingConflict() != null)
            {
                // A conflicting mod in this game places its seedlings through the server's placement too: the server plants nothing around them.
                prefs = prefs with { Enabled = false };
            }
            if (prefs != _sentPrefs && _plantingChannel!.SendToServer(prefs))
            {
                _sentPrefs = prefs;
            }
        }
        StepHoldToSkip(settings);
        ItemId? held = GameInput.Available ? GameInput.HeldItem : null;
        string? seedling = held is ItemId id ? NameOf(id) : null;
        if (!settings.AreaPlanting || !AreaPlanner.IsSeedling(seedling))
        {
            HidePreview();
            EndSnapCursor();
            return;
        }
        if (PlantingConflict() is string other)
        {
            HidePreview();
            EndSnapCursor();
            if (!_conflictToasted)
            {
                _conflictToasted = true;
                Hud.Toast(PlantingConflicts.Label(other), ToastKind.Warning, 4);
            }
            return;
        }
        RenderCamera camera = Render.Camera;
        if (camera.Valid)
        {
            int quarter = AreaPlanner.Quarter(camera.Heading);
            _localQuarter = quarter;
            if (joined && quarter != _sentQuarter && ServerPlants && _plantingChannel!.SendToServer(new PlantingFacingMessage((byte)quarter)))
            {
                _sentQuarter = quarter;
            }
        }
        if (!settings.ShowPreview && !settings.SnapToRows)
        {
            HidePreview();
            EndSnapCursor();
            return;
        }
        long now = Environment.TickCount64;
        if (GameInput.WasPressed(GameAction.PrimaryAttack) && now - _lastPressAt > PressResendMilliseconds)
        {
            _lastPressAt = now;
            SendPlantPress(held!.Value);
        }
        if (!AimSuitsSeedling(held!.Value))
        {
            // Aimed at ground the seedling can't take (stone, a building, a prop): no squares and no snapped ghost there.
            HidePreview();
            ClearSnapTarget();
            return;
        }
        if (now >= _nextPreviewAt)
        {
            _nextPreviewAt = now + PreviewIntervalMilliseconds;
            // The game's own snapping toggle: off, the player places freely, so the mod neither snaps the cursor nor the pattern.
            _localSnapping = GameSnapping(Client.LocalPlayer);
            RequestPreview(settings, held!.Value, seedling!, camera);
        }
        PreviewPlan? preview = _previewPlan;
        if (preview == null || preview.Item != held!.Value.Value || now - preview.At > PreviewStaleMilliseconds)
        {
            HidePreview();
            ClearSnapTarget();
            return;
        }
        if (settings.ShowPreview)
        {
            ShowPreview(preview);
        }
        else
        {
            HidePreview();
        }
        // The cursor follows the freshest crosshair every step, snapped onto the rows of the crops the last plan saw: the plan itself comes
        // a step or two late from the tick thread, which made the ghost lag and glide between spots in 1.4.5.
        if (settings.SnapToRows && _localSnapping && Crosshair.TryGet(out CrosshairHit hit) && hit.IsHit && hit.Position is WorldPosition aimed)
        {
            Point3 snapped = AreaPlanner.Snap(new Point3(aimed.X, aimed.Y, aimed.Z), preview.Plan.Crops, preview.Plan.Spacing, out bool onRows);
            if (onRows)
            {
                SnapCursorTo(snapped, hit.VoxelMaterial);
            }
            else
            {
                ClearSnapTarget();
            }
        }
        else
        {
            ClearSnapTarget();
        }
    }

    /// <summary>Whether the crosshair is on ground the held seedling can be planted on: a voxel whose material is in the seedling's allowedVoxels
    /// (the crosshair's material is the game's soil id, as the probe saw: 41 for a tomato on farm soil). On an entity (a crop, to plant around it):
    /// yes. On something without a voxel material (a prop, a building piece): no. Not known yet (the list is read on the tick thread): yes.</summary>
    private bool AimSuitsSeedling(ItemId held)
    {
        if (!Crosshair.TryGet(out CrosshairHit hit) || !hit.IsHit)
        {
            return true;
        }
        if (!_allowedSoils.TryGetValue(held.Value, out IReadOnlyCollection<uint>? soils))
        {
            if (_soilsAsked.Add(held.Value))
            {
                Context.Scheduler.Post(() =>
                {
                    try
                    {
                        // A joined game has no world items: the soils are read from the game's data by the item's id.
                        SeedlingFacts facts = Items.Available && Items.Get(held) is ItemInfo item ? FactsOf(item) : FactsOf(held.Value, NameOf(held));
                        _footprints[held.Value] = facts.Footprint;
                        _allowedSoils[held.Value] = facts.AllowedSoil;
                    }
                    catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException)
                    {
                        _allowedSoils[held.Value] = null;
                    }
                });
            }
            return true;
        }
        if (hit.HasEntity)
        {
            return true;
        }
        if (hit.VoxelMaterial is not byte material)
        {
            return false;
        }
        return soils == null || soils.Contains(material);
    }

    /// <summary>A place press with a seedling: where the game tried to place it goes to the server, which plants around a crop there if the game
    /// refused the seedling for it. The host's own goes straight to the tick thread.</summary>
    private void SendPlantPress(ItemId held)
    {
        bool snapped = _snapCursor is { Active: true, Target: WorldPosition };
        WorldPosition? at = _snapCursor is { Active: true, Target: WorldPosition target } ? target
            : Crosshair.TryGet(out CrosshairHit hit) && hit.IsHit ? hit.Position : null;
        if (at is not WorldPosition spot)
        {
            return;
        }
        if (WorldHere)
        {
            EntityId player = Client.LocalPlayer;
            Context.Scheduler.Post(() => QueuePlantAround(player, held.Value, new Point3(spot.X, spot.Y, spot.Z), snapped));
        }
        else if (ServerPlants)
        {
            _plantingChannel!.SendToServer(new PlantAroundMessage(held.Value, spot.X, spot.Y, spot.Z, snapped));
        }
    }

    /// <summary>Plans the preview around the crosshair: on the tick thread where the world runs here, else here without the world.</summary>
    private void RequestPreview(PlantingSettings settings, ItemId held, string seedling, RenderCamera camera)
    {
        if (!Crosshair.Available || !Crosshair.TryGet(out CrosshairHit hit) || !hit.IsHit || hit.Position is not WorldPosition aimed)
        {
            _previewPlan = null;
            return;
        }
        var aim = new Point3(aimed.X, aimed.Y, aimed.Z);
        PlantingPrefsMessage prefs = PlantingPrefsMessage.From(settings);
        double heading = camera.Valid ? camera.Heading : 0.0;
        if (WorldHere && Lifecycle.IsServerRunning)
        {
            if (_previewPending)
            {
                return;
            }
            _previewPending = true;
            EntityId player = Client.LocalPlayer;
            bool gridSnapping = _localSnapping;
            Context.Scheduler.Post(() =>
            {
                _previewPending = false;
                try
                {
                    if (!PlantingReady() || Items.Get(held) is not ItemInfo item)
                    {
                        return;
                    }
                    int? available = Items.Read(player)?.Count(held);
                    if (available is int bag && prefs.FromLinkedChests)
                    {
                        available = bag + ChestCountFor(player, held);
                    }
                    if (available is int sofar && prefs.FromBaseStorage)
                    {
                        available = sofar + BaseCountFor(player, new WorldPosition(aim.X, aim.Y, aim.Z), held);
                    }
                    // The seedling in hand is the one planted by hand: the pattern gets the rest.
                    PlantingPlan plan = PlanHere(item, aim, prefs, heading, available, gridSnapping);
                    _previewPlan = new PreviewPlan(plan, Environment.TickCount64, held.Value);
                    string summary = $"{(PlantingMode)prefs.Mode}: {Summary(plan)}{(plan.Pending ? ", pending" : "")}; soils {Soils(plan)}";
                    if (summary != _previewSummary)
                    {
                        _previewSummary = summary;
                        Log.Debug("area planting preview: " + summary);
                    }
                }
                catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
                {
                    Log.Debug($"area planting preview: {error.Message}");
                }
            });
            return;
        }
        // A joined game: the pattern as asked, judged by nothing but reach (the server judges the rest when planting).
        var context = new PlantingContext(heading, null, null, null) { GridSnapping = _localSnapping };
        _previewPlan = new PreviewPlan(AreaPlanner.Plan(aim, prefs.PatternFor(seedling, FootprintOf(held)), context, UnknownWorld.Instance), Environment.TickCount64, held.Value);
    }

    /// <summary>The room a seedling needs, once read from the game's data (0 until then, and when not known).</summary>
    private double FootprintOf(ItemId item) => _footprints.TryGetValue(item.Value, out double footprint) ? footprint : 0;

    /// <summary>The base storage count of an item where the player aims, refreshed every two seconds (it reads every container of the base).</summary>
    private int BaseCountFor(EntityId player, WorldPosition at, ItemId item)
    {
        long now = Environment.TickCount64;
        if (item.Value != _baseCountItem || now - _baseCountAt > ChestCountIntervalMilliseconds)
        {
            _baseCountItem = item.Value;
            _baseCountAt = now;
            _baseStock = BaseStockAt(player, at, item);
        }
        // A base storage chest the linked chests counted too is counted once, with them.
        return SeedlingCount.Outside(Ids(_baseStock), _chestCountLinked);
    }

    /// <summary>The linked chests' count of an item, refreshed every two seconds through Streamlined Logistics (0 until it answers).</summary>
    private int ChestCountFor(EntityId player, ItemId item)
    {
        long now = Environment.TickCount64;
        if (item.Value != _chestCountItem)
        {
            _chestCountItem = item.Value;
            _chestCount = 0;
            _chestCountAt = 0;
        }
        if (now - _chestCountAt > ChestCountIntervalMilliseconds)
        {
            _chestCountAt = now;
            string id = Guid.NewGuid().ToString("N");
            if (Mods.Send(LogisticsId, CountItemMethod, string.Create(CultureInfo.InvariantCulture, $"{id};{item.Value};{player.Value}")))
            {
                _chestCountId = id;
            }
        }
        return _chestCount;
    }

    private void ShowPreview(PreviewPlan preview)
    {
        if (ReferenceEquals(preview, _shownPreview) && _previewFaces is { State: WorldFaceBatchState.Live })
        {
            return;
        }
        if (!Render.FacesAvailable)
        {
            if (!_facesLogged)
            {
                _facesLogged = true;
                Log.Info($"area planting preview not shown: {Capabilities.Why("ui.world_faces")}");
            }
            return;
        }
        _shownPreview = preview;
        PlantingPlan plan = preview.Plan;
        var origin = new WorldPosition(plan.Hand.X, plan.Hand.Y, plan.Hand.Z);
        // The planted spot: red when a crop is already there (the game refuses the seedling, the pattern is still planted around it).
        var faces = new List<WorldFace> { Mark(plan.Hand, plan.Hand, plan.HandOccupied ? new Color(235, 75, 65, 130) : new Color(230, 230, 230, 150)) };
        foreach (PlannedSpot spot in plan.Spots)
        {
            faces.Add(Mark(plan.Hand, spot.Position, spot.State switch
            {
                SpotState.Plant => new Color(90, 220, 110, 150),
                SpotState.Short => new Color(245, 200, 60, 150),
                SpotState.Capped => new Color(120, 150, 210, 110),
                SpotState.Pending => new Color(200, 200, 200, 60),
                _ => new Color(235, 75, 65, 130),
            }));
        }
        var options = new WorldFaceOptions { Origin = origin, Depth = WorldFaceDepth.TestedOrPlain, OccludedAlpha = 0.3f };
        try
        {
            if (_previewFaces is not { State: WorldFaceBatchState.Live })
            {
                _previewFaces?.Dispose();
                _previewFaces = Render.CreateFaces(faces.ToArray(), options, "Area Planting");
                return;
            }
            if (_previewFaces.SetFaces(faces.ToArray()) == WorldFaceBatchReason.None)
            {
                _previewFaces.SetOptions(options);
            }
        }
        catch (Exception error) when (error is ArgumentException || error is InvalidOperationException)
        {
            if (!_facesLogged)
            {
                _facesLogged = true;
                Log.Warn($"area planting preview not shown: {error.Message}");
            }
        }
    }

    /// <summary>A small flat square on the ground, facing up, in metres from <paramref name="origin"/>.</summary>
    private static WorldFace Mark(Point3 origin, Point3 spot, Color color)
    {
        float half = MarkSize / 2f;
        var corner = new Vector3((float)(spot.X - origin.X) - half, (float)(spot.Y - origin.Y) + 0.05f, (float)(spot.Z - origin.Z) - half);
        return new WorldFace(corner, new Vector3(0, 0, MarkSize), new Vector3(MarkSize, 0, 0), color);
    }

    private void HidePreview()
    {
        _shownPreview = null;
        if (_previewFaces is { State: WorldFaceBatchState.Live } faces && !faces.Options.Hidden)
        {
            faces.SetOptions(faces.Options with { Hidden = true });
        }
    }

    /// <summary>Points the game's building cursor at the snapped spot, so the seedling planted by hand lands on the rows too. Since 1.6.1 the soil
    /// the crosshair is on goes with it (Kiln 0.2.0-dev.32.38, kiln#263, our report r50), so the game checks the seedling's allowed soils there
    /// instead of refusing it as "Terrain material unsuited"; the snapped spot is at most half a spacing away, on the same field. On an older
    /// Kiln, or with the crosshair on a crop (no voxel), the target carries no soil, and the server's plant at a refused press (1.5.2) stays as
    /// the backstop.</summary>
    private void SnapCursorTo(Point3 spot, byte? soil)
    {
        if (!BuildCursor.Available)
        {
            if (!_cursorLogged)
            {
                _cursorLogged = true;
                Log.Info($"snap to rows moves only the other spots here: {Capabilities.Why(BuildCursor.Capability)}");
            }
            return;
        }
        if (_snapCursor is not { Active: true })
        {
            long now = Environment.TickCount64;
            if (now < _cursorRetryAt)
            {
                return;
            }
            _cursorRetryAt = now + CursorRetryMilliseconds;
            _snapCursor?.Dispose();
            _snapCursor = BuildCursor.Begin(new BuildCursorOptions { DisplayName = "Snap To Rows" });
            if (!_snapCursor.Ok)
            {
                Log.Debug($"snap to rows: no building cursor now ({_snapCursor.Reason})");
                _snapCursor = null;
                return;
            }
        }
        try
        {
            WorldPosition target = new WorldPosition(spot.X, spot.Y, spot.Z);
            if (soil == null || !_cursorTakesSoil || !TargetWithSoil(_snapCursor, target, soil))
            {
                _snapCursor.SetTarget(target, Vector3.UnitY);
            }
        }
        catch (ArgumentOutOfRangeException error)
        {
            Log.Debug($"snap to rows: {error.Message}");
        }
    }

    // False once the running Kiln turned out to lack BuildCursorSession.SetTargetWithMaterial (older than 0.2.0-dev.32.38).
    private bool _cursorTakesSoil = true;

    private bool TargetWithSoil(BuildCursorSession cursor, WorldPosition target, byte? soil)
    {
        try
        {
            SetTargetWithSoil(cursor, target, soil);
            return true;
        }
        catch (Exception error) when (error is MissingMemberException or TypeLoadException)
        {
            _cursorTakesSoil = false;
            Log.Info("snap to rows: this Kiln can't tell the building cursor the soil (0.2.0-dev.32.38 or newer can); the server plants refused seedlings");
            return false;
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void SetTargetWithSoil(BuildCursorSession cursor, WorldPosition target, byte? soil) =>
        cursor.SetTargetWithMaterial(target, Vector3.UnitY, soil);

    private void ClearSnapTarget()
    {
        if (_snapCursor is { Active: true } cursor && cursor.Target != null)
        {
            cursor.ClearTarget();
        }
    }

    private void EndSnapCursor()
    {
        _snapCursor?.Dispose();
        _snapCursor = null;
    }
}
