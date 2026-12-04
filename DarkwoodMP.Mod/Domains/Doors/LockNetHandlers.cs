using System.Collections.Generic;
using DWMPHorde;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Patches;
using DWMPHorde.Sync;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>Constructible / padlock / locked / interactive bulk composed for 0.8.</summary>
    internal sealed partial class LockNetHandlers
    {
        private readonly LanNetworkManager _net;

        internal const int MaxPendingConstructibles = 64;

        /// <summary>
        /// A site is matched this close to the sender's position, as a damaged item is. Furniture
        /// a player dragged rests a unit or so apart on each machine (a body is about 40 across):
        /// 0.75 missed it, and a burned wardrobe the host rebuilt stayed burned on the client.
        /// </summary>
        private const float ConstructibleMatchRadius = BarricadeNetHandlers.ItemMatchRadius;
        private readonly Dictionary<string, ConstructibleMessage> _constructedSites =
            new Dictionary<string, ConstructibleMessage>();
        private readonly List<ConstructibleMessage> _pendingConstructibles = new List<ConstructibleMessage>();

        internal int PendingConstructibleCount => _pendingConstructibles.Count;

        internal LockNetHandlers(LanNetworkManager net)
        {
            _net = net ?? throw new System.ArgumentNullException(nameof(net));
        }

        internal void ClearPendingLocks()
        {
            _pendingInteractive.Clear();
            _pendingPadlocks.Clear();
            _pendingLocked.Clear();
        }

        internal void ClearConstructibleState()
        {
            _constructedSites.Clear();
            _pendingConstructibles.Clear();
        }


        internal void HandleConstructible(ConstructibleMessage msg)
        {
            RegisterConstructedSite(new Vector3(msg.PosX, msg.PosY, msg.PosZ), msg.OptionIndex);
            ApplyConstructible(msg, queueIfMissing: true);
        }

        /// <summary>
        /// The site at the sender's position. Height is left out when nothing is there in 3D:
        /// a broken item lies on its own layer (y about -50) and its whole twin on another.
        /// </summary>
        private static Constructible FindConstructible(Vector3 pos)
        {
            Constructible best = WorldQueryHelper.FindNearest<Constructible>(pos, ConstructibleMatchRadius);
            if (best != null) return best;
            float bestSq = ConstructibleMatchRadius * ConstructibleMatchRadius;
            Constructible[] all = WorldQueryHelper.GetCachedSceneComponents<Constructible>();
            for (int i = 0; i < all.Length; i++)
            {
                Constructible c = all[i];
                if (c == null || !c.gameObject.scene.IsValid()) continue;
                float dx = c.transform.position.x - pos.x;
                float dz = c.transform.position.z - pos.z;
                float dSq = dx * dx + dz * dz;
                if (dSq >= bestSq) continue;
                bestSq = dSq;
                best = c;
            }
            return best;
        }

        internal void ApplyConstructible(ConstructibleMessage msg, bool queueIfMissing)
        {
            Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            Constructible best = FindConstructible(pos);
            // Nothing at the sender's spot: a broken wardrobe the sender repaired lies where this
            // machine's slide left it. Its save id finds it (the repair stayed queued forever).
            if (best == null && msg.SaveId > 0)
            {
                best = WorldQueryHelper.FindFurnitureBySaveId<Constructible>(msg.SaveId, pos);
                if (best != null)
                    ModRuntime.LegacyInfo($"[ConstructibleSync] found {best.name} by save id {msg.SaveId} at {best.transform.position} (sender's spot {pos})");
            }
            if (best == null)
            {
                if (queueIfMissing)
                {
                    if (_pendingConstructibles.Count >= MaxPendingConstructibles)
                        _pendingConstructibles.RemoveAt(0);
                    _pendingConstructibles.Add(msg);
                    ModRuntime.LegacyInfo($"[ConstructibleSync] queued (not loaded yet) at {pos}");
                }
                else
                {
                    ModLog.WarnRate(LogCat.World, "constructible-miss", "[ConstructibleSync] no Constructible found near " + pos);
                }
                return;
            }

            // Already built locally; do not re-fire the game event or construct twice.
            // Still flush visuals waiting on the build (feeder water, well switch): they
            // queued while this site was unloaded and would otherwise lag a full interval.
            if (best.constructed)
            {
                ModRuntime.LegacyInfo($"[ConstructibleSync] already constructed {best.name} at {pos}");
                FlushPostConstructVisuals();
                return;
            }

            ModRuntime.LegacyInfo($"[ConstructibleSync] constructing {best.name} at {pos}");
            // Always pass manual=false on the receiving side; the
            // constructing player already consumed ingredients locally.
            // Using manual=true would crash (ConstructionMenu.Instance.
            // selectedIcon is null when the menu isn't open).
            int option = msg.OptionIndex >= 0 ? msg.OptionIndex : best.chosenOption;
            // A remote peer's world action, like a client combat hit: the host apply runs
            // under HostApplyGuard so its game event and flag fan out to every peer live
            // (otherwise a client-built repair stayed local to the host and the builder).
            // Off-host this is a no-op wrapper around the same call.
            HostApplyGuard.Run(() => best.construct(false, option));
            if (msg.HasPose)
            {
                // Stand it where the repairer's stands, turned the same way.
                Vector3 to = new Vector3(msg.PoseX, msg.PoseY, msg.PoseZ);
                Quaternion rot = Quaternion.Euler(msg.RotX, msg.RotY, msg.RotZ);
                best.transform.SetPositionAndRotation(to, rot);
                Rigidbody rb = best.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    rb.position = to;
                    rb.rotation = rot;
                }
                WorldPhysicsSyncService.NoteRemoteRelocated(best.gameObject);
            }
            // The build just enabled feeders/switches here: apply their queued states now
            // instead of the next 1s flush, so the place opens visually the same moment.
            FlushPostConstructVisuals();
        }

        /// <summary>
        /// A construct just landed (or already had): states held until the build enables
        /// their objects apply immediately rather than on the next periodic flush.
        /// </summary>
        private void FlushPostConstructVisuals()
        {
            try { _net.StationHandlers?.TryFlushPendingFeederStates(force: true); }
            catch (System.Exception ex) { ModLog.Swallowed(ex); }
            try { TryFlushPendingLocks(force: true); }
            catch (System.Exception ex) { ModLog.Swallowed(ex); }
        }

        /// <summary>Host registry of constructed sites for late-join bulk.</summary>
        internal void RegisterConstructedSite(Vector3 key, int optionIndex)
        {
            string id = ConstructibleSiteKey(key);
            _constructedSites[id] = new ConstructibleMessage
            {
                PosX = key.x,
                PosY = key.y,
                PosZ = key.z,
                UseIngredients = false,
                OptionIndex = optionIndex
            };
        }

        private static string ConstructibleSiteKey(Vector3 key)
        {
            return $"{key.x:F1}_{key.y:F1}_{key.z:F1}";
        }

        /// <summary>Host: push known constructed sites to a joiner (or all if target &lt;= 0).</summary>
        internal void SendConstructedSitesTo(int targetPlayerId)
        {
            if (_net.Role != NetworkRole.Host) return;

            // Live registry from this session
            int sent = 0;
            foreach (var kvp in _constructedSites)
            {
                var msg = kvp.Value;
                _net.SendBulkOrAll(NetMessageType.ConstructibleConstruction, w => msg.Serialize(w), targetPlayerId);
                sent++;
            }

            // Also any Constructible still in scene with constructed==true (save-loaded)
            Constructible[] all = WorldQueryHelper.GetCachedSceneComponents<Constructible>();
            for (int i = 0; i < all.Length; i++)
            {
                Constructible c = all[i];
                if (c == null || !c.constructed) continue;
                // Personal pads (the host's prologue, a solo dream) are not the world.
                if (PersonalPads.Contains(c.transform)) continue;
                Vector3 p = c.transform.position;
                Vector3 key = new Vector3(
                    Mathf.Round(p.x * 10f) / 10f,
                    Mathf.Round(p.y * 10f) / 10f,
                    Mathf.Round(p.z * 10f) / 10f);
                string id = ConstructibleSiteKey(key);
                if (_constructedSites.ContainsKey(id)) continue;
                var msg = new ConstructibleMessage
                {
                    PosX = key.x,
                    PosY = key.y,
                    PosZ = key.z,
                    UseIngredients = false,
                    OptionIndex = c.chosenOption
                };
                _constructedSites[id] = msg;
                _net.SendBulkOrAll(NetMessageType.ConstructibleConstruction, w => msg.Serialize(w), targetPlayerId);
                sent++;
            }

            ModRuntime.LegacyInfo(targetPlayerId > 0
                ? $"[BulkSync] Sent {sent} constructible sites to player {targetPlayerId}"
                : $"[BulkSync] Sent {sent} constructible sites to all clients");
        }

        private float _nextPendingConstructibleFlushTime;

        internal void TryFlushPendingConstructibles()
        {
            if (_pendingConstructibles.Count == 0) return;
            float now = Time.unscaledTime;
            if (now < _nextPendingConstructibleFlushTime) return;
            _nextPendingConstructibleFlushTime = now + PendingLockFlushInterval;
            for (int i = _pendingConstructibles.Count - 1; i >= 0; i--)
            {
                var msg = _pendingConstructibles[i];
                Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
                Constructible best = FindConstructible(pos);
                if (best == null) continue;
                _pendingConstructibles.RemoveAt(i);
                ApplyConstructible(msg, queueIfMissing: false);
            }
        }

        // Late-join / not-yet-loaded: retry unlock/switch when world objects appear.
        private readonly System.Collections.Generic.List<InteractiveItemSwitchMessage> _pendingInteractive =
            new System.Collections.Generic.List<InteractiveItemSwitchMessage>();
        private readonly System.Collections.Generic.List<PadlockUnlockMessage> _pendingPadlocks =
            new System.Collections.Generic.List<PadlockUnlockMessage>();
        private readonly System.Collections.Generic.List<LockedUnlockMessage> _pendingLocked =
            new System.Collections.Generic.List<LockedUnlockMessage>();
        private const float LockFindRadius = 2.5f;
        private const int MaxPendingLocks = 64;

        /// <summary>Pending padlock+locked+interactive counts for CoopPerfProbe.</summary>
        internal int PendingLockCount =>
            _pendingPadlocks.Count + _pendingLocked.Count + _pendingInteractive.Count;

        internal void HandleInteractiveItemSwitch(InteractiveItemSwitchMessage msg)
        {
            ApplyInteractiveItemSwitch(msg, queueIfMissing: true);
        }

        internal void ApplyInteractiveItemSwitch(InteractiveItemSwitchMessage msg, bool queueIfMissing)
        {
            Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            InteractiveItem best = WorldQueryHelper.FindNearest<InteractiveItem>(pos, LockFindRadius);
            if (best == null)
            {
                if (queueIfMissing)
                    QueuePendingLock(_pendingInteractive, msg, MaxPendingLocks);
                else
                    ModLog.WarnRate(LogCat.World, "interactive-miss", "[InteractiveItemSync] no InteractiveItem found near " + pos);
                return;
            }

            // Vanilla switchOn/Off force-fires EventTriggers (area) → GameEvents.
            // Client local fire is blocked; host apply sits under NetworkApplyGuard and
            // would swallow GameEventsFired unless wrapped in RunHostWorldFanout.
            // switchOn/Off do not open the InteractiveItem UI (that is switchMe/open).
            bool prevApply1 = LanNetworkManager.GetExplicitApplyingRemoteState();
            LanNetworkManager.IsApplyingRemoteState = true;
            try
            {
                if (msg.IsOn && !best.isOn)
                {
                    if (best.onTrigger == null)
                        best.isOn = true;
                    else
                        DialogHostApplyGuard.RunHostWorldFanout(() => best.switchOn());
                }
                else if (!msg.IsOn && best.isOn)
                {
                    if (best.offTrigger == null)
                        best.isOn = false;
                    else
                        DialogHostApplyGuard.RunHostWorldFanout(() => best.switchOff());
                }
            }
            finally
            {
                LanNetworkManager.SetExplicitApplyingRemoteState(prevApply1);
            }
        }

        internal void HandlePadlockUnlock(PadlockUnlockMessage msg)
        {
            ApplyPadlockUnlock(msg, queueIfMissing: true);
        }

        internal void ApplyPadlockUnlock(PadlockUnlockMessage msg, bool queueIfMissing)
        {
            Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            Padlock best = WorldQueryHelper.FindNearest<Padlock>(pos, LockFindRadius);
            if (best == null)
            {
                if (queueIfMissing)
                    QueuePendingLock(_pendingPadlocks, msg, MaxPendingLocks);
                else
                    ModLog.WarnRate(LogCat.World, "padlock-miss", "[PadlockSync] no Padlock found near " + pos);
                return;
            }

            bool wasLocked = best.locked;
            bool prevApply2 = LanNetworkManager.GetExplicitApplyingRemoteState();
            LanNetworkManager.IsApplyingRemoteState = true;
            try
            {
                // manually=false: set locked=false without UI / padlock Success HUD.
                // Client combination unlock already ran unlock(true) locally (triggers
                // blocked by GameEventsFiredPatch); host must synthesize the story
                // triggers or onUnlockPadlock one-shots never run for anyone.
                if (best.locked)
                {
                    if (InstalledGame.IsNightmare && _net.Role == NetworkRole.Host && _net.CurrentReceivePlayerId > 0)
                        DialogHostApplyGuard.RunHostWorldFanoutForPlayer(_net.CurrentReceivePlayerId, () => best.unlock(false));
                    else
                        best.unlock(false);
                }
            }
            finally
            {
                LanNetworkManager.SetExplicitApplyingRemoteState(prevApply2);
            }

            // Host-only: mirror Padlock.unlock(manually:true) trigger fan-out.
            // wasLocked gates late-join bulk / echo (already unlocked → no re-fire).
            // ProcessInboundMessage holds NetworkApplyGuard — bare sendTriggerInfo would
            // swallow GameEventsFired unless wrapped in RunHostWorldFanout (same as
            // InteractiveItem / examine). Auto-stamps CurrentReceivePlayerId so personal
            // GE grants land on the unlocking peer, not host Player.Instance.
            if (wasLocked && _net.Role == NetworkRole.Host)
            {
                try
                {
                    DialogHostApplyGuard.RunHostWorldFanout(() =>
                    {
                        Core.sendTriggerInfo(best.gameObject, EventTrigger.Type.onTryToOpenLocked);
                        Core.sendTriggerInfo(best.gameObject, EventTrigger.Type.onUnlockPadlock);
                    });
                }
                catch (System.Exception ex)
                {
                    ModRuntime.Log?.LogWarning("[PadlockSync] host trigger synth: " + ex.Message);
                }
            }
        }

        internal void HandleLockedUnlock(LockedUnlockMessage msg)
        {
            if (msg.RemovedCabinetLock)
            {
                if (_net.Role == NetworkRole.Host)
                    _net.SuppressRelay();
                HandleNightmareCabinetUnlock(msg);
                return;
            }
            ApplyLockedUnlock(msg, queueIfMissing: true);
        }

        private void HandleNightmareCabinetUnlock(LockedUnlockMessage msg)
        {
            if (!InstalledGame.IsNightmare || string.IsNullOrEmpty(msg.CabinetName) || msg.CabinetName.Length > 128)
                return;
            Item cabinet = FindNightmareCabinet(msg);
            if (_net.Role == NetworkRole.Client)
            {
                if (_net.CurrentReceivePlayerId != _net.HostPlayerId)
                    return;
                if (cabinet == null)
                    QueuePendingLock(_pendingLocked, msg, MaxPendingLocks);
                else
                    ApplyNightmareCabinet(cabinet);
                return;
            }
            if (_net.Role != NetworkRole.Host || cabinet == null)
                return;
            int actorId = _net.CurrentReceivePlayerId;
            var actor = _net.GetProxy(actorId);
            if (actor == null || actor.CachedCharBase?.alive != true || !_net.IsPeerReadyForGameplay(actorId)
                || !string.Equals(NightmareWorldPad.ScopeOf(actor.transform), msg.Pad, System.StringComparison.Ordinal))
                return;
            Transform target = cabinet.transform;
            Collider collider = cabinet.GetComponent<Collider>();
            Vector3 closest = collider != null ? collider.ClosestPoint(actor.transform.position) : target.position;
            Player local = Player.Instance;
            if (local == null || Vector3.Distance(closest, actor.transform.position) > SelectableDistance(local))
                return;

            Locked locked = cabinet.GetComponent<Locked>();
            if (locked == null && cabinet.GetComponent<NightmareCabinetUnlock>() == null)
                return;
            bool wasLocked = locked?.locked == true;
            ApplyNightmareCabinet(cabinet);
            var committed = cabinet.GetComponent<NightmareCabinetUnlock>().Describe();
            _net.SendToAll(NetMessageType.LockedUnlock, w => committed.Serialize(w), DeliveryMethod.ReliableOrdered);
            if (wasLocked)
                DialogHostApplyGuard.RunHostWorldFanout(() =>
                    Core.sendTriggerInfo(cabinet.gameObject, EventTrigger.Type.onActivate));
        }

        private static readonly HarmonyLib.AccessTools.FieldRef<Player, float> SelectableDistance =
            HarmonyLib.AccessTools.FieldRefAccess<Player, float>("selectableMaxDistance");

        private static Item FindNightmareCabinet(LockedUnlockMessage msg)
        {
            var position = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            Item candidate = msg.SaveId > 0
                ? WorldQueryHelper.FindFurnitureItemBySaveId(msg.SaveId, msg.CabinetName)
                : WorldQueryHelper.FindNearest<Item>(position, LockFindRadius);
            return NightmareCabinetUnlock.IsCabinet(candidate) && candidate.name == msg.CabinetName
                && string.Equals(NightmareWorldPad.ScopeOf(candidate.transform), msg.Pad, System.StringComparison.Ordinal)
                ? candidate : null;
        }

        private static void ApplyNightmareCabinet(Item cabinet)
        {
            var state = cabinet.GetComponent<NightmareCabinetUnlock>();
            Locked locked = cabinet.GetComponent<Locked>();
            if (state != null && locked?.locked != true)
                return;
            NightmareCabinetUnlock.Apply(cabinet, locked,
                locked != null ? new Locked.SaveState(locked) : new Locked.SaveState());
        }

        internal void ApplyLockedUnlock(LockedUnlockMessage msg, bool queueIfMissing)
        {
            Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            Locked best = WorldQueryHelper.FindNearest<Locked>(pos, LockFindRadius);
            if (best == null)
            {
                if (queueIfMissing)
                    QueuePendingLock(_pendingLocked, msg, MaxPendingLocks);
                else
                    ModLog.WarnRate(LogCat.World, "locked-miss", "[LockedSync] no Locked found near " + pos);
                return;
            }

            bool wasLocked = best.locked;
            bool prevApply3 = LanNetworkManager.GetExplicitApplyingRemoteState();
            LanNetworkManager.IsApplyingRemoteState = true;
            try
            {
                if (best.locked)
                    best.unlock();
            }
            finally
            {
                LanNetworkManager.SetExplicitApplyingRemoteState(prevApply3);
            }

            // Host: client key/lockpick path sent onActivate locally (one-shot GE blocked).
            // Without host synth under RunHostWorldFanout, door/chest unlock story never
            // fans (outer NetworkApplyGuard swallows GameEventsFired) and personal grants
            // would hit host Player.Instance.
            if (wasLocked && _net.Role == NetworkRole.Host)
            {
                try
                {
                    DialogHostApplyGuard.RunHostWorldFanout(() =>
                        Core.sendTriggerInfo(best.gameObject, EventTrigger.Type.onActivate));
                }
                catch (System.Exception ex)
                {
                    ModRuntime.Log?.LogWarning("[LockedSync] host onActivate synth: " + ex.Message);
                }
            }
        }

        private static void QueuePendingLock<T>(System.Collections.Generic.List<T> list, T msg, int max)
        {
            if (list.Count >= max)
                list.RemoveAt(0);
            list.Add(msg);
        }

        private float _nextPendingLockFlushTime;
        private const float PendingLockFlushInterval = 1f;

        /// <summary>Flush padlock/locked/interactive pending when world objects appear.</summary>
        internal void TryFlushPendingLocks(bool force = false)
        {
            if (_pendingPadlocks.Count == 0 && _pendingLocked.Count == 0 && _pendingInteractive.Count == 0)
                return;
            // Unloaded locks used to FindNearest every frame → sustained poll/upd hitches.
            float now = Time.unscaledTime;
            if (!force)
            {
                if (now < _nextPendingLockFlushTime) return;
                _nextPendingLockFlushTime = now + PendingLockFlushInterval;
            }

            for (int i = _pendingPadlocks.Count - 1; i >= 0; i--)
            {
                var msg = _pendingPadlocks[i];
                Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
                if (WorldQueryHelper.FindNearest<Padlock>(pos, LockFindRadius) == null)
                    continue;
                _pendingPadlocks.RemoveAt(i);
                ApplyPadlockUnlock(msg, queueIfMissing: false);
            }
            for (int i = _pendingLocked.Count - 1; i >= 0; i--)
            {
                var msg = _pendingLocked[i];
                if (msg.RemovedCabinetLock)
                {
                    Item cabinet = FindNightmareCabinet(msg);
                    if (cabinet != null)
                    {
                        _pendingLocked.RemoveAt(i);
                        ApplyNightmareCabinet(cabinet);
                    }
                    continue;
                }
                Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
                if (WorldQueryHelper.FindNearest<Locked>(pos, LockFindRadius) == null)
                    continue;
                _pendingLocked.RemoveAt(i);
                ApplyLockedUnlock(msg, queueIfMissing: false);
            }
            for (int i = _pendingInteractive.Count - 1; i >= 0; i--)
            {
                var msg = _pendingInteractive[i];
                Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
                if (WorldQueryHelper.FindNearest<InteractiveItem>(pos, LockFindRadius) == null)
                    continue;
                _pendingInteractive.RemoveAt(i);
                ApplyInteractiveItemSwitch(msg, queueIfMissing: false);
            }
        }

        /// <summary>
        /// Host join bulk: unlocked padlocks for late joiners.
        /// </summary>
        internal void SyncExistingPadlocksTo(int targetPlayerId)
        {
            if (_net.Role != NetworkRole.Host || targetPlayerId <= 0) return;

            int padlocks = 0;
            Padlock[] pads = WorldQueryHelper.GetCachedSceneComponents<Padlock>();
            for (int i = 0; i < pads.Length; i++)
            {
                Padlock p = pads[i];
                if (p == null || p.locked || !p.gameObject.scene.IsValid()) continue;
                if (PersonalPads.Contains(p.transform)) continue;
                Vector3 pos = p.transform.position;
                Vector3 key = new Vector3(
                    Mathf.Round(pos.x * 10f) / 10f,
                    Mathf.Round(pos.y * 10f) / 10f,
                    Mathf.Round(pos.z * 10f) / 10f);
                _net.SendToPlayer(targetPlayerId, NetMessageType.PadlockUnlock,
                    w => new PadlockUnlockMessage { PosX = key.x, PosY = key.y, PosZ = key.z }.Serialize(w),
                    DeliveryMethod.ReliableOrdered);
                padlocks++;
            }
            if (padlocks > 0)
                ModRuntime.LegacyInfo($"[BulkSync] Padlocks → p{targetPlayerId}: {padlocks}");
        }

        /// <summary>Host join bulk: unlocked Locked components.</summary>
        internal void SyncExistingLockedsTo(int targetPlayerId)
        {
            if (_net.Role != NetworkRole.Host || targetPlayerId <= 0) return;

            int locked = 0;
            Locked[] locks = WorldQueryHelper.GetCachedSceneComponents<Locked>();
            for (int i = 0; i < locks.Length; i++)
            {
                Locked l = locks[i];
                if (l == null || l.locked || !l.gameObject.scene.IsValid()) continue;
                if (PersonalPads.Contains(l.transform)) continue;
                Vector3 pos = l.transform.position;
                Vector3 key = new Vector3(
                    Mathf.Round(pos.x * 10f) / 10f,
                    Mathf.Round(pos.y * 10f) / 10f,
                    Mathf.Round(pos.z * 10f) / 10f);
                _net.SendToPlayer(targetPlayerId, NetMessageType.LockedUnlock,
                    w => new LockedUnlockMessage { PosX = key.x, PosY = key.y, PosZ = key.z }.Serialize(w),
                    DeliveryMethod.ReliableOrdered);
                locked++;
            }
            if (locked > 0)
                ModRuntime.LegacyInfo($"[BulkSync] Lockeds → p{targetPlayerId}: {locked}");
            SendRemovedCabinetsTo(targetPlayerId, null);
        }

        internal int SendRemovedCabinetsTo(int targetPlayerId, Location pad)
        {
            if (!InstalledGame.IsNightmare)
                return 0;
            NightmareCabinetUnlock[] cabinets = pad != null
                ? pad.GetComponentsInChildren<NightmareCabinetUnlock>(true)
                : Object.FindObjectsOfType<NightmareCabinetUnlock>(true);
            int sent = 0;
            foreach (var cabinet in cabinets)
            {
                if (cabinet == null || DWMPHorde.Sync.PersonalPads.Contains(cabinet.transform)
                    || cabinet.GetComponent<Locked>()?.locked == true)
                    continue;
                LockedUnlockMessage msg = cabinet.Describe();
                _net.SendToPlayer(targetPlayerId, NetMessageType.LockedUnlock, w => msg.Serialize(w),
                    DeliveryMethod.ReliableOrdered);
                sent++;
            }
            return sent;
        }

        /// <summary>Host join bulk: InteractiveItem isOn.</summary>
        internal void SyncExistingInteractivesTo(int targetPlayerId)
        {
            if (_net.Role != NetworkRole.Host || targetPlayerId <= 0) return;

            int interactive = 0;
            InteractiveItem[] items = WorldQueryHelper.GetCachedSceneComponents<InteractiveItem>();
            for (int i = 0; i < items.Length; i++)
            {
                InteractiveItem ii = items[i];
                if (ii == null || !ii.isOn || !ii.gameObject.scene.IsValid()) continue;
                if (PersonalPads.Contains(ii.transform)) continue;
                Vector3 pos = ii.transform.position;
                Vector3 key = new Vector3(
                    Mathf.Round(pos.x * 10f) / 10f,
                    Mathf.Round(pos.y * 10f) / 10f,
                    Mathf.Round(pos.z * 10f) / 10f);
                _net.SendToPlayer(targetPlayerId, NetMessageType.InteractiveItemSwitch,
                    w => new InteractiveItemSwitchMessage
                    {
                        PosX = key.x, PosY = key.y, PosZ = key.z, IsOn = true
                    }.Serialize(w),
                    DeliveryMethod.ReliableOrdered);
                interactive++;
            }
            if (interactive > 0)
                ModRuntime.LegacyInfo($"[BulkSync] Interactives → p{targetPlayerId}: {interactive}");
        }
    }
}
