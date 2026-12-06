using System.Collections.Generic;
using System.Linq;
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
        public const string PluginVersion = "0.1.0";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> TakeAllOnOpen;
        internal static ConfigEntry<bool> AutoLootBodies;
        internal static ConfigEntry<float> BodyRadius;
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
                "Loot animal and enemy bodies in range automatically. Chests and barrels are never auto-looted.");
            BodyRadius = Config.Bind("Containers", "Body Radius", 5f,
                new ConfigDescription("Range for auto-looting bodies.", new AcceptableValueRange<float>(1f, 30f)));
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

    internal static class WorldLoot
    {
        private static readonly AccessTools.FieldRef<Growable, bool> IsPlayersCrop =
            AccessTools.FieldRefAccess<Growable, bool>("isPlayers");

        private static LootContainer[] containers = new LootContainer[0];
        private static ItemPickup[] pickups = new ItemPickup[0];

        // A deer loses its AI component when it dies, so containers are classified while the creature lives
        // and the verdict is remembered by instance id.
        private static readonly Dictionary<int, bool> IsBodyByContainerId = new Dictionary<int, bool>();
        private static readonly HashSet<string> LoggedContainerNames = new HashSet<string>();

        public static void Rescan()
        {
            containers = Object.FindObjectsOfType<LootContainer>();
            pickups = Object.FindObjectsOfType<ItemPickup>();
            foreach (LootContainer container in containers)
            {
                Classify(container);
            }
        }

        private static bool Classify(LootContainer container)
        {
            int containerId = container.GetInstanceID();
            if (IsBodyByContainerId.TryGetValue(containerId, out bool isBody))
            {
                return isBody;
            }
            isBody = container.GetComponentInParent<AIDeer>() != null
                || container.GetComponentInParent<NPCController>() != null
                || container.GetComponentInParent<CharacterBase>() != null;
            IsBodyByContainerId[containerId] = isBody;
            if (LoggedContainerNames.Add(container.name))
            {
                Plugin.Log.LogInfo($"Container '{container.name}' classified as {(isBody ? "body" : "chest")}.");
            }
            return isBody;
        }

        public static void LootAround()
        {
            List<PlayerCharacterController> players = Players();
            if (players.Count == 0)
            {
                return;
            }

            if (Plugin.AutoLootBodies.Value)
            {
                foreach (LootContainer container in containers)
                {
                    if (container == null || !container.CanInteract() || !Classify(container))
                    {
                        continue;
                    }
                    PlayerCharacterController player = NearestInRange(players, container.transform.position, Plugin.BodyRadius.Value);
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
                    if (pickup == null || !pickup.CanInteract() || IsExcludedCrop(pickup))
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
