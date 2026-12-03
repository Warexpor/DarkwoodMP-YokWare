using System;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;
using DWMPHorde.Logging;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Host world-only dialog apply must not run vanilla DialogueWindow.close side effects:
    /// black-screen fade + autosave → SaveSync (Saving UI) for every peer.
    /// Client choice spam was closing after each displayDialogue; host's own talk never does.
    /// Still honours startDream (wantToDream + dreamToStart) without fade/save.
    /// </summary>
    [HarmonyPatch(typeof(DialogueWindow), "close")]
    public static class DialogHostSilentClosePatch
    {
        private static bool Prefix(DialogueWindow __instance)
        {
            if (!DialogHostApplyGuard.DialogueApplyActive)
                return true;
            if (__instance == null)
                return false;

            try
            {
                SilentCloseAfterWorldApply(__instance);
            }
            catch (Exception ex)
            {
                ModRuntime.Log?.LogWarning("[DialogOutcome] silent close failed: " + ex.Message);
            }

            return false;
        }

        /// <summary>
        /// Tear down apply state without fade, Save, forbidInputs, or onCloseDialogue triggers.
        /// </summary>
        internal static void SilentCloseAfterWorldApply(DialogueWindow dw)
        {
            if (dw == null) return;

            // startDream outcome sets wantToDream + dreamToStart then calls close().
            // Vanilla schedules prepareDream from close; keep that without fade or save.
            try
            {
                var dreams = Dreams.Instance;
                if (dreams != null && dreams.wantToDream && !string.IsNullOrEmpty(dw.dreamToStart))
                {
                    string preset = dw.dreamToStart;
                    dw.dreamToStart = "";
                    // Started now, or kept until the host can take it (DreamRetry).
                    DreamRetry.HostDialogueDream(preset);
                }
            }
            catch (Exception ex)
            {
                if (ModRuntime.VerboseLogging)
                    ModRuntime.Log?.LogWarning("[DialogOutcome] silent dream handoff: " + ex.Message);
            }

            dw.displayingDialogue = false;
            dw.currentDialogue = null;
            dw.dreamToStart = "";
            dw.wantToCook = false;
            dw.dontSaveOnExit = true;
            dw.dontTweenBlackScreenWhenExiting = true;
            dw.tweening = false;

            // changePortrait sets forbidInputs + schedules black fade; clear both so the
            // non-speaker host is not left locked/black after world-only apply. Not while the host
            // is in a real conversation or oven leveling UI of its own: that UI owns the input lock.
            bool hostOwnsUi = false;
            try
            {
                hostOwnsUi = Player.Instance != null
                    && ((Player.Instance.inDialogue && dw.opened && dw.npc != null)
                        || Player.Instance.inLevelingMenu);
            }
            catch (Exception ex) { ModLog.Swallowed(ex); /* non-fatal */ }
            if (!hostOwnsUi)
            {
                try
                {
                    Core.forbidInputs = false;
                    Core.cantChangeForbidInputs = false;
                    dw.forbidInputs = false;
                }
                catch (Exception ex) { ModLog.Swallowed(ex); /* non-fatal */ }
            }

            try
            {
                if (dw.currentBoardElements != null)
                    dw.currentBoardElements.Clear();
            }
            catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }

            // Only clear NPC pointer if host is not in a real conversation UI.
            // World-only apply never went through initiateDialogue/onTweenOpen.
            bool hostReallyTalking = Player.Instance != null && Player.Instance.inDialogue && dw.opened;
            if (!hostReallyTalking)
            {
                dw.npc = null;
                if (Player.Instance != null && Player.Instance.talkedToNPC != null)
                    Player.Instance.talkedToNPC = null;

                if (dw.gameObject != null && dw.gameObject.activeSelf && !dw.opened)
                    dw.gameObject.SetActive(false);
            }

            // Scrub portrait, video, and blackScreen after teardown; delayed setPortrait otherwise
            // re-enables speaker sprites on the non-talking peer (oven lookAt / lookKeyhole).
            DialogHostPresentation.ScrubAndDisarm(dw);

            ModRuntime.LegacyInfo("[DialogOutcome] silent host close (no fade/save/SaveSync)");
        }
    }
}
