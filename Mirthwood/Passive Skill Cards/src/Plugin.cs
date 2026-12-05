using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using _Mirthwood.Scripts.Demo.Combat;
using _Mirthwood.Scripts.Demo.Menus;
using _Mirthwood.Scripts.Demo.Utils;
using _Mirthwood.Scripts.Demo.Weather;
using _Mirthwood.Scripts.Runtime.Demo.ScriptableObjects;
using _Mirthwood.Scripts.Runtime.Demo.Skills;
using _Mirthwood.Scripts.Runtime.Demo.Utils;

namespace PassiveSkillCards
{
    // Every unlocked skill card grants its bonus passively; an equipped card grants it once more.
    // The mod owns all card bonuses: vanilla's card stat handling is replaced, with one source object per
    // card (passive) and per hand slot (equipped), so bonuses are removed exactly and never clash with the
    // skill-level bonuses vanilla stores under the same source.
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "fuzen.mirthwood.passiveskillcards";
        public const string PluginName = "Passive Skill Cards";
        public const string PluginVersion = "0.1.0";

        internal static ManualLogSource Log;

        private readonly Harmony harmony = new Harmony(PluginGuid);

        private void Awake()
        {
            Log = Logger;
            harmony.PatchAll(typeof(CardPatches));
            Log.LogInfo($"{PluginName} {PluginVersion} patched {harmony.GetPatchedMethods().Count()} methods.");
        }
    }

    internal static class CardBonuses
    {
        // Stat sources are compared by reference, so each one is a single cached object.
        private static readonly Dictionary<int, object> PassiveSourcesByCardId = new Dictionary<int, object>();
        private static readonly Dictionary<int, object> HandSourcesBySlot = new Dictionary<int, object>();

        private static object PassiveSource(int cardId)
        {
            if (!PassiveSourcesByCardId.TryGetValue(cardId, out object source))
            {
                source = new object();
                PassiveSourcesByCardId[cardId] = source;
            }
            return source;
        }

        private static object HandSource(int slotIndex)
        {
            if (!HandSourcesBySlot.TryGetValue(slotIndex, out object source))
            {
                source = new object();
                HandSourcesBySlot[slotIndex] = source;
            }
            return source;
        }

        public static void Refresh(PlayerCharacterController player, bool logCards)
        {
            Stats stats = player?.Stats;
            PlayerSkillData skillData = player?.SkillData;
            SkillData cardCatalog = SingletonScriptableObject<SkillData>.Instance;
            if (stats == null || skillData == null || cardCatalog?.skills == null)
            {
                return;
            }

            List<Skill> allCards = cardCatalog.skills.Where(card => card != null && card.id != -1 && card.statModifier != null).ToList();
            foreach (Skill card in allCards)
            {
                stats.RemoveStats(PassiveSource(card.id), card.statModifier);
                for (int slotIndex = 0; slotIndex < skillData.handSkills.Length; slotIndex++)
                {
                    stats.RemoveStats(HandSource(slotIndex), card.statModifier);
                }
            }

            List<Skill> unlockedCards = skillData.unlockedSkillIds.Distinct().Select(cardCatalog.GetSkill).Where(card => card?.statModifier != null).ToList();
            foreach (Skill card in unlockedCards)
            {
                stats.ApplyStats(PassiveSource(card.id), card.statModifier);
            }

            List<Skill> equippedCards = new List<Skill>();
            for (int slotIndex = 0; slotIndex < skillData.handSkills.Length; slotIndex++)
            {
                Skill card = cardCatalog.GetSkill(skillData.handSkills[slotIndex]);
                if (skillData.handSkills[slotIndex] == -1 || card?.statModifier == null)
                {
                    continue;
                }
                stats.ApplyStats(HandSource(slotIndex), card.statModifier);
                equippedCards.Add(card);
            }

            if (logCards)
            {
                Plugin.Log.LogInfo($"{player.name}: {unlockedCards.Count} passive cards, {equippedCards.Count} equipped.");
                foreach (Skill card in unlockedCards)
                {
                    Plugin.Log.LogInfo($"  Passive [{card.id}] {card.skillTitle} ({card.category}): {card.statModifier.StatType}");
                }
                foreach (Skill card in equippedCards)
                {
                    Plugin.Log.LogInfo($"  Equipped [{card.id}] {card.skillTitle}: {card.statModifier.StatType}");
                }
            }
        }

        public static void RefreshAllPlayers(bool logCards)
        {
            InputDevicesManager inputDevices = LazyLoadSingleton<InputDevicesManager>.Instance;
            for (int playerIndex = 1; playerIndex <= 2; playerIndex++)
            {
                PlayerCharacterController player = inputDevices.GetPlayerCharacterController(playerIndex);
                if (player != null)
                {
                    Refresh(player, logCards);
                }
            }
        }
    }

    [HarmonyPatch]
    internal static class CardPatches
    {
        // Load: replaces vanilla's hand-only card bonuses.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(PlayerCharacterController), "ApplySkillCardModifiers")]
        public static bool ApplySkillCardModifiersPrefix(PlayerCharacterController __instance)
        {
            CardBonuses.Refresh(__instance, logCards: true);
            return false;
        }

        // Equip and unequip: same slot and cooldown rules as vanilla, stats handled by the mod.
        // Runs last so other mods' prefixes (EasyLife zeroing the swap cooldown) apply first.
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Last)]
        [HarmonyPatch(typeof(PlayerSkillData), "SetHandSkill")]
        public static bool SetHandSkillPrefix(PlayerSkillData __instance, int handIndex, int skillId, int playerIndex, int ___handSwapCooldownDays)
        {
            if (handIndex < 0 || handIndex >= __instance.HandLimit)
            {
                Debug.LogError($"Invalid hand index: {handIndex}");
                return false;
            }
            __instance.handSkills[handIndex] = skillId;
            __instance.handSwapCooldowns[handIndex] = (int)(DayNightCycle.Instance.Now + ___handSwapCooldownDays);
            CardBonuses.Refresh(LazyLoadSingleton<InputDevicesManager>.Instance.GetPlayerCharacterController(playerIndex), logCards: false);
            return false;
        }

        // New unlocks become passive as soon as the unlock screen reveals them.
        [HarmonyPostfix]
        [HarmonyPatch(typeof(SkillsMenuController), "UnlockCards")]
        public static void UnlockCardsPostfix()
        {
            CardBonuses.RefreshAllPlayers(logCards: false);
        }
    }
}
