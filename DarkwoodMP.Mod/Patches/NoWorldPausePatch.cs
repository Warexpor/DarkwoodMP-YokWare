using System;
using System.Collections.Generic;
using System.Reflection;
using DWMPHorde.Harmony;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;
using DWMPHorde.Logging;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Counted suppression for Core.pause / Core.unpause while multiplayer UI is open.
    /// Host and clients must not freeze Time.timeScale independently (asymmetric world).
    /// Map / journal / padlock / dialogue / leveling / skill menus / interactive item UI.
    /// </summary>
    internal static class PauseSuppression
    {
        internal static int SuppressPause;
        internal static int SuppressUnpause;

        /// <summary>True while LevelingMenu.show holds one SuppressPause until hide releases it.</summary>
        internal static bool LevelingHold;

        /// <summary>Depth of the menu opens running right now (the ones whose pause co-op suppresses).</summary>
        internal static int UiOpenDepth; // process-scoped: call-scoped, unwound by the Finalizers

        /// <summary>
        /// The pause in effect is a menu's own vanilla pause: the menu was opened by a player who
        /// was alone, so nothing suppressed it. Its close must still unpause after another player
        /// has connected (<see cref="CoreUnpauseMultiplayerPatch"/>), and the world must not stay
        /// stopped for a party (<see cref="PauseMenuSync"/> lifts it when the first one connects).
        /// </summary>
        internal static bool UiPauseHeld; // process-scoped: follows Core.Paused, which outlives a session

        /// <summary>True when co-op is live, not offline with a dormant network component.</summary>
        internal static bool MultiplayerActive =>
            ModRuntime.Network != null && ModRuntime.Network.IsConnected;

        public static void Reset()
        {
            SuppressPause = 0;
            SuppressUnpause = 0;
            LevelingHold = false;
        }

        internal static void ReleaseLevelingHold()
        {
            if (LevelingHold)
            {
                LevelingHold = false;
                if (SuppressPause > 0)
                    SuppressPause--;
            }
        }

        internal static void BeginNoPause()
        {
            if (MultiplayerActive)
                SuppressPause++;
        }

        internal static void EndNoPause()
        {
            if (MultiplayerActive && SuppressPause > 0)
                SuppressPause--;
        }

        internal static void BeginNoUnpause()
        {
            if (MultiplayerActive)
                SuppressUnpause++;
        }

        internal static void EndNoUnpause()
        {
            if (MultiplayerActive && SuppressUnpause > 0)
                SuppressUnpause--;
        }
    }

    /// <summary>Blocks Core.pause during multiplayer non-blocking UI.</summary>
    [HarmonyPatch(typeof(Core), "pause")]
    internal static class CorePauseMultiplayerPatch
    {
        private static bool Prefix()
        {
            if (PauseSuppression.MultiplayerActive && PauseSuppression.SuppressPause > 0)
                return false;
            // A pause that starts here is a menu's own when that menu's open is running (the
            // leveling menu pauses from a coroutine half a second after its show).
            if (!Core.Paused)
                PauseSuppression.UiPauseHeld = PauseSuppression.UiOpenDepth > 0
                    || (Player.Instance != null && Player.Instance.inLevelingMenu);
            return true;
        }
    }

    /// <summary>
    /// Blocks Core.unpause during multiplayer UI. A menu that did pause (opened alone, before
    /// anyone connected) still unpauses on its close: with that unpause blocked as well, the
    /// game stayed stopped for good once a player had joined behind the open menu.
    /// </summary>
    [HarmonyPatch(typeof(Core), "unpause")]
    internal static class CoreUnpauseMultiplayerPatch
    {
        private static bool Prefix()
        {
            if (PauseSuppression.MultiplayerActive && PauseSuppression.SuppressUnpause > 0
                && !(Core.Paused && PauseSuppression.UiPauseHeld))
                return false;
            return true;
        }
    }

    // ---- UI open/show paths: hold pause suppression for the whole menu ----
    // Class-level stacked [HarmonyPatch] attributes merge into ONE target, so the groups resolve
    // their targets explicitly. Every UI listed in Open suppresses the vanilla Core.pause and
    // its counterpart in Close suppresses the matching Core.unpause (both or neither).

    [HarmonyPatch]
    internal static class UiOpenNoPausePatches
    {
        // An empty target list aborts PatchAll; skip the class instead (missing targets are logged).
        private static bool Prepare() => System.Linq.Enumerable.Any(TargetMethods());

        // Prepare and the patcher both call TargetMethods; resolve (and log misses) once.
        private static List<MethodBase> _targets; // process-scoped: immutable reflection result

        private static IEnumerable<MethodBase> TargetMethods() =>
            _targets ??= new List<MethodBase>(ResolveTargets());

        private static IEnumerable<MethodBase> ResolveTargets()
        {
            return PatchTargets.Resolve(
                PatchTargets.Find(typeof(Map), "open", Type.EmptyTypes),
                PatchTargets.Find(typeof(Journal), "open", Type.EmptyTypes),
                PatchTargets.Find(typeof(Journal), "showNote", new[] { typeof(JournalNote.Note) }),
                PatchTargets.Find(typeof(Padlock), "activate", Type.EmptyTypes),
                // Core.pause lives in SetDialogue (the setPortrait callback), not in an "open" method.
                PatchTargets.Find(typeof(DialogueWindow), "SetDialogue", Type.EmptyTypes),
                PatchTargets.Find(typeof(SkillPointsMenu), "open", Type.EmptyTypes),
                PatchTargets.Find(typeof(SkillSlotsMenu), "open", Type.EmptyTypes),
                PatchTargets.Find(typeof(InteractiveItem), "open", Type.EmptyTypes));
        }

        private static void Prefix()
        {
            PauseSuppression.UiOpenDepth++;
            PauseSuppression.BeginNoPause();
        }

        // Finalizer (not Postfix): open/show can throw after Begin → stuck
        // SuppressPause blocks Core.pause forever. Finalizer-only End so we do not
        // double-decrement against LevelingMenu.show's cross-method hold.
        private static void Finalizer()
        {
            PauseSuppression.EndNoPause();
            if (PauseSuppression.UiOpenDepth > 0)
                PauseSuppression.UiOpenDepth--;
        }
    }

    // ---- UI close/hide paths: hold unpause suppression ----

    [HarmonyPatch]
    internal static class UiCloseNoUnpausePatches
    {
        // An empty target list aborts PatchAll; skip the class instead (missing targets are logged).
        private static bool Prepare() => System.Linq.Enumerable.Any(TargetMethods());

        // Prepare and the patcher both call TargetMethods; resolve (and log misses) once.
        private static List<MethodBase> _targets; // process-scoped: immutable reflection result

        private static IEnumerable<MethodBase> TargetMethods() =>
            _targets ??= new List<MethodBase>(ResolveTargets());

        private static IEnumerable<MethodBase> ResolveTargets()
        {
            return PatchTargets.Resolve(
                PatchTargets.Find(typeof(Map), "close", new[] { typeof(bool) }),
                PatchTargets.Find(typeof(Journal), "close", new[] { typeof(bool) }),
                PatchTargets.Find(typeof(Journal), "hideNote", Type.EmptyTypes),
                PatchTargets.Find(typeof(Padlock), "deactivate", Type.EmptyTypes),
                // DialogueWindow.close() only starts the tween; the Core.unpause that pairs with
                // SetDialogue's pause runs in onTweenClose.
                PatchTargets.Find(typeof(DialogueWindow), "onTweenClose", Type.EmptyTypes),
                PatchTargets.Find(typeof(SkillPointsMenu), "close", Type.EmptyTypes),
                PatchTargets.Find(typeof(SkillSlotsMenu), "close", Type.EmptyTypes),
                PatchTargets.Find(typeof(InteractiveItem), "close", Type.EmptyTypes));
        }

        private static void Prefix() => PauseSuppression.BeginNoUnpause();
        // Finalizer (not Postfix): close/hide throw after Begin → stuck SuppressUnpause.
        private static void Finalizer() => PauseSuppression.EndNoUnpause();
    }

    // ---- Leveling / skill menus (delayed coroutine pause; different body) ----

    /// <summary>
    /// LevelingMenu.show starts a coroutine that later calls Core.pause().
    /// Hold SuppressPause from show until hide so the delayed pause is blocked.
    /// </summary>
    [HarmonyPatch(typeof(LevelingMenu), "show")]
    internal static class LevelingMenuShowNoPausePatch
    {
        private static void Prefix()
        {
            // One hold per show: a repeated show (or a hide that never ran the vanilla body)
            // must not leave the counter drifting and blocking Core.pause for other menus.
            if (PauseSuppression.MultiplayerActive && !PauseSuppression.LevelingHold)
            {
                PauseSuppression.LevelingHold = true;
                PauseSuppression.SuppressPause++;
            }
        }
    }

    [HarmonyPatch(typeof(LevelingMenu), "hide")]
    internal static class LevelingMenuHideNoUnpausePatch
    {
        private static void Prefix(LevelingMenu __instance, bool forceHide, out bool __state)
        {
            bool skillsOpen = Singleton<SkillsMenu>.Instance != null && Singleton<SkillsMenu>.Instance.opened;
            __state = __instance != null && NightmareCampaignPolicy.ShouldReleaseLevelingHold(
                forceHide, skillsOpen, __instance.wantToLevel, __instance.gameObject.activeInHierarchy, __instance.openedAndTweened);
            if (!__state)
                return;
            PauseSuppression.BeginNoUnpause();
            // Release hold from show
            if (PauseSuppression.LevelingHold)
            {
                PauseSuppression.LevelingHold = false;
                if (PauseSuppression.SuppressPause > 0)
                    PauseSuppression.SuppressPause--;
            }
        }

        // Finalizer (not Postfix): hide throw after BeginNoUnpause → stuck SuppressUnpause.
        private static void Finalizer(bool __state)
        {
            if (__state)
                PauseSuppression.EndNoUnpause();
        }
    }
}
namespace DWMPHorde.Patches
{
    /// <summary>
    /// The active-skills wheel (Q) slows time to 0.2x while it is open (vanilla
    /// <c>ActiveSkillsMenu.show</c> → <c>Core.setTimeScale(0.2f)</c>, back to 1 in <c>hide</c>). That
    /// time scale is one machine's: on the host it slowed the whole world for everyone while every
    /// client's own character ran at full speed; on a client it slowed only that player, in a world
    /// that ran on at full speed. In co-op the wheel opens without the slowdown. A player with
    /// nobody connected keeps it, and a wheel open across a connect or the last leave follows the
    /// rule from then on (<see cref="Sync.PauseMenuSync"/>).
    /// </summary>
    [HarmonyPatch(typeof(ActiveSkillsMenu), "show")]
    internal static class ActiveSkillsMenuNoSlowMoPatch
    {
        /// <summary>Vanilla's time scale while the wheel is open.</summary>
        internal const float VanillaSlowMo = 0.2f;

