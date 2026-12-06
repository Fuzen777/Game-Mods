using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using _Mirthwood.Scripts.Demo.AI;
using _Mirthwood.Scripts.Demo.Chat;
using _Mirthwood.Scripts.Demo.Combat;
using _Mirthwood.Scripts.Demo.Items;
using _Mirthwood.Scripts.Runtime.Demo.Combat.CharacterControllers;
using _Mirthwood.Scripts.Runtime.Demo.Effects;
using _Mirthwood.Scripts.Runtime.Demo.Utils;

namespace Autoloot
{
    // Take All on open for loot containers, auto-looting of bodies in range, and auto-collecting of pickups
    // in range. Everything goes through the game's own Interact, so gold, sounds, XP events, refresh timers and
    // quest steps waiting on an interaction behave as if the player had clicked.
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "fuzen.mirthwood.autoloot";
        public const string PluginName = "Autoloot";
        public const string PluginVersion = "1.0.0";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> TakeAllOnOpen;
        internal static ConfigEntry<bool> AutoLootBodies;
        internal static ConfigEntry<float> BodyRadius;
        internal static ConfigEntry<bool> AutoLootChests;
        internal static ConfigEntry<float> ChestRadius;
        internal static ConfigEntry<bool> AutoPickUp;
        internal static ConfigEntry<float> PickupRadius;
        internal static ConfigEntry<bool> IncludeCrops;

        private const float ScanInterval = 0.25f;
        private const float RescanInterval = 2f;

        private readonly Harmony harmony = new Harmony(PluginGuid);
        private float nextScanTime;
        private float nextRescanTime;

        private void Awake()
        {
            Log = Logger;
            TakeAllOnOpen = Config.Bind("Containers", "Take All on Open", true,
                "Opening a chest, barrel or body takes every item at once. Items that don't fit stay in the loot list.");
            AutoLootBodies = Config.Bind("Containers", "Auto-Loot Bodies", true,
                "Loot animal bodies and the loot bags enemies drop, in range, automatically.");
            BodyRadius = Config.Bind("Containers", "Body Radius", 5f,
                new ConfigDescription("Range for auto-looting bodies.", new AcceptableValueRange<float>(1f, 30f)));
            AutoLootChests = Config.Bind("Containers", "Auto-Loot Chests", true,
                "Loot chests, barrels and other containers in range automatically. Containers that would be stealing (labelled Steal, or costing morality) are never auto-looted.");
            ChestRadius = Config.Bind("Containers", "Chest Radius", 3f,
                new ConfigDescription("Range for auto-looting chests and barrels.", new AcceptableValueRange<float>(1f, 30f)));
            AutoPickUp = Config.Bind("Pickups", "Auto-Pick Up", true,
                "Collect ready pickups in range automatically: plants, herbs, dropped items. Trees, rocks and ore need a tool and are never touched.");
            PickupRadius = Config.Bind("Pickups", "Pickup Radius", 5f,
                new ConfigDescription("Range for auto-collecting pickups.", new AcceptableValueRange<float>(1f, 30f)));
            IncludeCrops = Config.Bind("Pickups", "Include Crops", false,
                "Also harvest crops you planted. Off: your crops are left for you to harvest by hand.");
            harmony.PatchAll(typeof(LootPatches));
            Log.LogInfo($"{PluginName} {PluginVersion} patched {harmony.GetPatchedMethods().Count()} methods.");
        }

