using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using _Mirthwood.Scripts.Demo.Crafting;
using _Mirthwood.Scripts.Demo.Tools;
using _Mirthwood.Scripts.Runtime.Demo.Items.Placement;
using _Mirthwood.Scripts.Runtime.Demo.Minigame;
using _Mirthwood.Scripts.Runtime.Demo.Spawning;
using _Mirthwood.Scripts.Runtime.Demo.Spawning.Grass;

namespace FarmTweaks
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "fuzen.mirthwood.farmtweaks";
        public const string PluginName = "Farm Tweaks";
        public const string PluginVersion = "1.1.0";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> NoFarmRegrowth;
        internal static ConfigEntry<int> WateringExtraTiles;
        internal static ConfigEntry<float> SickleHarvestRadius;
        internal static ConfigEntry<float> SickleGrassRadius;
        internal static ConfigEntry<int> ProcessorMaxPerClick;
        internal static ConfigEntry<float> MinigameZoneSize;
        internal static ConfigEntry<float> MinigameZoneSpeed;
        internal static ConfigEntry<float> MinigameCatchSpeed;
        internal static ConfigEntry<float> MinigameDrainSpeed;
        internal static ConfigEntry<float> MinigamePullWindow;
        internal static ConfigEntry<bool> MinigameSkipFishing;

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

            ProcessorMaxPerClick = Config.Bind("Processors", "Max per Click", 100, new ConfigDescription(
                "Batches queued by one click on a recipe, stopping early when the queue is full or ingredients or fuel run out. 1 is vanilla.",
                new AcceptableValueRange<int>(1, 100)));

            MinigameZoneSize = Config.Bind("Minigame", "Target Zone Size", 1.5f, new ConfigDescription(
                "Multiplier on the zone the needle must stay in, for fishing and jousting. 1 is vanilla.",
                new AcceptableValueRange<float>(1f, 4f)));
            MinigameZoneSpeed = Config.Bind("Minigame", "Zone Speed", 0.75f, new ConfigDescription(
                "Multiplier on how fast the zone moves, for fishing and jousting. 1 is vanilla.",
                new AcceptableValueRange<float>(0.1f, 1f)));
            MinigameCatchSpeed = Config.Bind("Minigame", "Catch Speed", 1.5f, new ConfigDescription(
                "Fishing: multiplier on how fast the catch bar fills. 1 is vanilla.",
                new AcceptableValueRange<float>(1f, 5f)));
            MinigameDrainSpeed = Config.Bind("Minigame", "Drain Speed", 0.5f, new ConfigDescription(
                "Fishing: multiplier on how fast the catch bar drains outside the zone. 0 means the fish can't escape. 1 is vanilla.",
                new AcceptableValueRange<float>(0f, 1f)));
            MinigamePullWindow = Config.Bind("Minigame", "Pull Window", 1.5f, new ConfigDescription(
                "Multiplier on the timing window for a Strong Pull, for fishing and jousting. 1 is vanilla.",
                new AcceptableValueRange<float>(1f, 4f)));
            MinigameSkipFishing = Config.Bind("Minigame", "Skip Fishing Minigame", false,
                "Every bite is caught at once, without the minigame.");

            harmony.PatchAll(typeof(FarmRegrowthPatches));
            harmony.PatchAll(typeof(ProcessorPatches));
            harmony.PatchAll(typeof(WateringCanPatches));
            harmony.PatchAll(typeof(SicklePatches));
            harmony.PatchAll(typeof(MinigamePatches));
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

    // ---------- Processors ----------

    [HarmonyPatch]
    internal static class ProcessorPatches
    {
        private static readonly AccessTools.FieldRef<RefinerUIWindow, Refiner> RefinerOf = AccessTools.FieldRefAccess<RefinerUIWindow, Refiner>("_refiner");
        private static readonly System.Action<RefinerUIWindow, RefinerRecipe> SelectRecipe =
            AccessTools.MethodDelegate<System.Action<RefinerUIWindow, RefinerRecipe>>(AccessTools.Method(typeof(RefinerUIWindow), "OnRecipeSelected"));
        private static bool repeating;

        // A click runs vanilla's single-batch step once; repeat that same step (queue space, ingredient, fuel
        // checks, fuel cost, UI refresh and recipe-started event included) until it stops queueing.
        [HarmonyPostfix]
        [HarmonyPatch(typeof(RefinerUIWindow), "OnRecipeSelected")]
        public static void OnRecipeSelectedPostfix(RefinerUIWindow __instance, RefinerRecipe recipe)
        {
            if (repeating)
            {
                return;
            }
            repeating = true;
            try
            {
                for (int batch = 1; batch < Plugin.ProcessorMaxPerClick.Value; batch++)
                {
                    Refiner refiner = RefinerOf(__instance);
                    if (refiner == null || refiner.QueueCount >= refiner.Data.maxQueue)
                    {
                        break;
                    }
                    int queuedBefore = refiner.QueueCount;
                    SelectRecipe(__instance, recipe);
                    if (refiner.QueueCount <= queuedBefore)
                    {
                        break;
                    }
                }
            }
            finally
            {
                repeating = false;
            }
        }
    }

    // ---------- Minigame ----------

    [HarmonyPatch]
    internal static class MinigamePatches
    {
        private static readonly System.Func<object, object> CloneOf =
            AccessTools.MethodDelegate<System.Func<object, object>>(AccessTools.Method(typeof(object), "MemberwiseClone"));
        private const float MaxZoneSize = 0.75f;

        // Fishing and jousting share this minigame. Fishing passes a fresh copy, but jousting passes its own
        // settings object every pass, so the eased settings are always a clone. Fishing repositions the
        // minigame; jousting doesn't.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(MiniGameMenuController), nameof(MiniGameMenuController.RunMiniGame))]
        public static void RunMiniGamePrefix(ref MiniGameSettings data, bool reposition)
        {
            if (data == null)
            {
                return;
            }
            bool isFishing = reposition;
            MiniGameSettings eased = (MiniGameSettings)CloneOf(data);

            eased.rotationTargetAreaSize = Mathf.Min(eased.rotationTargetAreaSize * Plugin.MinigameZoneSize.Value,
                Mathf.Max(MaxZoneSize, data.rotationTargetAreaSize));
            eased.rotationSpeedMin *= Plugin.MinigameZoneSpeed.Value;
            eased.rotationSpeedMax *= Plugin.MinigameZoneSpeed.Value;
            eased.boostSuccessThreshold = 1f + (eased.boostSuccessThreshold - 1f) * Plugin.MinigamePullWindow.Value;
            eased.boostPartialSuccessThreshold = 1f + (eased.boostPartialSuccessThreshold - 1f) * Plugin.MinigamePullWindow.Value;

            // Jousting scores a pass against its own unscaled boost score, so the score knobs stay fishing-only.
            if (isFishing)
            {
                eased.rotationScorePerSecond *= Plugin.MinigameCatchSpeed.Value;
                eased.boostSuccessScore *= Plugin.MinigameCatchSpeed.Value;
                eased.rotationScoreLossPerSecond *= Plugin.MinigameDrainSpeed.Value;
                if (Plugin.MinigameSkipFishing.Value)
                {
                    // The score starts at 1, so the first frame already counts as a catch.
                    eased.KeepScore = true;
                    eased.ScoreSuccess = 0f;
                }
            }
            data = eased;
        }
    }
}
