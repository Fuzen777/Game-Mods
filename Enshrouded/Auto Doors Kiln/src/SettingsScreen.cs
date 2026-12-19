using System;
using System.Threading;
using Kiln;

namespace AutoDoorsKiln;

// The settings window (Shift+F7, or the button on the mod's page of the Kiln menu): every setting in groups, in two columns, the
// on/off switch at the top. Laid out for Kiln's game look (mod API 0.2.35+: the game's UI scale and 21-unit text) with Kiln's compact
// widgets; Kiln remembers where the player left it and how big. It is drawn on the render thread; a change is shown at once from a
// copy of the settings and written on the tick thread, where the mod reads them.
public sealed partial class AutoDoorsMod
{
    private const string ScreenTitle = "Auto Doors";
    private const float WindowWidth = 1000f;
    private const float WindowHeight = 880f;
    private const string WindowPlacementId = "settings";
    private static readonly UiWidgetOptions Compact = new() { Compact = true };

    private UiWindow? _screen;
    // Slider values shown while dragged (render thread only).
    private readonly System.Collections.Generic.Dictionary<string, float> _sliding = new();
    private DoorSettings _draft = new();
    private int _pendingWrites;
    private double _lastTickAt = -10;

    private void CreateSettingsScreen()
    {
        _screen = Ui.Window(ScreenTitle, DrawSettingsScreen, new UiWindowOptions
        {
            Interactive = true,
            StartOpen = false,
            Width = WindowWidth,
            Height = WindowHeight,
            PlacementId = WindowPlacementId,
            RememberPlacement = true,
            ClassicLook = false,
        });
        _bindings.Add(_screen);
        _bindings.Add(KeyBindings.Register("auto-doors-kiln.settings", "Shift+F7", () => _screen?.Toggle(),
            "Auto Doors: Settings Window", Context.Info.Name));
        if (Ui.AddConfigPage(Context.Info.Id, DrawConfigPage) is { } page) _bindings.Add(page);
    }

    // Under Kiln's own controls on the mod's page of the Kiln menu.
    private void DrawConfigPage(UiDraw ui)
    {
        if (ui.Button("Open Settings Window", 0, 0)) _screen?.Show();
        ui.SameLine(0, -1);
        ui.TextDisabled("Shift + F7 In Game");
    }

    // Render thread. Changes go through Change: the copy shows them at once, the tick thread stores them.
    private void Change(Action<DoorSettings> edit)
    {
        edit(_draft);
        Interlocked.Increment(ref _pendingWrites);
        Context.Scheduler.Post(() =>
        {
            try
            {
                if (_settings == null) return;
                edit(_settings.Value);
                _settings.Save();
            }
            catch (Exception ex)
            {
                Log.Warn($"auto doors: saving a setting failed: {ex.Message}");
            }
            finally
            {
                Interlocked.Decrement(ref _pendingWrites);
            }
        });
    }

