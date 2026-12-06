using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using StatSystem;
using UnityEngine;
using _Mirthwood.Scripts.Demo.Combat;
using _Mirthwood.Scripts.Demo.Menus;
using _Mirthwood.Scripts.Demo.Menus.Views;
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
        public const string PluginVersion = "0.1.6";

        internal static ManualLogSource Log;
        internal static ConfigFile Settings;
        internal static ConfigEntry<float> GlobalPotency;

        private readonly Harmony harmony = new Harmony(PluginGuid);

        private void Awake()
        {
            Log = Logger;
            Settings = Config;
            GlobalPotency = Config.Bind("General", "Global Potency", 1f, new ConfigDescription(
                "Multiplies the bonus of every card, on top of each card's own potency.",
                new AcceptableValueRange<float>(0f, 10f),
                new ConfigurationManagerAttributes { Order = 100 }));
            GlobalPotency.SettingChanged += (sender, args) => CardBonuses.OnPotencyChanged(GlobalPotency);
            harmony.PatchAll(typeof(CardPatches));
            Log.LogInfo($"{PluginName} {PluginVersion} patched {harmony.GetPatchedMethods().Count()} methods.");
        }
    }

    // Read by Configuration Manager through reflection; only the fields used here are declared.
    internal sealed class ConfigurationManagerAttributes
    {
        public int? Order;
    }

    internal static class CardPotency
    {
        private static readonly AccessTools.FieldRef<StatModifier, ModifierData> ModifierDataOf =
            AccessTools.FieldRefAccess<StatModifier, ModifierData>("modifierData");
        private static readonly AccessTools.FieldRef<ModifierData, float> BaseValueOf =
            AccessTools.FieldRefAccess<ModifierData, float>("value");
        private static readonly AccessTools.FieldRef<ModifierData, ModifierType> ModifierTypeOf =
            AccessTools.FieldRefAccess<ModifierData, ModifierType>("type");

        private static readonly Dictionary<int, ConfigEntry<float>> PotencyByCardId = new Dictionary<int, ConfigEntry<float>>();

        // Card entries are bound once the card catalog exists (first refresh), grouped by skill.
        public static void BindCards(IEnumerable<Skill> cards)
        {
            HashSet<string> usedKeys = new HashSet<string>();
            foreach (Skill card in cards.OrderBy(card => card.id))
            {
                if (PotencyByCardId.ContainsKey(card.id))
                {
                    continue;
                }
                string key = SanitizeKey(card.skillTitle);
                if (string.IsNullOrEmpty(key) || !usedKeys.Add(card.category + "/" + key))
                {
                    key = $"{key} ({card.id})";
                }
                ModifierData modifierData = ModifierDataOf(card.statModifier);
                string baseValue = modifierData == null ? "?" : DescribeValue(BaseValueOf(modifierData), ModifierTypeOf(modifierData));
                ConfigEntry<float> potency = Plugin.Settings.Bind(card.category.ToString(), key, 1f, new ConfigDescription(
                    $"{card.statModifier.StatType}, base {baseValue}. Multiplies this card's bonus.",
                    new AcceptableValueRange<float>(0f, 10f),
                    new ConfigurationManagerAttributes { Order = -card.id }));
                potency.SettingChanged += (sender, args) => CardBonuses.OnPotencyChanged(potency);
                PotencyByCardId[card.id] = potency;
            }
        }

        public static float Multiplier(Skill card)
        {
            float cardPotency = PotencyByCardId.TryGetValue(card.id, out ConfigEntry<float> potency) ? potency.Value : 1f;
            return Plugin.GlobalPotency.Value * cardPotency;
        }

        // A fresh modifier per application: ModifierData caches its first Modifier together with the source it
        // was first asked for, so reusing the card's own StatModifier would ignore the source passed afterwards.
        public static StatModifier Scaled(Skill card)
        {
            ModifierData modifierData = ModifierDataOf(card.statModifier);
            if (modifierData == null)
            {
                return card.statModifier;
            }
            float scaledValue = BaseValueOf(modifierData) * Multiplier(card);
            return new StatModifier(card.statModifier.StatType, new ModifierData(scaledValue, ModifierTypeOf(modifierData)));
        }

        public static string Describe(Skill card)
        {
            ModifierData modifierData = ModifierDataOf(card.statModifier);
            if (modifierData == null)
            {
                return card.statModifier.StatType.ToString();
            }
            float multiplier = Multiplier(card);
            string scaled = DescribeValue(BaseValueOf(modifierData) * multiplier, ModifierTypeOf(modifierData));
            return $"{card.statModifier.StatType} {scaled} (x{multiplier.ToString("0.##", CultureInfo.InvariantCulture)})";
        }

        private const string ValueColor = "#B4F0A0";

        // Line appended to the in-game card description, e.g. "+25% Crop Growth Speed (x2)".
        public static string CardTextLine(Skill card)
        {
            ModifierData modifierData = ModifierDataOf(card.statModifier);
            if (modifierData == null)
            {
                return null;
            }
            float multiplier = Multiplier(card);
            string value = DescribeValue(BaseValueOf(modifierData) * multiplier, ModifierTypeOf(modifierData));
            string potency = Mathf.Approximately(multiplier, 1f) ? "" : $" (x{multiplier.ToString("0.##", CultureInfo.InvariantCulture)})";
            return $"<b><color={ValueColor}>{value}</color> {ReadableStatName(card.statModifier.StatType)}</b>{potency}";
        }

        // Short labels for the stats cards use; any other stat falls back to its readable enum name.
        private static readonly Dictionary<StatType, string> ShortStatNames = new Dictionary<StatType, string>
        {
            { StatType.Combat_Armor, "Armor" },
            { StatType.Combat_CritChance, "Crit Chance" },
            { StatType.Combat_DamageMelee, "Melee Damage" },
            { StatType.Combat_DamageRanged, "Ranged Damage" },
            { StatType.Combat_DamageRangedNight_Mult, "Night Ranged Damage" },
            { StatType.Combat_BowDrawSpeed, "Draw Speed" },
            { StatType.Combat_DevestatingBlowChance, "Devastating Blow" },
            { StatType.Combat_RangedPoisonDamage, "Poison Damage" },
            { StatType.Combat_NakedDamage_Mult, "Naked Damage" },
            { StatType.Vitals_MaxHealth, "Max Health" },
            { StatType.Vitals_HungerDrain, "Hunger Drain" },
            { StatType.Vitals_FoodEffectiveness, "Food Effect" },
            { StatType.Crop_GrowthSpeed, "Crop Growth" },
            { StatType.Crop_GrowthSpeedOrchard, "Orchard Growth" },
            { StatType.Crop_YieldAmountChance, "Crop Yield" },
            { StatType.Animal_BondingSpeed, "Bonding Speed" },
            { StatType.Animal_YieldAmountProductsChance, "Animal Products" },
            { StatType.Animal_YieldAmountMeatChance, "Meat Yield" },
            { StatType.Animal_YieldAmountWildDropsChance, "Hunting Drops" },
            { StatType.Resource_YieldAmountWoodChance, "Wood Yield" },
            { StatType.Resource_YieldAmountOreChance, "Ore Yield" },
            { StatType.Resource_YieldAmountGemsChance, "Gem Yield" },
            { StatType.Resource_YieldAmountHerbsChance, "Herb Yield" },
            { StatType.Resource_YieldAmountFishChance, "Fish Yield" },
            { StatType.Trade_PriceModifierSell, "Sell Price" },
            { StatType.Trade_PriceModifierBuy, "Buy Price" },
            { StatType.Craft_ItemRequirements, "Crafting Cost" },
            { StatType.Craft_RefinerSpeed, "Refiner Speed" },
            { StatType.Social_SuccessRateChat, "Chat Success" },
            { StatType.Social_SuccessRateJest, "Jest Success" },
            { StatType.Social_SuccessRateRomance, "Romance Success" },
            { StatType.Social_SuccessRateInfluence, "Influence Success" },
        };

        // Short label if known, else "Combat_DamageSword_Mult" -> "Damage Sword".
        private static string ReadableStatName(StatType statType)
        {
            if (ShortStatNames.TryGetValue(statType, out string shortName))
            {
                return shortName;
            }
            string name = statType.ToString();
            int prefixEnd = name.IndexOf('_');
            if (prefixEnd >= 0)
            {
                name = name.Substring(prefixEnd + 1);
            }
            if (name.EndsWith("Mult"))
            {
                name = name.Substring(0, name.Length - 4).TrimEnd('_');
            }
            name = name.Replace('_', ' ');
            System.Text.StringBuilder readable = new System.Text.StringBuilder(name.Length + 8);
            for (int index = 0; index < name.Length; index++)
            {
                char character = name[index];
                if (index > 0 && char.IsUpper(character) && char.IsLower(name[index - 1]))
                {
                    readable.Append(' ');
                }
                readable.Append(character);
            }
            return readable.ToString();
        }

        private static string DescribeValue(float value, ModifierType modifierType)
        {
            return modifierType == ModifierType.AdditiveMultiplier
                ? (value * 100f).ToString("+0.#;-0.#", CultureInfo.InvariantCulture) + "%"
                : value.ToString("+0.##;-0.##", CultureInfo.InvariantCulture);
        }

        private static string SanitizeKey(string title)
        {
            if (title == null)
            {
                return null;
            }
            char[] forbidden = { '=', '\n', '\t', '\\', '"', '\'', '[', ']' };
            return new string(title.Where(character => !forbidden.Contains(character)).ToArray()).Trim();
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
            CardPotency.BindCards(allCards);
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
                stats.ApplyStats(PassiveSource(card.id), CardPotency.Scaled(card));
            }

            List<Skill> equippedCards = new List<Skill>();
            for (int slotIndex = 0; slotIndex < skillData.handSkills.Length; slotIndex++)
            {
                Skill card = cardCatalog.GetSkill(skillData.handSkills[slotIndex]);
                if (skillData.handSkills[slotIndex] == -1 || card?.statModifier == null)
                {
                    continue;
                }
                stats.ApplyStats(HandSource(slotIndex), CardPotency.Scaled(card));
                equippedCards.Add(card);
            }

            if (logCards)
            {
                Plugin.Log.LogInfo($"{player.name}: {unlockedCards.Count} passive cards, {equippedCards.Count} equipped.");
                foreach (Skill card in unlockedCards)
                {
                    Plugin.Log.LogInfo($"  Passive [{card.id}] {card.skillTitle} ({card.category}): {CardPotency.Describe(card)}");
                }
                foreach (Skill card in equippedCards)
                {
                    Plugin.Log.LogInfo($"  Equipped [{card.id}] {card.skillTitle}: {CardPotency.Describe(card)}");
                }
            }
        }

        public static void OnPotencyChanged(ConfigEntryBase entry)
        {
            int refreshedPlayers = RefreshAllPlayers(logCards: false);
            Plugin.Log.LogDebug($"Potency changed: [{entry.Definition.Section}] {entry.Definition.Key} = {entry.BoxedValue}, refreshed {refreshedPlayers} player(s).");
        }

        public static int RefreshAllPlayers(bool logCards)
        {
            int refreshedPlayers = 0;
            try
            {
                InputDevicesManager inputDevices = LazyLoadSingleton<InputDevicesManager>.Instance;
                for (int playerIndex = 1; playerIndex <= 2; playerIndex++)
                {
                    PlayerCharacterController player = inputDevices?.GetPlayerCharacterController(playerIndex);
                    if (player != null)
                    {
                        Refresh(player, logCards);
                        refreshedPlayers++;
                    }
                }
            }
            catch (Exception exception)
            {
                Plugin.Log.LogWarning($"Card refresh skipped: {exception}");
            }
            return refreshedPlayers;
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

        // The card's description box has rich text off; the value line uses <b>.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(SkillPreviewData), nameof(SkillPreviewData.DisplaySkill))]
        public static void DisplaySkillPrefix(SkillCardView cardView)
        {
            if (cardView?.skillDescription != null)
            {
                cardView.skillDescription.richText = true;
            }
        }

        // Card text: the game only shows a vague sentence, so append the live, potency-scaled value.
        // The description is read each time a card view is filled, so it follows potency changes on redisplay.
        [HarmonyPostfix]
        [HarmonyPatch(typeof(Skill), nameof(Skill.DescriptionLocalized), MethodType.Getter)]
        public static void DescriptionLocalizedPostfix(Skill __instance, ref string __result)
        {
            if (__instance?.statModifier == null || __instance.id == -1)
            {
                return;
            }
            string valueLine = CardPotency.CardTextLine(__instance);
            if (valueLine != null)
            {
                __result = string.IsNullOrEmpty(__result) ? valueLine : __result + "\n" + valueLine;
            }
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
