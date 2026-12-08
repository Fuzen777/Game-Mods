using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Kiln;

namespace PerennialCrops;

/// <summary>
/// Auto Replant (Crops Regrow off): a planted crop's ripe stage is destroyed by the game when it is looted (by hand, by area harvest, by Kiln Auto
/// Loot or any other injected loot), and the game's growth program then removes the crop's root. Kiln's CropStageEvent says when a crop ripens:
/// the mod notes its ripe stage, root, template, place and facing then, so a loot whose stage is already gone still finds them. At the loot it
/// notes who looted; once the root is gone it takes one of the crop's seedlings from that player's backpack, else (Replant From
/// Linked Chests) asks Streamlined Logistics to take one from its linked chests, and spawns the root again where it stood: the game grows it from
/// its first stage, as Kiln's crops lab saw with a spawned cattail root. No seedling: the spot stays empty, as in the game.
/// </summary>
public sealed partial class PerennialCropsMod
{
    private const string LogisticsId = "streamlined-logistics";
    private const string TakeItemMethod = "take-item";
    private const string TakeItemResultMethod = "take-item-result";
    private const string ReplantTag = "perennial-crops-replant";
    // How long a looted crop's root may stay before the watch is dropped (a partial loot, a declined loot, a game perennial that stays).
    private const long ReplantRootWaitMilliseconds = 10_000;
    // How long Streamlined Logistics may take to answer.
    private const long ReplantLogisticsWaitMilliseconds = 5_000;
    private const int ReplantInfoLines = 40;

    private Dictionary<string, string> _seedlings = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly Dictionary<uint, ReplantWatch> _replantWatch = new Dictionary<uint, ReplantWatch>();
    private readonly Dictionary<string, ReplantWatch> _replantAsked = new Dictionary<string, ReplantWatch>(StringComparer.Ordinal);
    private IDisposable? _takeItemResult;
    // Ripe stages of planted crops that have a seedling (stage id to its crop), from CropStageEvent while Auto Replant can run.
    private readonly Dictionary<uint, RipeCrop> _ripe = new Dictionary<uint, RipeCrop>();
    private IDisposable? _cropWatch;
    private bool _cropWatchFailed;

    private sealed record RipeCrop(EntityId Root, string Template, WorldPosition Position, float Yaw);
    private int _replantLines;
    private int _replanted;

    private sealed class ReplantWatch
    {
        public ReplantWatch(EntityId root, string template, string seedling, WorldPosition position, float yaw, EntityId player, long since)
        {
            Root = root;
            Template = template;
            Seedling = seedling;
            Position = position;
            Yaw = yaw;
            Player = player;
            Since = since;
        }

        public EntityId Root { get; }
        public string Template { get; }
        public string Seedling { get; }
        public WorldPosition Position { get; }
        public float Yaw { get; }
        public EntityId Player { get; }
        public long Since { get; set; }
        public Task<ItemsResult>? Payment { get; set; }
        public string? AskedId { get; set; }
    }