        private void Update()
        {
            if (Time.unscaledTime >= nextRescanTime)
            {
                nextRescanTime = Time.unscaledTime + RescanInterval;
                WorldLoot.Rescan();
            }
            if (Time.unscaledTime < nextScanTime || Time.timeScale <= 0f)
            {
                return;
            }
            nextScanTime = Time.unscaledTime + ScanInterval;
            WorldLoot.LootAround();
        }
    }

    internal static class ContainerLooting
    {
        private static readonly AccessTools.FieldRef<LootContainer, List<Item>> ItemsOf =
            AccessTools.FieldRefAccess<LootContainer, List<Item>>("_items");

        public static int ItemCount(LootContainer container)
        {
            return ItemsOf(container)?.Count ?? 0;
        }

        // Moves every item that fits into the player's inventory. Returns true when nothing is left.
        public static bool TakeItems(LootContainer container, PlayerCharacterController player)
        {
            List<Item> items = ItemsOf(container);
            if (items == null)
            {
                return true;
            }
            for (int index = items.Count - 1; index >= 0; index--)
            {
                Item item = items[index];
                if (item == null || item.count <= 0 || item.itemData == null)
                {
                    items.RemoveAt(index);
                    continue;
                }
                if (player.AddItem(item.itemData, item.count))
                {
                    items.RemoveAt(index);
                }
            }
            return items.Count == 0;
        }
    }

    // Theft has no owner system in Mirthwood: a steal is an interaction labelled "Steal" (the game draws that
    // option in red), and its consequence lives in the loot effect as a morality loss. Either marks stealing.
    internal static class Stealing
    {
        private const int MaxEffectDepth = 6;

        public static bool IsStealing(Component lootSource, string effectFieldName)
        {
            object label = AccessTools.Field(lootSource.GetType(), "contextMenuText")?.GetValue(lootSource);
            if (label is string text && text.Trim().Equals("Steal", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            object effect = AccessTools.Field(lootSource.GetType(), effectFieldName)?.GetValue(lootSource);
            return CostsMorality(effect, 0, new HashSet<object>());
        }

        // Walks nested effects (groups, random picks, effect assets) looking for a morality loss.
        private static bool CostsMorality(object node, int depth, HashSet<object> visited)
        {
            if (node == null || depth > MaxEffectDepth || node is string || node.GetType().IsPrimitive || !visited.Add(node))
            {
                return false;
            }
            if (node is ModifyMoralityRenownEffect moralityEffect)
            {
                object morality = AccessTools.Field(typeof(ModifyMoralityRenownEffect), "morality")?.GetValue(moralityEffect);
                return morality is int moralityChange && moralityChange < 0;
            }
            if (node is UnityEngine.Object unityObject && !(unityObject is ScriptableObject))
            {
                return false;
            }
            if (node is IEnumerable sequence)
            {
                foreach (object element in sequence)
                {
                    if (CostsMorality(element, depth + 1, visited))
                    {
                        return true;
                    }
                }
                return false;
            }
            foreach (FieldInfo field in AccessTools.GetDeclaredFields(node.GetType()).Where(field => !field.IsStatic && !field.FieldType.IsValueType))
            {
                if (CostsMorality(field.GetValue(node), depth + 1, visited))
                {
                    return true;
                }
            }
            return false;
        }
    }

    internal static class WorldLoot
    {
        private static readonly AccessTools.FieldRef<Growable, bool> IsPlayersCrop =
            AccessTools.FieldRefAccess<Growable, bool>("isPlayers");

        private enum ContainerKind
        {
            Body,
            Chest,
            Stealing
        }

        private static LootContainer[] containers = new LootContainer[0];
        private static ItemPickup[] pickups = new ItemPickup[0];

        // A deer loses its AI component when it dies, so containers are classified while the creature lives
        // and the verdict is remembered by instance id.
        private static readonly Dictionary<int, ContainerKind> KindByContainerId = new Dictionary<int, ContainerKind>();
        private static readonly Dictionary<int, bool> IsStealingByPickupId = new Dictionary<int, bool>();
        private static readonly HashSet<string> LoggedNames = new HashSet<string>();

        public static void Rescan()
        {
            containers = UnityEngine.Object.FindObjectsOfType<LootContainer>();
            pickups = UnityEngine.Object.FindObjectsOfType<ItemPickup>();
            foreach (LootContainer container in containers)
            {
                Classify(container);
            }
        }

        private static ContainerKind Classify(LootContainer container)
        {
            int containerId = container.GetInstanceID();
            if (KindByContainerId.TryGetValue(containerId, out ContainerKind kind))
            {
                return kind;
            }
            if (Stealing.IsStealing(container, "onLootEffect"))
            {
                kind = ContainerKind.Stealing;
            }
            else if (container.GetComponentInParent<AIDeer>() != null
                || container.GetComponentInParent<NPCController>() != null
                || container.GetComponentInParent<CharacterBase>() != null
                || IsSpawnedDrop(container))
            {
                kind = ContainerKind.Body;
            }
            else
            {
                kind = ContainerKind.Chest;
            }
            KindByContainerId[containerId] = kind;
            if (LoggedNames.Add("container:" + StripInstanceSuffix(container.name) + ":" + kind))
            {
                object label = AccessTools.Field(typeof(LootContainer), "contextMenuText")?.GetValue(container);
                Plugin.Log.LogInfo($"Container '{container.name}' (label '{label}') classified as {kind.ToString().ToLowerInvariant()}.");
            }
            return kind;
        }

        // Enemies and predators drop a spawned loot bag ("lootBag Wolf(Clone)") instead of carrying a container.
        private static bool IsSpawnedDrop(LootContainer container)
        {
            string name = container.name;
            return name.StartsWith("lootBag", StringComparison.OrdinalIgnoreCase) && name.Contains("(Clone)");
        }

        // "lootBag Wild (12)" -> "lootBag Wild", so each kind of container is logged once.
        private static string StripInstanceSuffix(string name)
        {
            int suffixStart = name.LastIndexOf(" (", StringComparison.Ordinal);
            return suffixStart > 0 && name.EndsWith(")") ? name.Substring(0, suffixStart) : name;
        }

        private static bool IsStealingPickup(ItemPickup pickup)
        {
            int pickupId = pickup.GetInstanceID();
            if (!IsStealingByPickupId.TryGetValue(pickupId, out bool isStealing))
            {
                isStealing = Stealing.IsStealing(pickup, "onItemPickupEffect");
                IsStealingByPickupId[pickupId] = isStealing;
                if (isStealing && LoggedNames.Add("pickup:" + pickup.name))
                {
                    Plugin.Log.LogInfo($"Pickup '{pickup.name}' is stealing, never auto-picked.");
                }
            }
            return isStealing;
        }

        public static void LootAround()
        {
            List<PlayerCharacterController> players = Players();
            if (players.Count == 0)
            {
                return;
            }

            if (Plugin.AutoLootBodies.Value || Plugin.AutoLootChests.Value)
            {
                foreach (LootContainer container in containers)
                {
                    if (container == null || !container.CanInteract())
                    {
                        continue;
                    }
                    float radius;
                    switch (Classify(container))
                    {
                        case ContainerKind.Body when Plugin.AutoLootBodies.Value:
                            radius = Plugin.BodyRadius.Value;
                            break;
                        case ContainerKind.Chest when Plugin.AutoLootChests.Value:
                            radius = Plugin.ChestRadius.Value;
                            break;
                        default:
                            continue;
                    }
                    PlayerCharacterController player = NearestInRange(players, container.transform.position, radius);
                    // Interact only once every item fits, so a full inventory never pops the loot window open.
                    if (player != null && ContainerLooting.TakeItems(container, player))
                    {
                        container.Interact(player);
                    }
                }
            }

            if (Plugin.AutoPickUp.Value)
            {
                foreach (ItemPickup pickup in pickups)
                {
                    if (pickup == null || !pickup.CanInteract() || IsExcludedCrop(pickup) || IsStealingPickup(pickup))
                    {
                        continue;
                    }
                    PlayerCharacterController player = NearestInRange(players, pickup.transform.position, Plugin.PickupRadius.Value);
                    if (player != null)
                    {
                        pickup.Interact(player);
                    }
                }
            }
        }

        private static bool IsExcludedCrop(ItemPickup pickup)
        {
            if (Plugin.IncludeCrops.Value)
            {
                return false;
            }
            Growable growable = pickup.GetComponent<Growable>() ?? pickup.GetComponentInParent<Growable>();
            return growable != null && IsPlayersCrop(growable);
        }

        private static List<PlayerCharacterController> Players()
        {
            List<PlayerCharacterController> players = new List<PlayerCharacterController>(2);
            InputDevicesManager inputDevices = LazyLoadSingleton<InputDevicesManager>.Instance;
            if (inputDevices == null)
            {
                return players;
            }
            for (int playerIndex = 1; playerIndex <= 2; playerIndex++)
            {
                PlayerCharacterController player = inputDevices.GetPlayerCharacterController(playerIndex);
                if (player != null && player.isActiveAndEnabled)
                {
                    players.Add(player);
                }
            }
            return players;
        }

        private static PlayerCharacterController NearestInRange(List<PlayerCharacterController> players, Vector3 position, float radius)
        {
            PlayerCharacterController nearest = null;
            float nearestDistance = radius;
            foreach (PlayerCharacterController player in players)
            {
                float distance = Vector3.Distance(player.transform.position, position);
                if (distance <= nearestDistance)
                {
                    nearest = player;
                    nearestDistance = distance;
                }
            }
            return nearest;
        }
    }

    [HarmonyPatch]
    internal static class LootPatches
    {
        // Take All on open: move items first; vanilla then gives gold and effects, and only shows the loot
        // window when something did not fit.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(LootContainer), nameof(LootContainer.Interact))]
        public static void LootContainerInteractPrefix(LootContainer __instance, Actor actor)
        {
            if (Plugin.TakeAllOnOpen.Value && actor is PlayerCharacterController player && __instance.CanInteract())
            {
                ContainerLooting.TakeItems(__instance, player);
            }
        }
    }
}
