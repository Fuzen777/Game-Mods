using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Kiln;

namespace AutoDoorsKiln;

// Door Sounds (1.6.1): door open and close sounds Always, for Players Only, or Never.
//
// A door makes no sound of its own on the server: each game client plays it from the door's animation, through the
// SfxNotifierEvents of the door's open/close SequenceResources (dump 27234833), and every game sound starts in the client's
// SoundStart(sys, 0, scene, const Guid* cue, const PlayParams* p) (Kiln docs/re/audio.md: "one play function for
// everything"; Kiln names it audio/SoundStart in its own sigdb, so Kiln keeps the address across game updates). Kiln has no
// per-entity mute and Sound.Replace only acts on cues the game has not loaded yet, so the mod puts a mid hook on that symbol
// (the advanced tier) and, for a door cue that should be silent, returns 0 at the function's first instruction: the game's
// own "the sound did not start" answer, which every caller handles.
//
// Which door sounds are silent in Players Only: a door the mod moves is silent when it opens for a survivor or an animal
// with no player (or build camera) near, and when it closes after nobody but survivors or animals was near it since it
// opened. A door moved by anyone else (by hand, or a survivor through the game itself) is silent when no player or build
// camera stands within 4 m of it. The tick thread publishes the doors it moves and where the players are; the hook only
// reads that snapshot. Works on the game that hosts the world (the hook and the door logic share the process); a joined
// player hears the doors as before unless they pick Never in their own copy.
public sealed partial class AutoDoorsMod
{
    private const double SoundMatchRadius = 2.0;     // metres between a sound and the door it belongs to (sounds play at the door's root)
    private const double SoundMatchHeight = 3.0;
    private const double ListenerRadius = 4.0;       // a player within this of a door nobody here moved hears it (hand reach is about 3 m)
    private const double MoveSoundSeconds = 4.0;     // how long after the mod starts a move its verdict holds (accept + 1.3 s animation)
    private const long SnapshotMaxAgeMs = 1500;      // an older snapshot is no data: Players Only lets the sound through

