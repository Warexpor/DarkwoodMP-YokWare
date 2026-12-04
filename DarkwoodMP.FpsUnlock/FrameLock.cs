using System;
using System.Reflection;
using UnityEngine;

namespace YokWare.FpsUnlock
{
    /// <summary>
    /// Reoccurring Nightmare hardcodes the frame rate in Core.Awake
    /// (Application.targetFrameRate = 60, QualitySettings.vSyncCount = 0) on every
    /// launch, and its video menu offers no way to turn VSync back on. Vanilla
    /// Darkwood never sets a frame target at all, so there is nothing to lift there.
    /// This module detects the Nightmare build and, when the user enabled the
    /// unlock, re-applies their own VSync + frame-rate choice after every write
    /// the game performs (startup and the options menu).
    /// </summary>
    internal static class FrameLock
    {
        internal static bool IsNightmare()
        {
            try
            {
                // Same probe the co-op mod uses: this method only exists in the
                // Reoccurring Nightmare assembly.
                const BindingFlags any = BindingFlags.Instance | BindingFlags.Static
                    | BindingFlags.Public | BindingFlags.NonPublic;
                return typeof(NightScenario).GetMethod("spawnKamikaze", any) != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static void Apply(int vSync, int targetFps)
        {
            if (vSync < 0)
                vSync = 0;
            if (vSync > 4)
                vSync = 4;
            // -1 is Unity's "no cap" value; 0 is not a meaningful cap, treat it as off.
            if (targetFps < -1 || targetFps == 0)
                targetFps = -1;
            QualitySettings.vSyncCount = vSync;
            Application.targetFrameRate = targetFps;
        }
    }
}
