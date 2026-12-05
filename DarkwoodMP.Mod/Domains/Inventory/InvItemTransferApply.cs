using System.Collections.Generic;
using DWMPHorde.Networking;

namespace DWMPHorde.Sync
{
    /// <summary>
    /// Absolute durability + magazine ammo + shouldBeActive after peer createItem(…, 1f, …).
    /// createItem maps Amount→ammo for hasAmmo firearms; always overwrite ammo when
    /// hasAmmo so empty mags (Ammo=0 on wire) stay empty instead of Amount=1.
    /// Durability on the wire is absolute — assign even when 0 (broken item).
    /// shouldBeActive mirrors ClientStateBackup for flashlight on/off.
    /// </summary>
    internal static class InvItemTransferApply
    {
        internal static void ApplyMeta(InvItemClass item, float durability, int ammo, bool shouldBeActive)
        {
            if (InvItemClass.isNull(item))
                return;
            item.durability = durability;
            if (item.baseClass != null && item.baseClass.hasAmmo)
                item.ammo = ammo;
            item.shouldBeActive = shouldBeActive;
            // The icon was built by createItem with full durability before this ran:
            // refresh now or the container/workbench keeps showing a full bar until
            // the stack is grabbed back.
            try { item.refresh(); } catch (System.Exception ex) { DWMPHorde.Logging.ModLog.Swallowed(ex); }
        }

        // v1.1g repurposes this field as a percentage for the mounted flashlight.
        internal static bool HasMountedFlashlight(InvItemClass item)
            => InstalledGame.IsNightmare && !InvItemClass.isNull(item) && item.baseClass != null && item.baseClass.isFirearm
                && item.upgrades?.Exists(upgrade => upgrade != null && upgrade.name == "itemUpgrade_hardened") == true;

        internal static float MountedLightCharge(InvItemClass item)
            => HasMountedFlashlight(item) ? UnityEngine.Mathf.Clamp(item.timeDeactivated, 0f, 100f) : -1f;

        internal static void ApplyMountedLightCharge(InvItemClass item, float charge)
        {
            if (charge >= 0f && charge <= 100f && HasMountedFlashlight(item))
                item.timeDeactivated = charge;
        }

        internal static NightmareItemExtras CaptureExtras(InvItemClass item)
        {
            if (!InstalledGame.IsNightmare || InvItemClass.isNull(item))
                return default;
            var modifiers = new List<NightmareItemModifier>();
            if (item.modifiers != null)
            {
                foreach (InvItemModifier modifier in item.modifiers)
                {
                    if (modifier == null)
                        continue;
                    var entry = new NightmareItemModifier
                    {
                        Type = (int)modifier.type,
                        StrengthType = (int)modifier.strengthType,
                        Strength = modifier.strength,
                        IsAttachment = modifier.isAttachment
                    };
                    if (entry.IsValid && modifiers.Count < NightmareItemExtras.MaxModifiers)
                        modifiers.Add(entry);
                }
            }
            return new NightmareItemExtras
            {
                Present = true,
                RecipeTag = !item.isRecipe && item.recipeFor?.Length <= NightmareItemExtras.MaxTagLength ? item.recipeFor : null,
                Quality = (int)item.modifierQuality,
                UsedRecipe = item.usedRecipe,
                Uses = !item.isRecipe && item.baseClass != null && !item.baseClass.hasAmmo ? (int?)item.ammo : null,
                Modifiers = modifiers.ToArray()
            };
        }

        internal static void ApplyExtras(InvItemClass item, NightmareItemExtras extras)
        {
            if (!InstalledGame.IsNightmare || !extras.Present || InvItemClass.isNull(item))
                return;
            if (!item.isRecipe && (extras.RecipeTag == null || extras.RecipeTag.Length <= NightmareItemExtras.MaxTagLength))
                item.recipeFor = extras.RecipeTag;
            if (System.Enum.IsDefined(typeof(InvItem.ModifierQuality), extras.Quality))
                item.modifierQuality = (InvItem.ModifierQuality)extras.Quality;
            CraftingRecipes cr = item.baseClass != null ? item.baseClass.GetComponent<CraftingRecipes>() : null;
            if (extras.UsedRecipe >= 0 && cr != null && cr.recipes != null && cr.recipes.Count > extras.UsedRecipe)
                item.usedRecipe = extras.UsedRecipe;
            if (extras.Uses is int uses && uses >= 0 && !item.isRecipe && item.baseClass != null && !item.baseClass.hasAmmo)
                item.ammo = uses;
            if (extras.Modifiers == null || extras.Modifiers.Length > NightmareItemExtras.MaxModifiers)
                return;
            if (item.modifiers == null)
                item.modifiers = new List<InvItemModifier>();
            item.modifiers.Clear();
            foreach (NightmareItemModifier entry in extras.Modifiers)
            {
                if (entry.IsValid)
                {
                    item.modifiers.Add(new InvItemModifier
                    {
                        type = (InvItemModifier.Type)entry.Type,
                        strengthType = (InvItemModifier.Strength)entry.StrengthType,
                        strength = entry.Strength,
                        isAttachment = entry.IsAttachment
                    });
                }
            }
        }

        internal static bool TagsMatch(InvItemClass item, NightmareItemExtras extras)
            => !InstalledGame.IsNightmare || !extras.Present || item.isRecipe
                || string.Equals(item.recipeFor ?? "", extras.RecipeTag ?? "", System.StringComparison.Ordinal);

        internal static bool IdentityMatches(InvItemClass item, NightmareItemExtras extras, string[] upgrades)
        {
            if (!InstalledGame.IsNightmare || !extras.Present)
                return true;
            if (InvItemClass.isNull(item) || !TagsMatch(item, extras)
                || (int)item.modifierQuality != extras.Quality || item.usedRecipe != extras.UsedRecipe
                || (extras.Uses.HasValue && item.ammo != extras.Uses.Value))
                return false;
            var actual = CaptureExtras(item).Modifiers;
            var expected = extras.Modifiers;
            if (actual.Length != (expected?.Length ?? 0))
                return false;
            for (int i = 0; i < actual.Length; i++)
            {
                if (actual[i].Type != expected[i].Type || actual[i].StrengthType != expected[i].StrengthType
                    || actual[i].Strength != expected[i].Strength || actual[i].IsAttachment != expected[i].IsAttachment)
                    return false;
            }
            var actualUpgrades = InvItemUpgradeWire.CollectNames(item);
            int upgradeCount = actualUpgrades?.Length ?? 0;
            if (upgradeCount != (upgrades?.Length ?? 0))
                return false;
            for (int i = 0; i < upgradeCount; i++)
            {
                if (actualUpgrades[i] != upgrades[i])
                    return false;
            }
            return true;
        }
    }
}