    // The doors' sound cues: SfxNotifierEvent.sound of every door, gate and hatch open/close SequenceResource (dump 27234833).
    private static readonly HashSet<Guid> DoorCues = new(new[]
    {
        new Guid("00654c19-1207-40db-8e93-56da18668138"), // door_steppe_large
        new Guid("00a6a836-7ab0-48e5-a75c-c15e08ced83d"), // door_buildings_set_Wood_01_small
        new Guid("02287e96-4185-4acb-8a6d-7447874e37f0"), // door_roughwood_round
        new Guid("04c96616-31f1-4f55-8157-67b499dd4c38"), // door_coldheights_huge
        new Guid("058ec7b2-fd6f-4863-accd-4f1df7d81ae1"), // global_door_gardenFence_a_small
        new Guid("05c7570e-9a53-411d-bb43-788f86351085"), // door_secret
        new Guid("1002ad2f-55e6-45c7-90ec-8c46a68c1233"), // door_buildings_set_Wood_01_large, door_desert_large
        new Guid("1506728b-2a3c-4803-8896-58c50e10a2f5"), // gate_iron_01_large
        new Guid("1f927236-a06f-46ba-9d93-52f1dc7bc91c"), // door_desert_huge_01, door_vukah_huge
        new Guid("206e498d-ad0b-4553-a321-154876a350a7"), // door_ancient_round
        new Guid("2352a309-ffed-42a3-8f08-eea2840bff03"), // door_buildings_set_Wood_01_small
        new Guid("2d5914da-0e06-4f49-be17-22aea9e61fc7"), // gate_iron_roughwood
        new Guid("3344bb38-37c5-4001-883b-a1c5f7790f1c"), // gate_iron_roughwood
        new Guid("344ba95b-d33d-439c-b6db-41a31d89b3a1"), // door_secret
        new Guid("386a838e-29a2-4b07-a9a5-abaded06e794"), // prop_door_ancient_night
        new Guid("3b7f4fa5-13ed-4e29-b28c-6bb1597f1415"), // door_roughwood_round
        new Guid("41d53ec1-d05a-4b3d-9706-adceda3a00ab"), // gate_iron_01_small
        new Guid("41e33ef6-d539-4c60-8950-4df83ebe06a9"), // door_secret
        new Guid("46748127-c46b-4840-a2e7-9df2b24735be"), // door_coldheights_huge
        new Guid("47ff52b1-669c-40d7-be51-972ed3235e93"), // door_cairn_huge, door_cairn_huge_key
        new Guid("4d7da2ca-7b1d-41fc-b26e-9739d4c9bd67"), // door_coldheights_huge
        new Guid("519e90aa-1668-4252-952f-97672decf984"), // door_cairn_fence_large
        new Guid("52a7a405-2b8e-49d6-a202-5f226cd2bc20"), // door_buildings_desert_small
        new Guid("55ba6a29-2f7e-41b6-b069-5736b009602c"), // door_buildings_set_Wood_01_small
        new Guid("57f413e6-b8b7-4ec6-a598-40a7f0d22459"), // door_cairn_large
        new Guid("5c9efd2d-e678-40f1-ada7-08fe3da0547f"), // door_wetland_temple_large
        new Guid("6c40c3d3-fd72-4394-8ff5-060e1bd3715c"), // door_secret
        new Guid("721e1499-78ea-4db0-b72b-1aba57476538"), // door_desert_large
        new Guid("72f60693-793e-4791-91fc-a188e24bdb97"), // door_secret
        new Guid("75928eac-483e-4d71-833d-4e642ae27dc2"), // door_steel_large
        new Guid("7a2a2967-5137-42da-b33f-1cc94702c903"), // dropdoor_rouhwood_01
        new Guid("7b993c2a-4ec5-4e41-8194-4b3c3dbd6667"), // door_ancient_round
        new Guid("7cb0711b-e858-451c-ac4c-f0d359e58773"), // door_ancient_huge
        new Guid("807824bc-fc8f-4336-bec1-a1e4320a92ea"), // door_steel_round
        new Guid("820a0607-5e01-4e90-8fdc-bcea6e7778e8"), // door_dungeon_large
        new Guid("8be5f901-4791-4141-ad78-731584f2daff"), // waergate_01
        new Guid("8e9e928a-baa9-4037-999d-f1e7b99d6b7c"), // gate_iron_01_small_small
        new Guid("8fb6137a-9967-4217-bbad-abb54fb7c37c"), // dropdoor_rouhwood_01
        new Guid("9183293c-53c0-4fa8-844f-edd0e1988b2d"), // door_buildings_set_Wood_01_small, door_chinese_new_year_small
        new Guid("9c2d7c66-7f94-4bc9-844b-e44502035650"), // door_steel_small
        new Guid("9f13c114-a15d-4340-9c40-9a9de8baac56"), // door_buildings_set_desert_small
        new Guid("a30ab586-9313-4f6c-95af-068d09db1a8e"), // prop_door_ancient_night
        new Guid("a5d8b814-dc34-43f0-9e52-47a3450d641b"), // watergate_01
        new Guid("a6c16e65-b79e-4edd-b5b7-389c5dfd77c7"), // prop_door_ancient_night
        new Guid("ac0cc4ee-e2d1-4e7b-8980-8729a61ed7d3"), // gate_iron_01_large
        new Guid("ac44a9b8-bbb0-46d5-aff0-8fa1427d22cc"), // door_cairn_huge_key
        new Guid("acf77aca-752e-4548-a30d-df951ad29682"), // door_secret
        new Guid("ad1a5d7d-d241-4c5b-999c-6f106ccee4b4"), // prop_door_ancient_night
        new Guid("b2576fdf-bc0b-4b70-a9eb-71ce292e4203"), // door_ancient_huge
        new Guid("b2afe1df-c906-4fea-b965-3a7720368ae2"), // door_ancient_huge, door_ancient_large
        new Guid("b8e959f2-7b0e-4199-942c-92342c121d54"), // door_coldheights_huge
        new Guid("bceb9d1b-02d4-4165-917a-79ed86dc84cd"), // door_ancient_huge, door_ancient_large
        new Guid("bf868772-e1f5-4c47-b5b2-6978b746af3d"), // door_cairn_huge, door_cairn_huge_key
        new Guid("c031b54f-1b64-4218-a8c7-4a85a8b9f5a7"), // door_dungeon_large
        new Guid("cd8563b3-a1eb-482e-9393-f4bafc2fd84a"), // global_door_gardenFence_a_small
        new Guid("ce342b8d-e248-4528-99ce-6feb2fdcd2c8"), // door_desert_large
        new Guid("d243a5a5-a41a-4fe1-84f8-1cd27a71944d"), // door_buildings_set_steppes_small
        new Guid("d2cbd8cb-7eb9-4a3f-a622-b66990090ffe"), // watergate_01
        new Guid("d6b28b66-9f66-4835-b7c5-32b417a7d8f0"), // watergate_01
        new Guid("dabb1763-52d0-45f3-8c3e-02b705428fae"), // door_buildings_set_Wood_01_small
        new Guid("ddf2e3ac-a73f-461d-8ec5-f1395fa77f69"), // door_steel_large
        new Guid("deea45fc-43e9-48cb-affd-c47498448dc8"), // gate_iron_roughwood
        new Guid("e281dbdb-c8aa-41bf-941e-1e9b17b6896a"), // door_wetland_temple_large
        new Guid("ea676bc4-bb2b-4265-9c3f-77a0c58b4ee2"), // door_desert_large
        new Guid("ed6fb41b-75f6-45be-b989-bcffc43d50d8"), // door_desert_large, door_steppe_large
        new Guid("ee173345-df7d-456a-ac26-da952e62cc32"), // prop_door_ancient_night
        new Guid("f06c95ab-ba3a-4699-a222-8e43d71994bb"), // door_cairn_fence_large
        new Guid("f16b0913-25f2-40a5-98b3-2a69f97ec971"), // door_steel_small
        new Guid("f845bc36-632a-4ce9-89e5-ece698455be2"), // door_cairn_large
        new Guid("fa145bc9-838d-46dc-adf7-adff29724b23"), // door_buildings_steppes_small
        new Guid("fa2ad662-bab6-44cb-9f4f-5bae3baa9e1f"), // door_steel_round
        new Guid("fbe8f04a-e2c4-4c53-b8e5-75a40604bb79"), // door_desert_huge_01, door_vukah_huge
        new Guid("fe2e88cb-500f-4ed2-967d-32225e076959"), // door_buildings_set_Wood_01_small, door_chinese_new_year_small
    });

