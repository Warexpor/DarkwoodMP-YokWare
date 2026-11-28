using System;
using System.IO;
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
                : "EnableNightmarePlaytest is off. Enable it in the YokWare config and restart to play Reoccurring Nightmare co-op.",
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

                bool hasNightmareCode = AccessTools.Method(typeof(NightScenario), "spawnKamikaze") != null
                    || AccessTools.Property(typeof(SteamManager), "UseSteam") != null;
                Edition = GameEditionPolicy.Identify(
                    Fingerprint(typeof(Player).Assembly.Location), Fingerprint(resources), hasNightmareCode);
            }
            catch (Exception ex)
            {
                Edition = GameEdition.Unknown;
                ModLog.Warn(LogCat.Core, "Could not verify Darkwood files: " + ex.Message);
            }

            NightmareCoopEnabled = GameEditionPolicy.EnablesNightmareCoop(
                Edition, ModConfig.EnableNightmarePlaytest?.Value == true);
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
