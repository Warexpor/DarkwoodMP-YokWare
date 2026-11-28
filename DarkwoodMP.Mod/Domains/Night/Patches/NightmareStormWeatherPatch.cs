using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    [HarmonyPatch]
    internal static class NightmareStormWindSpawnPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static MethodBase TargetMethod()
            => AccessTools.Method(AccessTools.Inner(typeof(Rain), "<>c__2"), "<fadeInClouds>b__0_0");

        private static bool Prefix()
        {
            Rain rain = Singleton<Rain>.Instance;
            Player player = Player.Instance;
            // The native cloud callback runs after 1,200 frames, by which time the storm can have ended.
            return rain != null && player != null && rain.preRainLightning && !PadWeather.LocalInPad()
                && (rain.Raining || (rain.rainToday && Core.time < rain.timeToStart))
                && player.transform.Find("nose_mutated_01_wind") == null;
        }
    }

    [HarmonyPatch(typeof(Rain), "onUpdateTime")]
    internal static class NightmareStormWeatherPatch
    {
        private static readonly Action<Rain> ShowClouds = AccessTools.MethodDelegate<Action<Rain>>(
            AccessTools.Method(typeof(Rain), "fadeInClouds"));
        private static readonly Action<Rain> HideClouds = AccessTools.MethodDelegate<Action<Rain>>(
            AccessTools.Method(typeof(Rain), "fadeOutClouds"));

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        // World weather keeps running while an overworld peer is outside and the host is on a pad.
        private static bool IsHiddenHost() => PadWeather.LocalInPad() && NetGuard.ConnectedHost(out _);

        private static bool RainIsBlocked(WhereAmI area) => !IsHiddenHost() && area.inUndergroundLocation;

        private static void ShowPreRainClouds(Rain rain)
        {
            if (!IsHiddenHost())
                ShowClouds(rain);
        }

        private static void Strike(Lightning flash)
        {
            if (!IsHiddenHost())
                flash.strike();
        }

        private static void StrikeFar(Lightning flash)
        {
            if (!IsHiddenHost())
                flash.strikeVeryFar();
        }

        internal static void EndClientWind(Rain rain)
        {
            HideClouds(rain);
            foreach (GameObject go in UnityEngine.Object.FindObjectsOfType<GameObject>(includeInactive: true))
            {
                if (go == null)
                    continue;
                if (go.name == "nose_mutated_01_smoke")
                {
                    foreach (var particles in go.GetComponentsInChildren<ParticleSystem>(includeInactive: true))
                        particles.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                    UnityEngine.Object.Destroy(go, 9f);
                }
                else if (go.name == "nose_mutated_01_wind")
                {
                    SoundArea sound = go.GetComponent<SoundArea>();
                    if (sound != null)
                        sound.fadeOut();
                    UnityEngine.Object.Destroy(go, 8f);
                }
            }
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            Replace(code, AccessTools.PropertyGetter(typeof(WhereAmI), nameof(WhereAmI.inUndergroundLocation)), nameof(RainIsBlocked), 3);
            Replace(code, AccessTools.Method(typeof(Rain), "fadeInClouds"), nameof(ShowPreRainClouds), 1);
            Replace(code, AccessTools.Method(typeof(Lightning), nameof(Lightning.strike)), nameof(Strike), 1);
            Replace(code, AccessTools.Method(typeof(Lightning), nameof(Lightning.strikeVeryFar)), nameof(StrikeFar), 1);
            return code;
        }

        private static void Replace(List<CodeInstruction> code, MethodInfo original, string replacement, int expected)
        {
            var hook = AccessTools.Method(typeof(NightmareStormWeatherPatch), replacement);
            int replaced = 0;
            foreach (var op in code)
            {
                if (!op.Calls(original))
                    continue;
                op.opcode = OpCodes.Call;
                op.operand = hook;
                replaced++;
            }
            if (replaced != expected)
                throw new InvalidOperationException($"Reoccurring Nightmare weather hook {replacement} matched {replaced}, expected {expected}.");
        }
    }
}
