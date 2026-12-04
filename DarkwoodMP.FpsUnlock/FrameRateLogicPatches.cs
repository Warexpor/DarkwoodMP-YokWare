using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace YokWare.FpsUnlock
{
    // The frame-rate audit found exactly two genuinely rate-broken sites (the
    // rest either self-cancel in their own accumulation math or are feel-only):
    // Crosshair fades a fixed 0.05 per rendered frame, and Player's rotation
    // NaN-fallback turns a fixed 5 degrees per rendered frame. Both run twice
    // as fast at 120fps as at 60. The fixes keep the exact 60fps behavior
    // (3 units/sec, 5 deg/frame) and make every other rate match it.
    // Unscaled time keeps slow-mo behavior identical to the original.
    internal static class FrameRateLogic
    {
        internal static bool AppliedFallbackTurn;
        /// <summary>The vsync value the mod last showed in the menu (-1 = menu not opened).
        /// The options Apply/Revert patches adopt the menu value only when it differs
        /// from this, so the in-game toggle drives the mod instead of fighting it.</summary>
        internal static int MenuSetVsync = -1;

        internal static float CrosshairStep(float stepped)
        {
            return Mathf.Sign(stepped) * 3f * Time.unscaledDeltaTime;
        }

        internal static float FallbackTurnStep()
        {
            return 300f * Time.unscaledDeltaTime;
        }
    }

    internal static class FpsLogicGate
    {
        internal static bool Enabled()
        {
            return Settings.LogicFixes != null && Settings.LogicFixes.Value;
        }
    }

    internal static class MenuChoice
    {
        internal static void AdoptAndApply(VideoMenu video)
        {
            try
            {
                if (video != null && FrameRateLogic.MenuSetVsync >= 0)
                {
                    int dest = video.destVsync;
                    if (dest >= 0 && dest != FrameRateLogic.MenuSetVsync)
                        Settings.VSync.Value = dest > 0 ? 1 : 0;
                }
            }
            catch (Exception) { }
            FrameRateLogic.MenuSetVsync = -1;
            FrameLock.Apply(Settings.VSync.Value, Settings.TargetFps.Value);
        }
    }

    // Nightmare's menu shows a "disabled but preserved" note and dead toggle.
    // The toggle logic itself is untouched vanilla, so re-enabling the button
    // and showing the mod's own value is enough to make it work again.
    [HarmonyPatch(typeof(VideoMenu), "OnEnable")]
    internal static class VideoMenuVsyncUnlock
    {
        private static void Postfix(VideoMenu __instance)
        {
            if (Settings.Enabled == null || !Settings.Enabled.Value || !FrameLock.IsNightmare())
                return;
            try
            {
                Transform t = __instance.transform.Find("VsyncBtn");
                if (t != null)
                {
                    Button btn = t.GetComponent<Button>();
                    if (btn != null)
                    {
                        btn.disabled = false;
                        if (btn.disabledBackground != null)
                            btn.disabledBackground.SetActive(false);
                        if (string.IsNullOrEmpty(btn.function))
                            btn.function = "switchVsync";
                    }
                }
                int want = Settings.VSync.Value >= 1 ? 1 : 0;
                __instance.destVsync = want;
                FrameRateLogic.MenuSetVsync = want;
                __instance.refreshVsyncText();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[FpsUnlock] vsync menu unlock skipped: " + ex.GetType().Name);
            }
        }
    }

    [HarmonyPatch(typeof(Crosshair), "Update")]
    internal static class CrosshairFadeRateFix
    {
        private static void Prefix(Crosshair __instance, out float __state)
        {
            __state = __instance.alpha;
        }

        private static void Postfix(Crosshair __instance, float __state)
        {
            if (!FpsLogicGate.Enabled())
                return;
            float stepped = __instance.alpha - __state;
            if (stepped == 0f)
                return;
            // 0.05/frame at 60fps == 3/sec.
            __instance.alpha = __state + FrameRateLogic.CrosshairStep(stepped);
        }
    }

    [HarmonyPatch(typeof(Player), "ProcessMovement")]
    internal static class PlayerFallbackTurnRateFix
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = new List<CodeInstruction>(instructions);
            var moveTowards = AccessTools.Method(typeof(Mathf), nameof(Mathf.MoveTowardsAngle),
                new[] { typeof(float), typeof(float), typeof(float) });
            var step = AccessTools.Method(typeof(FrameRateLogic), nameof(FrameRateLogic.FallbackTurnStep));
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].opcode != OpCodes.Call || !Equals(list[i].operand, moveTowards))
                    continue;
                for (int j = i - 1; j >= 0 && j >= i - 8; j--)
                {
                    if (list[j].opcode == OpCodes.Ldc_R4 && list[j].operand is float f && f == 5f)
                    {
                        // 5 deg/frame at 60fps == 300 deg/sec. The helper keeps the
                        // 5f constant when the fixes are toggled off.
                        list[j] = new CodeInstruction(OpCodes.Call, step);
                        FrameRateLogic.AppliedFallbackTurn = true;
                        return list;
                    }
                }
            }
            return list;
        }
    }

    internal static class PatchHelper
    {
        internal static void TryPatch(HarmonyLib.Harmony harmony, Type patchClass, Action<string> warn)
        {
            try
            {
                harmony.PatchAll(patchClass);
            }
            catch (Exception ex)
            {
                warn("patch skipped for " + patchClass.Name + ": " + ex.GetType().Name);
            }
        }
    }
}
