using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde
{
    internal static class InstalledGame
    {
        internal static GameEdition Edition { get; private set; } // process-scoped: identifies the files loaded at startup

        internal static bool IsNightmare => Edition == GameEdition.ReoccurringNightmare11g;
        internal static bool NightmareCoopEnabled { get; private set; } // process-scoped: selected before Harmony applies patches
        internal static bool NightmareCoopRequested => ModConfig.EnableNightmarePlaytest?.Value == true;

        internal static string SaveDirectory => Edition switch
        {
            GameEdition.ReoccurringNightmare11g => "ReoccurringNightmare-1.1g",
            GameEdition.Unknown => "UnverifiedDarkwood",
            _ => null,
        };

        internal static string SessionBlockReason => Edition switch
        {
            GameEdition.Vanilla => null,
            GameEdition.ReoccurringNightmare11g => NightmareCoopEnabled
                ? null
                : NightmareCoopRequested
                    ? "Restart Darkwood to enable Nightmare co-op."
                    : "Open Multiplayer to enable Nightmare co-op.",
            _ => "YokWare could not verify the game files. Reinstall both files from Reoccurring Nightmare v1.1g or restore vanilla Darkwood.",
        };

        internal static void Identify()
        {
            try
            {
                string data = Application.dataPath;
                string resources = Path.Combine(data, "resources.assets");
                if (!File.Exists(resources))
                    resources = Path.Combine(data, "Resources.assets");

                // Plain reflection: AccessTools logs a warning for each member the stock game
                // does not have, and this probe runs on every launch. Include Static because
                // SteamManager.UseSteam is a static property.
                const BindingFlags anyMember = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                bool hasNightmareCode = typeof(NightScenario).GetMethod("spawnKamikaze", anyMember) != null
                    || typeof(SteamManager).GetProperty("UseSteam", anyMember) != null;
                Edition = GameEditionPolicy.Identify(
                    Fingerprint(typeof(Player).Assembly.Location), Fingerprint(resources), hasNightmareCode);
            }
            catch (Exception ex)
            {
                Edition = GameEdition.Unknown;
                ModLog.Warn(LogCat.Core, "Could not verify Darkwood files: " + ex.Message);
            }

            NightmareCoopEnabled = GameEditionPolicy.EnablesNightmareCoop(
                Edition, NightmareCoopRequested);
            ModLog.Event(LogCat.Core, "Game edition: " + GameEditionPolicy.DisplayName(Edition)
                + (IsNightmare ? (SessionBlockReason == null ? " (co-op playtest enabled)" : " (co-op playtest disabled)") : ""));
        }

        private static string Fingerprint(string path)
        {
            using var stream = File.OpenRead(path);
            using var sha256 = SHA256.Create();
            return BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", "");
        }
    }
}
