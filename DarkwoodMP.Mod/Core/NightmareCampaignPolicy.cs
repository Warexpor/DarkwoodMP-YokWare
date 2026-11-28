using System;

namespace DWMPHorde
{
    internal static class NightmareCampaignPolicy
    {
        internal const int Hard = 10;
        internal const int Nightmare = 20;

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
    }
}
