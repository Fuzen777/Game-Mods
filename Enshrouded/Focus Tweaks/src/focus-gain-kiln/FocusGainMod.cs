using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Kiln;

namespace FocusGain;

/// <summary>
/// Focus Tweaks on Kiln (Focus Gain until 2.3.0; Kiln since 2.0.0; Shroudforge Lua mod tool-focus until 1.0.5). Every value is changed through Kiln's game data service as
/// this mod's layer over the game's own value: a setting at its neutral value gives the layer back, and unloading the mod gives back
/// all of them. Applies at every world load and at every settings change, on the tick thread.
/// <list type="bullet">
/// <item>Focus per hit: the Sint32 config 0x49aeed9a (1236200858, the hit programs' SpecialAbilityGain) in each item's impactValues.
/// Felling axes and pickaxes carry 3, weapons 3 to 5. One multiplier per kind (FocusRules.KindOf).</item>
/// <item>Special costs: SpecialAbilityCost (0x2de5f1f5) of the cost items Ability_SpecialAbility (weapons' specials, costOverride)
/// and Ability_SpecialAbility_Tools (felling axe and pickaxe specials), 100 each.</item>
/// <item>Focus On Kill: the killer player gets focus through the game's attribute code when an entity dies (server only).</item>
/// <item>Debug Mode (2.2.1): each player special (a sequence whose name holds "SpecialAbility") logs the player's focus at its start and
/// end, with the cost in place. The game's cost check (client 0x419f90) refuses a special only while focus is below its cost.</item>
/// <item>The felling axe special's area moved to Calibrate in 2.2.1 (its Specials tab), which imports the old fellingAxeSpecialRange.</item>
/// </list>
/// </summary>
public sealed class FocusGainMod : Mod
{
    private const string FocusPath = "impactValues.0x49aeed9a";
    private const string CostPath = "impactValues.0x2de5f1f5";
    private const string WeaponCostItem = "Ability_SpecialAbility";
    private const string ToolCostItem = "Ability_SpecialAbility_Tools";
    private const string SlotPath = "equipment.slot";
    private const string AnimationSetPath = "equipment.primaryAnimationSet";
    // Tool specials (felling axe whirl, pickaxe smash) pay through ToolCostItem, the others through WeaponCostItem.
    private const string ToolSpecialPattern = "_WoodAxe_|_Pickaxe_";
    private const int MaxRefusalLines = 10;

    private ModConfig<FocusSettings>? _settings;
    private bool _subscribed;
    private readonly object _applyLock = new object();
    private bool _applyQueued;
    private readonly HashSet<string> _pendingChanges = new HashSet<string>(StringComparer.Ordinal);
    private bool _waitingForWorldLogged;
    // The items that give focus per hit, found at each world load (a world load gives new entries).
    private List<(GameDataEntry Item, GearKind Kind)> _focusItems = new List<(GameDataEntry, GearKind)>();
    private int _refusalLines;
    private int _written;
    private int _refused;
    private int _killLines;
    // Debug Mode: the special sequences by id (FNV-1a of their GUID), the costs in place, and each actor's running special.
    private IDisposable? _specialStarts;
    private IDisposable? _specialEnds;
    private Dictionary<uint, string> _specialNames = new Dictionary<uint, string>();
    private long _weaponCost = 100;
    private long _toolCost = 100;
    private readonly Dictionary<EntityId, (uint Sequence, int Focus)> _runningSpecials = new Dictionary<EntityId, (uint, int)>();
    // Ready Sound and Ready Glow (2.3.0): the client's watcher, and the felling axes' and pickaxes' item ids (their specials pay the tool cost).
    private ReadySignal? _readySignal;
    private volatile HashSet<uint> _toolItemIds = new HashSet<uint>();

    public override void OnLoad()
    {
        _settings = Config.Register<FocusSettings>(ConfigKind.Common, null);
        if (!Content.Available || !Content.GameDataAvailable)
        {
            Log.Warn($"loaded {Context.Info.Version}, but it can't change focus here: Kiln's content and game data services are not both available");
            return;
        }
        _settings.Changed += OnSettingsChanged;
        _subscribed = true;
        // Runs at every world load, after Kiln has put the game's data in place.
        Content.OnReady(_ =>
        {
            _focusItems.Clear();
            Apply("world loaded");
        });
        Log.Info($"loaded {Context.Info.Version}: settings in the Kiln menu (Mods, {Context.Info.Name})");
    }

