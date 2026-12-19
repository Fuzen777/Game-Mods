using System;
using System.Collections.Generic;
using System.Linq;
using Kiln;

namespace PerennialCrops;

/// <summary>Player to server: the player held Interact for <see cref="PerennialCropsMod.HoldToSkipMilliseconds"/> with the crosshair here
/// (1.6.5). <see cref="Entity"/> is the crosshair's entity as the player's game knows it (the server's own only on a host; 0 for none).</summary>
internal sealed record SkipReplantMessage(uint Entity, double X, double Y, double Z) : INetMessage<SkipReplantMessage>
{
    public void Encode(NetWriter w) => w.UInt32(Entity).Double(X).Double(Y).Double(Z);

    public static SkipReplantMessage Decode(ref NetReader r) => new(r.UInt32(), r.Double(), r.Double(), r.Double());
}

/// <summary>
/// Hold to Harvest Once (1.6.5 as Hold to Skip Replant; Regrow mode since 1.7.6): in Replant mode, holding Interact on a ripe planted crop
/// harvests it, and what area harvest takes with it, without replanting; in Regrow mode the held crop, and what its area harvest takes, is
/// harvested and then removed (its ripe stage, then its growth root, as Off mode does) instead of regrowing. The game harvests on a tap of Interact and does nothing on a hold (Fuzen checked in the game), so the hold is free.
/// The player's game times the hold (Kiln's GameInput) and sends where the crosshair is; the server finds the ripe planted crop there, checks
/// the player's reach, and harvests it as the player's own hand harvest (the Seedling Warning re-inject path), with a mark on that crop and on
/// the crops its area harvest sends so that Auto Replant leaves them alone.
/// </summary>
public sealed partial class PerennialCropsMod
{
    // How long Interact is held before the crop is harvested without replanting (the game documents no hold threshold of its own).
    internal const long HoldToSkipMilliseconds = 500;
    // How far from the crosshair's point the ripe crop may stand (the crosshair may pass a thin crop and hit the soil next to it).
    private const double SkipSearchMeters = 1.0;
    // How far the crop may be from the player (the game's interaction reach is a few metres; this leaves room for lag).
    private const double SkipReachMeters = 6.0;
    private const string SkipNotice = "Harvested Without Replanting";
    private const string RemoveNotice = "Harvested and Removed";

    // Crops (ripe stages) whose next loot must not be replanted, with when they were marked.
    private readonly Dictionary<uint, long> _skipReplant = new Dictionary<uint, long>();
    // The held crops among them: their loot shows the notice and marks what its area harvest sends.
    private readonly HashSet<uint> _skipTriggers = new HashSet<uint>();
    private long _interactHeldSince;
    private bool _holdSent;
    private int _skipLines;

    // ---- player's half -------------------------------------------------------------------------------------------------------

    /// <summary>Each client step: times Interact; once per hold, past the threshold, sends the crosshair's target to the server.</summary>
    private void StepHoldToSkip(PlantingSettings settings)
    {
        if (!settings.HoldToSkipReplant || _crops?.Value.Mode is not (CropMode.Replant or CropMode.Regrow) || !GameInput.Available
            || !GameInput.IsHeld(GameAction.Interact))
        {
            // Re-armed on release.
            _interactHeldSince = 0;
            _holdSent = false;
            return;
        }
        long now = Environment.TickCount64;
        if (_interactHeldSince == 0)
        {
            _interactHeldSince = now;
            return;
        }
        if (_holdSent || now - _interactHeldSince < HoldToSkipMilliseconds)
        {
            return;
        }
        _holdSent = true;
        if (!Crosshair.TryGet(out CrosshairHit hit) || !hit.IsHit || hit.Position is not WorldPosition at)
        {
            return;
        }
        uint entity = hit.HasEntity ? hit.Entity.Value : 0;
        if (WorldHere)
        {
            EntityId player = Client.LocalPlayer;
            Context.Scheduler.Post(() => SkipReplantHarvest(player, new EntityId(entity), at));
        }
        else if (ServerPlants)
        {
            _plantingChannel!.SendToServer(new SkipReplantMessage(entity, at.X, at.Y, at.Z));
        }
    }

    // ---- server half ---------------------------------------------------------------------------------------------------------

    private void OnSkipReplantMessage(SkipReplantMessage message, NetContext ctx)
    {
        if (!ctx.Player.IsNone && double.IsFinite(message.X) && double.IsFinite(message.Y) && double.IsFinite(message.Z))
        {
            // A joined game's entity ids are its own client world's: only the spot is trusted.
            SkipReplantHarvest(ctx.Player, EntityId.None, new WorldPosition(message.X, message.Y, message.Z));
        }
    }