    private sealed record SoundSnapshot(long StampMs, double[] Listeners, double[] Moves);

    private volatile int _soundMode;                 // (int)DoorSounds, read by the hook
    private SoundSnapshot? _soundSnapshot;           // Volatile.Read/Write
    private HookHandle? _soundHook;
    private bool _soundHookTried;
    private long _soundMuted, _soundPassed;
    private int _soundLogs;

    // Tick thread (any game client): keeps the mode for the hook and puts the hook in the first time it is needed.
    private void CheckSoundSettings(DoorSettings s)
    {
        int mode = Enum.IsDefined(s.DoorSounds) ? (int)s.DoorSounds : 0;
        _soundMode = mode;
        if (mode != (int)DoorSounds.Always && !_soundHookTried) InstallSoundHook();
    }

    private unsafe void InstallSoundHook()
    {
        _soundHookTried = true;
        if (!Ui.Available) return;   // a dedicated server plays no sound
        try
        {
            if (!Hooks.Available) { Log.Warn("auto doors: Door Sounds is off here: Kiln's hooks are not available"); return; }
            if (!Symbols.TryGet("audio/SoundStart", out _))
            {
                Log.Warn("auto doors: Door Sounds is off here: Kiln does not know the game's sound start on this build (audio/SoundStart)");
                return;
            }
            _soundHook = Hooks.Mid("audio/SoundStart", OnSoundStart);
            Log.Info($"auto doors: Door Sounds hook on audio/SoundStart ({DoorCues.Count} door cues)");
        }
        catch (Exception ex)
        {
            Log.Warn($"auto doors: Door Sounds is off here: {ex.Message}");
        }
    }

    private void RemoveSoundHook()
    {
        _soundHook?.Dispose();
        _soundHook = null;
        _soundMode = 0;
    }

    private static long NowMs => Environment.TickCount64;

    // Tick thread, every evaluation: the doors the mod moves with their verdict, and where the players and the build camera are.
    private void PublishSounds(List<Trigger> triggers, List<Player> players, double now)
    {
        if (_soundMode != (int)DoorSounds.PlayersOnly) return;
        var listeners = new List<double>(players.Count * 3 + 6);
        foreach (var p in players)
            if (p.Position is { } at) { listeners.Add(at.X); listeners.Add(at.Y); listeners.Add(at.Z); }
        foreach (var t in triggers)
            if (t.Who == Who.Camera) { listeners.Add(t.At.X); listeners.Add(t.At.Y); listeners.Add(t.At.Z); }
        var moves = new List<double>();
        foreach (var d in _doors.Values)
        {
            if (d.SoundUntil <= now) continue;
            moves.Add(d.At.X); moves.Add(d.At.Y); moves.Add(d.At.Z); moves.Add(d.SoundQuiet ? 1 : 0);
        }
        Volatile.Write(ref _soundSnapshot, new SoundSnapshot(NowMs, listeners.ToArray(), moves.ToArray()));
    }

