using System;
using System.Collections.Generic;
using System.Linq;
using Kiln;

namespace AutoDoorsKiln;

// Hide Door Hints (1.5.3, Fuzen 10 Dec 2026: doors that open by themselves should show no "Open"/"Close" prompt, like the
// game's secret doors). The prompt is the door's interaction offer; the game shows it only while
// InteractionOfferRuntime.isDisabled (+0x2e) is false (interaction_offer clears isOffered otherwise; the same flag Kiln's own
// door locks set, native/services/queries/doors.cpp). The mod sets it through Kiln's tracked writes (World.WriteField,
// "writes": ["InteractionOfferRuntime"] in kiln.mod.json) on the doors it opens for players, and clears it again on doors it
// no longer should hide (setting off, mod off, Manual mode, a door it may not open). Server side, so it holds for every player.
// An accept of a door with no prompt may be refused by the game, so the mod shows the prompt for the steps of its own accept
// (Stage.Showing) and hides it again once the door has moved.
public sealed partial class AutoDoorsMod
{
    private const string OfferComponent = "InteractionOfferRuntime";
    private const string DisabledField = "isDisabled";
    private const int ShowWaitSteps = 12;   // a tracked write lands 1-2 steps after the call; then the accept goes anyway
    private int _disabledOffset = 0x2e;     // corrected from the first write's answer
    private bool _hintsOff;
    private string _hintSignature = "";
    private int _hintLogs;

    // Whether a door should show no prompt now.
    private bool HideHint(DoorState d, DoorSettings s)
    {
        if (!s.HideDoorHints || !s.Enabled || !s.OpenForPlayers || d.Secret || d.ShowForAction) return false;
        if (d.Locked && !s.BypassLockedDoors) return false;          // a lock needs its prompt to be picked
        if (!d.InBase && s.OnlyInsideBases) return false;
        var mode = d.InBase ? ModeOf(d) : DoorMode.Everyone;
        return Allowed(mode, Who.Player) && mode != DoorMode.CloseOnly;
    }

    private bool? PromptDisabled(EntityId door)
    {
        var bytes = World.ReadBytes(door, OfferComponent);
        return bytes != null && bytes.Length > _disabledOffset ? bytes[_disabledOffset] != 0 : null;
    }

    // The settings and door modes that decide which doors hide their prompt; a change re-checks every door at once.
    private void CheckHintSettings(DoorSettings s)
    {
        string sig = $"{s.HideDoorHints}{s.Enabled}{s.OpenForPlayers}{s.OnlyInsideBases}{s.BypassLockedDoors}{_modes.Count}";
        if (sig == _hintSignature) return;
        _hintSignature = sig;
        SyncHints(s);
    }

    // Every known door: hide or show its prompt as it should be. Costs nothing while the setting is off and no prompt is hidden.
    private void SyncHints(DoorSettings s)
    {
        if (_hintsOff || (!s.HideDoorHints && !_doors.Values.Any(d => d.HintHidden))) return;
        foreach (var d in _doors.Values) SyncHint(d, s);
    }

    private void SyncHint(DoorState d, DoorSettings s)
    {
        if (_hintsOff || d.HintPending || d.Stage != Stage.None) return;
        bool hide = HideHint(d, s);
        if (!hide && !d.HintHidden) return;
        if (PromptDisabled(d.Id) is not { } disabled) return;
        if (hide && !disabled) WriteHint(d, true);
        else if (!hide && d.HintHidden && disabled) WriteHint(d, false);
        else d.HintHidden = hide;
    }

    private void WriteHint(DoorState d, bool hide)
    {
        if (_hintsOff) return;
        try
        {
            d.HintPending = true;
            World.WriteField(d.Id, OfferComponent, DisabledField, hide).ContinueWith(t =>
            {
                d.HintPending = false;
                if (t.IsFaulted)
                {
                    if (_hintLogs++ < 10) Log.Warn($"auto doors: door {d.Id.Value}: hiding its prompt failed: {t.Exception?.GetBaseException().Message}");
                    return;
                }
                var r = t.Result;
                if (r.Ok)
                {
                    d.HintHidden = hide;
                    if (r.Offset > 0) _disabledOffset = r.Offset;
                    if (_hintLogs++ < 10)
                        Log.Info($"auto doors: door {d.Id.Value} ({d.Name}) prompt {(hide ? "hidden" : "shown")} ({r.Status}, offset {r.Offset}, " +
                                 $"kept {r.Kept?.ToString() ?? "?"}, saved {r.SaveTracked?.ToString() ?? "?"}, game writers {string.Join("/", r.GameWriters)})");
                }
                else
                {
                    if (r.Status is WorldWriteStatus.NotDeclared or WorldWriteStatus.LayoutMismatch or WorldWriteStatus.OutOfRange) HintsUnavailable(r.Reason ?? r.Status.ToString());
                    else if (_hintLogs++ < 10) Log.Warn($"auto doors: door {d.Id.Value}: {(hide ? "hiding" : "showing")} its prompt: {r.Status} {r.Reason}");
                }
            }, System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously);
        }
        catch (Exception ex) when (ex is KilnUnavailableException or InvalidOperationException or ArgumentException)
        {
            d.HintPending = false;
            HintsUnavailable(ex.Message);
        }
    }

    private void HintsUnavailable(string why)
    {
        if (_hintsOff) return;
        _hintsOff = true;
        Log.Warn($"auto doors: Hide Door Hints is not available ({why}); door prompts stay as the game shows them");
    }

    // Before the mod's own accept: a door whose prompt is hidden shows it for the accept (the game may refuse an accept
    // of a door with no prompt). True when the accept has to wait for that (Stage.Showing).
    private bool ShowForAccept(DoorState d)
    {
        if (_hintsOff || PromptDisabled(d.Id) != true) return false;
        d.ShowForAction = true;
        WriteHint(d, false);
        return true;
    }

    // After an action ends (done, failed or waiting): hide the prompt again if it should be.
    private void AfterAction(DoorState d)
    {
        bool shown = d.ShowForAction;
        d.ShowForAction = false;
        if (shown || d.HintHidden || S.HideDoorHints) SyncHint(d, S);
    }

    // The mod unloads: every prompt it hid comes back (best effort: the write needs the tick thread).
    private void RestoreHints()
    {
        foreach (var d in _doors.Values.Where(d => d.HintHidden).ToList())
        {
            try { World.WriteField(d.Id, OfferComponent, DisabledField, false); }
            catch (Exception) { break; }
        }
    }
}