    /// <summary>Harvests the ripe planted crop at the spot for the player, as their own hand harvest, without replanting it or what its area
    /// harvest takes.</summary>
    private void SkipReplantHarvest(EntityId player, EntityId aimed, WorldPosition at)
    {
        bool modeFits = ReplantMode ? _seedlings.Count > 0 : RegrowMode && _madeStages.Count > 0;
        if (!Lifecycle.IsServerRunning || player.IsNone || !modeFits || !Capabilities.Is(CropsCapability) || !Capabilities.Is("kiln.spawn"))
        {
            SkipLine($"hold to harvest once from player {player.Value} ignored (Mode {_crops?.Value.Mode}, {_seedlings.Count} crops with a seedling, "
                + $"{_madeStages.Count} ripe stages made perennial)");
            return;
        }
        EntityId crop = SkippableCrop(aimed) ? aimed : FindSkippableCrop(at);
        if (crop.IsNone)
        {
            SkipLine($"hold to skip replant from player {player.Value}: no ripe planted crop at {at.X:0.##}, {at.Y:0.##}, {at.Z:0.##}");
            return;
        }
        if (Spawn.Inspect(player) is EntityInfo who && Spawn.Inspect(crop) is EntityInfo info
            && Distance(who.Position, info.Position) > SkipReachMeters)
        {
            SkipLine($"hold to skip replant from player {player.Value}: entity {crop.Value} is out of reach");
            return;
        }
        if (!Ecs.TryGet(crop, out Ecs.InteractionOfferRuntime offer) || offer.isDisabled)
        {
            return;
        }
        long now = Environment.TickCount64;
        _skipReplant[crop.Value] = now;
        _skipTriggers.Add(crop.Value);
        // Counts as the player's own harvest (area harvest included), as after a Seedling Warning check.
        _reinjected[crop.Value] = now;
        _pending.Enqueue((player, crop, offer.offerId, true));
        SendPending();
        SkipLine($"hold to harvest once: player {player.Value} harvests entity {crop.Value} "
            + (ReplantMode ? "without replanting" : "and removes it (Regrow mode)"));
    }

    /// <summary>A planted crop's ripe stage with produce to harvest: in Replant mode one whose crop has a seedling, in Regrow mode one of a
    /// ripe stage this mod made perennial (the game's own perennials and trees are left to the game).</summary>
    private bool SkippableCrop(EntityId entity)
    {
        if (entity.IsNone || AskRipe(entity) is not RipeCrop ripe || Planted(entity) != true)
        {
            return false;
        }
        if (ReplantMode ? !_seedlings.ContainsKey(ripe.Template) : Spawn.Inspect(entity)?.TemplateName is not string stage || !_madeStages.Contains(stage))
        {
            return false;
        }
        return !(Ecs.TryGet(entity, out Ecs.InventoryEmptyState inventory) && inventory.isEmpty);
    }

    /// <summary>The skippable crop nearest the spot, within <see cref="SkipSearchMeters"/> across (none when there is none).</summary>
    private EntityId FindSkippableCrop(WorldPosition at)
    {
        EntityQueryResult found = Queries.EntitiesInBox(at, new WorldPosition(SkipSearchMeters, 2.0, SkipSearchMeters), EntityId.None, Queries.MaxEntities);
        if (!found.Ok)
        {
            return EntityId.None;
        }
        EntityId best = EntityId.None;
        double bestDistance = double.MaxValue;
        foreach (EntityId candidate in found.Entities)
        {
            if (Spawn.Inspect(candidate) is not EntityInfo info || !SkippableCrop(candidate))
            {
                continue;
            }
            double distance = Distance(at, info.Position);
            if (distance < bestDistance)
            {
                best = candidate;
                bestDistance = distance;
            }
        }
        return best;
    }

    private static double Distance(WorldPosition a, WorldPosition b)
    {
        double x = a.X - b.X, y = a.Y - b.Y, z = a.Z - b.Z;
        return Math.Sqrt(x * x + y * y + z * z);
    }

    /// <summary>At a loot: true when this crop was marked to skip replanting (the mark is used up). The held crop's own loot also tells the
    /// player.</summary>
    private bool TakeSkipMark(EntityId host, EntityId player)
    {
        if (host.Value == 0 || !_skipReplant.Remove(host.Value))
        {
            return false;
        }
        if (_skipTriggers.Remove(host.Value))
        {
            try
            {
                NoticeResult shown = Notices.Show(player, RegrowMode ? RemoveNotice : SkipNotice, ToastKind.Info, 3);
                if (!shown.Ok)
                {
                    Log.Debug($"hold to skip replant: notice for player {player.Value} not shown: {shown.Reason}");
                }
            }
            catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
            {
                Log.Debug($"hold to skip replant: notice not shown: {error.Message}");
            }
        }
        return true;
    }

    /// <summary>At a loot in Regrow mode: whether this crop was held (or sent by a held crop's area harvest), so it is removed after the loot
    /// (1.7.6). The mark itself is used up by <see cref="TakeSkipMark"/>.</summary>
    private bool RemovesHeld(EntityId host) => RegrowMode && host.Value != 0 && _skipReplant.ContainsKey(host.Value);

    /// <summary>Mode is Regrow now.</summary>
    private bool RegrowMode => _crops?.Value.Mode == CropMode.Regrow;

    /// <summary>Whether this loot is a held crop's own (its area harvest is marked too).</summary>
    private bool IsSkipTrigger(EntityId host) => host.Value != 0 && _skipTriggers.Contains(host.Value);

    private void StepSkipMarks(long now)
    {
        if (_skipReplant.Count == 0)
        {
            return;
        }
        foreach (uint id in _skipReplant.Where(entry => now - entry.Value > QueuedForgetMilliseconds).Select(entry => entry.Key).ToList())
        {
            _skipReplant.Remove(id);
            _skipTriggers.Remove(id);
        }
    }

    private void ForgetSkipMarks()
    {
        _skipReplant.Clear();
        _skipTriggers.Clear();
        _skipLines = 0;
    }

    private void SkipLine(string line)
    {
        if (_skipLines++ < ReplantInfoLines)
        {
            Log.Info(line);
        }
        else
        {
            Log.Debug(line);
        }
    }
}
