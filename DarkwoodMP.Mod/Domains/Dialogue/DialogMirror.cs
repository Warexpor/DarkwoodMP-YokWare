using System.Collections;
using System.Collections.Generic;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;
using UnityEngine.Video;

namespace DWMPHorde.Sync
{
    /// <summary>
    /// Listening in on another player's dialogue. One player talks to an NPC (the dialogue lock
    /// keeps it to one); a second player who tries to talk to that NPC now joins as a listener
    /// instead of being turned away, and sees the talking player's dialogue window as it is: the
    /// same portrait (and its changes), the same lines writing out, the same options, the same
    /// highlighted choice. Only the talking player acts; the listener can leave with Esc. The
    /// trading screen is not shown (the listener keeps the portrait until the talk goes on).
    /// <para>
    /// The talking player reports every screen of its window to the host as built (each element's
    /// text, place, colour, sprite, typing speed), so the listener rebuilds exactly that, without
    /// evaluating anything itself: its own bag, flags or location never change what it sees, and
    /// nothing it watches runs an outcome on its side (choices reach the world from the talking
    /// player as before). The host keeps each talk's latest screen for a player joining midway.
    /// </para>
    /// </summary>
    internal static class DialogMirror
    {
        private const string PrefabRoot = "UI/Dialogue/";

        // ---- shared helpers -------------------------------------------------------------------

        private static readonly AccessTools.FieldRef<DialogueWindow, int> CurrentBoard =
            AccessTools.FieldRefAccess<DialogueWindow, int>("currentBoard");
        private static readonly AccessTools.FieldRef<DialogueWindow, float> BoardStartedAt =
            AccessTools.FieldRefAccess<DialogueWindow, float>("timeStartedDisplayingBoard");
        private static readonly AccessTools.FieldRef<WritingText, float> WriteSpeed =
            AccessTools.FieldRefAccess<WritingText, float>("writeSpeed");

        private static DialogueWindow Window => Singleton<UI>.Instance != null ? Singleton<UI>.Instance.dialogueWindow : null;

        /// <summary>
        /// Runs the mirror's waits on the controller. The dialogue window's own GameObject is
        /// inactive until a talk opens: a listener's open started there was dropped by Unity
        /// ("Coroutine couldn't be started … DialogueWindow is inactive"), so joining took a
        /// second try.
        /// </summary>
        private static void Run(IEnumerator routine)
        {
            MonoBehaviour host = Singleton<Controller>.Instance;
            if (host == null || !host.isActiveAndEnabled)
                host = ModRuntime.Network as MonoBehaviour;
            if (host != null)
                host.StartCoroutine(routine);
        }

        /// <summary>Marks a mirrored option's vanilla Button.function in its Target (options have no DialogueButton).</summary>
        private const string FunctionMark = "fn:";

        /// <summary>The options a listener may use itself: leave, and open its own trade.</summary>
        internal static bool IsListenerFunction(string function)
            => function == "exitDialogue" || function == "showTrading";

        internal static void Reset()
        {
            // Session end: a listener's window goes with it.
            if (SpectatorActive)
            {
                try { ForceCloseView(); }
                catch (System.Exception ex) { ModLog.Swallowed(ex); /* UI mid-teardown */ }
            }
            SpectatorActive = false;
            Closing = false;
            Driving = false;
            _viewReady = false;
            _pendingJoin = false;
            DeniedNpc = null;
            _joinSentAt = 0f;
            _lastHighlightSent = -2;
            _npc = null;
            _npcRef = default;
            _ownerId = -1;
            _pendingScreen = null;
            _pendingDone = false;
            _pendingSelect = -1;
            _pendingPortrait = -1;
            _portraitOverride = -1;
            _renderFrame = -1;
            _sessions.Clear();
            _ownerOpen = false;
            _ownerDoneSent = false;
            _openAsOwner = false;
            _openWaiting = false;
            _autoTradeDone = false;
            HandingOver = false;
            BoardDepth = 0;
        }

        private static string KindName(byte kind)
        {
            switch (kind)
            {
                case DialogMirrorElement.KindDialogueOption: return "DialogueOption";
                case DialogMirrorElement.KindExclamationMark: return "ExclamationMark";
                case DialogMirrorElement.KindItemIcon: return "DialogueItemIcon";
                case DialogMirrorElement.KindShowItemBtn: return "ShowItemBtn";
                case DialogMirrorElement.KindDecisionBtn: return "DecisionBtn";
                case DialogMirrorElement.KindText: return "Text";
                case DialogMirrorElement.KindDescText: return "DescText";
                default: return null;
            }
        }

        private static int KindOf(string name)
        {
            switch (name)
            {
                case "DialogueOption": return DialogMirrorElement.KindDialogueOption;
                case "ExclamationMark": return DialogMirrorElement.KindExclamationMark;
                case "DialogueItemIcon": return DialogMirrorElement.KindItemIcon;
                case "ShowItemBtn": return DialogMirrorElement.KindShowItemBtn;
                case "DecisionBtn": return DialogMirrorElement.KindDecisionBtn;
                case "Text": return DialogMirrorElement.KindText;
                case "DescText": return DialogMirrorElement.KindDescText;
                default: return -1;
            }
        }

        private static void Stamp(ref DialogMirrorMessage m, NpcRef npc)
        {
            m.NpcName = npc.Name ?? "";
            m.HasPos = npc.HasPos;
            m.PosX = npc.Pos.x;
            m.PosY = npc.Pos.y;
            m.PosZ = npc.Pos.z;
            m.Dream = npc.Dream;
        }

        private static NpcRef RefOf(DialogMirrorMessage m) => new NpcRef
        {
            Name = m.NpcName,
            HasPos = m.HasPos,
            Pos = new Vector3(m.PosX, m.PosY, m.PosZ),
            Dream = m.Dream
        };

        // ---- talking player: report the window --------------------------------------------------

        private static bool _ownerOpen; // reset-in: Reset
        private static bool _ownerDoneSent; // reset-in: Reset
        internal static bool AllowOwnerCaptureDuringApply; // process-scoped: call-scoped, restored in finally

        /// <summary>This window is the local player's own conversation (not a replay, not a listener's view).</summary>
        internal static bool OwnerCapturing(DialogueWindow dw)
        {
            if (dw == null || dw.npc == null || SpectatorActive)
                return false;
            if (DialogHostApplyGuard.DialogueApplyActive
                || (LanNetworkManager.IsApplyingRemoteState && !AllowOwnerCaptureDuringApply))
                return false;
            return NetGuard.Connected(out _);
        }