    private void DrawSettingsScreen(UiDraw ui)
    {
        if (ui.KeyPressed(UiKey.Escape, claim: true))
        {
            _screen?.Hide();
            return;
        }
        // The stored values, unless a change is still on its way (then the copy already holds it).
        if (Volatile.Read(ref _pendingWrites) == 0) _draft = S.Clone();
        var s = _draft;
        if (!UiWidgets.Available)
        {
            ui.TextWrapped("Kiln's widgets are not available here. The same settings are in the Kiln menu.");
            return;
        }

        Toggle(ui, "Mod Enabled", s.Enabled, (x, v) => x.Enabled = v, "Doors open and close by themselves. Off: every door stays as it is until you use it.");
        if (Now - _lastTickAt > 2)
        {
            ui.SameLine(0, 24f * ui.Scale);
            ui.TextDisabled("No World Loaded");
        }

        UiCursor start = ui.Cursor;
        float gap = 24f * ui.Scale;
        float columnWidth = Math.Max(200f * ui.Scale, (start.AvailWidth - gap) / 2f);
        float columnHeight = Math.Max(120f * ui.Scale, start.AvailHeight - 64f * ui.Scale);

        if (ui.BeginChild("left", columnWidth, columnHeight))
        {
            ui.SectionDivider("Where");
            Toggle(ui, "Bases Only", s.OnlyInsideBases, (x, v) => x.OnlyInsideBases = v,
                "Only doors inside a flame altar's area open and close by themselves. Off: doors everywhere do. Door modes, their key and the label are for doors in your base either way.");
            Toggle(ui, "Bypass Locked Doors", s.BypassLockedDoors, (x, v) => x.BypassLockedDoors = v,
                "Doors that need a lockpick or a key open by themselves too, which unlocks them for good. Off: they stay shut until you pick or unlock them.");
            Toggle(ui, "Line of Sight", s.LineOfSight, (x, v) => x.LineOfSight = v,
                "A door opens only for someone who can see it, not through a wall, a floor or another closed door. The build camera opens doors without it.");

            ui.SectionDivider("Who Opens Doors");
            Toggle(ui, "Players", s.OpenForPlayers, (x, v) => x.OpenForPlayers = v, "You and the players in your world.");
            Toggle(ui, "Survivors", s.OpenForSurvivors, (x, v) => x.OpenForSurvivors = v, "Survivors and workshop NPCs as they walk about the base.");
            Toggle(ui, "Build Camera", s.OpenForBuildCamera, (x, v) => x.OpenForBuildCamera = v, "The free camera of build mode, swinging the door away from it.");
            Toggle(ui, "Animals", s.OpenForAnimals, (x, v) => x.OpenForAnimals = v, "Farm animals and pets. They may wander out.");

            ui.SectionDivider("Prompts");
            Toggle(ui, "Hide Door Hints", s.HideDoorHints, (x, v) => x.HideDoorHints = v,
                "Doors that open by themselves for players show no Open or Close prompt, like secret doors. Manual doors, locked doors and secret pieces keep theirs.");

            ui.SectionDivider("Door Sounds");
            int sound = Choice(ui, "sounds", (int)s.DoorSounds, SoundLabels,
                "Always: doors sound as in the game. Players Only: a door that opens or closes for survivors or animals, with no player near it, makes no sound. Never: no door makes a sound. Players Only works in a world you host.");
            if (sound != (int)s.DoorSounds) Change(x => x.DoorSounds = (DoorSounds)sound);
        }
        ui.EndChild();
        ui.SameLine(0, gap);
        if (ui.BeginChild("right", columnWidth, columnHeight))
        {
            ui.SectionDivider("Distances");
            Slider(ui, "open", "Open Distance", s.OpenDistance, DoorRules.MinDistance, DoorRules.MaxOpenDistance, DoorRules.Step, "%.1f m", (x, v) =>
            {
                x.OpenDistance = Math.Clamp(v, DoorRules.MinDistance, DoorRules.MaxOpenDistance);
                x.CloseDistance = Math.Max(x.CloseDistance, x.OpenDistance);
            }, "How close someone has to come, along the ground, for a door to open.");
            Slider(ui, "close", "Close Distance", s.CloseDistance, DoorRules.MinDistance, DoorRules.MaxCloseDistance, DoorRules.Step, "%.1f m",
                (x, v) => x.CloseDistance = Math.Clamp(v, x.OpenDistance, DoorRules.MaxCloseDistance),
                "A door closes once everyone is farther than this. Never less than the open distance.");
            Slider(ui, "height", "Height Reach", s.HeightReach, DoorRules.MinHeightReach, DoorRules.MaxHeightReach, DoorRules.Step, "%.1f m",
                (x, v) => x.HeightReach = Math.Clamp(v, DoorRules.MinHeightReach, DoorRules.MaxHeightReach),
                "Someone farther than this above or below a door, on another floor, neither opens it nor keeps it open.");
            Slider(ui, "delay", "Close Delay", s.CloseDelaySeconds, 0, 30, 1, "%.0f s",
                (x, v) => x.CloseDelaySeconds = (int)Math.Clamp(Math.Round(v), 0, 30),
                "How long a door stays open after everyone has left.");

            ui.SectionDivider("Doors Used By Hand");
            Toggle(ui, "Respect Hand Toggles", s.RespectHandToggles, (x, v) => x.RespectHandToggles = v,
                "A door you open or close by hand stays that way while you are near it, then works on its own again once everyone has left.");
            Toggle(ui, "Close Doors Opened By Hand", s.CloseDoorsOpenedByHand, (x, v) => x.CloseDoorsOpenedByHand = v,
                "A door someone opened by hand closes too once everyone has left. Off: only doors the mod opened close by themselves.");

            ui.SectionDivider("On Screen");
            Toggle(ui, "Door Mode Label", s.DoorLabel, (x, v) => x.DoorLabel = v,
                "Looking at a door in your base shows its mode under the crosshair (Players, Players & Survivors or Manual); nothing for Everyone.");
            Toggle(ui, "Messages", s.Toasts, (x, v) => x.Toasts = v, "A message on screen when the Door Mode key changes a door's mode.");
            Toggle(ui, "Timing Log", s.TimingLog, (x, v) => x.TimingLog = v, "Writes each part's time to kiln.log every 30 s.");
        }
        ui.EndChild();

        if (ui.Button("Defaults", 0, 0))
        {
            _sliding.Clear();
            Change(x =>
            {
                var d = new DoorSettings { Enabled = x.Enabled };
                x.OpenDistance = d.OpenDistance; x.CloseDistance = d.CloseDistance; x.HeightReach = d.HeightReach;
                x.CloseDelaySeconds = d.CloseDelaySeconds; x.OnlyInsideBases = d.OnlyInsideBases; x.BypassLockedDoors = d.BypassLockedDoors;
                x.OpenForPlayers = d.OpenForPlayers; x.OpenForSurvivors = d.OpenForSurvivors; x.OpenForBuildCamera = d.OpenForBuildCamera;
                x.OpenForAnimals = d.OpenForAnimals; x.LineOfSight = d.LineOfSight; x.CloseDoorsOpenedByHand = d.CloseDoorsOpenedByHand;
                x.RespectHandToggles = d.RespectHandToggles; x.HideDoorHints = d.HideDoorHints; x.DoorSounds = d.DoorSounds; x.DoorLabel = d.DoorLabel; x.Toasts = d.Toasts;
                x.TimingLog = d.TimingLog;
            });
        }
        ui.Tooltip("Every setting back to its default, except on/off. Door modes are kept.");
        ui.SameLine(0, gap);
        ui.TextDisabled("Door Mode: Shift + Middle Mouse / LB + Y     Settings: Shift + F7");
    }