        /// <summary>The wheel's show is running in co-op: its slowdown is skipped.</summary>
        internal static bool InCoopShow; // process-scoped: call-scoped, unwound by the Finalizer

        private static void Prefix() => InCoopShow = PauseSuppression.MultiplayerActive;

        // Finalizer (not Postfix): a throwing show must not leave every later slowdown blocked.
        private static void Finalizer() => InCoopShow = false;

        /// <summary>The wheel is open on this machine.</summary>
        internal static bool WheelOpen()
        {
            try
            {
                UI ui = Singleton<UI>.Instance;
                return ui != null && ui.activeSkillsMenu != null && ui.activeSkillsMenu.opened;
            }
            catch (Exception ex) { ModLog.Swallowed(ex); return false; }
        }

        /// <summary>Another player connected while the wheel was open alone: time runs at full speed again.</summary>
        internal static void OnCoopStarted()
        {
            if (!WheelOpen() || Core.Paused || Time.timeScale >= 1f || Time.timeScale <= 0f)
                return;
            Core.setTimeScale(1f);
            Logging.ModLog.Event(Logging.LogCat.Session, "[SkillWheel] another player connected: the wheel's slowdown is lifted");
        }

        /// <summary>The last other player left while the wheel was open: it slows time as in single player.</summary>
        internal static void OnAlone()
        {
            if (!WheelOpen() || Core.Paused || !Mathf.Approximately(Time.timeScale, 1f))
                return;
            GameProfile profile = Core.currentProfile;
            bool ironman = InstalledGame.IsNightmare && profile != null
                && NightmareCampaignPolicy.IsIronman((int)profile.difficulty, profile.backerOnlyContent);
            Core.setTimeScale(ironman ? 0.4f : VanillaSlowMo);
            Logging.ModLog.Event(Logging.LogCat.Session, "[SkillWheel] alone with the wheel open: its slowdown applies");
        }
    }

    [HarmonyPatch(typeof(Core), "setTimeScale")]
    internal static class CoreSetTimeScaleSkillWheelPatch
    {
        private static bool Prefix(float _timeScale)
            => !(ActiveSkillsMenuNoSlowMoPatch.InCoopShow && _timeScale < 1f);
    }

    [HarmonyPatch(typeof(Core), nameof(Core.showHidePauseMenu))]
    internal static class NightmareControllerSessionMenuPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix()
        {
            GameProfile profile = Core.currentProfile;
            MainMenu menu = Singleton<MainMenu>.Instance;
            if (!PauseMenuSync.CoopInWorld() || menu == null || menu.gameObject.activeInHierarchy
                || Singleton<Globals>.Instance?.controllerMode != true || Player.Instance?.InCombat != true
                || profile == null || !NightmareCampaignPolicy.IsIronman((int)profile.difficulty, profile.backerOnlyContent))
                return true;
            MultiplayerScreens.OpenRoot();
            return false;
        }
    }
}