    public override void OnUnload()
    {
        WatchSpecials(false);
        _readySignal?.Dispose();
        _readySignal = null;
        if (_subscribed && _settings != null)
        {
            _settings.Changed -= OnSettingsChanged;
            _subscribed = false;
        }
    }

    // Settings ------------------------------------------------------------------------------------------------------------------

    // A setting changed in the Kiln menu or in the file. Kiln's game data may only be changed on the world's own thread.
    private void OnSettingsChanged(ConfigChangedEvent change)
    {
        lock (_applyLock)
        {
            _pendingChanges.UnionWith(change.Changed);
            if (_applyQueued)
            {
                return;
            }
            _applyQueued = true;
        }
        Context.Scheduler.Post(() =>
        {
            string reason;
            lock (_applyLock)
            {
                reason = "settings changed (" + string.Join(", ", _pendingChanges) + ")";
                _pendingChanges.Clear();
                _applyQueued = false;
            }
            Apply(reason);
        });
    }

    private FocusSettings Settings => _settings?.Value ?? new FocusSettings();

    private double Multiplier(GearKind kind)
    {
        FocusSettings settings = Settings;
        double value = kind switch
        {
            GearKind.FellingAxe => settings.FellingAxeFocusMultiplier,
            GearKind.Pickaxe => settings.PickaxeFocusMultiplier,
            GearKind.Bow => settings.BowFocusMultiplier,
            GearKind.Magic => settings.MagicFocusMultiplier,
            GearKind.Unarmed => settings.UnarmedFocusMultiplier,
            _ => settings.MeleeFocusMultiplier,
        };
        return FocusRules.Clamp(value, FocusRules.MinMultiplier, FocusRules.MaxMultiplier);
    }

    // Applying ------------------------------------------------------------------------------------------------------------------

