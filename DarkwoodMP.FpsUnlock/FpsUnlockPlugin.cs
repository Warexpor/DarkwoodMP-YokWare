using System;
using HarmonyLib;
using UnityEngine;

#if BEPINEX
using BepInEx;
#endif

#if MELONLOADER
using MelonLoader;

[assembly: MelonInfo(typeof(YokWare.FpsUnlock.FpsUnlockPlugin),
    "YokWare FPS Unlock", YokWare.FpsUnlock.PluginInfo.Version, "yokware")]
[assembly: MelonGame("Acid Wizard Studio", "Darkwood")]
#endif

namespace YokWare.FpsUnlock
{
#if BEPINEX
    [BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
    public sealed class FpsUnlockPlugin : BaseUnityPlugin
    {
        private void Awake()
        {
            Settings.Bind(Config);
            if (!Settings.Enabled.Value)
            {
                Logger.LogInfo(PluginInfo.Name + " v" + PluginInfo.Version + " disabled by config.");
                return;
            }
            var harmony = new HarmonyLib.Harmony(PluginInfo.Guid);
            PatchHelper.TryPatch(harmony, typeof(CrosshairFadeRateFix), Logger.LogWarning);
            PatchHelper.TryPatch(harmony, typeof(PlayerFallbackTurnRateFix), Logger.LogWarning);
            if (!FrameRateLogic.AppliedFallbackTurn)
                Logger.LogWarning(PluginInfo.Name + ": turn-rate pattern not found, fallback fix skipped.");
            if (!FrameLock.IsNightmare())
            {
                Logger.LogInfo(PluginInfo.Name + " v" + PluginInfo.Version
                    + ": vanilla game detected, no frame lock present (logic fixes active).");
                return;
            }
            FrameLock.Apply(Settings.VSync.Value, Settings.TargetFps.Value);
            PatchHelper.TryPatch(harmony, typeof(CoreAwakeUnlock), Logger.LogWarning);
            PatchHelper.TryPatch(harmony, typeof(CoreSettingsInitUnlock), Logger.LogWarning);
            PatchHelper.TryPatch(harmony, typeof(MenuApplyUnlock), Logger.LogWarning);
            PatchHelper.TryPatch(harmony, typeof(RevertVsyncAdopt), Logger.LogWarning);
            PatchHelper.TryPatch(harmony, typeof(VideoMenuVsyncUnlock), Logger.LogWarning);
            PatchHelper.TryPatch(harmony, typeof(VsyncToggleAdopt), Logger.LogWarning);
            PatchHelper.TryPatch(harmony, typeof(VsyncClickIntercept), Logger.LogWarning);
            PatchHelper.TryPatch(harmony, typeof(VsyncNoteRewrite), Logger.LogWarning);
            Logger.LogInfo(PluginInfo.Name + " v" + PluginInfo.Version
                + ": Nightmare 60fps lock lifted (vsync=" + QualitySettings.vSyncCount
                + " target=" + Application.targetFrameRate + ").");
        }
    }
#endif

#if MELONLOADER
    public sealed class FpsUnlockPlugin : MelonMod
    {
        public override void OnInitializeMelon()
        {
            Settings.BindMelon();
            if (!Settings.Enabled.Value)
            {
                LoggerInstance.Msg(PluginInfo.Name + " v" + PluginInfo.Version + " disabled by config.");
                return;
            }
            var harmony = new HarmonyLib.Harmony(PluginInfo.Guid);
            PatchHelper.TryPatch(harmony, typeof(CrosshairFadeRateFix), LoggerInstance.Warning);
            PatchHelper.TryPatch(harmony, typeof(PlayerFallbackTurnRateFix), LoggerInstance.Warning);
            if (!FrameRateLogic.AppliedFallbackTurn)
                LoggerInstance.Warning(PluginInfo.Name + ": turn-rate pattern not found, fallback fix skipped.");
            if (!FrameLock.IsNightmare())
            {
                LoggerInstance.Msg(PluginInfo.Name + " v" + PluginInfo.Version
                    + ": vanilla game detected, no frame lock present (logic fixes active).");
                return;
            }
            FrameLock.Apply(Settings.VSync.Value, Settings.TargetFps.Value);
            PatchHelper.TryPatch(harmony, typeof(CoreAwakeUnlock), LoggerInstance.Warning);
            PatchHelper.TryPatch(harmony, typeof(CoreSettingsInitUnlock), LoggerInstance.Warning);
            PatchHelper.TryPatch(harmony, typeof(MenuApplyUnlock), LoggerInstance.Warning);
            PatchHelper.TryPatch(harmony, typeof(RevertVsyncAdopt), LoggerInstance.Warning);
            PatchHelper.TryPatch(harmony, typeof(VideoMenuVsyncUnlock), LoggerInstance.Warning);
            PatchHelper.TryPatch(harmony, typeof(VsyncToggleAdopt), LoggerInstance.Warning);
            PatchHelper.TryPatch(harmony, typeof(VsyncClickIntercept), LoggerInstance.Warning);
            PatchHelper.TryPatch(harmony, typeof(VsyncNoteRewrite), LoggerInstance.Warning);
            LoggerInstance.Msg(PluginInfo.Name + " v" + PluginInfo.Version
                + ": Nightmare 60fps lock lifted (vsync=" + QualitySettings.vSyncCount
                + " target=" + Application.targetFrameRate + ").");
        }
    }
#endif

    internal static class Settings
    {
#if BEPINEX
        internal static BepInEx.Configuration.ConfigEntry<bool> Enabled;
        internal static BepInEx.Configuration.ConfigEntry<int> VSync;
        internal static BepInEx.Configuration.ConfigEntry<int> TargetFps;
        internal static BepInEx.Configuration.ConfigEntry<bool> LogicFixes;

        internal static void Bind(BepInEx.Configuration.ConfigFile config)
        {
            Enabled = config.Bind("General", "UnlockFrameRate", true,
                "Lift Reoccurring Nightmare's hardcoded 60fps + vsync-off lock. Off = fully inert.");
            VSync = config.Bind("General", "VSync", 1,
                "VSync count to use when unlocked (0 = off, 1 = on). The in-game toggle stays superseded while unlocked.");
            TargetFps = config.Bind("General", "TargetFrameRate", -1,
                "Frame-rate cap when unlocked. -1 = uncapped, otherwise a positive cap (e.g. 120, 144).");
            LogicFixes = config.Bind("General", "FrameRateIndependentLogic", true,
                "Fix the two genuinely rate-broken spots (crosshair fade, rotation fallback) so they behave the same at any fps. Identical to vanilla at 60fps.");
        }
#else
        internal static SimpleEntry<bool> Enabled;
        internal static SimpleEntry<int> VSync;
        internal static SimpleEntry<int> TargetFps;
        internal static SimpleEntry<bool> LogicFixes;

        internal static void BindMelon()
        {
            var cat = MelonPreferences.CreateCategory("FpsUnlock", "FPS Unlock");
            Enabled = new SimpleEntry<bool>(cat.CreateEntry("UnlockFrameRate", true,
                "Unlock frame rate", "Lift Reoccurring Nightmare's hardcoded 60fps + vsync-off lock. Off = fully inert."));
            VSync = new SimpleEntry<int>(cat.CreateEntry("VSync", 1,
                "VSync", "VSync count to use when unlocked (0 = off, 1 = on)."));
            TargetFps = new SimpleEntry<int>(cat.CreateEntry("TargetFrameRate", -1,
                "Target frame rate", "Frame-rate cap when unlocked. -1 = uncapped, otherwise a positive cap."));
            LogicFixes = new SimpleEntry<bool>(cat.CreateEntry("FrameRateIndependentLogic", true,
                "Frame-rate independent logic", "Fix the two genuinely rate-broken spots so they behave the same at any fps."));
        }
#endif
    }

#if MELONLOADER
    internal sealed class SimpleEntry<T>
    {
        private readonly MelonPreferences_Entry<T> _inner;
        internal SimpleEntry(MelonPreferences_Entry<T> inner) { _inner = inner; }
        internal T Value { get => _inner.Value; set => _inner.Value = value; }
    }
#endif

    // Re-apply the user's choice after every write the game performs, so the
    // startup lock and the options menu can never sneak the cap back in.
    // The game writes in Core.Awake (the Nightmare 60/0 lock), Core.Start via
    // machineSettingsInit (stored setting), and MainMenu.applyOptionsSettings
    // (menu Apply). A void Postfix needs no Harmony state handling.
    [HarmonyPatch(typeof(Core), "Awake")]
    internal static class CoreAwakeUnlock
    {
        private static void Postfix()
        {
            if (UnlockGate.Active())
                FrameLock.Apply(Settings.VSync.Value, Settings.TargetFps.Value);
        }
    }

    [HarmonyPatch(typeof(Core), "machineSettingsInit")]
    internal static class CoreSettingsInitUnlock
    {
        private static void Postfix()
        {
            if (UnlockGate.Active())
                FrameLock.Apply(Settings.VSync.Value, Settings.TargetFps.Value);
        }
    }

    [HarmonyPatch(typeof(MainMenu), "applyOptionsSettings")]
    internal static class MenuApplyUnlock
    {
        private static void Postfix(MainMenu __instance)
        {
            if (!UnlockGate.Active())
                return;
            // No adoption here: the toggle click already wrote the config, and a
            // stale menu value must never overwrite it. Just re-apply.
            FrameRateLogic.MenuSetVsync = -1;
            FrameLock.Apply(Settings.VSync.Value, Settings.TargetFps.Value);
        }
    }

    [HarmonyPatch(typeof(UI), "revertOptionsSettings")]
    internal static class RevertVsyncAdopt
    {
        private static void Postfix()
        {
            if (!UnlockGate.Active())
                return;
            VideoMenu video = null;
            try
            {
                var main = Singleton<MainMenu>.Instance;
                if (main != null)
                    video = main.VideoMenu;
            }
            catch (Exception) { }
            MenuChoice.AdoptStoredAndApply(video);
        }
    }

    internal static class UnlockGate
    {
        internal static bool Active()
        {
            return Settings.Enabled != null && Settings.Enabled.Value && FrameLock.IsNightmare();
        }
    }
}
