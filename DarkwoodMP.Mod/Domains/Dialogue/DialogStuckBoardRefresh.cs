using DWMPHorde.Logging;
using HarmonyLib;

namespace DWMPHorde.Sync
{
    /// <summary>
    /// A client shows a dialogue board's options only when their requirements pass at
    /// display time (vanilla one-shot check). Requirement flags come from the host's
    /// replay of the same board, so a fast clicker can display the next board before
    /// its flags arrive: the option list stays empty and the talk cannot continue
    /// (lever positions, oven cook choices). When synced flags land while the open
    /// window is stuck with no options, show the current board again so the options
    /// re-evaluate. Re-display runs under the normal board defer, so it cannot
    /// double-apply world state (shared flag writes are skipped, events blocked).
    /// </summary>
    internal static class DialogStuckBoardRefresh
    {
        internal static void RefreshIfDecisionStuck()
        {
            try
            {
                if (DialogMirror.Driving)
                    return;
                DialogueWindow dw = Singleton<UI>.Instance != null
                    ? Singleton<UI>.Instance.dialogueWindow
                    : null;
                if (dw == null || !dw.opened || !dw.displayingDialogue || !dw.needsDecision)
                    return;
                if (dw.currentDialogue == null)
                    return;
                if (dw.menuOptions != null && dw.menuOptions.Count > 0)
                    return;
                Traverse t = Traverse.Create(dw);
                int cur = t.Field("currentBoard").GetValue<int>();
                if (cur < 0)
                    return;
                t.Field("currentBoard").SetValue(cur - 1);
                t.Method("displayNextBoard").GetValue();
                ModLog.Event(LogCat.Session,
                    "[DialogOutcome] re-showed stuck board of '" + dw.currentDialogue.fullName + "' after flags arrived");
            }
            catch (System.Exception ex) { ModLog.Swallowed(ex); }
        }
    }
}