    private static readonly string[] SoundLabels = { "Always", "Players Only", "Never" };
    private const float ChoicePadding = 36f;

    // A multi-state switch: every choice in view as a row of buttons, the chosen one in the game's gold-trimmed stone (as in
    // Perennial Crops). No label: the section's header says what it is. Returns the index picked this frame, else current.
    private static int Choice(UiDraw ui, string id, int current, string[] labels, string tip)
    {
        int picked = current;
        float scale = Math.Max(ui.Scale, 0.01f);
        for (int i = 0; i < labels.Length; i++)
        {
            if (i > 0) ui.SameLine(0f, 4f * scale);
            float width = ui.MeasureText(labels[i], 0f).Width / scale + ChoicePadding;
            var options = new UiWidgetOptions { Compact = true, Width = width, Selected = i == current };
            if (ui.ActionButton($"{labels[i]}##{id}.{i}", i == current ? UiButtonKind.Primary : UiButtonKind.Secondary, options) && i != current)
                picked = i;
            ui.Tooltip(tip);
        }
        return picked;
    }

    private void Toggle(UiDraw ui, string label, bool value, Action<DoorSettings, bool> set, string tip)
    {
        bool v = value;
        if (ui.Toggle(label, ref v, Compact)) Change(x => set(x, v));
        ui.Tooltip(tip);
    }

    // A slider on a grid of `step`; a drag is written once, when it ends, a click, a key or a typed value at once.
    private void Slider(UiDraw ui, string id, string label, double current, double min, double max, double step, string format,
        Action<DoorSettings, double> set, string tip)
    {
        float value = _sliding.TryGetValue(id, out float held) ? held : (float)current;
        bool changed = ui.ValueSlider(label, ref value, (float)min, (float)max, (float)step, format, Compact);
        UiWidgetState state = ui.LastWidget;
        if (changed) _sliding[id] = value;
        if (state.Committed || state.GestureEnd || (changed && !state.Active))
        {
            double sent = Math.Round(_sliding.TryGetValue(id, out float last) ? last : value, 1);
            _sliding.Remove(id);
            Change(x => set(x, sent));
        }
        ui.Tooltip(tip);
    }
}
