using System;

namespace DWMPHorde
{
    internal static class NightmareCampaignPolicy
    {
        internal const int Hard = 10;
        internal const int Nightmare = 20;

        internal static float FirearmAlertRange(float baseRange, bool nightmare, bool silenced, int pellets, int clipSize)
            => nightmare && silenced && (pellets >= 8 || clipSize == 1) ? baseRange * 0.6f : baseRange;

        internal static bool ShouldSeedWorkbench(int day, int chapter, int level, int hideout)
            => day == 1 && chapter < 2 && level <= 1 && hideout == 1;

        internal static int WorkbenchCapacity(int level, int preference, int capacity)
            => level >= 4 && level != 5 && level != 7 && preference == 0 && capacity < 60
                ? Math.Min(capacity + 6, 60) : capacity;

        internal static bool BenchBonusEligible(int level, int preference, bool firearm, int value, string product)
            => level > 1 && preference == 1 && ((firearm && value < 200) || product == "torch");

        internal static int BenchRefundAmount(int level, int preference, string product)
        {
            if (level <= 5 || preference != 2)
                return 0;
            return product == "noiseLure" ? 5 : product == "barrelExploding" || product == "gasBottle" ? 1 : 0;
        }

        internal static bool ThrowableSinks(bool waterRipple, int damage) => waterRipple && damage < 30;

        internal static float ThrowableImpactDamage(float scaledDamage, int baseDamage, bool upgradedSweater)
            => upgradedSweater ? baseDamage * 0.75f : scaledDamage;

        internal static int StackCapacity(int baseCapacity, bool stackable, bool ammo, bool strong)
        {
            if (!stackable)
                return 1;
            if (!strong)
                return Math.Max(1, baseCapacity);
            if (baseCapacity < 5)
                return ammo ? 3 : 4;
            switch (baseCapacity)
            {
                case 5: return 6;
                case 10: return 12;
                case 15: return 20;
                case 50: return 60;
                default: return baseCapacity;
            }
        }

        internal readonly struct ToolMutation
        {
            internal readonly bool IsApplicable;
            internal readonly float? Durability;
            internal readonly float? Charge;
            internal readonly string RecipeTag;

            internal ToolMutation(float? durability = null, float? charge = null, string recipeTag = null)
            {
                IsApplicable = true;
                Durability = durability;
                Charge = charge;
                RecipeTag = recipeTag;
            }

            internal bool ChangesItem => Durability.HasValue || Charge.HasValue || RecipeTag != null;
        }

        internal static ToolMutation ResolveToolMutation(string tool, string target, bool meleeOrArmor,
            bool firearm, bool flashlight, bool mountedFlashlight, float durability, float maxDurability,
            float charge, string recipeTag)
        {
            switch (tool)
            {
                case "toolbox" when meleeOrArmor || target == "rubberBoots" || target == "gasmask":
                    bool partialRepair = target == "axe" || target == "shovel" || target == "sweater";
                    return new ToolMutation(durability: durability == maxDurability ? (float?)null
                        : partialRepair ? Math.Min(maxDurability, durability + maxDurability * 0.7f) : maxDurability);
                case "acid" when firearm:
                    return new ToolMutation(recipeTag: recipeTag == "upgradeTool" ? null : "upgradeTool");
                case "battery9v" when mountedFlashlight:
                    return new ToolMutation(charge: charge < 97f ? 100f : (float?)null);
                case "battery9v" when flashlight || target == "electronics":
                    return new ToolMutation(durability: durability < maxDurability - 6f ? maxDurability : (float?)null);
                default:
                    return default;
            }
        }

        internal static bool IsIronman(int difficulty, bool backerOnlyContent)
            => difficulty == Nightmare && backerOnlyContent;

        internal static int StartingLives(int difficulty, bool backerOnlyContent, bool trueIronman,
            bool supernature, bool expanded, bool gungHo, int mutator, int prefabLives)
        {
            if (difficulty < Hard)
                return prefabLives;
            int lives = difficulty > Hard ? 5 : 7;
            if (supernature)
                lives = 4;
            if (expanded || gungHo)
                lives = 3;
            if (IsIronman(difficulty, backerOnlyContent))
                lives = 1;
            if (mutator == 9 && !trueIronman)
                lives++;
            return lives;
        }

        // RN uses the sign for the selected syringe. The native oven caps its magnitude.
        internal static int? ValidSyringeProgress(int? progress)
            => progress >= -13500 && progress <= 13500 ? progress : null;

        internal static int SyringeProgressForLoad(int? playerBackup, int? playerCheckpoint)
            => ValidSyringeProgress(playerBackup) ?? ValidSyringeProgress(playerCheckpoint) ?? 0;

        internal static float SkillSeed(Guid campaign)
            => (float)Math.Max(new Random(BitConverter.ToInt32(campaign.ToByteArray(), 0)).NextDouble(), 1.0 / int.MaxValue);

        internal const float MaxClockHoldSeconds = 90f;