        private static void OwnerSend(DialogMirrorMessage m)
        {
            if (!NetGuard.Connected(out LanNetworkManager net))
                return;
            m.OwnerId = net.LocalPlayerId;
            if (net.Role == NetworkRole.Host)
                OnOwnerEvent(net, net.LocalPlayerId, m);
            else
                net.Send(NetMessageType.DialogMirror, w => m.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        /// <summary>initiateDialogue went ahead (the lock let this player talk).</summary>
        internal static void OwnerOpened(DialogueWindow dw)
        {
            if (!OwnerCapturing(dw))
                return;
            _ownerOpen = true;
            _ownerDoneSent = false;
            var m = new DialogMirrorMessage { Kind = DialogMirrorMessage.KindOpen, Index = (int)dw.npc.portraitType };
            Stamp(ref m, NpcRef.Of(dw.npc));
            OwnerSend(m);
        }

        /// <summary>
        /// Boards being displayed right now (displayNextBoard on the stack). A close inside one is
        /// the talk ending itself (an exit outcome), not the player leaving it.
        /// </summary>
        internal static int BoardDepth; // process-scoped: call-scoped, unwound by DialogDisplayNextBoardPatch's Finalizer

        /// <summary>The talk closing now ended itself: it is over for its listeners too.</summary>
        internal static bool TalkEndedItself => BoardDepth > 0;

        /// <param name="ended">The talk ended itself (no hand-over to a listener).</param>
        internal static void OwnerClosed(bool ended = false)
        {
            if (!_ownerOpen)
                return;
            _ownerOpen = false;
            OwnerSend(new DialogMirrorMessage { Kind = DialogMirrorMessage.KindClose, Flag = ended });
        }

        internal static void OwnerSimple(DialogueWindow dw, byte kind, int index = 0, bool flag = false)
        {
            if (!_ownerOpen || !OwnerCapturing(dw))
                return;
            OwnerSend(new DialogMirrorMessage { Kind = kind, Index = index, Flag = flag });
        }

        /// <summary>The children a populate / board call is about to replace (Destroy is deferred).</summary>
        internal static HashSet<int> ChildIds(Transform container)
        {
            var set = new HashSet<int>();
            if (container == null)
                return set;
            for (int i = 0; i < container.childCount; i++)
                set.Add(container.GetChild(i).gameObject.GetInstanceID());
            return set;
        }

        /// <summary>The options or show-item list just built (children not in <paramref name="before"/>).</summary>
        internal static void OwnerPanel(DialogueWindow dw, byte kind, Transform container, HashSet<int> before)
        {
            if (!_ownerOpen || !OwnerCapturing(dw) || container == null)
                return;
            _ownerDoneSent = false;
            _lastHighlightSent = -2;
            var list = new List<DialogMirrorElement>(8);
            for (int i = 0; i < container.childCount && list.Count < DialogMirrorMessage.MaxElements; i++)
            {
                Transform t = container.GetChild(i);
                if (before != null && before.Contains(t.gameObject.GetInstanceID()))
                    continue;
                if (TryCapture(dw, t, out DialogMirrorElement e))
                    list.Add(e);
            }
            var m = new DialogMirrorMessage { Kind = kind, Elements = list.ToArray() };
            PositionMe pm = container.GetComponent<PositionMe>();
            if (pm != null)
            {
                m.OffsetX = pm.offset.x;
                m.OffsetY = pm.offset.y;
            }
            OwnerSend(m);
        }

        /// <summary>A board vanilla just displayed (its elements were added after <paramref name="before"/>).</summary>
        internal static void OwnerBoard(DialogueWindow dw, HashSet<int> before)
        {
            if (!_ownerOpen || !OwnerCapturing(dw) || dw.currentDialogue == null)
                return;
            _ownerDoneSent = false;
            _lastHighlightSent = -2;
            var list = new List<DialogMirrorElement>(6);
            bool started = false;
            bool first = true;
            for (int i = 0; i < dw.currentBoardElements.Count && list.Count < DialogMirrorMessage.MaxElements; i++)
            {
                Transform t = dw.currentBoardElements[i];
                if (t == null || t.parent != dw.dialogue)
                    continue;
                if (before != null && before.Contains(t.gameObject.GetInstanceID()))
                    continue;
                if (!TryCapture(dw, t, out DialogMirrorElement e))
                    continue;
                if (first)
                {
                    WritingText wt = t.GetComponent<WritingText>();
                    started = wt != null && wt.writing;
                    first = false;
                }
                list.Add(e);
            }
            var m = new DialogMirrorMessage
            {
                Kind = DialogMirrorMessage.KindBoard,
                DialogueName = dw.currentDialogue.fullName ?? "",
                Index = CurrentBoard(dw),
                Flag = started,
                Elements = list.ToArray()
            };
            PositionMe pm = dw.dialogue.GetComponent<PositionMe>();
            if (pm != null)
            {
                m.OffsetX = pm.offset.x;
                m.OffsetY = pm.offset.y;
            }
            OwnerSend(m);
        }

        private static int _lastHighlightSent = -2; // reset-in: Reset

        /// <summary>A button of the talking player's window was highlighted or unhighlighted.</summary>
        internal static void OwnerHighlightChanged(Button changed)
        {
            DialogueWindow dw = Window;
            if (!_ownerOpen || !OwnerCapturing(dw) || dw.menuOptions.IndexOf(changed) < 0)
                return;
            int index = -1;
            for (int i = 0; i < dw.menuOptions.Count; i++)
            {
                if (dw.menuOptions[i] != null && dw.menuOptions[i].rolledOver)
                {
                    index = i;
                    break;
                }
            }
            if (index == _lastHighlightSent)
                return;
            _lastHighlightSent = index;
            OwnerSimple(dw, DialogMirrorMessage.KindSelect, index);
        }

        /// <summary>The board's lines are all written (vanilla finishedElement / speedUpBoard).</summary>
        internal static void OwnerBoardDone(DialogueWindow dw)
        {
            if (_ownerDoneSent || !dw.boardFinished || !dw.displayingDialogue)
                return;
            _ownerDoneSent = true;
            OwnerSimple(dw, DialogMirrorMessage.KindBoardDone);
        }

        private static bool TryCapture(DialogueWindow dw, Transform t, out DialogMirrorElement e)
        {
            e = default;
            int kind = KindOf(t.gameObject.name);
            if (kind < 0)
                return false;
            Vector3 p = t.localPosition;
            e.Kind = (byte)kind;
            e.X = p.x;
            e.Y = p.y;
            e.Z = p.z;
            e.Menu = -1;
            Color c = Color.white;
            WritingText wt = t.GetComponent<WritingText>();
            tk2dTextMesh tm = t.GetComponent<tk2dTextMesh>();
            tk2dBaseSprite sp = t.GetComponent<tk2dBaseSprite>();
            if (wt != null)
            {
                e.Text = wt.destWriteText ?? "";
                e.WriteSpeed = WriteSpeed(wt);
                e.Interval = wt.dialogueCallbackInterval;
                if (wt.textMesh != null)
                    c = wt.textMesh.color;
            }
            else if (tm != null)
            {
                e.Text = tm.text ?? "";
                c = tm.color;
            }
            if (DialogTextKeys.TryFind(e.Text, out string key, out string sheet, out byte mode, out string arg))
            {
                e.LangKey = key;
                e.LangSheet = sheet;
                e.LangMode = mode;
                e.LangArg = arg;
            }
            if (sp != null)
            {
                e.Sprite = sp.CurrentSprite != null ? sp.CurrentSprite.name : "";
                if (tm == null && wt == null)
                    c = sp.color;
            }
            e.R = c.r;
            e.G = c.g;
            e.B = c.b;
            e.A = c.a;
            DialogueButton db = t.GetComponent<DialogueButton>();
            if (db != null)
                e.Target = db.destDialogueName ?? "";
            Button b = t.GetComponent<Button>();
            if (b != null)
            {
                e.Menu = (short)dw.menuOptions.IndexOf(b);
                // Exit and Trade work for a listener too (its own leave, its own trade).
                if (db == null && IsListenerFunction(b.function))
                    e.Target = FunctionMark + b.function;
            }
            return true;
        }

        /// <summary>The board about to display changes the portrait (vanilla's own outcome condition).</summary>
        internal static bool BoardPortraitChange(DialogueWindow dw, out int portrait, out bool overlay)
        {
            portrait = -1;
            overlay = false;
            CharacterDialogue.Dialogue d = dw != null ? dw.currentDialogue : null;
            if (d == null || d.boards == null)
                return false;
            int next = CurrentBoard(dw) + 1;
            if (next < 0 || next >= d.boards.Count || d.boards[next] == null || !d.boards[next].hasOutcome
                || d.boards[next].outcomes == null)
                return false;
            foreach (CharacterDialogue.Dialogue.Board.Outcome o in d.boards[next].outcomes)
            {
                if (o == null || (d.alreadyShown && !o.multipleFire))
                    continue;
                bool plain = o.type == CharacterDialogue.Dialogue.Board.Outcome.Type.changePortrait;
                bool anim = o.type == CharacterDialogue.Dialogue.Board.Outcome.Type.changePortraitWithOverlayAnim;
                if (!plain && !anim)
                    continue;
                bool met;
                try { met = o.requirementsMet(); }
                catch (System.Exception ex) { ModLog.Swallowed(ex); met = true; }
                if (!met)
                    continue;
                portrait = (int)o.portraitType;
                overlay = anim;
                return true;
            }
            return false;
        }

        // ---- host: talks, their latest screen, their listeners ----------------------------------

        private sealed class Session
        {
            public NpcRef Npc;
            public int Portrait;
            public DialogMirrorMessage? Screen;
            public bool Done;
            public int Select = -1;
            public readonly HashSet<int> Listeners = new HashSet<int>();
        }

        private static readonly Dictionary<int, Session> _sessions = new Dictionary<int, Session>(); // reset-in: Reset
        private static readonly List<int> _scratchIds = new List<int>(4); // process-scoped: scratch, cleared before each use

        /// <summary>Host: a message from a peer (or this machine's own listener / talk).</summary>
        internal static void Handle(LanNetworkManager net, DialogMirrorMessage m)
        {
            if (net == null)
                return;
            if (net.Role == NetworkRole.Host)
            {
                int sender = net.CurrentReceivePlayerId;
                if (sender <= 0)
                    return;
                if (m.Kind == DialogMirrorMessage.KindJoin)
                    HostJoin(net, sender, RefOf(m));
                else if (m.Kind == DialogMirrorMessage.KindLeave)
                    HostLeave(sender);
                else if (m.Kind < DialogMirrorMessage.KindJoin && m.Kind != DialogMirrorMessage.KindPromote)
                    OnOwnerEvent(net, sender, m);
                return;
            }
            Apply(m);
        }

        private static void OnOwnerEvent(LanNetworkManager net, int ownerId, DialogMirrorMessage m)
        {
            m.OwnerId = ownerId;
            if (m.Kind == DialogMirrorMessage.KindOpen)
            {
                // A new talk of this player: whoever watched its last one is done. A talk just
                // handed to it (no screen yet, same NPC) keeps its listeners: that is this talk.
                if (_sessions.TryGetValue(ownerId, out Session old))
                {
                    if (!old.Screen.HasValue && old.Npc.Matches(RefOf(m)))
                    {
                        old.Portrait = m.Index;
                        return;
                    }
                    CloseListeners(net, ownerId, old);
                }
                _sessions[ownerId] = new Session { Npc = RefOf(m), Portrait = m.Index };
                return;
            }
            if (!_sessions.TryGetValue(ownerId, out Session s))
                return;
            switch (m.Kind)
            {
                case DialogMirrorMessage.KindBoard:
                case DialogMirrorMessage.KindOptions:
                case DialogMirrorMessage.KindItems:
                case DialogMirrorMessage.KindTrade:
                    s.Screen = m;
                    s.Done = false;
                    s.Select = -1;
                    break;
                case DialogMirrorMessage.KindTextStart:
                    if (s.Screen.HasValue && s.Screen.Value.Kind == DialogMirrorMessage.KindBoard)
                    {
                        DialogMirrorMessage b = s.Screen.Value;
                        b.Flag = true;
                        s.Screen = b;
                    }
                    break;
                case DialogMirrorMessage.KindSpeedup:
                case DialogMirrorMessage.KindBoardDone:
                    s.Done = true;
                    break;
                case DialogMirrorMessage.KindSelect:
                    s.Select = m.Index;
                    break;
                case DialogMirrorMessage.KindPortrait:
                    s.Portrait = m.Index;
                    break;
                case DialogMirrorMessage.KindClose:
                    // Someone still listens in: the talk goes on with them, unless it ended itself
                    // (the speaker's last board closed it): then it is over for everyone in it.
                    if (!m.Flag && HandOver(net, ownerId, s))
                        return;
                    CloseListeners(net, ownerId, s);
                    _sessions.Remove(ownerId);
                    return;
            }
            foreach (int id in s.Listeners)
                Deliver(net, id, m);
        }

        private static void CloseListeners(LanNetworkManager net, int ownerId, Session s)
        {
            if (s.Listeners.Count == 0)
                return;
            var close = new DialogMirrorMessage { Kind = DialogMirrorMessage.KindClose, OwnerId = ownerId };
            _scratchIds.Clear();
            _scratchIds.AddRange(s.Listeners);
            s.Listeners.Clear();
            for (int i = 0; i < _scratchIds.Count; i++)
                Deliver(net, _scratchIds[i], close);
        }

        private static void HostJoin(LanNetworkManager net, int listenerId, NpcRef npc)
        {
            int owner = NpcDialogueLock.GetOwner(npc);
            if (owner < 0 || owner == listenerId || !_sessions.TryGetValue(owner, out Session s) || !s.Npc.Matches(npc))
            {
                var refused = new DialogMirrorMessage { Kind = DialogMirrorMessage.KindRefused, OwnerId = owner };
                Stamp(ref refused, npc);
                Deliver(net, listenerId, refused);
                return;
            }
            HostLeave(listenerId);
            // The listener of a talk cannot itself be talking (its own talk would hold another NPC).
            s.Listeners.Add(listenerId);
            ModLog.Event(LogCat.Session, $"[DialogMirror] p{listenerId} listens in on p{owner} at {s.Npc}");

            var open = new DialogMirrorMessage { Kind = DialogMirrorMessage.KindOpen, OwnerId = owner, Index = s.Portrait };
            Stamp(ref open, s.Npc);
            Deliver(net, listenerId, open);
            if (s.Screen.HasValue)
                Deliver(net, listenerId, s.Screen.Value);
            if (s.Done)
                Deliver(net, listenerId, new DialogMirrorMessage { Kind = DialogMirrorMessage.KindBoardDone, OwnerId = owner });
            if (s.Select >= 0)
                Deliver(net, listenerId, new DialogMirrorMessage { Kind = DialogMirrorMessage.KindSelect, OwnerId = owner, Index = s.Select });
        }

        private static void HostLeave(int listenerId)
        {
            foreach (var kv in _sessions)
                kv.Value.Listeners.Remove(listenerId);
        }

        /// <summary>Host: this player talks to this NPC or listens in on its talk.</summary>
        internal static bool HostInTalk(NpcRef npc, int playerId)
        {
            if (NpcDialogueLock.GetOwner(npc) == playerId)
                return true;
            foreach (var kv in _sessions)
                if (kv.Value.Npc.Matches(npc) && (kv.Key == playerId || kv.Value.Listeners.Contains(playerId)))
                    return true;
            return false;
        }

        /// <summary>Host: someone listens in on this player's talk.</summary>
        internal static bool HostHasListeners(int ownerId)
            => _sessions.TryGetValue(ownerId, out Session s) && s.Listeners.Count > 0;

        /// <summary>
        /// Host: this player's talk lock is being released (it closed its window). When someone
        /// listens in, the talk is handed to them instead and the NPC's close events wait for the
        /// last player in it. True when handed over.
        /// </summary>
        internal static bool HostHandOverTalk(LanNetworkManager net, int ownerId)
            => _sessions.TryGetValue(ownerId, out Session s) && HandOver(net, ownerId, s);

        /// <summary>
        /// The talking player left while others listen in: the first of them takes the talk over
        /// (its own lock, its own options from here on; no second onEnterDialogue, the NPC is
        /// already talking), and the rest listen to it. One player's Exit no longer closes the
        /// window for everyone else in the talk.
        /// </summary>
        private static bool HandOver(LanNetworkManager net, int ownerId, Session s)
        {
            if (net == null || s == null || s.Listeners.Count == 0)
                return false;
            int next = int.MaxValue;
            foreach (int id in s.Listeners)
                if (id < next)
                    next = id;
            s.Listeners.Remove(next);
            _sessions.Remove(ownerId);

            NpcDialogueLock.HostRelease(net, s.Npc, ownerId);
            NpcDialogueLock.HostTryGrant(net, s.Npc, next, fireEnterDialogue: false);

            var taken = new Session { Npc = s.Npc, Portrait = s.Portrait };
            if (s.Screen.HasValue && s.Screen.Value.Kind == DialogMirrorMessage.KindTrade)
            {
                DialogMirrorMessage carried = s.Screen.Value;
                carried.OwnerId = next;
                taken.Screen = carried;
            }
            foreach (int id in s.Listeners)
                taken.Listeners.Add(id);
            _sessions[next] = taken;
            ModLog.Event(LogCat.Session,
                $"[DialogMirror] p{ownerId} left the talk at {s.Npc}: p{next} talks now, {taken.Listeners.Count} still listening");

            var promote = new DialogMirrorMessage { Kind = DialogMirrorMessage.KindPromote, OwnerId = next, Index = s.Portrait };
            Stamp(ref promote, s.Npc);
            Deliver(net, next, promote);
            _scratchIds.Clear();
            _scratchIds.AddRange(taken.Listeners);
            for (int i = 0; i < _scratchIds.Count; i++)
                Deliver(net, _scratchIds[i], promote);
            return true;
        }

        /// <summary>Host: a peer left. Its talk goes to a listener (or ends); it stops listening.</summary>
        internal static void HostPeerLeft(LanNetworkManager net, int playerId)
        {
            if (_sessions.TryGetValue(playerId, out Session s) && !HandOver(net, playerId, s))
            {
                CloseListeners(net, playerId, s);
                _sessions.Remove(playerId);
            }
            HostLeave(playerId);
        }

        private static void Deliver(LanNetworkManager net, int playerId, DialogMirrorMessage m)
        {
            if (playerId == net.LocalPlayerId)
            {
                Apply(m);
                return;
            }
            net.SendToPlayer(playerId, NetMessageType.DialogMirror, w => m.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        // ---- listener: the read-only view ------------------------------------------------------

        /// <summary>The local dialogue window is a listener's view (from its opening until it closed).</summary>
        internal static bool SpectatorActive; // reset-in: Reset
        /// <summary>The listener's own close is running (no exit dialogue, no close triggers, no save).</summary>
        internal static bool Closing; // reset-in: Reset
        /// <summary>The mirror itself is moving the highlight / buttons (the listener's mouse is not).</summary>
        internal static bool Driving; // reset-in: Reset

        private static bool _pendingJoin; // reset-in: Reset
        private static float _joinSentAt; // reset-in: Reset
        private static NPC _npc; // reset-in: Reset
        private static NpcRef _npcRef; // reset-in: Reset
        private static int _ownerId = -1; // reset-in: Reset
        private static bool _viewReady; // reset-in: Reset
        private static DialogMirrorMessage? _pendingScreen; // reset-in: Reset
        private static bool _pendingDone; // reset-in: Reset
        private static int _pendingSelect = -1; // reset-in: Reset
        private static int _pendingPortrait = -1; // reset-in: Reset
        private static int _portraitOverride = -1; // reset-in: Reset
        private static int _renderFrame = -1; // reset-in: Reset
        /// <summary>The talk was handed to this player before its view had opened: open it as its own.</summary>
        private static bool _openAsOwner; // reset-in: Reset
        /// <summary>OpenWhenIdle is waiting for the window to be free (it has not called initiateDialogue yet).</summary>
        private static bool _openWaiting; // reset-in: Reset
        /// <summary>This listener's own trade already opened for the talking player's current trade.</summary>
        private static bool _autoTradeDone; // reset-in: Reset

        /// <summary>Host: its own talk closes while others listen in (the talk goes on: no close triggers).</summary>
        internal static bool HandingOver; // reset-in: Reset

        /// <summary>A listener in its own trading screen (the talking player's screens wait until it closes).</summary>
        internal static bool InOwnTrade => SpectatorActive && Player.Instance != null && Player.Instance.inShop;

        /// <summary>This player's own talk the host turned down (someone else got there first).</summary>
        internal static NPC DeniedNpc; // reset-in: Reset

        /// <summary>
        /// Client: the host denied this player's talk (both started it at once). Close it as it
        /// stands (nothing of it runs: no welcome while it was still opening, no exit dialogue, no
        /// close triggers), then listen in on the other player's talk.
        /// </summary>
        internal static void OnOwnTalkDenied(NPC talked)
        {
            DialogueWindow dw = Window;
            if (dw == null || talked == null)
            {
                Say("Someone is already talking to them…");
                return;
            }
            DeniedNpc = talked;
            Run(CloseDenied(dw, talked));
        }

        /// <param name="listenAfter">Listen in on the talk once closed (a denied talk of this player's own).</param>
        private static IEnumerator CloseDenied(DialogueWindow dw, NPC talked, bool listenAfter = true)
        {
            // Still opening: vanilla close() refuses while tweening, and the opening would carry on
            // by itself afterwards. Let it finish opening (its welcome is held back), then close.
            // No time limit: the portrait clip can take seconds to prepare (Proton), and a window
            // still opening when a 4 s wait ended opened afterwards as this player's own talk,
            // without the lock, with the listener view asked for meanwhile drawn into it. The
            // window only lets go of the NPC by closing; a session end clears DeniedNpc.
            while (DeniedNpc == talked && dw.npc == talked && (!dw.opened || dw.tweening))
                yield return null;
            if (DeniedNpc != talked)
                yield break;
            if (dw.npc == talked)
            {
                PrepareClose(dw);
                dw.close();
            }
            DeniedNpc = null;
            if (listenAfter && !TryStartSpectating(talked))
                Say("Someone is already talking to them…");
        }

        /// <summary>
        /// The local player tried to talk to an NPC someone else is talking to: ask to listen in.
        /// False when it cannot (the caller falls back to vanilla, i.e. "someone is talking").
        /// </summary>
        internal static bool TryStartSpectating(NPC npc)
        {
            if (npc == null || npc.characterDialogue == null || SpectatorActive)
                return false;
            if (!NetGuard.Connected(out LanNetworkManager net))
                return false;
            if (_pendingJoin && Time.unscaledTime - _joinSentAt < 4f)
                return true;
            Player p = Player.Instance;
            if (p == null || !p.alive)
                return false;
            _pendingJoin = true;
            _joinSentAt = Time.unscaledTime;
            _npc = npc;
            _npcRef = NpcRef.Of(npc);
            var m = new DialogMirrorMessage { Kind = DialogMirrorMessage.KindJoin };
            Stamp(ref m, _npcRef);
            ModLog.Event(LogCat.Session, $"[DialogMirror] asking to listen in at {_npcRef}");
            if (net.Role == NetworkRole.Host)
                HostJoin(net, net.LocalPlayerId, _npcRef);
            else
                net.Send(NetMessageType.DialogMirror, w => m.Serialize(w), DeliveryMethod.ReliableOrdered);
            return true;
        }

        private static void Apply(DialogMirrorMessage m)
        {
            if (m.Kind == DialogMirrorMessage.KindRefused)
            {
                if (_pendingJoin)
                {
                    _pendingJoin = false;
                    Say("They're not talking anymore.");
                }
                return;
            }
            if (m.Kind == DialogMirrorMessage.KindPromote)
            {
                OnPromote(m);
                return;
            }
            if (m.Kind == DialogMirrorMessage.KindOpen)
            {
                if (!_pendingJoin || SpectatorActive || _npc == null)
                    return;
                _pendingJoin = false;
                _ownerId = m.OwnerId;
                BeginView(m.Index);
                return;
            }
            if (!SpectatorActive || m.OwnerId != _ownerId)
                return;
            DialogueWindow dw = Window;
            if (dw == null)
                return;
            // Shown live only while the view is open and this player is not in its own trade.
            bool live = _viewReady && !InOwnTrade;

            switch (m.Kind)
            {
                case DialogMirrorMessage.KindBoard:
                case DialogMirrorMessage.KindOptions:
                case DialogMirrorMessage.KindItems:
                case DialogMirrorMessage.KindTrade:
                    _pendingScreen = m;
                    _pendingDone = false;
                    _pendingSelect = -1;
                    // A new trade of the talking player opens this player's own again.
                    if (m.Kind != DialogMirrorMessage.KindTrade)
                        _autoTradeDone = false;
                    if (live)
                        RenderPending(dw);
                    break;
                case DialogMirrorMessage.KindTextStart:
                    if (!live)
                    {
                        if (_pendingScreen.HasValue && _pendingScreen.Value.Kind == DialogMirrorMessage.KindBoard)
                        {
                            DialogMirrorMessage b = _pendingScreen.Value;
                            b.Flag = true;
                            _pendingScreen = b;
                        }
                    }
                    else
                        StartText(dw);
                    break;
                case DialogMirrorMessage.KindSpeedup:
                case DialogMirrorMessage.KindBoardDone:
                    if (live)
                        FinishBoard(dw);
                    else
                        _pendingDone = true;
                    break;
                case DialogMirrorMessage.KindSelect:
                    if (live)
                        Select(dw, m.Index);
                    else
                        _pendingSelect = m.Index;
                    break;
                case DialogMirrorMessage.KindPortrait:
                    if (live)
                        Run(ChangePortrait(dw, m.Index, m.Flag));
                    else
                        _pendingPortrait = m.Index;
                    break;
                case DialogMirrorMessage.KindClose:
                    StopView(sendLeave: false);
                    break;
            }
        }

        private static void BeginView(int portrait)
        {
            DialogueWindow dw = Window;
            if (dw == null || _npc == null)
                return;
            SpectatorActive = true;
            _viewReady = false;
            _pendingScreen = null;
            _pendingDone = false;
            _pendingSelect = -1;
            _pendingPortrait = -1;
            _portraitOverride = portrait;
            _autoTradeDone = false;
            Run(OpenWhenIdle(dw));
        }

        /// <summary>The window may still be closing (a denied talk of this player's own): open after it.</summary>
        private static IEnumerator OpenWhenIdle(DialogueWindow dw)
        {
            _openWaiting = true;
            try
            {
                float until = Time.realtimeSinceStartup + 4f;
                // A talk handed over meanwhile (SpectatorActive cleared) waits the same way.
                while ((SpectatorActive || _openAsOwner) && Time.realtimeSinceStartup < until
                       && (dw.opened || dw.tweening || (Player.Instance != null && Player.Instance.inDialogue)))
                    yield return null;
            }
            finally { _openWaiting = false; }
            bool asOwner = _openAsOwner;
            _openAsOwner = false;
            if (!SpectatorActive && !asOwner)
                yield break;
            if (_npc == null || dw.opened || dw.tweening || Player.Instance == null || Player.Instance.inDialogue)
            {
                SpectatorActive = false;
                if (asOwner)
                    GiveUpHandedTalk();
                else
                    SendLeave();
                yield break;
            }
            ModLog.Event(LogCat.Session, asOwner
                ? $"[DialogMirror] talking to {_npcRef} (handed over before the view opened)"
                : $"[DialogMirror] listening in on p{_ownerId} at {_npcRef}");
            Player.Instance.closePopups();
            // As its own talk: the lock is already this player's, the welcome is its own.
            dw.initiateDialogue(_npc);
        }

        /// <summary>
        /// Host's KindPromote: the talking player left. The named player takes the talk over;
        /// any other listener now listens to it.
        /// </summary>
        private static void OnPromote(DialogMirrorMessage m)
        {
            if (!NetGuard.Connected(out LanNetworkManager net))
                return;
            if (m.OwnerId != net.LocalPlayerId)
            {
                if (SpectatorActive && _npcRef.Matches(RefOf(m)))
                {
                    _ownerId = m.OwnerId;
                    ModLog.Event(LogCat.Session, $"[DialogMirror] p{m.OwnerId} talks to {_npcRef} now; still listening");
                }
                return;
            }
            if (!SpectatorActive && !_pendingJoin)
                return;
            DialogueWindow dw = Window;
            bool ready = _viewReady && dw != null && dw.npc != null && dw.opened;
            SpectatorActive = false;
            _pendingJoin = false;
            _viewReady = false;
            _pendingScreen = null;
            _pendingDone = false;
            _pendingSelect = -1;
            _pendingPortrait = -1;
            _portraitOverride = -1;
            _autoTradeDone = false;
            _ownerOpen = true;
            _ownerDoneSent = false;
            _lastHighlightSent = -2;
            ModLog.Event(LogCat.Session, $"[DialogMirror] p{_ownerId} left; this player talks to {_npcRef} now");
            _ownerId = -1;
            if (!ready)
            {
                if (dw != null && _npc != null && dw.npc == _npc)
                {
                    // The view is opening already (initiateDialogue ran): its welcome now runs as
                    // this player's own (SpectatorActive is off), the lock is this player's.
                    dw.dontSaveOnExit = false;
                    NpcDialogueLock.BeginLeaseRenewal(dw.npc);
                    return;
                }
                // About to open: it opens as this player's own talk. Handed over before the host's
                // Open reached this player, nothing was going to open it: the talk sat with
                // nobody's window, holding the NPC until the lease ran out.
                if (_npc == null || dw == null)
                {
                    GiveUpHandedTalk();
                    return;
                }
                _openAsOwner = true;
                if (!_openWaiting)
                    Run(OpenWhenIdle(dw));
                return;
            }
            dw.dontSaveOnExit = false;
            NpcDialogueLock.BeginLeaseRenewal(dw.npc);
            // In its own trade: that goes on (and whoever still listens opens theirs); closing it
            // shows its own options (vanilla closeTrade).
            bool prevAllow = AllowOwnerCaptureDuringApply;
            AllowOwnerCaptureDuringApply = true;
            try
            {
                if (Player.Instance != null && Player.Instance.inShop)
                {
                    // Vanilla closeTrade only brings the options back: whatever the other player's
                    // last screen left behind (a line still written out, an item list, a talk marked
                    // as running) stayed under this player's own options when the trade closed.
                    ClearOtherPlayersScreen(dw);
                    dw.dialogue.gameObject.SetActive(false);
                    dw.showItems.gameObject.SetActive(false);
                    OwnerSimple(dw, DialogMirrorMessage.KindTrade);
                    return;
                }
                ShowOwnOptions(dw);
            }
            finally
            {
                AllowOwnerCaptureDuringApply = prevAllow;
            }
        }

        private static void ClearOtherPlayersScreen(DialogueWindow dw)
        {
            dw.currentBoardElements.Clear();
            dw.displayingDialogue = false;
            dw.currentDialogue = null;
            dw.needsDecision = false;
            dw.boardFinished = true;
            dw.currentMenu = DialogueWindow.CurrentMenu.main;
            dw.dialogue.DestroyChildren();
            dw.showItems.DestroyChildren();
        }

        private static readonly System.Action<DialogueWindow> ShowMainOptions =
            AccessTools.MethodDelegate<System.Action<DialogueWindow>>(AccessTools.Method(typeof(DialogueWindow), "showMainOptions"));

        /// <summary>The window held the other player's screen: show this player's own main options.</summary>
        private static void ShowOwnOptions(DialogueWindow dw)
        {
            ClearOtherPlayersScreen(dw);
            try { ShowMainOptions(dw); }
            catch (System.Exception ex) { ModLog.Warn(LogCat.Session, "[DialogMirror] own options: " + ex.Message); }
        }

        /// <summary>A talk handed over that could not open here: give the lock back (as a close would).</summary>
        private static void GiveUpHandedTalk()
        {
            if (!NetGuard.Connected(out LanNetworkManager net) || !_npcRef.IsValid)
                return;
            _ownerOpen = true;
            OwnerClosed();
            int localId = net.LocalPlayerId;
            if (net.Role == NetworkRole.Host)
            {
                NpcDialogueLock.HostRelease(net, _npcRef, localId);
                return;
            }
            NpcRef released = NpcDialogueLock.Release(_npcRef, localId);
            net.Send(NetMessageType.DialogNpcLock,
                w => NpcDialogueLock.BuildMessage(released, localId, granted: true, release: true).Serialize(w),
                DeliveryMethod.ReliableOrdered);
        }

        /// <summary>setPortrait Prefix: the listener's view opens on the talking player's current portrait.</summary>
        internal static void ApplyPortraitOverride(DialogueWindow dw)
        {
            if (!SpectatorActive || _portraitOverride < 0 || dw == null || dw.npc == null)
                return;
            dw.npc.portraitType = (CharacterDialogue.PortraitType)_portraitOverride;
            _portraitOverride = -1;
        }

        /// <summary>checkIfWantToDisplayWelcome Prefix: the view opened; show the talking player's screen.</summary>
        internal static void OnViewOpened(DialogueWindow dw)
        {
            _viewReady = true;
            dw.options.gameObject.SetActive(false);
            dw.showItems.gameObject.SetActive(false);
            dw.dialogue.gameObject.SetActive(false);
            if (_pendingPortrait >= 0)
            {
                int p = _pendingPortrait;
                _pendingPortrait = -1;
                Run(ChangePortrait(dw, p, false));
            }
            if (_pendingScreen.HasValue)
                RenderPending(dw);
            else if (dw.npc != null && dw.npc.trader && dw.npc.wantsToTrade)
                RenderTradeChoice(dw);
        }

        private static void RenderPending(DialogueWindow dw)
        {
            DialogMirrorMessage m = _pendingScreen.Value;
            bool done = _pendingDone;
            int select = _pendingSelect;
            _pendingDone = false;
            _pendingSelect = -1;
            try
            {
                switch (m.Kind)
                {
                    case DialogMirrorMessage.KindBoard:
                        RenderBoard(dw, m);
                        break;
                    case DialogMirrorMessage.KindOptions:
                        RenderPanel(dw, dw.options, m, DialogueWindow.CurrentMenu.main);
                        break;
                    case DialogMirrorMessage.KindItems:
                        RenderPanel(dw, dw.showItems, m, DialogueWindow.CurrentMenu.showItems);
                        break;
                    case DialogMirrorMessage.KindTrade:
                        // The talking player trades: so does this one, on its own screen (its own
                        // standing and bag, the host's stock). Closed again, it gets Trade / Exit.
                        RenderTradeChoice(dw);
                        if (!_autoTradeDone)
                        {
                            _autoTradeDone = true;
                            Run(OpenTradeWhenIdle(dw));
                        }
                        break;
                }
            }
            catch (System.Exception ex)
            {
                ModLog.Warn(LogCat.Session, "[DialogMirror] render: " + ex.Message);
            }
            _renderFrame = Time.frameCount;
            if (done)
                FinishBoard(dw);
            if (select >= 0)
                Select(dw, select);
        }

        /// <summary>While the talking player trades: this player's own Trade and Exit options.</summary>
        private static void RenderTradeChoice(DialogueWindow dw)
        {
            dw.menuOptions.Clear();
            dw.currentlySelectedMenuOption = 0;
            dw.currentBoardElements.Clear();
            dw.displayingDialogue = false;
            dw.currentDialogue = null;
            dw.currentMenu = DialogueWindow.CurrentMenu.main;
            dw.dialogue.gameObject.SetActive(false);
            dw.showItems.gameObject.SetActive(false);
            dw.options.gameObject.SetActive(true);
            dw.options.DestroyChildren();
            const float rowHeight = 45f;
            string[] functions = { "showTrading", "exitDialogue" };
            string[] keys = { "trade", "exitDialogue" };
            for (int i = 0; i < functions.Length; i++)
            {
                GameObject go = Core.AddPrefab(PrefabRoot + "DialogueOption", new Vector3(0f, 5f, -i * rowHeight),
                    Quaternion.Euler(90f, 0f, 0f), dw.options.gameObject);
                if (go == null)
                    continue;
                go.transform.localScale = Vector3.one;
                tk2dTextMesh tm = go.GetComponent<tk2dTextMesh>();
                if (tm != null)
                    tm.text = Language.Get(keys[i], "Dialogue");
                Button b = go.GetComponent<Button>();
                if (b != null)
                {
                    b.function = functions[i];
                    dw.menuOptions.Add(b);
                }
            }
            PositionMe pm = dw.options.GetComponent<PositionMe>();
            if (pm != null)
            {
                pm.offset = new Vector2(pm.offset.x, functions.Length * rowHeight / 2f);
                pm.init();
            }
        }

        /// <summary>vanilla openTrade refuses while the window tweens (it does on opening).</summary>
        private static IEnumerator OpenTradeWhenIdle(DialogueWindow dw)
        {
            float until = Time.realtimeSinceStartup + 4f;
            while (SpectatorActive && dw.tweening && Time.realtimeSinceStartup < until)
                yield return null;
            if (!SpectatorActive || !_viewReady || dw.npc == null || dw.tweening || InOwnTrade)
                yield break;
            // The talking player may have left the trade meanwhile.
            if (!_pendingScreen.HasValue || _pendingScreen.Value.Kind != DialogMirrorMessage.KindTrade)
                yield break;
            if (!dw.npc.trader)
                yield break;
            ModLog.Event(LogCat.Session, $"[DialogMirror] own trade at {_npcRef} (p{_ownerId} trades)");
            dw.openTrade();
        }

        /// <summary>closeTrade Postfix on a listener: back to the talking player's current screen.</summary>
        internal static void AfterOwnTradeClosed(DialogueWindow dw)
        {
            if (!SpectatorActive || dw == null || !_viewReady)
                return;
            dw.options.gameObject.SetActive(false);
            dw.showItems.gameObject.SetActive(false);
            dw.dialogue.gameObject.SetActive(false);
            if (_pendingPortrait >= 0)
            {
                int p = _pendingPortrait;
                _pendingPortrait = -1;
                Run(ChangePortrait(dw, p, false));
            }
            if (_pendingScreen.HasValue)
                RenderPending(dw);
            else if (dw.npc != null && dw.npc.trader && dw.npc.wantsToTrade)
                RenderTradeChoice(dw);
        }

        private static GameObject Spawn(byte kind, DialogMirrorElement e, Transform parent)
        {
            string name = KindName(kind);
            if (name == null)
                return null;
            GameObject go = Core.AddPrefab(PrefabRoot + name, new Vector3(e.X, e.Y, e.Z), Quaternion.Euler(90f, 0f, 0f), parent.gameObject);
            if (go != null)
                go.transform.localScale = Vector3.one;
            return go;
        }

        private static void RenderPanel(DialogueWindow dw, Transform container, DialogMirrorMessage m, DialogueWindow.CurrentMenu menu)
        {
            dw.menuOptions.Clear();
            dw.currentlySelectedMenuOption = 0;
            dw.currentBoardElements.Clear();
            dw.displayingDialogue = false;
            dw.currentDialogue = null;
            dw.currentMenu = menu;
            dw.dialogue.gameObject.SetActive(false);
            dw.options.gameObject.SetActive(container == dw.options);
            dw.showItems.gameObject.SetActive(container == dw.showItems);
            container.DestroyChildren();

            var buttons = new SortedDictionary<int, Button>();
            if (m.Elements != null)
            {
                for (int i = 0; i < m.Elements.Length; i++)
                {
                    DialogMirrorElement e = m.Elements[i];
                    GameObject go = Spawn(e.Kind, e, container);
                    if (go == null)
                        continue;
                    var color = new Color(e.R, e.G, e.B, e.A);
                    tk2dTextMesh tm = go.GetComponent<tk2dTextMesh>();
                    if (tm != null)
                    {
                        // In this player's language, not the talking player's.
                        tm.text = DialogTextKeys.Local(e.LangKey, e.LangSheet, e.LangMode, e.LangArg) ?? e.Text ?? "";
                        tm.color = color;
                    }
                    tk2dBaseSprite sp = go.GetComponent<tk2dBaseSprite>();
                    if (sp != null && !string.IsNullOrEmpty(e.Sprite))
                    {
                        try { sp.SetSprite(e.Sprite); }
                        catch (System.Exception ex) { ModLog.Swallowed(ex); /* sprite not in this collection */ }
                        if (tm == null)
                            sp.color = color;
                    }
                    string target = e.Target ?? "";
                    bool function = target.StartsWith(FunctionMark, System.StringComparison.Ordinal);
                    DialogueButton db = go.GetComponent<DialogueButton>();
                    if (db != null && !function)
                        db.destDialogueName = target;
                    Button b = go.GetComponent<Button>();
                    if (b != null)
                    {
                        // Only Exit and Trade do anything on a listener (DialogMirrorButtonClickPatch).
                        b.function = function ? target.Substring(FunctionMark.Length) : "";
                        if (e.Menu >= 0)
                            buttons[e.Menu] = b;
                    }
                }
            }
            dw.menuOptions.AddRange(buttons.Values);
            PositionMe pm = container.GetComponent<PositionMe>();
            if (pm != null)
            {
                pm.offset = new Vector2(m.OffsetX, m.OffsetY);
                pm.init();
            }
        }

        private static void RenderBoard(DialogueWindow dw, DialogMirrorMessage m)
        {
            dw.menuOptions.Clear();
            dw.currentlySelectedMenuOption = 0;
            dw.currentTextLine = 0;
            dw.displayingDialogue = true;
            dw.currentMenu = DialogueWindow.CurrentMenu.main;
            dw.showItems.gameObject.SetActive(false);
            dw.options.gameObject.SetActive(false);
            dw.dialogue.gameObject.SetActive(true);
            dw.dialogue.DestroyChildren();
            dw.currentBoardElements.Clear();
            dw.currentDialogue = FindDialogue(dw.npc, m.DialogueName);

            var buttons = new SortedDictionary<int, Button>();
            bool decisions = false;
            // How much further down the lines below sit: a line in this player's language can
            // take more rows, or fewer, than the talking player's did.
            float lower = 0f;
            if (m.Elements != null)
            {
                for (int i = 0; i < m.Elements.Length; i++)
                {
                    DialogMirrorElement e = m.Elements[i];
                    if (e.Kind != DialogMirrorElement.KindText && e.Kind != DialogMirrorElement.KindDescText
                        && e.Kind != DialogMirrorElement.KindDecisionBtn)
                        continue;
                    GameObject go = Spawn(e.Kind, e, dw.dialogue);
                    if (go == null)
                        continue;
                    WritingText wt = go.GetComponent<WritingText>();
                    if (wt != null)
                    {
                        string sent = e.Text ?? "";
                        string own = DialogTextKeys.Local(e.LangKey, e.LangSheet, e.LangMode, e.LangArg);
                        wt.destWriteText = own != null ? wt.formattedText(own) : sent;
                        if (lower != 0f)
                        {
                            Vector3 p = go.transform.localPosition;
                            p.z -= lower;
                            go.transform.localPosition = p;
                        }
                        if (wt.destWriteText != sent && wt.textMesh != null && e.Kind != DialogMirrorElement.KindDecisionBtn)
                        {
                            wt.textMesh.Commit();
                            wt.textMesh.ForceBuild();
                            lower += (wt.textMesh.GetEstimatedMeshBoundsForString(wt.destWriteText).extents.y
                                - wt.textMesh.GetEstimatedMeshBoundsForString(sent).extents.y) * 2f;
                        }
                        if (e.WriteSpeed > 0f)
                            WriteSpeed(wt) = e.WriteSpeed;
                        wt.dialogueCallbackInterval = e.Interval;
                        if (wt.textMesh != null)
                        {
                            wt.textMesh.color = new Color(e.R, e.G, e.B, e.A);
                            wt.textMesh.text = "";
                        }
                    }
                    if (e.Kind == DialogMirrorElement.KindDecisionBtn)
                    {
                        decisions = true;
                        DialogueButton db = go.GetComponent<DialogueButton>();
                        if (db != null)
                            db.destDialogueName = e.Target ?? "";
                        Button b = go.GetComponent<Button>();
                        if (b != null && e.Menu >= 0)
                            buttons[e.Menu] = b;
                    }
                    dw.currentBoardElements.Add(go.transform);
                }
            }
            dw.menuOptions.AddRange(buttons.Values);
            dw.boardFinished = false;
            dw.needsDecision = decisions;
            CurrentBoard(dw) = m.Index;
            BoardStartedAt(dw) = Time.realtimeSinceStartup;
            PositionMe pm = dw.dialogue.GetComponent<PositionMe>();
            if (pm != null)
            {
                pm.offset = new Vector2(m.OffsetX, m.OffsetY);
                pm.init();
            }
            if (m.Flag)
                StartText(dw);
        }

        private static CharacterDialogue.Dialogue FindDialogue(NPC npc, string fullName)
        {
            if (npc == null || npc.characterDialogue == null || string.IsNullOrEmpty(fullName))
                return null;
            List<CharacterDialogue.Dialogue> list = npc.characterDialogue.dialogues;
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && list[i].fullName == fullName)
                    return list[i];
            return null;
        }

        private static void StartText(DialogueWindow dw)
        {
            if (!dw.displayingDialogue || dw.currentBoardElements.Count == 0 || dw.currentBoardElements[0] == null)
                return;
            WritingText wt = dw.currentBoardElements[0].GetComponent<WritingText>();
            if (wt != null)
                wt.initialize();
        }

        private static void FinishBoard(DialogueWindow dw)
        {
            if (!dw.displayingDialogue || dw.boardFinished)
                return;
            Driving = true;
            try { Traverse.Create(dw).Method("speedUpBoard").GetValue(); }
            catch (System.Exception ex) { ModLog.Warn(LogCat.Session, "[DialogMirror] finish board: " + ex.Message); }
            finally { Driving = false; }
        }

        private static void Select(DialogueWindow dw, int index)
        {
            // Buttons built this frame have not run Start (it takes their base colour from the text):
            // highlighting them now would make the highlight their base colour.
            if (Time.frameCount == _renderFrame)
            {
                Run(SelectNextFrame(dw, index));
                return;
            }
            Driving = true;
            try
            {
                for (int i = 0; i < dw.menuOptions.Count; i++)
                {
                    Button b = dw.menuOptions[i];
                    if (b == null || i == index)
                        continue;
                    if (b.rolledOver)
                        b.rollout();
                }
                if (index >= 0 && index < dw.menuOptions.Count && dw.menuOptions[index] != null)
                {
                    dw.menuOptions[index].rollover();
                    dw.currentlySelectedMenuOption = index;
                }
            }
            catch (System.Exception ex) { ModLog.Swallowed(ex); /* buttons mid-rebuild */ }
            finally { Driving = false; }
        }

        private static IEnumerator SelectNextFrame(DialogueWindow dw, int index)
        {
            yield return null;
            yield return null;
            if (SpectatorActive && _viewReady)
                Select(dw, index);
        }

        /// <summary>Vanilla's changePortrait / changePortraitWithOverlayAnim presentation, without its board advance.</summary>
        private static IEnumerator ChangePortrait(DialogueWindow dw, int portrait, bool overlay)
        {
            UI ui = Singleton<UI>.Instance;
            if (ui != null)
                ui.tweenBlackScreenTop(overlay ? new Color(1f, 1f, 1f, 1f) : new Color(0f, 0f, 0f, 1f), 1f);
            yield return new WaitForSecondsRealtime(1.5f);
            if (dw == null || dw.npc == null)
                yield break; // closed: the close has its own fade
            if (!SpectatorActive)
            {
                // Handed the talk mid-fade (its own options are up now): lift the black. Left
                // up, it hid the window and vanilla drops Esc while it is up.
                ui = Singleton<UI>.Instance;
                if (ui != null)
                    ui.tweenBlackScreenTop(new Color(0f, 0f, 0f, 0f), 1f);
                yield break;
            }
            if (dw.portrait != null)
            {
                Renderer r = dw.portrait.GetComponent<Renderer>();
                if (r != null && r.material != null && r.material.mainTexture != null)
                    Resources.UnloadAsset(r.material.mainTexture);
            }
            dw.npc.portraitType = (CharacterDialogue.PortraitType)portrait;
            if (dw.npc.characterDialogue != null)
                dw.npc.characterDialogue.portraitType = (CharacterDialogue.PortraitType)portrait;
            System.Action done = () =>
            {
                // The view closed while the clip was loading: the close has its own fade.
                if (dw == null || dw.npc == null)
                    return;
                if (dw.portrait != null)
                {
                    VideoPlayer vp = dw.portrait.GetComponent<VideoPlayer>();
                    if (vp != null)
                        vp.Play();
                }
                UI doneUi = Singleton<UI>.Instance;
                if (doneUi != null)
                    doneUi.tweenBlackScreenTop(new Color(0f, 0f, 0f, 0f), 1f);
            };
            if (AccessTools.Method(typeof(DialogueWindow), "setPortrait")?.Invoke(dw, new object[] { done }) is IEnumerator it)
                Run(it);
        }

        /// <summary>
        /// The talking player is gone with nobody to tell this listener (it was the host, lost
        /// in a host migration): the view closes. Kept, the listener sat in a dead talk.
        /// </summary>
        internal static void OwnerGone(int ownerId)
        {
            if (ownerId <= 0 || _ownerId != ownerId)
                return;
            if (SpectatorActive)
                StopView(sendLeave: false);
            _pendingJoin = false;
        }

        /// <summary>The listener leaves (Esc), or the talk ended for it.</summary>
        internal static void StopView(bool sendLeave)
        {
            if (!SpectatorActive)
                return;
            if (_stopFrame == Time.frameCount)
                return;
            _stopFrame = Time.frameCount;
            if (sendLeave)
                SendLeave();
            DialogueWindow dw = Window;
            if (dw == null)
            {
                SpectatorActive = false;
                return;
            }
            Run(CloseWhenIdle(dw));
        }

        private static IEnumerator CloseWhenIdle(DialogueWindow dw)
        {
            // Opening or a portrait tween: vanilla close() refuses while tweening. A view that
            // initiateDialogue is still opening (its portrait clip preparing) is waited for too:
            // given up on there, it finished opening with SpectatorActive off, so it showed the
            // NPC's own welcome as this player's talk, with no lock, and its decision board
            // (the oven's look-at options) could not be left with Esc.
            float until = Time.realtimeSinceStartup + 15f;
            while (SpectatorActive && (dw.tweening || (dw.npc != null && !dw.opened))
                   && Time.realtimeSinceStartup < until)
                yield return null;
            if (!SpectatorActive)
                yield break;
            if (dw.npc == null)
            {
                // Never opened (still waiting to): nothing to close.
                SpectatorActive = false;
                yield break;
            }
            if (!dw.opened || dw.tweening)
            {
                // Still not open: its welcome stays held back (DeniedNpc) and closes it once open.
                DeniedNpc = dw.npc;
                SpectatorActive = false;
                Run(CloseDenied(dw, dw.npc, listenAfter: false));
                yield break;
            }
            // The talk ended while this player was in its own trade: vanilla close() leaves the
            // trading screen up (Esc closes the trade first), with the items laid out in it.
            if (Player.Instance != null && Player.Instance.inShop)
                dw.closeTrade();
            dw.close();
        }

        private static int _stopFrame = -1; // process-scoped: one leave per frame

        /// <summary>
        /// Every frame: a listener's Esc. Vanilla drops Esc while the top fade screen is up
        /// (InputScript), and a listener's view raises it on every portrait change of the talk
        /// (a door talk changes it on each look and listen), so Esc did nothing for as long as
        /// the talking player kept moving between those screens.
        /// </summary>
        internal static void TickListener()
        {
            if (!SpectatorActive || !_viewReady || InOwnTrade || !Input.GetKeyDown(KeyCode.Escape))
                return;
            UI ui = Singleton<UI>.Instance;
            if (ui == null || ui.blackScreenTop == null || !ui.blackScreenTop.activeInHierarchy)
                return; // vanilla's own Esc reaches escPress
            StopView(sendLeave: true);
        }

        private static void ForceCloseView()
        {
            DialogueWindow dw = Window;
            if (dw != null && dw.npc != null && dw.opened && !dw.tweening)
                dw.close();
        }

        /// <summary>close Prefix while this is a listener's view: a close with nothing of the talk's.</summary>
        internal static void PrepareClose(DialogueWindow dw)
        {
            Closing = true;
            dw.currentMenu = DialogueWindow.CurrentMenu.main;
            dw.displayingDialogue = false;
            dw.dontSaveOnExit = true;
            dw.wantToCook = false;
            dw.dreamToStart = "";
            dw.pauseAfterClosing = false;
        }

        /// <summary>close Postfix: the view is gone (or close() refused and it stays).</summary>
        internal static void AfterClose(DialogueWindow dw, bool sendLeave)
        {
            Closing = false;
            if (dw != null && dw.npc != null)
                return;
            bool was = SpectatorActive;
            SpectatorActive = false;
            _viewReady = false;
            _pendingScreen = null;
            _autoTradeDone = false;
            if (was && sendLeave)
                SendLeave();
        }

        private static void SendLeave()
        {
            if (!NetGuard.Connected(out LanNetworkManager net))
                return;
            if (net.Role == NetworkRole.Host)
            {
                HostLeave(net.LocalPlayerId);
                return;
            }
            var m = new DialogMirrorMessage { Kind = DialogMirrorMessage.KindLeave };
            net.Send(NetMessageType.DialogMirror, w => m.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        /// <summary>
        /// A button of the listener's mirrored panels (its mouse and clicks do nothing there, but
        /// for Exit and Trade). Its own trading screen is its own.
        /// </summary>
        internal static bool IsViewButton(Button b)
        {
            DialogueWindow dw = Window;
            if (b == null || dw == null)
                return false;
            Transform t = b.transform;
            return t.IsChildOf(dw.options) || t.IsChildOf(dw.showItems) || t.IsChildOf(dw.dialogue);
        }

        /// <summary>A listener's mouse and clicks act on this view button (Exit, Trade).</summary>
        internal static bool IsListenerAction(Button b) => b != null && IsListenerFunction(b.function);

        private static void Say(string text)
        {
            if (Player.Instance == null)
                return;
            Patches.PersonalFlavorHud.BeginBypass();
            try { Player.Instance.displayMessage(Loc.T(text)); }
            catch (System.Exception ex) { ModLog.Swallowed(ex); /* HUD mid-teardown */ }
            finally { Patches.PersonalFlavorHud.EndBypass(); }
        }
    }
}
