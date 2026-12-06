using System;
using System.Collections.Generic;
using System.Reflection;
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
            if (!FpsLogicGate.Enabled())
                return 5f;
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
        /// <summary>Adopt the menu's own value after Revert restores the stored
        /// setting, but only if the video menu was actually opened (otherwise a
        /// background call could adopt a stale value nobody chose).</summary>
        internal static void AdoptStoredAndApply(VideoMenu video)
        {
            try
            {
                if (video != null && FrameRateLogic.MenuSetVsync >= 0 && video.destVsync >= 0)
                    Settings.VSync.Value = video.destVsync > 0 ? 1 : 0;
            }
            catch (Exception) { }
            FrameRateLogic.MenuSetVsync = -1;
            FrameLock.Apply(Settings.VSync.Value, Settings.TargetFps.Value);
        }
    }

    // Nightmare rewrote UI.showPopup with name-based special cases (its body is
    // ~60% larger than vanilla and starts with name comparisons): the Vsync
    // row's "hardcoded 60FPS / disabled but preserved" note is injected there,
    // which is why clearing the row's own popup key was not enough. Both the
    // argument and the displayed text are rewritten, so either injection path
    // ends up telling the truth. Matches by content, so vanilla popups (which
    // never contain these markers) are untouched.
    [HarmonyPatch(typeof(UI), "showPopup", new Type[] { typeof(string), typeof(Button) })]
    internal static class VsyncNoteRewrite
    {
        private const string Replacement = "VSync control restored by YokWare FPS Unlock. Flip the row and Apply.";

        internal static bool MatchesNote(string s)
        {
            return !string.IsNullOrEmpty(s)
                && (s.IndexOf("disabled but preserved", StringComparison.OrdinalIgnoreCase) >= 0
                    || s.IndexOf("hardcoded at 60FPS", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static void Prefix(object[] __args)
        {
            if (!UnlockGate.Active() || __args == null || __args.Length < 1)
                return;
            if (MatchesNote(__args[0] as string))
            {
                __args[0] = Replacement;
                Debug.Log("[FpsUnlock] rewrote Nightmare's hardcoded-60FPS menu note.");
            }
        }

        private static void Postfix(UI __instance)
        {
            if (!UnlockGate.Active())
                return;
            try
            {
                var f = typeof(UI).GetField("popupText", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var pt = f != null ? f.GetValue(__instance) : null;
                var prop = pt != null ? pt.GetType().GetProperty("text") : null;
                if (prop == null || !prop.CanRead || !prop.CanWrite)
                    return;
                string s = null;
                try { s = prop.GetValue(pt, null) as string; }
                catch (Exception) { return; }
                if (MatchesNote(s))
                {
                    try { prop.SetValue(pt, Replacement, null); }
                    catch (Exception) { return; }
                    Debug.Log("[FpsUnlock] rewrote Nightmare's hardcoded-60FPS menu note.");
                }
            }
            catch (Exception) { }
        }
    }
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
                        try { btn.setNormal(); } catch (Exception) { }
                        if (string.IsNullOrEmpty(btn.function))
                            btn.function = "switchVsync";
                        // Nightmare's "disabled but preserved" note is the row's hover
                        // popup (Button.popupType -> Language text). Clearing it
                        // restores vanilla behavior: no popup on this row.
                        btn.popupType = "";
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

    // SendMessage-by-name never reaches the private parameterless handler
    // (proven: direct reflection flips it, every SendMessage path does not),
    // whether RN neutered the body or delivery itself fails. So intercept at
    // getClicked — reached by every real click as a plain method call — and
    // perform vanilla's full trio (toggle + label + Apply-enable) here. The
    // switchVsync takeover below stays as a second layer for direct callers.
    [HarmonyPatch(typeof(Button), "getClicked")]
    internal static class VsyncClickIntercept
    {
        private static bool Prefix(Button __instance, bool force, bool fromSwitch)
        {
            if (Settings.Enabled == null || !Settings.Enabled.Value || !FrameLock.IsNightmare())
                return true;
            try
            {
                if (__instance == null || __instance.function != "switchVsync")
                    return true;
                var main = Singleton<MainMenu>.Instance;
                var video = main != null ? main.VideoMenu : null;
                if (video == null)
                    return true;
                video.destVsync = video.destVsync >= 1 ? 0 : 1;
                video.refreshVsyncText();
                Settings.VSync.Value = video.destVsync;
                FrameRateLogic.MenuSetVsync = video.destVsync;
                try { FrameLock.Apply(video.destVsync, Settings.TargetFps.Value); } catch (Exception) { }
                // Do NOT call checkForChangedSettings here: the choice is already
                // applied above, arming Apply only spammed the apply-confirmation
                // on every menu switch for a change that was already live.
                try
                {
                    if (Singleton<InputScript>.Instance != null)
                    {
                        Singleton<InputScript>.Instance.didInstantAction = true;
                        Singleton<InputScript>.Instance.clickedTime = Time.realtimeSinceStartup;
                    }
                }
                catch (Exception) { }
                Debug.Log("[FpsUnlock] vsync row clicked: destVsync=" + video.destVsync);
                return false;
            }
            catch (Exception) { return true; }
        }
    }

    // Second layer: if switchVsync itself ever runs (direct callers) but leaves
    // destVsync untouched, perform vanilla's toggle here instead. On an
    // un-neutered build the body flips it and this only adopts.
    [HarmonyPatch(typeof(Button), "switchVsync")]
    internal static class VsyncToggleAdopt
    {
        private static void Prefix(out int __state)
        {
            __state = -1;
            try
            {
                var main = Singleton<MainMenu>.Instance;
                var video = main != null ? main.VideoMenu : null;
                if (video != null)
                    __state = video.destVsync;
            }
            catch (Exception) { }
        }

        private static void Postfix(int __state)
        {
            if (Settings.Enabled == null || !Settings.Enabled.Value || !FrameLock.IsNightmare())
                return;
            try
            {
                var main = Singleton<MainMenu>.Instance;
                var video = main != null ? main.VideoMenu : null;
                if (video == null)
                    return;
                if (__state >= 0 && video.destVsync == __state)
                {
                    video.destVsync = __state >= 1 ? 0 : 1;
                    video.refreshVsyncText();
                }
                if (video.destVsync >= 0)
                {
                    Settings.VSync.Value = video.destVsync > 0 ? 1 : 0;
                    FrameRateLogic.MenuSetVsync = video.destVsync;
                    try { FrameLock.Apply(video.destVsync, Settings.TargetFps.Value); } catch (Exception) { }
                }
            }
            catch (Exception) { }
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