        internal static bool TryParseClockHoldSeconds(string payload, out float seconds)
        {
            if (float.TryParse(payload, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out seconds)
                && !float.IsNaN(seconds) && !float.IsInfinity(seconds)
                && seconds >= 0f && seconds <= MaxClockHoldSeconds)
                return true;
            seconds = 0f;
            return false;
        }

        internal static bool IsClockHoldActive(float until, float now) => until > now;

        internal static bool IsWeakOvenNight(int day, int hideoutId, int difficulty, int month)
        {
            if (hideoutId <= 0)
                return false;
            return day == 33
                || day == 41
                || day == month * 2 + 3
                || (hideoutId == 3 && day % 2 == 1 && day % 3 == 0)
                || (day == month - 2 && difficulty == Nightmare);
        }

        internal static int LureDrain(int amountToRemove, int difficulty, float eaterMaxHealth, bool isDog)
        {
            int sizeBonus = 1;
            if (!isDog)
            {
                if (eaterMaxHealth > 80f) sizeBonus = 10;
                else if (eaterMaxHealth > 60f) sizeBonus = 7;
                else if (eaterMaxHealth > 45f) sizeBonus = 2;
            }
            return amountToRemove * difficulty + sizeBonus;
        }

        internal static string RollGeneratorExamineReward(float roll1, float roll2)
        {
            if (roll1 < 0.4f)
                return "playerUpgradeIngredient";
            if (roll2 < 0.3f)
                return "ring2";
            return "chitin";
        }

        internal static float ComputeBloodScaleRatio(float currentScaleX, float baseScaleX)
        {
            if (float.IsNaN(currentScaleX) || float.IsInfinity(currentScaleX)
                || float.IsNaN(baseScaleX) || float.IsInfinity(baseScaleX)
                || baseScaleX <= 0.001f || currentScaleX <= 0f)
                return 1f;
            float ratio = currentScaleX / baseScaleX;
            if (ratio < 0.25f) return 0.25f;
            if (ratio > 2f) return 2f;
            return ratio;
        }

        internal static bool IsCapturableLocationMutationPrefabPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;
            if (path.StartsWith("Characters/", StringComparison.OrdinalIgnoreCase))
                return false;
            if (path.StartsWith("UI/", StringComparison.OrdinalIgnoreCase))
                return false;
            if (path.Equals("tk2dTextMesh", StringComparison.OrdinalIgnoreCase))
                return false;
            if (path.StartsWith("Audio/", StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        internal static bool AllowNightmareDaytimeShadow(bool nightmare, bool isAfterNight)
            => nightmare && !isAfterNight;

        internal static float RunFootstepAlertRange(bool nightmare, bool flatFoot)
            => nightmare && flatFoot ? 450f : 350f;

        internal static float RunFootstepVolumeModifier(bool nightmare, bool flatFoot)
            => nightmare ? (flatFoot ? 1.6f : 1.4f) : 1.5f;

        internal static bool ShouldReleaseLevelingHold(bool forceHide, bool skillsMenuOpen,
            bool wantToLevel, bool activeInHierarchy, bool openedAndTweened)
            => forceHide || (!skillsMenuOpen && !wantToLevel && activeInHierarchy && openedAndTweened);

        internal static bool IsChasingBlackChomper(string objectName, bool alive, bool activeInHierarchy,
            bool chasingTarget, bool targetMatchesProxy, bool inPersonalPad)
            => !inPersonalPad && alive && activeInHierarchy && chasingTarget && targetMatchesProxy
                && string.Equals(objectName, "ChomperBlack", StringComparison.Ordinal);

        internal static string ResolveClientNightChomperTrack(bool isDay, bool isNightmareDifficulty,
            bool isRaining, float playerHealth, bool chasedByBlackChomper, string currentTrack)
        {
            if (isDay || !isNightmareDifficulty)
                return null;
            if (isRaining)
                return string.Equals(currentTrack, "Trumpet", StringComparison.Ordinal) ? "glos" : null;
            if (chasedByBlackChomper && playerHealth > 0f)
                return "Trumpet";
            if (string.Equals(currentTrack, "Trumpet", StringComparison.Ordinal))
                return "nightMusic";
            return null;
        }

        internal static bool TryExtractUniformSpriteTint(float[] rgba,
            out float r, out float g, out float b, out float a)
        {
            r = g = b = a = 1f;
            if (rgba == null || rgba.Length < 4 || (rgba.Length & 3) != 0)
                return false;
            float r0 = rgba[0], g0 = rgba[1], b0 = rgba[2], a0 = rgba[3];
            const float eps = 0.01f;
            if (Math.Abs(r0 - 1f) <= eps && Math.Abs(g0 - 1f) <= eps
                && Math.Abs(b0 - 1f) <= eps && Math.Abs(a0 - 1f) <= eps)
                return false;
            for (int i = 4; i < rgba.Length; i += 4)
            {
                if (Math.Abs(rgba[i] - r0) > eps || Math.Abs(rgba[i + 1] - g0) > eps
                    || Math.Abs(rgba[i + 2] - b0) > eps || Math.Abs(rgba[i + 3] - a0) > eps)
                    return false;
            }
            r = r0; g = g0; b = b0; a = a0;
            return true;
        }
    }
}
