using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using _Mirthwood.Scripts.Demo.Combat;

namespace BetterArchery
{
    // Vanilla aims a player arrow at a ground point 1.25x past the picked target, at foot height, so the arc is
    // usually still above the target when it reaches it. This ends the arc on the target's body instead and
    // strengthens the existing in-flight homing. Gamepad and mouse alike: both go through BowController's
    // target pick, which this mod leaves untouched.
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "fuzen.mirthwood.betterarchery";
        public const string PluginName = "Better Archery";
        public const string PluginVersion = "0.1.0";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> ArcEndsOnTarget;
        internal static ConfigEntry<float> HomingStrength;
        internal static ConfigEntry<bool> ApplyToEnemies;

        private readonly Harmony harmony = new Harmony(PluginGuid);

        private void Awake()
        {
            Log = Logger;
            ArcEndsOnTarget = Config.Bind("General", "Arc Ends on Target", true,
                "When the bow picks a target, the arrow's arc lands on the target's body instead of past its feet.");
            HomingStrength = Config.Bind("General", "Homing Strength", 2f, new ConfigDescription(
                "How fast an arrow steers toward a moving target during flight. Vanilla is 0.1 (barely any). 0 disables homing.",
                new AcceptableValueRange<float>(0f, 10f)));
            ApplyToEnemies = Config.Bind("General", "Apply to Enemies", false,
                "Also apply these fixes to arrows shot by enemy archers.");
            harmony.PatchAll(typeof(ArrowPatches));
            Log.LogInfo($"{PluginName} {PluginVersion} patched {harmony.GetPatchedMethods().Count()} methods.");
        }
    }

    [HarmonyPatch]
    internal static class ArrowPatches
    {
        private static readonly AccessTools.FieldRef<Arrow, Transform> TargetOf = AccessTools.FieldRefAccess<Arrow, Transform>("_target");
        private static readonly AccessTools.FieldRef<Arrow, Collider> TargetColliderOf = AccessTools.FieldRefAccess<Arrow, Collider>("_targetCollider");
        private static readonly AccessTools.FieldRef<Arrow, Vector3> StartPositionOf = AccessTools.FieldRefAccess<Arrow, Vector3>("_startPosition");
        private static readonly AccessTools.FieldRef<Arrow, Vector3> EndPositionOf = AccessTools.FieldRefAccess<Arrow, Vector3>("_endPosition");
        private static readonly AccessTools.FieldRef<Arrow, float> ArrowSpeedOf = AccessTools.FieldRefAccess<Arrow, float>("arrowSpeed");
        private static readonly AccessTools.FieldRef<Arrow, float> GravityOf = AccessTools.FieldRefAccess<Arrow, float>("gravity");
        private static readonly AccessTools.FieldRef<Arrow, float> FlightDurationOf = AccessTools.FieldRefAccess<Arrow, float>("flightDuration");
        private static readonly AccessTools.FieldRef<Arrow, float> InitialVerticalVelocityOf = AccessTools.FieldRefAccess<Arrow, float>("initialVerticalVelocity");

        // Minimum horizontal distance for the arc; a target practically on top of the archer keeps vanilla's path.
        private const float MinimumHorizontalDistance = 0.5f;

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Arrow), nameof(Arrow.Fire))]
        public static void FirePostfix(Arrow __instance, GameObject owner)
        {
            bool shotByPlayer = owner != null && owner.GetComponent<PlayerCharacterController>() != null;
            if (!shotByPlayer && !Plugin.ApplyToEnemies.Value)
            {
                return;
            }

            __instance.magnetism = Plugin.HomingStrength.Value;

            Transform target = TargetOf(__instance);
            if (!Plugin.ArcEndsOnTarget.Value || target == null)
            {
                return;
            }
            Collider targetCollider = TargetColliderOf(__instance);
            Vector3 aimPoint = targetCollider != null ? targetCollider.bounds.center : target.position + Vector3.up;

            Vector3 startPosition = StartPositionOf(__instance);
            float horizontalDistance = new Vector3(aimPoint.x - startPosition.x, 0f, aimPoint.z - startPosition.z).magnitude;
            if (horizontalDistance < MinimumHorizontalDistance)
            {
                return;
            }

            // Same ballistic setup as Arrow.Fire, aimed at the body center.
            float flightDuration = horizontalDistance / ArrowSpeedOf(__instance);
            float gravity = GravityOf(__instance);
            float heightDifference = aimPoint.y - startPosition.y;
            EndPositionOf(__instance) = aimPoint;
            FlightDurationOf(__instance) = flightDuration;
            InitialVerticalVelocityOf(__instance) = (heightDifference - 0.5f * gravity * flightDuration * flightDuration) / flightDuration * __instance.arcFactor;
        }
    }
}
