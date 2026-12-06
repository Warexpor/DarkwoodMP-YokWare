using System;
using System.Collections.Generic;
using DWMPHorde;
using DWMPHorde.Logging;
using DWMPHorde.Patches;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>
    /// Dialog outcome apply / world-only drain (host displayDialogue + one-shot boards).
    /// </summary>
    internal sealed partial class DialogOutcomeApplyNetHandlers
    {
        private readonly LanNetworkManager _net;
        private DialogOutcomeCloseNetHandlers _close;

        private Coroutine _dialogWorldDrainCo;
        // The closes waiting for the drain / a queued outcome. One per NPC: with three players
        // two talks can end during one drain, and a single slot kept only the later close (the
        // first NPC's onCloseDialogue, e.g. a dream door opening, never ran).
        private readonly List<NpcRef> _pendingCloses = new List<NpcRef>(2);
        // Whose drain is running (the NPC body and the peer), so another peer's Release / apply,
        // or a talk with another NPC of the same name, cannot abort it.
        private NPC _drainNpc;
        private int _drainOwnerId;
        // The drain's talk ended on its speaker: advance each board at once (RushWorldOnlyDrainForRelease).
        private bool _drainRush;

        // Outcomes that arrived while the host's dialogue window was busy with another NPC.
        private sealed class DeferredApply
        {
            public DialogOutcomeSyncMessage Msg;
            public int From;
            public float QueuedAt;
        }

        /// <summary>A queued outcome for this NPC is still waiting (its close must wait too).</summary>
        internal bool HasDeferredApplyFor(NpcRef npc)
        {
            for (int i = 0; i < _deferredApplies.Count; i++)
                if (NpcRef.From(_deferredApplies[i].Msg).Matches(npc))
                    return true;
            return false;
        }
        private readonly System.Collections.Generic.List<DeferredApply> _deferredApplies =
            new System.Collections.Generic.List<DeferredApply>();
        private Coroutine _deferredApplyCo;
        // The queue itself is applying its head (that apply must not queue behind the rest).
        private bool _applyingDeferred;
        // Drain start / finish counters (see the StartCoroutine site).
        private int _drainGeneration;
        private int _drainDoneGeneration;

        internal DialogOutcomeApplyNetHandlers(LanNetworkManager net)
        {
            _net = net ?? throw new ArgumentNullException(nameof(net));
        }

        /// <summary>Wire close sibling after both are constructed (Awake order).</summary>
        internal void BindClose(DialogOutcomeCloseNetHandlers close)
        {
            _close = close ?? throw new ArgumentNullException(nameof(close));
        }

        internal bool IsWorldDrainActive => _dialogWorldDrainCo != null;

        internal void DeferCloseUntilDrainDone(NpcRef npc)
        {
            if (!npc.IsValid)
                return;
            for (int i = 0; i < _pendingCloses.Count; i++)
            {
                if (_pendingCloses[i].Matches(npc))
                    return;
            }
            _pendingCloses.Add(npc);
        }

        private bool TakePendingClose(NpcRef npc, out NpcRef pending)
        {
            for (int i = 0; i < _pendingCloses.Count; i++)
            {
                if (!_pendingCloses[i].Matches(npc))
                    continue;
                pending = _pendingCloses[i];
                _pendingCloses.RemoveAt(i);
                return true;
            }
            pending = default;
            return false;
        }

        /// <summary>
        /// The one shared DialogueWindow cannot replay a peer's node while the host is mid-talk
        /// with a different NPC (rebinding dw.npc / displayDialogue wiped the host's own window and
        /// the silent close then swallowed its real close), nor preempt another peer's pending drain
        /// (another NPC, including one that only shares the name).
        /// </summary>
        private bool ApplyBusyFor(DialogueWindow dw, NPC npc)
        {
            if (dw == null) return false;
            // The host listens in on someone's talk: its window is that view until it leaves.
            if (DialogMirror.SpectatorActive)
                return true;
            // Host is mid-tween (e.g. closing dialogue/trade black-screen fade), in a shop, or in
            // the oven leveling menu: world-only apply would deactivate DialogueWindow mid-fade
            // and strand the host on a black screen.
            if (dw.tweening || (dw.gameObject.activeInHierarchy && dw.opened))
                return true;
            if (Player.Instance != null && (Player.Instance.inShop || Player.Instance.inLevelingMenu))
                return true;
            // The host is this NPC's speaker (it was handed the talk a peer left): what that peer
            // still had on the way would run its boards in the host's own open window.
            if (npc != null && NpcDialogueLock.GetOwner(NpcRef.Of(npc)) == _net.LocalPlayerId
                && GeFireActorContext.PeekOr(_net.CurrentReceivePlayerId) != _net.LocalPlayerId)
                return true;
            if (Player.Instance != null && Player.Instance.inDialogue && dw.opened
                && dw.npc != null && (npc == null || dw.npc != npc))
                return true;
            if (_dialogWorldDrainCo != null && _drainNpc != null && _drainNpc != npc)
                return true;
            return false;
        }

        /// <summary>Outcomes are applied in the order they came: a new one never passes the queue.</summary>
        private bool QueuedAhead => !_applyingDeferred && _deferredApplies.Count > 0;

        /// <summary>
        /// Session end: drop queued outcomes, stop the drain / replay coroutines and forget the pending
        /// close, so nothing from this session replays into (or closes a dialogue of) the next one.
        /// </summary>
        internal void ClearPendingApply()
        {
            if (_deferredApplyCo != null)
            {
                try { _net.StopCoroutine(_deferredApplyCo); } catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
                _deferredApplyCo = null;
            }
            _deferredApplies.Clear();
            if (_dialogWorldDrainCo != null)
            {
                try { _net.StopCoroutine(_dialogWorldDrainCo); } catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
                _dialogWorldDrainCo = null;
            }
            _drainNpc = null;
            _drainOwnerId = 0;
            _pendingCloses.Clear();
        }

        /// <summary>A queued outcome may have been holding back that NPC's close: run it once none is left.</summary>
        private void ReplayDeferredCloseIfIdle(NpcRef npc)
        {
            if (_dialogWorldDrainCo != null || HasDeferredApplyFor(npc))
                return;
            if (TakePendingClose(npc, out NpcRef pending))
                _close.HostFireNpcCloseDialogue(pending);
        }

        private void DeferApply(DialogOutcomeSyncMessage msg)
        {
            var deferred = new DeferredApply
            {
                Msg = msg,
                From = GeFireActorContext.PeekOr(_net.CurrentReceivePlayerId),
                QueuedAt = Time.realtimeSinceStartup
            };
            // The queue's own head found the window busy again: it keeps its place.
            if (_applyingDeferred)
                _deferredApplies.Insert(0, deferred);
            else
                _deferredApplies.Add(deferred);
            ModRuntime.LegacyInfo(
                $"[DialogOutcome] host window busy — deferring apply NPC={msg.NpcName} "
                + $"dialogue={msg.DialogueName} target={msg.TargetDialogueName}");
            if (_deferredApplyCo == null)
                _deferredApplyCo = _net.StartCoroutine(DrainDeferredApplies());
        }

        /// <summary>
        /// A peer's dialogue outcome is its quest progress (flags, story events, shared reputation;
        /// the items already changed hands on the peer). It is never dropped: it waits, in order,
        /// until the host's one dialogue window is free, including while the host talks to that
        /// same NPC. Only the end of the session clears the queue (<see cref="ClearPendingApply"/>).
        /// </summary>
        private System.Collections.IEnumerator DrainDeferredApplies()
        {
            try
            {
                while (_deferredApplies.Count > 0)
                {
                    DeferredApply next = _deferredApplies[0];
                    var dw = Singleton<UI>.Instance?.dialogueWindow;
                    NPC npc = DialogOutcomeCloseNetHandlers.ResolveNpc(NpcRef.From(next.Msg));
                    bool hostTalkingToIt = dw != null && npc != null && Player.Instance != null
                        && Player.Instance.inDialogue && dw.opened && dw.npc == npc;
                    if (hostTalkingToIt || dw != null && ApplyBusyFor(dw, npc))
                    {
                        yield return new WaitForSecondsRealtime(0.25f);
                        continue;
                    }

                    _deferredApplies.RemoveAt(0);
                    float waited = Time.realtimeSinceStartup - next.QueuedAt;
                    if (waited > 5f)
                        ModRuntime.LegacyInfo($"[DialogOutcome] applying outcome NPC={next.Msg.NpcName} after {waited:F0}s wait");
                    // Outside the inbound packet: stamp the sender as the GE actor explicitly.
                    bool pushed = next.From > 0 && GeFireActorContext.Depth == 0;
                    if (pushed) GeFireActorContext.Push(next.From);
                    _applyingDeferred = true;
                    try { HandleDialogOutcomeSync(next.Msg); }
                    catch (Exception ex)
                    {
                        ModRuntime.Log?.LogWarning("[DialogOutcome] deferred apply failed: " + ex.Message);
                    }
                    finally
                    {
                        _applyingDeferred = false;
                        if (pushed) GeFireActorContext.Pop();
                    }
                    ReplayDeferredCloseIfIdle(NpcRef.From(next.Msg));
                    // One outcome per frame: an apply that queued itself again cannot spin.
                    yield return null;
                }
            }
            finally
            {
                _deferredApplyCo = null;
            }
        }

        internal void HandleDialogOutcomeSync(DialogOutcomeSyncMessage msg)
        {
            if (string.IsNullOrEmpty(msg.NpcName) || _net.Role != NetworkRole.Host) return;

            UI ui = Singleton<UI>.Instance;
            var dw = ui != null ? ui.dialogueWindow : null;
            if (dw == null) return;

            // Linear / source board commit (no dest). Decision-board world outcomes live here.
            if (string.IsNullOrEmpty(msg.TargetDialogueName))
            {
                HostOneShotApplyBoard(msg);
                return;
            }

            // Path A: dest dialogue node (reliable for solo-client conversations).
            if (!string.IsNullOrEmpty(msg.TargetDialogueName))
            {
                NPC npc = DialogOutcomeCloseNetHandlers.ResolveNpc(NpcRef.From(msg));
                if (npc == null)
                {
                    ModLog.WarnRate(LogCat.World, "dlg-apply-npc-miss:" + msg.NpcName,
                        $"[DialogOutcome] NPC '{NpcRef.From(msg)}' not found for target={msg.TargetDialogueName}");
                    return;
                }

                if (QueuedAhead || ApplyBusyFor(dw, npc))
                {
                    DeferApply(msg);
                    return;
                }

                // Decided on instance identity BEFORE any rebind: a name compare after
                // `dw.npc = npc` is always true, and two NPCs can share a name across worlds.
                bool hostWasInThisTalk = Player.Instance != null
                    && Player.Instance.inDialogue
                    && dw.opened
                    && dw.npc == npc;

                // Vanilla onPress marks source node alreadyShown before switching.
                if (!string.IsNullOrEmpty(msg.DialogueName) && npc.characterDialogue != null)
                {
                    try
                    {
                        var source = npc.characterDialogue.getDialogue(msg.DialogueName);
                        if (source != null)
                        {
                            source.alreadyShown = true;
                            source.gossipShown = true;
                        }
                    }
                    catch (System.Exception ex)
                    {
                        if (ModRuntime.VerboseLogging)
                            ModRuntime.Log?.LogWarning("[DialogOutcome] mark source: " + ex.Message);
                    }
                }

                ModRuntime.LegacyInfo(
                    $"[DialogOutcome] Host world-only displayDialogue target={msg.TargetDialogueName} " +
                    $"source={msg.DialogueName} NPC={msg.NpcName} (wasInTalk={hostWasInThisTalk})");

                // Guard must stay active through displayDialogue + teardown: vanilla close
                // (and startDream close inside displayNextBoard) black-fades + Save → SaveSync.
                // lookKeyhole_dream changePortrait chains displayNextBoard after 1.5s. Do not
                // silent-close immediately or later boards / flags never run (door stays shut).
                if (_dialogWorldDrainCo != null)
                {
                    try { _net.StopCoroutine(_dialogWorldDrainCo); } catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
                    _dialogWorldDrainCo = null;
                    _drainNpc = null;
                    // The stopped drain held no guard scope across its waits; nothing to unwind.
                    DialogHostApplyGuard.EndDrain();
                    // Scrub leftover oven/keyhole backdrop before the next world-only apply.
                    // SilentClose nulls dw.npc — re-bind after scrub (lookAtBottle→lookAtPot NRE).
                    try
                    {
                        DWMPHorde.Patches.DialogHostSilentClosePatch.SilentCloseAfterWorldApply(dw);
                    }
                    catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
                }

                // Bind AFTER drain scrub — SilentCloseAfterWorldApply clears dw.npc.
                dw.npc = npc;
                if (Player.Instance != null)
                    Player.Instance.talkedToNPC = npc;
                if (dw.npc == null || dw.npc.characterDialogue == null)
                {
                    ModRuntime.Log?.LogWarning(
                        "[DialogOutcome] world-only displayDialogue aborted — npc/characterDialogue null"
                        + " target=" + msg.TargetDialogueName + " NPC=" + msg.NpcName);
                    HostFinishDialogWorldApply(npc);
                    return;
                }

                DialogHostApplyGuard.BeginWorldOnly();
                try
                {
                    // Inside the try: a throw here must still reach the catch's EndWorldOnly.
                    DialogHostApplyGuard.ClearChainedDisplayBlock();
                    DialogHostApplyGuard.DestDrainActive = true;
                    if (!hostWasInThisTalk)
                        DWMPHorde.Patches.DialogHostPresentation.ArmStickySuppress();

                    // World-only apply needs an active DialogueWindow (lookKeyhole boards
                    // StartCoroutine setPortrait on an inactive object can leave
                    // Core.forbidInputs set.
                    if (dw.gameObject != null && !dw.gameObject.activeSelf)
                        dw.gameObject.SetActive(true);

                    dw.displayDialogue(msg.TargetDialogueName);

                    if (hostWasInThisTalk)
                    {
                        DialogHostApplyGuard.EndWorldOnly();
                    }
                    else if (Core.forbidInputs || (dw.displayingDialogue && dw.currentDialogue != null
                             && dw.currentDialogue.boards != null && dw.currentDialogue.boards.Count > 1))
                    {
                        // Multi-board / portrait chain: delayed boards finish over the next
                        // frames. The guard is not held across the wait; each board advance and
                        // the final close re-enter it for just their synchronous body.
                        _drainNpc = npc;
                        _drainOwnerId = GeFireActorContext.PeekOr(_net.CurrentReceivePlayerId);
                        DialogHostApplyGuard.BeginDrain(_drainOwnerId);
                        // The drain can finish inside StartCoroutine (first slice exits the loop);
                        // its finally already ran, so a finished handle must not be stored as live.
                        int drainGen = ++_drainGeneration;
                        Coroutine co = _net.StartCoroutine(HostDrainWorldOnlyDialogue(dw, npc));
                        if (_drainDoneGeneration != drainGen)
                            _dialogWorldDrainCo = co;
                        DialogHostApplyGuard.EndWorldOnly();
                        return;
                    }
                    else
                    {
                        if (dw.displayingDialogue || dw.npc != null)
                            dw.close(); // DialogHostSilentClosePatch while guard Active
                        else
                            DWMPHorde.Patches.DialogHostSilentClosePatch.SilentCloseAfterWorldApply(dw);
                        DialogHostApplyGuard.EndWorldOnly();
                    }
                }
                catch (Exception ex)
                {
                    ModRuntime.Log?.LogWarning(
                        "[DialogOutcome] world-only displayDialogue failed: " + ex.Message
                        + " target=" + msg.TargetDialogueName
                        + " NPC=" + msg.NpcName
                        + " npcBound=" + (dw != null && dw.npc != null));
                    try
                    {
                        DWMPHorde.Patches.DialogHostSilentClosePatch.SilentCloseAfterWorldApply(dw);
                    }
                    catch (Exception inner) { ModLog.Swallowed(inner); /* ignore */ }
                    try
                    {
                        Core.forbidInputs = false;
                        Core.cantChangeForbidInputs = false;
                    }
                    catch (Exception inner) { ModLog.Swallowed(inner); /* ignore */ }
                    DialogHostApplyGuard.EndWorldOnly();
                    HostFinishDialogWorldApply(npc);
                    return;
                }

                HostFinishDialogWorldApply(npc);
                return;
            }

            // Path B: legacy index click when host UI matches exactly (also world-only).
            if (dw.npc == null || !NpcRef.From(msg).Matches(dw.npc)) return;
            if (dw.currentDialogue == null || dw.currentDialogue.fullName != msg.DialogueName) return;

            int currentBoard = Traverse.Create(dw).Field("currentBoard").GetValue<int>();
            if (currentBoard != msg.BoardIndex) return;
            if (msg.DecisionIndex < 0 || msg.DecisionIndex >= dw.menuOptions.Count) return;

            var btn = dw.menuOptions[msg.DecisionIndex];
            if (btn != null)
            {
                ModRuntime.LegacyInfo($"[DialogOutcome] Host world-only click decision index={msg.DecisionIndex} NPC={msg.NpcName}");
                DialogHostApplyGuard.BeginWorldOnly();
                DWMPHorde.Patches.DialogHostPresentation.ArmStickySuppress();
                try
                {
                    btn.getClicked();
                }
                finally
                {
                    DialogHostApplyGuard.EndWorldOnly();
                    UI uiAfter = Singleton<UI>.Instance;
                    var dwUi = uiAfter != null ? uiAfter.dialogueWindow : null;
                    if (dwUi == null || !dwUi.displayingDialogue)
                        DWMPHorde.Patches.DialogHostPresentation.ScrubAndDisarm(dwUi);
                }
            }
        }

        internal void HostOneShotApplyBoard(DialogOutcomeSyncMessage msg)
        {
            if (string.IsNullOrEmpty(msg.DialogueName) || msg.BoardIndex < 0)
                return;

            NPC npc = DialogOutcomeCloseNetHandlers.ResolveNpc(NpcRef.From(msg));
            if (npc == null || npc.characterDialogue == null)
            {
                ModLog.WarnRate(LogCat.World, "dlg-board-npc-miss:" + msg.NpcName,
                    $"[DialogOutcome] NPC '{NpcRef.From(msg)}' not found for board apply");
                return;
            }

            UI ui = Singleton<UI>.Instance;
            var dw = ui != null ? ui.dialogueWindow : null;
            if (dw == null) return;

            CharacterDialogue.Dialogue dialogue = null;
            try { dialogue = npc.characterDialogue.getDialogue(msg.DialogueName); }
            catch (Exception ex) { ModLog.Swallowed(ex); dialogue = null; }
            if (dialogue == null)
            {
                ModLog.WarnRate(LogCat.World, "dlg-board-dialogue-miss:" + msg.NpcName + ":" + msg.DialogueName,
                    $"[DialogOutcome] dialogue '{msg.DialogueName}' not found on {msg.NpcName}");
                return;
            }

            if (QueuedAhead || ApplyBusyFor(dw, npc))
            {
                DeferApply(msg);
                return;
            }

            // Identity check first; only then bind. Rebinding first made this always true and the
            // silent close that follows tore down the host's own conversation.
            bool hostWasInThisTalk = Player.Instance != null
                && Player.Instance.inDialogue
                && dw.opened
                && dw.npc == npc;

            dw.npc = npc;
            if (Player.Instance != null)
                Player.Instance.talkedToNPC = npc;

            DialogHostApplyGuard.BeginWorldOnly();
            DialogHostApplyGuard.BeginOneShotBoard();
            if (!hostWasInThisTalk)
                DWMPHorde.Patches.DialogHostPresentation.ArmStickySuppress();
            try
            {
                if (dw.gameObject != null && !dw.gameObject.activeSelf)
                    dw.gameObject.SetActive(true);

                dw.currentDialogue = dialogue;
                Traverse.Create(dw).Field("currentBoard").SetValue(msg.BoardIndex - 1);
                // The porter's "which hideout" board lists choices by the hideout the local body is
                // in (whereAmI.bigLocation.hideoutId). Replaying a client's talk with the host out in
                // the forest threw there and lost the board's outcomes: list them for the hideout the
                // porter stands in, which is where the client is.
                WhereAmI where = Player.Instance != null ? Player.Instance.whereAmI : null;
                Location prevWhere = where != null ? where.location : null;
                bool swapWhere = where != null
                    && dialogue.type == CharacterDialogue.Dialogue.Type.porterHideoutQuestion;
                if (swapWhere)
                {
                    Location npcLoc = npc.GetComponentInParent<Location>(true);
                    if (npcLoc != null)
                        where.location = npcLoc.bigLocation != null ? npcLoc.bigLocation : npcLoc;
                    else
                        swapWhere = false;
                }
                try
                {
                    Traverse.Create(dw).Method("displayNextBoard").GetValue();
                }
                finally
                {
                    if (swapWhere)
                        where.location = prevWhere;
                }

                if (!hostWasInThisTalk)
                    DWMPHorde.Patches.DialogHostSilentClosePatch.SilentCloseAfterWorldApply(dw);
            }
            catch (Exception ex)
            {
                ModRuntime.Log?.LogWarning("[DialogOutcome] one-shot board apply failed: " + ex.Message);
            }
            finally
            {
                DialogHostApplyGuard.EndOneShotBoard();
                DialogHostApplyGuard.EndWorldOnly();
                if (!hostWasInThisTalk)
                    DWMPHorde.Patches.DialogHostPresentation.ScrubAndDisarm(dw);
            }

            HostFinishDialogWorldApply(npc);
            ModRuntime.LegacyInfo(
                $"[DialogOutcome] one-shot board NPC={msg.NpcName} dialogue={msg.DialogueName} board={msg.BoardIndex}");
        }

        internal void HandleDialogTreeState(DialogTreeStateMessage msg)
        {
            if (string.IsNullOrEmpty(msg.Payload)) return;

            DWMPHorde.Sync.DialogTreeSync.ApplyPayload(msg.Payload);

            // Host: fan-out to other peers after apply.
            if (_net.Role == NetworkRole.Host)
            {
                int from = _net.CurrentReceivePlayerId;
                if (from > 0)
                {
                    _net.SendToAllExcept(from, NetMessageType.DialogTreeState,
                        w => msg.Serialize(w), LiteNetLib.DeliveryMethod.ReliableOrdered);
                }
            }
        }
    }
}
