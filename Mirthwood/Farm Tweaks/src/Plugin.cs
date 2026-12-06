using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using _Mirthwood.Scripts.Demo.Tools;
using _Mirthwood.Scripts.Runtime.Demo.Items.Placement;
using _Mirthwood.Scripts.Runtime.Demo.Spawning;
using _Mirthwood.Scripts.Runtime.Demo.Spawning.Grass;

namespace FarmTweaks
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "fuzen.mirthwood.farmtweaks";
        public const string PluginName = "Farm Tweaks";
        public const string PluginVersion = "0.1.0";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> NoFarmRegrowth;
        internal static ConfigEntry<int> WateringExtraTiles;
        internal static ConfigEntry<float> SickleHarvestRadius;
        internal static ConfigEntry<float> SickleGrassRadius;

        private readonly Harmony harmony = new Harmony(PluginGuid);

        private void Awake()
        {
            Log = Logger;
            NoFarmRegrowth = Config.Bind("Farm", "No Farm Regrowth", true,
                "Herbs, trees, stones and other spawner objects no longer appear inside the farm (the area where building is allowed). What is already there stays.");
            WateringExtraTiles = Config.Bind("Watering Can", "Extra Tiles", 1, new ConfigDescription(
                "Tiles added in each direction to the watered area (1 turns 3x3 into 5x5).",
                new AcceptableValueRange<int>(0, 5)));
            SickleHarvestRadius = Config.Bind("Sickle", "Crop Harvest Radius", 2f, new ConfigDescription(
                "Multiplier on the radius of crops harvested in one swing.",
                new AcceptableValueRange<float>(1f, 5f)));
            SickleGrassRadius = Config.Bind("Sickle", "Grass Cut Radius", 2f, new ConfigDescription(
                "Multiplier on the grass-cutting radius (1.25 in vanilla).",
                new AcceptableValueRange<float>(1f, 5f)));

            harmony.PatchAll(typeof(FarmRegrowthPatches));
            harmony.PatchAll(typeof(WateringCanPatches));
            harmony.PatchAll(typeof(SicklePatches));
            Log.LogInfo($"{PluginName} {PluginVersion} patched {harmony.GetPatchedMethods().Count()} methods.");
        }
    }

    internal static class ToolBuffers
    {
        // Tool queries fill a fixed 50-collider buffer; larger areas need room for more hits.
        private static readonly AccessTools.FieldRef<Tool, Collider[]> ResultsOf = AccessTools.FieldRefAccess<Tool, Collider[]>("_results");
        private const int BufferSize = 256;

        public static void Ensure(Tool tool)
        {
            if (ResultsOf(tool) == null || ResultsOf(tool).Length < BufferSize)
            {
                ResultsOf(tool) = new Collider[BufferSize];
            }
        }
    }

    // ---------- Farm Regrowth ----------

    internal static class FarmZones
    {
        private const float RefreshIntervalSeconds = 5f;
        private const float Margin = 1f;

        private static readonly List<PlacementAllowedTrigger> Triggers = new List<PlacementAllowedTrigger>();
        private static readonly List<Bounds> Zones = new List<Bounds>();
        private static float nextRefreshTime;
        private static string lastLoggedZones;

        public static bool Contains(Vector3 point)
        {
            Refresh();
            foreach (Bounds zone in Zones)
            {
                if (point.x >= zone.min.x - Margin && point.x <= zone.max.x + Margin && point.z >= zone.min.z - Margin && point.z <= zone.max.z + Margin)
                {
                    return true;
                }
            }
            return false;
        }

        private static void Refresh()
        {
            bool triggerLost = Triggers.Any(trigger => trigger == null);
            if (!triggerLost && Time.realtimeSinceStartup < nextRefreshTime)
            {
                return;
            }
            nextRefreshTime = Time.realtimeSinceStartup + RefreshIntervalSeconds;
            Triggers.Clear();
            Triggers.AddRange(Object.FindObjectsOfType<PlacementAllowedTrigger>());
            Zones.Clear();
            foreach (PlacementAllowedTrigger trigger in Triggers)
            {
                foreach (Collider collider in trigger.GetComponents<Collider>())
                {
                    if (collider.enabled)
                    {
                        Zones.Add(collider.bounds);
                    }
                }
            }
            string description = string.Join("; ", Zones.Select(zone =>
                string.Format(CultureInfo.InvariantCulture, "center ({0:0}, {1:0}) size {2:0}x{3:0}", zone.center.x, zone.center.z, zone.size.x, zone.size.z)));
            if (description != lastLoggedZones)
            {
                lastLoggedZones = description;
                Plugin.Log.LogInfo($"Farm zones found: {Zones.Count}{(Zones.Count > 0 ? " - " + description : "")}");
            }
        }
    }

    [HarmonyPatch]
    internal static class FarmRegrowthPatches
    {
        // Every spawn (regular top-up, first spawn and the seasonal re-roll) picks its spot through this check.
        [HarmonyPostfix]
        [HarmonyPatch(typeof(Spawner), "IsValidLocation")]
        public static void IsValidLocationPostfix(Vector3 spawnPosition, ref bool __result)
        {
            if (__result && Plugin.NoFarmRegrowth.Value && FarmZones.Contains(spawnPosition))
            {
                __result = false;
            }
        }
    }

    // ---------- Watering Can ----------

    [HarmonyPatch]
    internal static class WateringCanPatches
    {
        private static Vector2 ExtraHalfSize => new Vector2(Grid.GridSize.x, Grid.GridSize.z) * Plugin.WateringExtraTiles.Value;

        // Area used by the watering check, the overlap query and the preview.
        [HarmonyPostfix]
        [HarmonyPatch(typeof(WateringPot), nameof(WateringPot.WateringHalfSize))]
        public static void WateringHalfSizePostfix(ref Vector2 __result)
        {
            __result += ExtraHalfSize;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(WateringPot), "FindWaterablesInArea")]
        public static void FindWaterablesInAreaPrefix(WateringPot __instance)
        {
            ToolBuffers.Ensure(__instance);
        }

        // The preview is scaled relative to the level-1 area, which the postfix above also enlarges.
        // Rescale it once so it matches the real area again.
        private static readonly AccessTools.FieldRef<WateringPot, Transform> PreviewOf = AccessTools.FieldRefAccess<WateringPot, Transform>("_waterPreview");
        private static readonly HashSet<int> CorrectedPreviewIds = new HashSet<int>();

        [HarmonyPostfix]
        [HarmonyPatch(typeof(WateringPot), "UseWateringPot", MethodType.Enumerator)]
        public static void UseWateringPotMoveNextPostfix(object __instance)
        {
            WateringPot wateringPot = Traverse.Create(__instance).Field("<>4__this").GetValue<WateringPot>();
            Transform preview = wateringPot != null ? PreviewOf(wateringPot) : null;
            if (preview == null || !CorrectedPreviewIds.Add(preview.GetInstanceID()))
            {
                return;
            }
            Vector2 enlargedLevelOne = WateringPot.WateringHalfSize(1);
            Vector2 vanillaLevelOne = enlargedLevelOne - ExtraHalfSize;
            Vector3 scale = preview.localScale;
            scale.x *= enlargedLevelOne.x / vanillaLevelOne.x;
            scale.z *= enlargedLevelOne.y / vanillaLevelOne.y;
            preview.localScale = scale;
        }
    }

    // ---------- Sickle ----------

    [HarmonyPatch]
    internal static class SicklePatches
    {
        private static readonly AccessTools.FieldRef<Tool, float> UseRadiusOf = AccessTools.FieldRefAccess<Tool, float>("useRadius");

        // Crops are found with the tool's use radius during Use; widen it for the call only.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(Scythe), nameof(Scythe.Use))]
        public static void UsePrefix(Scythe __instance, out float __state)
        {
            __state = UseRadiusOf(__instance);
            ToolBuffers.Ensure(__instance);
            UseRadiusOf(__instance) = __state * Plugin.SickleHarvestRadius.Value;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Scythe), nameof(Scythe.Use))]
        public static void UsePostfix(Scythe __instance, float __state)
        {
            UseRadiusOf(__instance) = __state;
        }

        // Only the sickle calls these; it always passes the fixed 1.25 radius.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(GrassManager), nameof(GrassManager.CanCutGrassAtPlayer))]
        public static void CanCutGrassAtPlayerPrefix(ref float size)
        {
            size *= Plugin.SickleGrassRadius.Value;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(GrassManager), nameof(GrassManager.CutGrassAtPlayer))]
        public static void CutGrassAtPlayerPrefix(ref float size)
        {
            size *= Plugin.SickleGrassRadius.Value;
        }
    }
}