    private void StartReplanting(Dictionary<string, string>? seedlings)
    {
        _seedlings = new Dictionary<string, string>(seedlings ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        if (_seedlings.Count == 0)
        {
            return;
        }
        _takeItemResult = Context.Messages.On(TakeItemResultMethod, OnTakeItemResult);
        Log.Info($"auto replant can run: {_seedlings.Count} crops have a seedling (Crops Regrow off)");
    }

    private void StopReplanting()
    {
        _takeItemResult?.Dispose();
        _takeItemResult = null;
        StopCropWatch();
    }

    private void StopCropWatch()
    {
        _cropWatch?.Dispose();
        _cropWatch = null;
        _ripe.Clear();
    }

    /// <summary>Follows ripening crops (Kiln's CropStageEvent) while Auto Replant can run in a hosted world; the watch costs a walk every 8 steps.</summary>
    private void SyncCropWatch()
    {
        bool wanted = _seedlings.Count > 0 && _harvest?.Value.AutoReplant == true && Lifecycle.IsServerRunning && Capabilities.Is(CropsCapability)
            && !_cropWatchFailed;
        if (!wanted)
        {
            if (_cropWatch != null)
            {
                StopCropWatch();
            }
            return;
        }
        if (_cropWatch != null)
        {
            return;
        }
        try
        {
            _cropWatch = Events.On<CropStageEvent>(OnCropStage);
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException)
        {
            _cropWatchFailed = true;
            Log.Warn($"auto replant can't follow crops here: {error.Message}");
        }
    }

    private void OnCropStage(CropStageEvent e)
    {
        string? template = e.Info.CropTemplateName;
        if (!e.Info.IsLastStage || e.Stage.Value == 0 || template == null || !_seedlings.ContainsKey(template))
        {
            return;
        }
        EntityInfo? root = Spawn.Inspect(e.Crop);
        if (root == null)
        {
            return;
        }
        if (_ripe.Count >= 8192)
        {
            foreach (uint gone in _ripe.Keys.Where(id => Spawn.Inspect(new EntityId(id)) == null).ToList())
            {
                _ripe.Remove(gone);
            }
        }
        _ripe[e.Stage.Value] = new RipeCrop(e.Crop, template, root.Position, root.YawDegrees);
    }

    private void ForgetReplants()
    {
        _cropWatchFailed = false;
        StopCropWatch();
        _replantWatch.Clear();
        _replantAsked.Clear();
        _replantLines = 0;
        _replanted = 0;
    }

    /// <summary>At a loot of anything (hand or injected): when it is a planted crop's ripe stage and its crop has a seedling, watches its root.</summary>
    private void WatchReplant(EntityId host, EntityId player)
    {
        HarvestSettings? settings = _harvest?.Value;
        if (_seedlings.Count == 0 || settings == null || !settings.AutoReplant || host.Value == 0 || player.Value == 0
            || !Capabilities.Is(CropsCapability) || !Capabilities.Is("kiln.spawn"))
        {
            return;
        }
        if (!_ripe.Remove(host.Value, out RipeCrop? ripe))
        {
            // Not seen ripening (the watch started after it ripened and before Kiln reported it): ask Kiln now, while the stage is still there.
            ripe = AskRipe(host);
            if (ripe == null)
            {
                return;
            }
        }
        if (_replantWatch.ContainsKey(ripe.Root.Value) || !_seedlings.TryGetValue(ripe.Template, out string? seedling))
        {
            return;
        }
        _replantWatch[ripe.Root.Value] = new ReplantWatch(ripe.Root, ripe.Template, seedling, ripe.Position, ripe.Yaw, player, Environment.TickCount64);
    }

    private static RipeCrop? AskRipe(EntityId host)
    {
        CropResult crop;
        try
        {
            crop = Crops.Of(host);
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            return null;
        }
        if (crop.Part != CropPart.Stage || !crop.IsLastStage || crop.Crop.Value == 0 || crop.CropTemplateName == null)
        {
            return null;
        }
        EntityInfo? root = Spawn.Inspect(crop.Crop);
        return root == null ? null : new RipeCrop(crop.Crop, crop.CropTemplateName, root.Position, root.YawDegrees);
    }

    /// <summary>Each step: pays and replants each watched crop whose root the game removed.</summary>
    private void StepReplant()
    {
        SyncCropWatch();
        if (_replantWatch.Count == 0)
        {
            return;
        }
        long now = Environment.TickCount64;
        foreach (ReplantWatch watch in _replantWatch.Values.ToList())
        {
            if (watch.AskedId != null)
            {
                if (now - watch.Since > ReplantLogisticsWaitMilliseconds)
                {
                    Drop(watch, "Streamlined Logistics did not answer: not replanted");
                }
                continue;
            }
            if (watch.Payment != null)
            {
                if (watch.Payment.IsCompleted)
                {
                    Paid(watch);
                }
                continue;
            }
            if (Spawn.Inspect(watch.Root) != null)
            {
                if (now - watch.Since > ReplantRootWaitMilliseconds)
                {
                    // The ripe stage stayed (only part of it was taken, the loot was declined) or the crop regrows: nothing to replant.
                    _replantWatch.Remove(watch.Root.Value);
                }
                continue;
            }
            ItemInfo? item = Items.Lookup(watch.Seedling);
            if (item == null)
            {
                Drop(watch, $"seedling {watch.Seedling} unknown to Kiln's items: not replanted");
                continue;
            }
            watch.Since = now;
            try
            {
                watch.Payment = Items.Take(watch.Player, item.Id, 1);
            }
            catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
            {
                Drop(watch, $"the seedling could not be taken ({error.Message}): not replanted", warn: true);
            }
        }
    }

    private void Paid(ReplantWatch watch)
    {
        Task<ItemsResult> payment = watch.Payment!;
        watch.Payment = null;
        if (payment.IsCompletedSuccessfully && payment.Result.Ok)
        {
            Replant(watch, "backpack");
            return;
        }
        HarvestSettings? settings = _harvest?.Value;
        ItemInfo? item = Items.Lookup(watch.Seedling);
        if (settings?.ReplantFromLinkedChests == true && item != null)
        {
            string id = Guid.NewGuid().ToString("N");
            string payload = string.Create(CultureInfo.InvariantCulture, $"{id};{item.Id.Value};1;{watch.Player.Value}");
            if (Mods.Send(LogisticsId, TakeItemMethod, payload))
            {
                watch.AskedId = id;
                watch.Since = Environment.TickCount64;
                _replantAsked[id] = watch;
                return;
            }
        }
        Drop(watch, "no seedling in the backpack" + (settings?.ReplantFromLinkedChests == true ? " and Streamlined Logistics is not loaded" : "") + ": not replanted");
    }

    /// <summary>Streamlined Logistics' answer: "id;taken" (1 when it took the seedling from a linked chest).</summary>
    private void OnTakeItemResult(ImcMessage message)
    {
        string[] parts = (message.PayloadAs<string>() ?? "").Split(';');
        if (parts.Length < 2 || !_replantAsked.Remove(parts[0], out ReplantWatch? watch))
        {
            return;
        }
        watch.AskedId = null;
        if (parts[1] == "1")
        {
            Replant(watch, "linked chest");
        }
        else
        {
            Drop(watch, "no seedling in the backpack or the linked chests: not replanted");
        }
    }

    private void Replant(ReplantWatch watch, string paidFrom)
    {
        _replantWatch.Remove(watch.Root.Value);
        string? why = null;
        try
        {
            SpawnResult made = Spawn.TryEntity(watch.Template, watch.Position, watch.Yaw, new SpawnOptions { Tag = ReplantTag });
            if (!made.Ok)
            {
                why = made.Reason ?? "refused";
            }
        }
        catch (Exception error) when (error is KilnUnavailableException || error is InvalidOperationException || error is ArgumentException)
        {
            why = error.Message;
        }
        if (why != null)
        {
            // The seedling goes back to the player who paid it.
            ItemInfo? item = Items.Lookup(watch.Seedling);
            if (item != null)
            {
                _ = Items.Give(watch.Player, item.Id, 1);
            }
            ReplantLine($"{watch.Template} could not be replanted ({why}); seedling given back", warn: true);
            return;
        }
        _replanted++;
        ReplantLine($"replanted {watch.Template} at {watch.Position.X:0.##}, {watch.Position.Y:0.##}, {watch.Position.Z:0.##} with a seedling from the {paidFrom} of player {watch.Player.Value} ({_replanted} this world)");
    }

    private void Drop(ReplantWatch watch, string why, bool warn = false)
    {
        _replantWatch.Remove(watch.Root.Value);
        if (watch.AskedId != null)
        {
            _replantAsked.Remove(watch.AskedId);
        }
        ReplantLine($"{watch.Template}: {why}", warn);
    }

    private void ReplantLine(string line, bool warn = false)
    {
        if (warn)
        {
            Log.Warn("auto replant: " + line);
        }
        else if (_replantLines++ < ReplantInfoLines)
        {
            Log.Info("auto replant: " + line);
        }
        else
        {
            Log.Debug("auto replant: " + line);
        }
    }
}