    private void Apply(string reason)
    {
        if (!Content.Ready)
        {
            if (!_waitingForWorldLogged)
            {
                _waitingForWorldLogged = true;
                Log.Info($"{reason}: no world is loaded, the settings apply when one is");
            }
            return;
        }
        _waitingForWorldLogged = false;
        _refusalLines = 0;
        _written = 0;
        _refused = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            ApplyFocus();
            ApplyCosts();
            WatchSpecials(Settings.DebugMode);
            UpdateReadySignal();
        }
        catch (Exception error)
        {
            Log.Error($"{reason}: stopped by {error.GetType().Name}: {error.Message}");
            return;
        }
        Log.Info($"{reason}: {_written} values written, {_refused} refused, in {watch.ElapsedMilliseconds} ms");
    }

    private void FindFocusItems()
    {
        var found = new List<(GameDataEntry, GearKind)>();
        foreach (GameDataEntry item in Content.ItemData)
        {
            if (!Has(item, FocusPath))
            {
                continue;
            }
            string? slot = NameAt(item, SlotPath);
            string? animationSet = NameAt(item, AnimationSetPath);
            found.Add((item, FocusRules.KindOf(item.Name, slot, animationSet)));
        }
        _focusItems = found;
        var tools = new HashSet<uint>();
        foreach ((GameDataEntry item, GearKind kind) in found)
        {
            if (kind == GearKind.FellingAxe || kind == GearKind.Pickaxe)
            {
                tools.Add(item.Id);
            }
        }
        _toolItemIds = tools;
    }

    private void ApplyFocus()
    {
        if (_focusItems.Count == 0)
        {
            FindFocusItems();
        }
        // Per kind: how many items, and each game value with what it became.
        var lines = new SortedDictionary<GearKind, SortedDictionary<long, (long Now, int Count)>>();
        foreach ((GameDataEntry item, GearKind kind) in _focusItems)
        {
            double multiplier = Multiplier(kind);
            long game = 0;
            long now = 0;
            bool done = Put(item, FocusPath, () =>
            {
                game = item.Original(FocusPath).Integer;
                now = FocusRules.Focus(game, multiplier);
                PutWhole(item, FocusPath, game, now);
            });
            if (!done)
            {
                continue;
            }
            if (!lines.TryGetValue(kind, out var values))
            {
                values = new SortedDictionary<long, (long, int)>();
                lines[kind] = values;
            }
            values[game] = values.TryGetValue(game, out var seen) ? (now, seen.Count + 1) : (now, 1);
        }
        var parts = new List<string>();
        foreach (var (kind, values) in lines)
        {
            int count = values.Values.Sum(value => value.Count);
            string changes = string.Join(", ", values.Select(value => $"{value.Key} -> {value.Value.Now}"));
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{FocusRules.Label(kind)} x{Multiplier(kind):0.##} ({count} items: {changes})"));
        }
        Log.Info("focus per hit: " + (parts.Count == 0 ? "no items with focus per hit found" : string.Join("; ", parts)));
    }

    private void ApplyCosts()
    {
        _weaponCost = PutCost(WeaponCostItem, Settings.WeaponSpecialCostMultiplier, "weapon specials");
        _toolCost = PutCost(ToolCostItem, Settings.ToolSpecialCostMultiplier, "tool specials");
    }

    // Returns the cost now in place (100 when it can't be read).
    private long PutCost(string itemName, double multiplier, string label)
    {
        multiplier = FocusRules.Clamp(multiplier, FocusRules.MinCost, FocusRules.MaxCost);
        GameDataEntry? item = Content.ItemData.Get(itemName);
        if (item == null || !Has(item, CostPath))
        {
            Log.Warn($"{label}: {itemName} or its SpecialAbilityCost is not in this world's data");
            return 100;
        }
        long game = 0;
        long now = 0;
        Put(item, CostPath, () =>
        {
            game = item.Original(CostPath).Integer;
            now = FocusRules.Cost(game, multiplier);
            PutWhole(item, CostPath, game, now);
        });
        Log.Info(string.Create(CultureInfo.InvariantCulture, $"{label} cost x{multiplier:0.##}: {game} -> {now} focus"));
        return now > 0 ? now : 100;
    }

    // Ready signal --------------------------------------------------------------------------------------------------------------

    // The client's Ready Sound, Ready Glow and Focus Bar Ticks (2.3.1) run while one of them is on and a special costs less than the game's 100 (at the full
    // cost the game's own signal is the one). Not on a dedicated server, nor where Kiln has no overlay, audio or VFX.
    private void UpdateReadySignal()
    {
        FocusSettings settings = Settings;
        bool cheaper = FocusRules.Clamp(settings.WeaponSpecialCostMultiplier, FocusRules.MinCost, FocusRules.MaxCost) < 1
            || FocusRules.Clamp(settings.ToolSpecialCostMultiplier, FocusRules.MinCost, FocusRules.MaxCost) < 1;
        bool needed = cheaper && (settings.ReadySound || settings.ReadyGlow || settings.FocusBarTicks);
        try
        {
            if (needed && _readySignal == null)
            {
                _readySignal = new ReadySignal(Log, () => (Settings.ReadySound, Settings.ReadyGlow, Settings.FocusBarTicks), tool => tool ? _toolCost : _weaponCost, () => _toolItemIds);
            }
            _readySignal?.Update(needed);
        }
        catch (Exception error) when (error is MissingMethodException or TypeLoadException or KilnUnavailableException or InvalidOperationException)
        {
            Log.Info($"ready signal is not available here: {error.Message}");
            _readySignal = null;
        }
    }

    // Debug Mode ----------------------------------------------------------------------------------------------------------------

    // Watches the players' specials while Debug Mode is on (Kiln polls sequences only while someone listens).
    private void WatchSpecials(bool on)
    {
        if (!on)
        {
            _specialStarts?.Dispose();
            _specialEnds?.Dispose();
            _specialStarts = null;
            _specialEnds = null;
            _runningSpecials.Clear();
            return;
        }
        var names = new Dictionary<uint, string>();
        foreach (GameDataEntry sequence in Content.Sequences)
        {
            if (sequence.Name.Contains("SpecialAbility", StringComparison.Ordinal) && sequence.Name.Contains("_Player_", StringComparison.Ordinal))
            {
                names[Abilities.IdOf(sequence.Guid)] = sequence.Name;
            }
        }
        _specialNames = names;
        if (_specialStarts == null)
        {
            _specialStarts = Events.On<SequenceStartedEvent>(OnSequenceStarted);
            _specialEnds = Events.On<SequenceEndedEvent>(OnSequenceEnded);
            Log.Info($"debug mode: watching {names.Count} special sequences");
        }
    }

    private void OnSequenceStarted(SequenceStartedEvent started)
    {
        try
        {
            if (!_specialNames.TryGetValue(started.Sequence, out string? name) || !Players.IsPlayer(started.Actor))
            {
                return;
            }
            int focus = Abilities.Attributes.Get(started.Actor, AbilityResource.SpecialAbility) ?? -1;
            int max = Abilities.Attributes.Max(started.Actor, AbilityResource.SpecialAbility) ?? -1;
            long cost = System.Text.RegularExpressions.Regex.IsMatch(name, ToolSpecialPattern) ? _toolCost : _weaponCost;
            _runningSpecials[started.Actor] = (started.Sequence, focus);
            Log.Info($"debug: special {name} started, focus {focus}/{max}, cost {cost} (the game refuses a special while focus is below its cost; a cost paid at the start is already taken)");
        }
        catch (Exception error)
        {
            Log.Warn($"debug: special start: {error.GetType().Name}: {error.Message}");
        }
    }

    private void OnSequenceEnded(SequenceEndedEvent ended)
    {
        try
        {
            if (!_runningSpecials.TryGetValue(ended.Actor, out var running) || running.Sequence != ended.Sequence)
            {
                return;
            }
            _runningSpecials.Remove(ended.Actor);
            int focus = Abilities.Attributes.Get(ended.Actor, AbilityResource.SpecialAbility) ?? -1;
            int max = Abilities.Attributes.Max(ended.Actor, AbilityResource.SpecialAbility) ?? -1;
            Log.Info($"debug: special {_specialNames.GetValueOrDefault(ended.Sequence, "?")} ended, focus {focus}/{max} (was {running.Focus} at its start)");
        }
        catch (Exception error)
        {
            Log.Warn($"debug: special end: {error.GetType().Name}: {error.Message}");
        }
    }

    // Focus On Kill -------------------------------------------------------------------------------------------------------------

    [Subscribe]
    private void OnDeath(EntityDeathEvent death)
    {
        try
        {
            int focus = Math.Clamp(Settings.FocusOnKill, 0, FocusRules.MaxFocusOnKill);
            if (focus <= 0 || death.IsPlayer || !death.Killer.IsPlayer || !Lifecycle.IsServerRunning || !Players.IsPlayer(death.Killer))
            {
                return;
            }
            bool added = Abilities.Attributes.Add(death.Killer, AbilityResource.SpecialAbility, focus);
            if (_killLines < 3)
            {
                _killLines++;
                Log.Info(added
                    ? $"focus on kill: +{focus} for player {death.Killer.Value} (now {Abilities.Attributes.Get(death.Killer, AbilityResource.SpecialAbility)?.ToString() ?? "?"})"
                    : $"focus on kill: player {death.Killer.Value} has no focus attribute");
            }
        }
        catch (Exception error)
        {
            if (_killLines < 3)
            {
                _killLines++;
                Log.Warn($"focus on kill: {error.GetType().Name}: {error.Message}");
            }
        }
    }

    // Game data helpers ---------------------------------------------------------------------------------------------------------

    private static bool Has(GameDataEntry entry, string path)
    {
        try
        {
            System.Text.Json.Nodes.JsonNode? node = entry.GetJson(path);
            return node != null && !(node is System.Text.Json.Nodes.JsonObject found && found.ContainsKey("absent"));
        }
        catch (Exception error) when (IsRefusal(error))
        {
            return false;
        }
    }

    private static string? NameAt(GameDataEntry entry, string path)
    {
        try
        {
            ContentValue value = entry.Original(path);
            return value.Name ?? value.ToString();
        }
        catch (Exception error) when (IsRefusal(error))
        {
            return null;
        }
    }

    // A whole number: the game's own when the setting leaves it alone (the layer is taken off), the wanted one otherwise. Only a
    // value that changes is written.
    private void PutWhole(GameDataEntry entry, string path, long game, long wanted)
    {
        if (entry.Get(path).Integer == wanted)
        {
            return;
        }
        _written++;
        if (wanted == game)
        {
            entry.Reset(path);
        }
        else
        {
            entry.Set(path, wanted);
        }
    }

    private bool Put(GameDataEntry entry, string path, Action put)
    {
        try
        {
            put();
            return true;
        }
        catch (Exception error) when (IsRefusal(error))
        {
            _refused++;
            if (_refusalLines < MaxRefusalLines)
            {
                _refusalLines++;
                Log.Warn($"{entry.Name} {path} refused: {error.Message}");
            }
            return false;
        }
    }

    // What Kiln throws for a path or a value it doesn't take.
    private static bool IsRefusal(Exception error)
    {
        return error is ArgumentException or KeyNotFoundException or InvalidOperationException;
    }
}
