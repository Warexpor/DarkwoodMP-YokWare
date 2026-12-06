using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Video;
using DWMPHorde.Logging;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Host world-only DialogOutcome replay must not present speaker-only UI:
    /// lookKeyhole_dream changePortrait fades blackScreenTop opaque then schedules
    /// a fade-out after silent close; otherwise the host stays black.
    /// Oven lookAt* / keyhole also re-enable the portrait renderer via delayed
    /// setPortrait after the guard ends on dialog Release; sticky suppression covers that.
    /// </summary>
    [HarmonyPatch(typeof(UI), nameof(UI.tweenBlackScreen))]
    public static class DialogHostSuppressBlackScreenPatch
    {
        private static bool Prefix(Color _color)
        {
            // Only inside the synchronous apply scope. The sticky flag outlives it for the whole
            // drain and swallowed the host's own fades (sleep, death) during that window.
            if (!DialogHostApplyGuard.DialogueApplyActive) return true;
            // Allow clearing; block fade-to-black from changePortrait / journal note.
            return _color.a < 0.01f;
        }
    }

    [HarmonyPatch(typeof(UI), nameof(UI.tweenBlackScreenTop))]
    public static class DialogHostSuppressBlackScreenTopPatch
    {
        private static bool Prefix(Color _color)
        {
            if (!DialogHostApplyGuard.DialogueApplyActive) return true;
            return _color.a < 0.01f;
        }
    }

    /// <summary>
    /// World-only displayDialogue turns on the dialogue text root; hide it so the peer
    /// boards never appear on the non-speaker host (flags/GE still run).
    /// </summary>
    [HarmonyPatch(typeof(DialogueWindow), nameof(DialogueWindow.displayDialogue))]
    public static class DialogHostSuppressDialogueTextPatch
    {
        private static bool Prefix(DialogueWindow __instance)
        {
            if (DialogHostApplyGuard.OneShotBoardActive && !DialogHostApplyGuard.DestDrainActive)
                return false;
            if (!DialogHostPresentation.ShouldSuppress) return true;
            DialogHostPresentation.HideSpeakerVisuals(__instance);
            return true;
        }

        private static void Postfix(DialogueWindow __instance)
        {
            if (!DialogHostPresentation.ShouldSuppress) return;
            DialogHostPresentation.HideSpeakerVisuals(__instance);
        }
    }

    /// <summary>
    /// changePortrait's delayed setPortrait re-enables the portrait renderer after
    /// SilentClose / EndWorldOnly; keep it scrubbed while sticky suppression is armed.
    /// </summary>
    [HarmonyPatch(typeof(DialogueWindow), "setPortrait")]
    public static class DialogHostSuppressSetPortraitPatch
    {
        private static void Postfix(DialogueWindow __instance)
        {
            if (!DialogHostPresentation.ShouldSuppress) return;
            DialogHostPresentation.HideSpeakerVisuals(__instance);
        }
    }

    internal static class DialogHostPresentation
    {
        /// <summary>
        /// Survives EndWorldOnly until ScrubAndDisarm. Pending changePortrait Invokes
        /// otherwise flash portrait/video on the non-speaker after dialog Release abort.
        /// </summary>
        private static bool _stickySuppress;

        public static bool ShouldSuppress =>
            _stickySuppress || DialogHostApplyGuard.DialogueApplyActive;

        public static void ArmStickySuppress()
        {
            _stickySuppress = true;
        }

        public static void ScrubAndDisarm(DialogueWindow dw)
        {
            HideSpeakerVisuals(dw);
            ClearBlackScreens();
            _stickySuppress = false;
        }

        public static void Reset()
        {
            _stickySuppress = false;
        }

        internal static void HideSpeakerVisuals(DialogueWindow dw)
        {
            if (dw == null) return;
            try
            {
                // Oven lookAt* / keyhole: background is the full-screen dialogue backdrop;
                // HideSpeakerVisuals previously left it enabled → host saw peer overlays.
                if (dw.background != null)
                {
                    var br = dw.background.GetComponent<Renderer>();
                    if (br != null) br.enabled = false;
                }
                if (dw.inventoryBackground != null && dw.inventoryBackground.gameObject != null)
                    dw.inventoryBackground.gameObject.SetActive(false);
                if (dw.trading != null && dw.trading.gameObject != null)
                    dw.trading.gameObject.SetActive(false);

                if (dw.dialogue != null)
                {
                    try { dw.dialogue.DestroyChildren(); } catch (System.Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
                    if (dw.dialogue.gameObject != null)
                        dw.dialogue.gameObject.SetActive(false);
                }
                if (dw.options != null)
                {
                    try { dw.options.DestroyChildren(); } catch (System.Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
                    if (dw.options.gameObject != null)
                        dw.options.gameObject.SetActive(false);
                }
                if (dw.showItems != null && dw.showItems.gameObject != null)
                    dw.showItems.gameObject.SetActive(false);

                if (dw.portrait != null)
                {
                    try
                    {
                        var vp = dw.portrait.GetComponent<VideoPlayer>();
                        if (vp != null)
                        {
                            if (vp.isPlaying) vp.Stop();
                            vp.clip = null;
                        }
                    }
                    catch (System.Exception ex) { ModLog.Swallowed(ex); /* ignore */ }

                    var r = dw.portrait.GetComponent<Renderer>();
                    if (r != null) r.enabled = false;
                }
            }
            catch (System.Exception ex) { ModLog.Swallowed(ex); /* ignore */ }

            try
            {
                if (dw.currentBoardElements != null)
                    dw.currentBoardElements.Clear();
            }
            catch (System.Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
        }

        internal static bool LocalOwnsBlackScreen()
        {
            Player local = Player.Instance;
            if (local != null && (local.inLevelingMenu || local.inShop))
                return true;
            UI ui = Singleton<UI>.Instance;
            if (ui != null && ui.LevelingMenu != null && ui.LevelingMenu.gameObject.activeInHierarchy)
                return true;
            if (Singleton<SkillsMenu>.Instance != null && Singleton<SkillsMenu>.Instance.opened)
                return true;
            if (ui != null && ui.dialogueWindow != null && ui.dialogueWindow.tweening)
                return true;
            if (local != null && local.inDialogue && ui != null && ui.dialogueWindow != null && ui.dialogueWindow.opened)
                return true;
            return false;
        }

        internal static void ClearBlackScreens()
        {
            try
            {
                if (LocalOwnsBlackScreen()) return;
                var ui = Singleton<UI>.Instance;
                if (ui == null) return;
                ui.tweenBlackScreen(new Color(0f, 0f, 0f, 0f), 0f);
                ui.tweenBlackScreenTop(new Color(0f, 0f, 0f, 0f), 0f);
                ForceClearSpriteAlpha(ui.blackScreen != null ? ui.blackScreen.transform : null);
                ForceClearSpriteAlpha(ui.blackScreenTop != null ? ui.blackScreenTop.transform : null);
            }
            catch (System.Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
        }

        private static void ForceClearSpriteAlpha(Transform t)
        {
            if (t == null) return;
            var spr = t.GetComponent<tk2dBaseSprite>();
            if (spr == null) return;
            Color c = spr.color;
            c.a = 0f;
            spr.color = c;
        }
    }
}
