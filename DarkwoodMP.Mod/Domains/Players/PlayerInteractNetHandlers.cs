using System;
using System.Collections.Generic;
using System.Linq;
using DWMPHorde;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Patches;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>Drag / body-push interact handlers composed for 0.8.</summary>
    internal sealed partial class PlayerInteractNetHandlers
    {
        private readonly LanNetworkManager _net;

        /// <summary>Tracks which player currently claims each dragged object.</summary>
        internal readonly Dictionary<string, int> DragClaims = new Dictionary<string, int>();
        /// <summary>Instance IDs of items currently dragged by a remote peer.</summary>
        internal readonly HashSet<int> RemoteDragItemIds = new HashSet<int>();
        /// <summary>Names of items currently dragged by a remote peer (cross-peer claim check).</summary>
        internal readonly HashSet<string> RemoteDragItemNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Last synced position per dragged item (drag scrape gating).</summary>
        internal readonly Dictionary<string, Vector3> LastDragSyncPos = new Dictionary<string, Vector3>();
        /// <summary>After reliable DragSync STOP, ignore late Unreliable IsDragging packets.</summary>
        internal readonly Dictionary<string, float> DragEndedAt =
            new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// Whose drag ended at <see cref="DragEndedAt"/>. Only that player's late grab packets are
        /// stale: in a shared drag the co-holder drags on the moment the dragger lets go, and its
        /// first second of samples was dropped as the old drag's leftovers.
        /// </summary>
        internal readonly Dictionary<string, int> DragEndedBy =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Ignore stale IsDragging packets for this long after a stop.</summary>
        internal const float DragStopStaleGraceConst = 1.0f;

        // Tracks host-spawned copies of items that don't exist on this side
        // (e.g. remote player dragged an item in an unloaded world-grid chunk).
        private readonly HashSet<int> _spawnedDragProxyItems = new HashSet<int>();

        internal PlayerInteractNetHandlers(LanNetworkManager net)
        {
            _net = net ?? throw new System.ArgumentNullException(nameof(net));
        }

        internal void ClearSpawnedDragProxyItems()
        {
            _spawnedDragProxyItems.Clear();
        }

        internal void ClearDragSessionState()
        {
            // Release played-back copies while their remote-drag ids are still recorded.
            RemoteDragTimeline.Reset();
            Sync.SharedDrag.Reset();
            Sync.DoorSwing.Reset();
            Sync.ScriptedSpin.Reset();
            DragClaims.Clear();
            LastDragSyncPos.Clear();
            DragEndedAt.Clear();
            DragEndedBy.Clear();
            RemoteDragItemIds.Clear();
            RemoteDragItemNames.Clear();
            _spawnedDragProxyItems.Clear();
        }

        /// <summary>True if the object is claimed by a remote player (not the local one).</summary>
        internal bool IsDragClaimedByOther(string objectName, int localPlayerId)
        {
            if (string.IsNullOrEmpty(objectName)) return false;
            if (DragClaims.TryGetValue(objectName, out int claimerId))
                return claimerId >= 0 && claimerId != localPlayerId;
            return false;
        }

        /// <summary>A peer's drag this close to the local player's dragged body is that body.</summary>
        private const float SameDraggedBodyRadius = 60f;

        internal void HandleDragSync(DragSyncMessage msg)
        {
            // Host: the transport peer is the only trustworthy claimer id; an embedded id could
            // claim, steal or release another player's drag.
            if (_net.Role == NetworkRole.Host && _net.CurrentReceivePlayerId > 0)
                msg.ClaimedByPlayerId = _net.CurrentReceivePlayerId;

            Vector3 targetPos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            Vector3 targetRot = new Vector3(msg.RotX, msg.RotY, msg.RotZ);

            // Late Unreliable IsDragging after reliable STOP re-claimed the object and
            // left host blocked ("already being moved"). Drop stale grab packets.
            if (msg.IsDragging && !string.IsNullOrEmpty(msg.ObjectName)
                && _net.PlayerInteractHandlers.DragEndedAt.TryGetValue(msg.ObjectName, out float endedAt)
                && (Time.unscaledTime - endedAt) < LanNetworkManager.DragStopStaleGraceConst
                && (!DragEndedBy.TryGetValue(msg.ObjectName, out int endedBy) || endedBy == msg.ClaimedByPlayerId))
            {
                if (ModRuntime.VerboseLogging)
                    ModRuntime.LegacyInfo($"[DragSync] ignore stale IsDragging for {msg.ObjectName} (stop {(Time.unscaledTime - endedAt).ToString("F2")}s ago)");
                return;
            }

            // Claim only while actively dragging (end packets release, not re-claim).
            if (msg.IsDragging && msg.ClaimedByPlayerId >= 0 && !string.IsNullOrEmpty(msg.ObjectName))
            {
                _net.PlayerInteractHandlers.DragClaims[msg.ObjectName] = msg.ClaimedByPlayerId;
                _net.PlayerInteractHandlers.DragEndedAt.Remove(msg.ObjectName);
                _net.PlayerInteractHandlers.DragEndedBy.Remove(msg.ObjectName);
                if (DragEndedAt.Count > 32)
                    PruneExpiredDragStops();
            }

            // Shared drag: the local player holds this body with its dragger. The dragger's machine
            // runs it (and this player's body with it); here it plays back like any remote drag.
            bool coFollowing = Sync.SharedDrag.IsFollowing(msg.ObjectName, msg.ClaimedByPlayerId);
            if (msg.IsDragging)
                Sync.SharedDrag.NoteCoHolders(msg.ObjectName, msg);
            if (coFollowing)
            {
                if (msg.IsDragging)
                    Sync.SharedDrag.OnLeaderSample(msg);
                else
                {
                    // The dragger let go (or left): the co-holder still has hold of it and drags on.
                    // Its claim goes first, so ending the playback also frees the name.
                    if (!string.IsNullOrEmpty(msg.ObjectName)
                        && _net.PlayerInteractHandlers.DragClaims.TryGetValue(msg.ObjectName, out int oldClaim)
                        && oldClaim == msg.ClaimedByPlayerId)
                        _net.PlayerInteractHandlers.DragClaims.Remove(msg.ObjectName);
                    // Who drags on comes from the crew the last sample named: cleared after.
                    Sync.SharedDrag.PromoteFollower(msg);
                    Sync.SharedDrag.ClearCoHolder(msg.ObjectName, msg.ClaimedByPlayerId);
                    DWMPHorde.Audio.ItemMovingSoundHelper.SoftStopNetwork(msg.ObjectName);
                    if (!string.IsNullOrEmpty(msg.ObjectName))
                        _net.PlayerInteractHandlers.LastDragSyncPos.Remove(msg.ObjectName);
                    Sync.WorldPhysicsSyncService.ReleaseClientPushHoldByName(msg.ObjectName);
                    return;
                }
            }

            // Names repeat (every "chair" in a hideout): the same object only when the peer's
            // grab is where the local player's dragged body is, or two players dragging two
            // identical chairs force-stopped each other.
            bool locallyDraggingThis = !coFollowing && Player.Instance != null && Player.Instance.dragging &&
                Player.Instance.itemBeingDragged != null &&
                string.Equals(Player.Instance.itemBeingDragged.gameObject.name, msg.ObjectName,
                    System.StringComparison.Ordinal)
                && Core.trueDistance(Player.Instance.itemBeingDragged.transform.position, targetPos) <= SameDraggedBodyRadius;

            // For the local DragSync echo, native ItemSounds already owns scrape,
            // applying MOS here doubles the sound for the dragging client.
            if (msg.IsDragging
                && (msg.ClaimedByPlayerId == _net.LocalPlayerId || locallyDraggingThis))
                return;

            // If a remote player claims an item we're dragging, force-stop our
            // drag to resolve the conflict and prevent double-drag desync.
            if (locallyDraggingThis && msg.IsDragging
                && msg.ClaimedByPlayerId >= 0 && msg.ClaimedByPlayerId != _net.LocalPlayerId)
            {
                ModRuntime.LegacyInfo($"[DragSync] remote player {msg.ClaimedByPlayerId} claimed {msg.ObjectName} — force-stopping local drag");
                Player.Instance.itemBeingDragged.stopDragging(force: true);
                _net.WasDragging = false;
                _net.LastDraggedItemName = null;
            }

            if (!msg.IsDragging)
            {
                Sync.SharedDrag.ClearCoHolder(msg.ObjectName, msg.ClaimedByPlayerId);
                bool ownStop = msg.ClaimedByPlayerId == _net.LocalPlayerId
                    || locallyDraggingThis
                    || (_net.PlayerInteractHandlers.DragClaims.TryGetValue(msg.ObjectName ?? "", out int stopClaim)
                        && stopClaim == _net.LocalPlayerId)
                    || DWMPHorde.Audio.ItemMovingSoundHelper.IsLocalPushOrDragOwner(msg.ObjectName);

                if (ownStop)
                {
                    // The local owner already stopped native audio; clear residual MOS only.
                    // ForceStopByName here zeroed RB + re-armed suppress while native still
                    // owned scrape on the next residual PhysicsState (felt like 2× scrape).
                    DWMPHorde.Audio.ItemMovingSoundHelper.SoftStopNetwork(msg.ObjectName);
                }
                else
                {
                    // Intentional end for observers: kill native residual + MOS.
                    DWMPHorde.Audio.ItemMovingSoundHelper.ForceStopByName(msg.ObjectName);
                    // Host: same intentional stop signal as body-push so residual PhysicsState
                    // after claim clear cannot re-arm scrape on observers.
                    if (_net.Role == NetworkRole.Host && !string.IsNullOrEmpty(msg.ObjectName))
                        NotifyBodyPushStopped(msg.ObjectName);
                    ModRuntime.LegacyInfo($"[DragSync] STOP IsDragging=false for {msg.ObjectName} — ForceStopByName issued");
                }

                if (!string.IsNullOrEmpty(msg.ObjectName))
                    _net.PlayerInteractHandlers.LastDragSyncPos.Remove(msg.ObjectName);
                CleanupSpawnedDragProxy(msg.ObjectName);
                // The copy played back from this dragger runs on to the pose the drag ended on
                // (the STOP carries it) and turns physical when its timeline gets there; it keeps
                // its remote-drag id until then so PhysicsState does not move it meanwhile.
                // Without a pose or a playing copy: release now, while the instance ids are
                // still recorded, then drop them.
                if (!RemoteDragTimeline.End(msg))
                {
                    ReleaseRemoteDragKinematic(msg.ObjectName);
                    RemoveRemoteDragIds(msg.ObjectName);
                }
                // Host free-body hold from client PhysicsState must also drop on drag end
                // or the object stays kinematic / untouchable for the host.
                if (!string.IsNullOrEmpty(msg.ObjectName))
                    Sync.WorldPhysicsSyncService.ReleaseClientPushHoldByName(msg.ObjectName);
                // Always clear claim on stop (late unreliables cannot re-block; see grace above).
                if (!string.IsNullOrEmpty(msg.ObjectName))
                {
                    _net.PlayerInteractHandlers.DragClaims.Remove(msg.ObjectName);
                    _net.PlayerInteractHandlers.DragEndedAt[msg.ObjectName] = Time.unscaledTime;
                    DragEndedBy[msg.ObjectName] = msg.ClaimedByPlayerId;
                }
                return;
            }

            Item item = RemoteDragTimeline.TrackedItem(msg.ObjectName, msg.ClaimedByPlayerId)
                ?? FindDraggedItemLocally(msg.ObjectName, targetPos);
            if (item == null)
            {
                // Item does not exist on this side. Spawn it on demand so we
                // can reflect the remote player's manipulation.
                item = SpawnDraggedItem(msg);
                if (item == null)
                {
                    ModRuntime.LegacyInfo($"[DragSync] cannot spawn \"{msg.ObjectName}\" type={msg.ItemType}");
                    return;
                }
                _spawnedDragProxyItems.Add(item.GetInstanceID());
                ModRuntime.LegacyInfo($"[DragSync] spawned {item.name} for remote drag");
            }
            else if (!coFollowing
                && (item.beingDragged || (Player.Instance != null && Player.Instance.dragging && Player.Instance.itemBeingDragged == item)))
            {
                // Skip remote drag-updates for an object the local player is also
                // dragging. This prevents tug-of-war jitter between both sides.
                RemoteDragTimeline.Drop(item);
                Sync.WorldPhysicsSyncService.RemoveObjectFromInterpolation(item.gameObject);
                // Release kinematic so local HingeJoint can drive position.
                if (ModRuntime.Network != null && ModRuntime.Network.Role != NetworkRole.Host)
                {
                    Rigidbody kinematicRb = item.GetComponent<Rigidbody>();
                    if (kinematicRb != null)
                        kinematicRb.isKinematic = false;
                }
                // Tag so TryBuildWorldSnapshot skips this item. This prevents
                // PhysicsState (0.3 Hz) from fighting DragSync (30 Hz) even
                // when BOTH peers are dragging the same item (double grab).
                _net.PlayerInteractHandlers.RemoteDragItemIds.Add(item.GetInstanceID());
                _net.PlayerInteractHandlers.RemoteDragItemNames.Add(item.gameObject.name);
                return;
            }

            // Remove from interpolation. DragSyncMessage is more authoritative
            // and instant, while UpdateObjectInterpolation would smooth over
            // the jump and fight subsequent DragSync updates.
            Sync.WorldPhysicsSyncService.RemoveObjectFromInterpolation(item.gameObject);
            // Tag so TryBuildWorldSnapshot skips this item. This prevents
            // PhysicsState (0.3 Hz) from fighting DragSync (30 Hz).
            _net.PlayerInteractHandlers.RemoteDragItemIds.Add(item.GetInstanceID());
            _net.PlayerInteractHandlers.RemoteDragItemNames.Add(item.gameObject.name);

            // The dragger's machine owns the body while it drags: every observer (host too)
            // holds its copy kinematic and plays the dragger's poses back on a timeline
            // (RemoteDragTimeline, posed each LateUpdate) — not a teleport per packet, and no
            // local collision turning or shoving it between packets.
            RemoteDragTimeline.AddSample(item, msg);

            Rigidbody targetRb = item.GetComponent<Rigidbody>();
            if (targetRb != null)
            {
                // Scrape: sender sets ScrapeActive from *player walk intent* (body-push style).
                // When false (reliable), stop fade now. Do not wait for posDelta quiet or
                // Unreliable packet loss. First grab packet may still have ScrapeActive false.
                ItemSounds dragSounds = item.GetComponent<ItemSounds>();
                bool hasPrev = _net.PlayerInteractHandlers.LastDragSyncPos.TryGetValue(msg.ObjectName, out Vector3 prevPos);
                float dist = hasPrev ? Vector3.Distance(prevPos, targetPos) : 0f;
                const float dragMoveStart = 0.02f;
                const float dragRearmWhileFading = 0.08f;
                bool fading = DWMPHorde.Audio.MovingObjectSoundService.IsFading(msg.ObjectName);
                bool moved = hasPrev && dist >= (fading ? dragRearmWhileFading : dragMoveStart);

                if (!msg.ScrapeActive)
                {
                    // Intentional quiet while still grabbed. Start vanilla fade immediately.
                    // No ForceStop/Sleep (still remote-kinematic); no suppress so walk-resume re-arms.
                    DWMPHorde.Audio.MovingObjectSoundService.StopNetwork(msg.ObjectName);
                }
                else if (moved)
                {
                    DWMPHorde.Audio.MovingObjectSoundService.NoteMoving(
                        item.gameObject, msg.ObjectName, dragSounds);
                }
                else if (hasPrev)
                {
                    // ScrapeActive but the object barely moved (turning in place). Soft fade.
                    DWMPHorde.Audio.MovingObjectSoundService.NoteStationary(msg.ObjectName);
                }
                _net.PlayerInteractHandlers.LastDragSyncPos[msg.ObjectName] = targetPos;
            }

            // One line every DragPoseLogSec per object, not one per packet (30 a second).
            if (ModRuntime.VerboseLogging)
            {
                float now = Time.realtimeSinceStartup;
                _dragPoseLog.TryGetValue(msg.ObjectName, out DragPoseLog log);
                log.Count++;
                if (now >= log.NextAt)
                {
                    ModRuntime.LegacyInfo($"[DragSync] {item.name} -> {targetPos} yaw={targetRot.y:F1} t={msg.SendTime:F3} ({log.Count} pose(s))");
                    log.NextAt = now + DragPoseLogSec;
                    log.Count = 0;
                }
                _dragPoseLog[msg.ObjectName] = log;
            }
        }

        private const float DragPoseLogSec = 2f;
        private struct DragPoseLog { public float NextAt; public int Count; }
        private readonly System.Collections.Generic.Dictionary<string, DragPoseLog> _dragPoseLog
            = new System.Collections.Generic.Dictionary<string, DragPoseLog>();
        private readonly System.Collections.Generic.List<string> _expiredDragScratch
            = new System.Collections.Generic.List<string>(16);

        private void PruneExpiredDragStops()
        {
            float now = Time.unscaledTime;
            _expiredDragScratch.Clear();
            foreach (var kv in DragEndedAt)
            {
                if (now - kv.Value >= DragStopStaleGraceConst * 2f)
                    _expiredDragScratch.Add(kv.Key);
            }
            for (int i = 0; i < _expiredDragScratch.Count; i++)
            {
                string key = _expiredDragScratch[i];
                DragEndedAt.Remove(key);
                DragEndedBy.Remove(key);
                if (!DragClaims.ContainsKey(key))
                {
                    LastDragSyncPos.Remove(key);
                    _dragPoseLog.Remove(key);
                }
            }
            _expiredDragScratch.Clear();
        }
    }
}
