using System.Collections.Generic;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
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
    /// re-evaluate. Re-display runs under the network-apply guard plus the normal
    /// board defer, so it cannot ghost-sync a board commit or double-apply world
    /// state; boards carrying item, experience, reputation, transport, dream or cook
    /// outcomes are left alone (their local effects are not idempotent).
    /// </summary>
    internal static class DialogStuckBoardRefresh
    {
        /// <summary>Refreshes per talk board before giving up for this talk.</summary>
        private const int MaxRefreshesPerBoard = 3;

        private static readonly Dictionary<string, int> _refreshCounts = new Dictionary<string, int>(); // reset-in: Reset

        internal static void Reset()
        {
            _refreshCounts.Clear();
        }

        internal static void RefreshIfDecisionStuck()
        {
            try
            {
                if (DialogMirror.Driving)
                    return;
                DialogueWindow dw = Singleton<UI>.Instance != null
                    ? Singleton<UI>.Instance.dialogueWindow
                    : null;
                if (dw == null || dw.npc == null || !dw.opened || !dw.displayingDialogue || !dw.needsDecision)
                    return;
                if (dw.currentDialogue == null)
                    return;
                if (dw.menuOptions != null && dw.menuOptions.Count > 0)
                    return;
                Traverse t = Traverse.Create(dw);
                int cur = t.Field("currentBoard").GetValue<int>();
                if (cur < 0 || dw.currentDialogue.boards == null || cur >= dw.currentDialogue.boards.Count)
                    return;
                var board = dw.currentDialogue.boards[cur];
                if (board == null || !BoardSafeToReplay(board))
                    return;
                string key = (dw.currentDialogue.fullName ?? "?") + "#" + cur;
                if (!_refreshCounts.TryGetValue(key, out int n))
                    n = 0;
                if (n >= MaxRefreshesPerBoard)
                    return;
                _refreshCounts[key] = n + 1;
                using (new NetworkApplyGuard())
                {
                    t.Field("currentBoard").SetValue(cur - 1);
                    t.Method("displayNextBoard").GetValue();
                }
                ModLog.Event(LogCat.Session,
                    "[DialogOutcome] re-showed stuck board of '" + dw.currentDialogue.fullName + "' after flags arrived");
            }
            catch (System.Exception ex) { ModLog.Swallowed(ex); }
        }

        /// <summary>
        /// True when showing this board twice changes nothing locally: flag sets are
        /// skipped on the client and re-apply identically, event fires and map marks
        /// are blocked, portraits and option unlocks are idempotent.
        /// </summary>
        private static bool BoardSafeToReplay(CharacterDialogue.Dialogue.Board board)
        {
            if (board.outcomes == null)
                return true;
            for (int i = 0; i < board.outcomes.Count; i++)
            {
                var o = board.outcomes[i];
                if (o == null)
                    continue;
                switch (o.type)
                {
                    case CharacterDialogue.Dialogue.Board.Outcome.Type.worldFlag:
                    case CharacterDialogue.Dialogue.Board.Outcome.Type.fireWorldEvent:
                    case CharacterDialogue.Dialogue.Board.Outcome.Type.setDontWantToTalk:
                    case CharacterDialogue.Dialogue.Board.Outcome.Type.addSpecialDialogueOption:
                    case CharacterDialogue.Dialogue.Board.Outcome.Type.enableDialogue:
                    case CharacterDialogue.Dialogue.Board.Outcome.Type.changePortrait:
                    case CharacterDialogue.Dialogue.Board.Outcome.Type.changePortraitWithOverlayAnim:
                    case CharacterDialogue.Dialogue.Board.Outcome.Type.displayMainOptions:
                    case CharacterDialogue.Dialogue.Board.Outcome.Type.dontSaveAfterExit:
                    case CharacterDialogue.Dialogue.Board.Outcome.Type.dontTweenBlackScreenWhenExiting:
                        break;
                    default:
                        return false;
                }
            }
            return true;
        }
    }
}