    // Someone who hears doors (a player or the build camera) near the door.
    private static bool ListenerNear(DoorState d, List<Trigger> triggers, List<Player> players, double reach, double height)
    {
        foreach (var p in players)
            if (p.Position is { } at && Math.Abs(at.Y - d.At.Y) <= height && Ground(at, d.At) <= reach) return true;
        foreach (var t in triggers)
            if (t.Who == Who.Camera && InHeight(d, t, height) && Ground(t.At, d.At) <= reach) return true;
        return false;
    }

    // Tick thread, as the mod starts moving a door: whether its sound plays in Players Only.
    private void MarkSound(DoorState d, bool open, List<Trigger> triggers, List<Player> players, DoorSettings s)
    {
        double reach = Math.Max(s.CloseDistance, s.OpenDistance) + 2.0;
        double height = s.HeightReach + 1.0;
        if (open)
        {
            d.PlayerSinceOpen = ListenerNear(d, triggers, players, reach, height);
            d.SoundQuiet = !d.PlayerSinceOpen;
        }
        else
        {
            d.SoundQuiet = !d.PlayerSinceOpen && !ListenerNear(d, triggers, players, reach, height);
        }
        d.SoundUntil = Now + MoveSoundSeconds;
    }

    // Game main thread, at SoundStart's first instruction: rcx sys, rdx 0, r8 scene, r9 the cue's GUID, [rsp+0x28] PlayParams*.
    private unsafe void OnSoundStart(ref Registers r)
    {
        int mode = _soundMode;
        if (mode == (int)DoorSounds.Always) return;
        byte* g = (byte*)r.R9;
        if (g == null) return;
        var cue = new Guid(new ReadOnlySpan<byte>(g, 16));
        if (!DoorCues.Contains(cue)) return;
        bool mute;
        double x = 0, y = 0, z = 0;
        if (mode == (int)DoorSounds.Never) mute = true;
        else
        {
            long* p = *(long**)(r.Rsp + 0x28);
            if (p == null) return;
            // PlayParams: +0x00 u64 0, +0x08 x/y/z in 32.32 fixed-point metres
            x = p[1] / 4294967296.0; y = p[2] / 4294967296.0; z = p[3] / 4294967296.0;
            mute = Silent(x, y, z);
        }
        if (!mute) { Interlocked.Increment(ref _soundPassed); return; }
        r.Rax = 0;                    // "the sound did not start"
        r.TrampolineRsp = r.Rsp;      // return to the caller without running SoundStart
        long n = Interlocked.Increment(ref _soundMuted);
        if (n <= 10 && Interlocked.Increment(ref _soundLogs) <= 10)
            Log.Info($"auto doors: door sound {cue} silenced at {x:0.0}, {y:0.0}, {z:0.0} ({(DoorSounds)mode}, #{n})");
    }

    // Players Only: the verdict for a door sound at (x, y, z).
    private bool Silent(double x, double y, double z)
    {
        var snap = Volatile.Read(ref _soundSnapshot);
        if (snap == null || NowMs - snap.StampMs > SnapshotMaxAgeMs) return false;   // no data: as in the game
        var m = snap.Moves;
        for (int i = 0; i + 3 < m.Length; i += 4)
        {
            double dx = m[i] - x, dz = m[i + 2] - z;
            if (dx * dx + dz * dz <= SoundMatchRadius * SoundMatchRadius && Math.Abs(m[i + 1] - y) <= SoundMatchHeight)
                return m[i + 3] != 0;
        }
        var l = snap.Listeners;
        for (int i = 0; i + 2 < l.Length; i += 3)
        {
            double dx = l[i] - x, dz = l[i + 2] - z;
            if (dx * dx + dz * dz <= ListenerRadius * ListenerRadius && Math.Abs(l[i + 1] - y) <= SoundMatchHeight + 1) return false;
        }
        return true;
    }

    private string SoundStatus() =>
        _soundHook == null ? (_soundHookTried ? "off (see kiln.log)" : "not needed yet")
                           : $"{Interlocked.Read(ref _soundMuted)} silenced, {Interlocked.Read(ref _soundPassed)} played";
}
