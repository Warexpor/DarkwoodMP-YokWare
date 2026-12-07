using System;
using System.Collections.Generic;
using System.IO;
using DWMPHorde.Audio;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Sync
{
    public static partial class WorldPhysicsSyncService
    {
        /// <summary>Turn, in degrees since the last scan, that counts as a body moving.</summary>
        private const float RotMoveThresholdDeg = 0.5f;

        /// <summary>The draw layer a broken destructible's body drops to (vanilla PosType.low2).</summary>
        private const float WreckLayerY = -50f;

        private static bool IsLocallyTouchedByPlayer(Collider col)
        {
            Player p = Player.Instance;
            if (p == null || p.touchingColliders == null || col == null)
                return false;
            for (int i = 0; i < p.touchingColliders.Count; i++)
            {
                if (p.touchingColliders[i] == col)
                    return true;
            }
            return false;
        }

        private static void ScanPhysicsAround(Vector3 center, LanNetworkManager net,
            float scanRadius = -1f, bool fromLocalDrag = false)
        {
            if (_objects.Count >= 256)
                return;

            // Y is the draw layer in this top-down game, not height: a broken destructible drops to
            // low2 (y -50, Item.setDeathState), far below the players' layer, and a sphere round
            // the player never reached it. The host's wreck slid on its own and the client's stayed
            // where it broke. A column down to that layer covers every free body under the player.
            Vector3 low = new Vector3(center.x, Mathf.Min(center.y, WreckLayerY), center.z);
            float effectiveRadius = scanRadius > 0f ? scanRadius : _scanRadius;
            int hitCount = Physics.OverlapCapsuleNonAlloc(center, low, effectiveRadius, _overlap3D);
            float now = Time.time;
            bool fullResync = (now - _s.FullResyncTimer) >= FullResyncInterval;

            for (int i = 0; i < hitCount && i < _overlap3D.Length; i++)
            {
                Collider col = _overlap3D[i];
                if (col == null) continue;

                // A broken destructible keeps moving on a trigger collider (setDeathState): the
                // shotgun blast that breaks a wardrobe shoves the wreck after it broke. Skipped
                // as a trigger, the wreck slid on the host only, and a client looting it asked
                // for a container where the host had none.
                if (col.isTrigger && !IsBrokenDestructible(col.attachedRigidbody))
                {
                    DetectTrap(col);
                    continue;
                }

                Rigidbody rb = col.attachedRigidbody;
                if (rb == null) continue;

                GameObject rootGo = rb.gameObject;
                if (rootGo == null || rootGo.isStatic) continue;

                int rootId = rootGo.GetInstanceID();
                if (!_s.ScannedObjectIds.Add(rootId))
                    continue; // already processed from another scan center

                // When locally dragging a body into a neighbour whose previous remote push has
                // already settled, release any stale sync-lock so vanilla PhysX can shove it
                // instead of hitting a frozen kinematic wall.
                if (fromLocalDrag && IsSyncLocked(rb))
                {
                    bool remoteDragged = net != null && (net.PlayerInteractHandlers.RemoteDragItemIds.Contains(rootId)
                        || net.PlayerInteractHandlers.DragClaims.ContainsKey(rootGo.name)
                        || net.PlayerInteractHandlers.RemoteDragItemNames.Contains(rootGo.name));
                    bool activeRemoteLerp = _s.ObjectInterp.TryGetValue(rootId, out ObjectInterpState activeDrive)
                        && activeDrive.Target != null && now < activeDrive.TargetTime;
                    if (!remoteDragged && !activeRemoteLerp)
                    {
                        ReleaseKinematic(rb);
                        _s.ObjectInterp.Remove(rootId);
                        _s.ClientKinematic.Remove(rootId);
                    }
                }

                // Check for motion before touching components; idle free bodies
                // are common in hideouts. Key by InstanceID (no name+id string alloc).
                int trackingKey = rootId;
                Vector3 pos = rootGo.transform.position;
                Quaternion rotNow = rootGo.transform.rotation;

                if (!_s.LastPos.TryGetValue(trackingKey, out Vector3 last))
                {
                    _s.LastPos[trackingKey] = pos;
                    _s.LastRot[trackingKey] = rotNow;
                    // Seed as "already quiet" so first sighting does not force a 10 Hz stream.
                    _s.LastMoveTime[trackingKey] = now - QuietConfirmWindow - 1f;
                    continue;
                }

                float distSq = Vector3.SqrMagnitude(pos - last);
                // Turning is motion too. Furniture spins about Y as it is pushed off-centre (a
                // light chair a lot); counted by position alone, a turn on the spot sent nothing
                // and the peer's copy snapped round to it at the next resync.
                bool turned = _s.LastRot.TryGetValue(trackingKey, out Quaternion lastRot)
                    && Quaternion.Angle(lastRot, rotNow) >= RotMoveThresholdDeg;
                bool reallyMoved = distSq >= 0.0009f || turned;
                _s.LastMoveTime.TryGetValue(trackingKey, out float timeSinceMoved);
                bool inQuietConfirm = !reallyMoved
                    && (now - timeSinceMoved) < QuietConfirmWindow;

                // Motion this peer did not make is not sent. A copy following another player's
                // push (interpolating to its states) was seen moving here and sent back as this
                // peer's own push: the sender then held the object against its own push, and the
                // echo claimed the object here, so the rest of that push was ignored (a client
                // that had pushed the lamp before saw the host's push stop dead). Until a scan
                // after its last pose lands.
                if (_s.ObjectInterp.TryGetValue(trackingKey, out ObjectInterpState drive)
                    && drive.Target != null && now <= drive.TargetTime + InterpFixedDuration)
                {
                    _s.LastPos[trackingKey] = pos;
                    _s.LastRot[trackingKey] = rotNow;
                    continue;
                }

                // An observer's kinematic remote-drag copy can bump an adjacent free body before
                // the dragger's PhysicsState arrives. Do not echo that local bump back as our own
                // push, or the dragger will kinematic-lock the neighbour and snap it.
                if (reallyMoved && !fromLocalDrag && RemoteDragTimeline.IsNearRemoteDrag(pos, 50f)
                    && !IsLocallyTouchedByPlayer(col))
                {
                    _s.LastPos[trackingKey] = pos;
                    _s.LastRot[trackingKey] = rotNow;
                    continue;
                }

                // The host owns the world: a client's resend is for bodies it moved itself lately
                // (a lost last state); its copy of the rest may lag the host and would pull the
                // host's back.
                bool resync = fullResync && (net == null || net.Role == NetworkRole.Host
                    || (now - timeSinceMoved) < FullResyncInterval);
                if (!reallyMoved && !inQuietConfirm && !resync)
                    continue;

                if (_s.LastClientUpdateTime.TryGetValue(trackingKey, out float lastClient) && (now - lastClient) < 0.5f)
                    continue;

                // Read after the motion test: an idle body (most of them, every scan) never pays
                // for the name string. Not cached by id: vanilla renames bodies at runtime
                // (ShadowArmor end restores name_noShadowArmor) and the name goes on the wire.
                string rootName = rootGo.name;
                if (rootName == "Player" || rootName == "PlayerLegs" || rootName == "RemotePlayer") continue;
                if (rootName.IndexOf("DoorSensor", StringComparison.Ordinal) >= 0) continue;
                // Cheap name reject for common non-freebodies (avoids Character GetComponent).
                if (rootName.IndexOf("RemotePlayer", StringComparison.Ordinal) >= 0) continue;

                // Heavy filters only for objects we are about to serialize.
                // Personal pads (the host's prologue, a solo dream) are not the world.
                if (PersonalPads.Contains(rootGo.transform)) continue;
                if (rootGo.GetComponent<Player>() != null) continue;
                if (rootGo.GetComponent<RemotePlayerProxy>() != null) continue;
                if (rootGo.GetComponent<Character>() != null) continue;
                if (rootGo.GetComponent<DroppedItemIdentifier>() != null) continue;
                if (rootGo.GetComponent<DeathDrop>() != null) continue;
                // In-flight throwables are owned by ThrowableSpawn + local ThrownItem physics.
                // Streaming them as free-bodies kinematic-locks the peer arc → lands at feet.
                if (IsInFlightThrownItem(rootGo)) continue;

                // World lamps / switch lights: LightState owns on/off. PhysicsState
                // kinematic-lock on client makes them walk-blockers (host stays vanilla).
                if (IsSceneFixedLightItem(rootGo)) continue;

                Item itemComp = rootGo.GetComponent<Item>();
                // E-drag uses DragSync. Do not also stream claimed free bodies
                // through PhysicsState, or both paths can start scrape audio.
                // (start/stop thrash) and could echo MOS onto the dragging client.
                if (net != null && !string.IsNullOrEmpty(rootName)
                    && (net.PlayerInteractHandlers.DragClaims.ContainsKey(rootName)
                        || net.PlayerInteractHandlers.RemoteDragItemNames.Contains(rootName)))
                    continue;
                if (itemComp != null && (itemComp.beingDragged
                    || (Player.Instance != null && Player.Instance.dragging
                        && Player.Instance.itemBeingDragged == itemComp)))
                    continue;

                if (net != null && net.PlayerInteractHandlers.RemoteDragItemIds.Contains(rootId))
                    continue;

                if (rootGo.GetComponentInParent<Jumpable>() != null)
                    continue;
                if (rootGo.GetComponentInChildren<ConfigurableJoint>() != null)
                    continue;

                // While dreaming, only free bodies in the dream pocket.
                if (!DreamSyncManager.ShouldSyncPhysicsObject(rootGo.transform))
                    continue;

                Vector3 rot = rootGo.transform.eulerAngles;
                _s.LastPos[trackingKey] = pos;
                _s.LastRot[trackingKey] = rotNow;
                // Only real motion extends the quiet window.
                if (reallyMoved)
                    _s.LastMoveTime[trackingKey] = now;

                // Host: keep client-owned free-bodies in interp (posDelta for scrape +
                // smooth apply). Clearing them made every client packet look stationary
                // A zero position delta must not arm body-push audio.
                if (net == null || net.Role == NetworkRole.Host)
                {
                    if (!_s.ClientKinematic.ContainsKey(rootId))
                        _s.ObjectInterp.Remove(rootId);
                }

                if (_objects.Count >= 256) return;

                string itemType = itemComp != null && itemComp.invItem != null ? itemComp.invItem.type : "";

                _objects.Add(new WorldObjectState
                {
                    Name = rootName,
                    PosX = pos.x,
                    PosY = pos.y,
                    PosZ = pos.z,
                    RotX = rot.x,
                    RotY = rot.y,
                    RotZ = rot.z,
                    ItemType = itemType,
                    SaveId = itemComp != null ? WorldQueryHelper.FurnitureSaveId(rootGo) : 0
                });
                // Client free-body send: refresh authority so host PhysicsState echo cannot
                // arm MOS while native ItemSounds owns the scrape (round-trip latency gap).
                // Only for motion of its own: a quiet resend (every few seconds, every body
                // in range) claimed bodies the client never touched and dropped the host's
                // pushes of them.
                if (reallyMoved)
                    _s.RecentMovers[rootId] = rootGo.transform;
                if (reallyMoved && net != null && net.Role == NetworkRole.Client && !string.IsNullOrEmpty(rootName))
                {
                    ItemMovingSoundHelper.NoteClientPhysicsSent(rootName);
                    if (fromLocalDrag)
                        ItemMovingSoundHelper.NoteLocalPushAuthority(rootName);
                }
            }
        }

        /// <summary>
        /// Scans non-player, non-static physics objects within <see cref="_scanRadius"/> of the local player
        /// (and, on host, of every remote proxy), plus doors, traps, and generators.
        /// Returns false when nothing has changed (avoids sending empty messages).
        /// </summary>
        /// <param name="msg">Output parameter populated with the current world snapshot.</param>
        /// <returns>True if any state was captured; false if everything is idle.</returns>
        /// <summary>Most creatures whose surroundings are scanned in one snapshot.</summary>
        private const int MaxCreatureScanCenters = 32;

        /// <summary>
        /// Host: around every moving creature a peer has streamed to it. The host's creatures shove
        /// furniture wherever they walk: a redneck in a client's hideout pushed a wardrobe 160 units
        /// from the client, beyond the scan round each player, so the client's copy stayed where it
        /// was ("DESYNC Containers Wardrobe_low_01 ... client's nearest" seven units off).
        /// </summary>
        private static float _nextCreatureScanAt; // process-scoped: throttle for AddMovingCreatureCenters
        private static void AddMovingCreatureCenters(LanNetworkManager net)
        {
            float now = Time.time;
            if (now < _nextCreatureScanAt)
                return;
            _nextCreatureScanAt = now + 0.5f;
            int n = CharacterTracker.CopyAll(out Character[] all);
            float rangeSq = GameplayConstants.EntityInterestLeaveRange * GameplayConstants.EntityInterestLeaveRange;
            int added = 0;
            for (int i = 0; i < n && added < MaxCreatureScanCenters; i++)
            {
                Character c = all[i];
                if (c == null || !c.alive || !c.gameObject.activeInHierarchy)
                    continue;
                // Vanilla keeps its own body (CharBase._rigidBody, set in Awake); look it up only
                // when that is unset.
                Rigidbody rb = c._rigidBody;
                if (rb == null)
                    rb = c.GetComponent<Rigidbody>();
                if (rb == null || rb.velocity.sqrMagnitude < 1f)
                    continue;
                Vector3 at = c.transform.position;
                bool seen = false;
                foreach (var proxy in net.GetAllProxies())
                {
                    if (proxy == null)
                        continue;
                    Vector3 d = proxy.transform.position - at;
                    if (d.x * d.x + d.z * d.z <= rangeSq) { seen = true; break; }
                }
                if (!seen)
                    continue;
                _s.ScanCenters.Add(at);
                added++;
            }
        }

        /// <summary>
        /// Host: a body knocked away (by a door, a creature) keeps sliding after what shoved it
        /// stopped, out of every scan round a player: it is scanned where it is until it settles,
        /// so its last pose is sent too.
        /// </summary>
        private static void AddRecentMoverCenters()
        {
            float now = Time.time;
            _s.RecentMoversDone.Clear();
            foreach (KeyValuePair<int, Transform> kv in _s.RecentMovers)
            {
                if (kv.Value == null || !_s.LastMoveTime.TryGetValue(kv.Key, out float moved)
                    || now - moved > QuietConfirmWindow + 1f)
                    _s.RecentMoversDone.Add(kv.Key);
                else
                    _s.ScanCenters.Add(kv.Value.position);
            }
            for (int i = 0; i < _s.RecentMoversDone.Count; i++)
                _s.RecentMovers.Remove(_s.RecentMoversDone[i]);
        }

        /// <summary>
        /// Host: a body a scripted push moves (vanilla <c>MoveMe</c>: the poltergeist nights'
        /// <c>Vortex</c>, GameEvents moveMe steps) is scanned where it is while the push lasts. The
        /// vortex shoves every item round the hideout, the stocked wardrobe 160 units from the
        /// client in its bedroom: beyond the scan round each player, so the client's copy stayed
        /// where it was all night ("DESYNC Containers Wardrobe_low_01", host and client 130 units
        /// apart) until a player walked up to it.
        /// </summary>
        internal static void NoteScriptedMove(Transform body)
        {
            if (body == null)
                return;
            int id = body.gameObject.GetInstanceID();
            _s.RecentMovers[id] = body;
            _s.LastMoveTime[id] = Time.time;
        }

        private static int _proxyScanStart; // process-scoped: round-robin start offset so late proxies never starve at 256 cap
        private static readonly List<Vector3> _proxyScanScratch = new List<Vector3>(16); // process-scoped: scratch for rotated proxy scan
        private static readonly List<float> _scanCenterRadii = new List<float>(32); // process-scoped: merged scan radius per cluster

        /// <summary>
        /// Add a scan center, merging into an existing center within 6 units and expanding that
        /// cluster's radius by the exact offset so huddled players share one OverlapCapsuleNonAlloc
        /// with zero loss of coverage.
        /// </summary>
        private static void AddMergedScanCenter(Vector3 pos)
        {
            const float mergeDistSq = 6f * 6f;
            for (int i = 0; i < _s.ScanCenters.Count; i++)
            {
                Vector3 c = _s.ScanCenters[i];
                float dx = pos.x - c.x;
                float dz = pos.z - c.z;
                float dSq = dx * dx + dz * dz;
                if (dSq <= mergeDistSq)
                {
                    float need = _scanRadius + Mathf.Sqrt(dSq);
                    if (need > _scanCenterRadii[i])
                        _scanCenterRadii[i] = need;
                    return;
                }
            }
            _s.ScanCenters.Add(pos);
            _scanCenterRadii.Add(_scanRadius);
        }

        public static bool TryBuildWorldSnapshot(out PhysicsStateMessage msg)
        {
            msg = default;
            Player local = Player.Instance;
            if (local == null) return false;

            _objects.Clear();
            _doors.Clear();
            _traps.Clear();
            _generators.Clear();

            var net = ModRuntime.Network;

            // Scan around the local player and, on the host, every remote proxy so
            // free bodies / traps near a far client enter the snapshot (3+ / split map).
            _s.ScanCenters.Clear();
            _scanCenterRadii.Clear();
            AddMergedScanCenter(local.transform.position);
            if (net != null && net.Role == NetworkRole.Host)
            {
                _proxyScanScratch.Clear();
                foreach (var proxy in net.GetAllProxies())
                {
                    if (proxy != null)
                        _proxyScanScratch.Add(proxy.transform.position);
                }
                int pc = _proxyScanScratch.Count;
                if (pc > 0)
                {
                    int start = _proxyScanStart % pc;
                    _proxyScanStart = (start + 1) % pc;
                    for (int k = 0; k < pc; k++)
                        AddMergedScanCenter(_proxyScanScratch[(start + k) % pc]);
                }
                // A body a repeating event turns is sent from where it stands, not only when a
                // player is next to it (the dream carousel is seen from far off).
                ScriptedSpin.AddScanCenters(_s.ScanCenters);
                AddMovingCreatureCenters(net);
                DoorSwing.AddScanCenters(_s.ScanCenters);
                while (_scanCenterRadii.Count < _s.ScanCenters.Count)
                    _scanCenterRadii.Add(_scanRadius);
            }
            AddRecentMoverCenters();
            while (_scanCenterRadii.Count < _s.ScanCenters.Count)
                _scanCenterRadii.Add(_scanRadius);

            _s.ScannedObjectIds.Clear();
            // Scan around a locally dragged body first so neighbours shoved by its far end are
            // captured with local drag-push authority and stale kinematic locks are cleared.
            if ((local.dragging || local.startingDragging) && local.itemBeingDragged != null)
            {
                Collider dragCol = local.itemBeingDragged.GetComponent<Collider>();
                Vector3 dragCenter = dragCol != null ? dragCol.bounds.center : local.itemBeingDragged.transform.position;
                float dragExtent = dragCol != null
                    ? Mathf.Clamp(Mathf.Max(dragCol.bounds.extents.x, dragCol.bounds.extents.z), 0f, 120f)
                    : 40f;
                ScanPhysicsAround(dragCenter, net, _scanRadius + dragExtent, fromLocalDrag: true);
            }
            for (int cIdx = 0; cIdx < _s.ScanCenters.Count; cIdx++)
                ScanPhysicsAround(_s.ScanCenters[cIdx], net, _scanCenterRadii[cIdx]);

            // Doors, traps, and generators are host-authoritative.
            // Clients still send free physics objects (pushables) and drag uses DragSync.
            bool isHost = net == null || net.Role == NetworkRole.Host;
            if (isHost)
            {
                SyncDoors();
                SyncTraps();
                SyncGenerators();
            }

            // Reset full-resync timer after processing (so the next call checks
            // elapsed time from this point, not from the previous reset).
            if ((Time.time - _s.FullResyncTimer) >= FullResyncInterval)
                _s.FullResyncTimer = Time.time;

            // Early scrape-stop once motion updates go quiet (timer not extended).
            // Start and stop once per active session instead of every tick.
            float nowS = Time.time;
            _snapStaleIntKeys.Clear();
            foreach (var kv in _s.BodyPushSoundTimer)
            {
                if (nowS < kv.Value) continue;
                _snapStaleIntKeys.Add(kv.Key);
            }
            for (int si = 0; si < _snapStaleIntKeys.Count; si++)
            {
                int id = _snapStaleIntKeys[si];
                string oName = null;
                if (_s.ClientKinematic.TryGetValue(id, out var kinData))
                {
                    if (kinData.rb != null)
                    {
                        kinData.rb.velocity = Vector3.zero;
                        kinData.rb.angularVelocity = Vector3.zero;
                    }
                    oName = kinData.objName;
                }
                if (string.IsNullOrEmpty(oName) && _s.PushGidToName.TryGetValue(id, out var mapped))
                    oName = mapped;

                if (!string.IsNullOrEmpty(oName) && _s.BodyPushSoundActive.Remove(oName))
                {
                    // NotifyBodyPushStopped force-stops native+MOS on all roles + broadcast.
                    LanNetworkManager.NotifyBodyPushStopped(oName);
                    ModRuntime.LegacyInfo($"[SND] body-push stop {oName}");
                }

                _s.BodyPushSoundTimer.Remove(id);
                _s.PushSoundAO.Remove(id);
                _s.PushSoundSource.Remove(id);
                _s.LastPushSoundTime.Remove(id);
                _s.PushStationaryCount.Remove(id);
                if (_s.PushGidToName.TryGetValue(id, out var __sn)) _s.PushNameToGid.Remove(__sn);
                _s.PushGidToName.Remove(id);
            }

            // Release client-kinematic objects whose timeout has expired (no recent
            // client PhysicsState update for that object).  This lets host physics
            // resume control when the client stops pushing the object.
            float now_ = Time.time;
            _snapStaleIntKeys.Clear();
            foreach (var kv in _s.ClientKinematic)
            {
                if (now_ >= kv.Value.releaseTime)
                {
                    var (rBody, _, objName) = kv.Value;
                    ReleaseKinematic(rBody);
                    // Sound may already have stopped via early timer; ensure once.
                    if (!string.IsNullOrEmpty(objName) && _s.BodyPushSoundActive.Remove(objName))
                        LanNetworkManager.NotifyBodyPushStopped(objName);
                    _s.ClientKinematicGate[kv.Key] = Time.time;
                    _snapStaleIntKeys.Add(kv.Key);
                }
            }
            for (int ei = 0; ei < _snapStaleIntKeys.Count; ei++)
            {
                int id = _snapStaleIntKeys[ei];
                _s.ClientKinematic.Remove(id);
                _s.BodyPushSoundTimer.Remove(id);
                _s.PushSoundAO.Remove(id);
                _s.PushSoundSource.Remove(id);
                _s.LastPushSoundTime.Remove(id);
                _s.PushStationaryCount.Remove(id);
                if (_s.PushGidToName.TryGetValue(id, out var __ekn))
                {
                    _s.BodyPushSoundActive.Remove(__ekn);
                    _s.PushNameToGid.Remove(__ekn);
                }
                _s.PushGidToName.Remove(id);
            }

            // Periodically purge stale client-update timestamps (every ~10s)
            // to prevent unbounded growth of _s.LastClientUpdateTime.
            if (++_s.ClientUpdateCleanupCounter % 100 == 0)
            {
                float now2 = Time.time;
                _snapStaleIntKeys.Clear();
                foreach (var kv in _s.LastClientUpdateTime)
                {
                    if (now2 - kv.Value > 2f)
                        _snapStaleIntKeys.Add(kv.Key);
                }
                for (int i = 0; i < _snapStaleIntKeys.Count; i++)
                    _s.LastClientUpdateTime.Remove(_snapStaleIntKeys[i]);

                // Purge stale _s.ClientKinematicGate entries (entries > 3s old)
                // This cleans up the re-entry guard after the client's 2.5s
                // PhysicsState grace period has elapsed.
                _snapStaleIntKeys.Clear();
                foreach (var kv in _s.ClientKinematicGate)
                {
                    if (now2 - kv.Value > 3f)
                        _snapStaleIntKeys.Add(kv.Key);
                }
                for (int i = 0; i < _snapStaleIntKeys.Count; i++)
                    _s.ClientKinematicGate.Remove(_snapStaleIntKeys[i]);

                // Also purge stale entries from _s.LastPos / _s.LastMoveTime (entries > 5s idle)
                _snapStaleIntKeys.Clear();
                foreach (var kv in _s.LastMoveTime)
                {
                    if (now2 - kv.Value > 5f)
                        _snapStaleIntKeys.Add(kv.Key);
                }
                for (int i = 0; i < _snapStaleIntKeys.Count; i++)
                {
                    int k = _snapStaleIntKeys[i];
                    _s.LastMoveTime.Remove(k);
                    _s.LastPos.Remove(k);
                    _s.LastRot.Remove(k);
                }

                // Vector3-keyed "last sent state" for doors, traps and generators: forget keys
                // that left range or were destroyed, and re-send a few long-unsent ones per pass.
                PruneStateKeys(_s.DoorKeyAge, _s.LastDoorOpen, null, now2);
                PruneStateKeys(_s.TrapKeyAge, _s.LastTrapTriggered, null, now2);
                PruneStateKeys(_s.GeneratorKeyAge, _s.LastGeneratorOn, _s.LastGeneratorFuel, now2);
                PruneTrapResultCache(now2);
            }

            if (_objects.Count == 0 && _doors.Count == 0 && _traps.Count == 0 && _generators.Count == 0)
                return false;

            CopyGrow(_objects, ref _snapObjects, out int oc);
            CopyGrow(_doors, ref _snapDoors, out int dc);
            CopyGrow(_traps, ref _snapTraps, out int tc);
            CopyGrow(_generators, ref _snapGenerators, out int gc);
            msg = new PhysicsStateMessage
            {
                Sequence = ++_s.NextSnapshotSequence,
                Reliable = false,
                Objects = oc > 0 ? _snapObjects : null,
                Doors = dc > 0 ? _snapDoors : null,
                Traps = tc > 0 ? _snapTraps : null,
                Generators = gc > 0 ? _snapGenerators : null,
                ObjectCount = oc,
                DoorCount = dc,
                TrapCount = tc,
                GeneratorCount = gc
            };
            return true;
        }

        private static WorldObjectState[] _snapObjects = Array.Empty<WorldObjectState>(); // process-scoped: scratch
        private static DoorState[] _snapDoors = Array.Empty<DoorState>(); // process-scoped: scratch
        private static TrapState[] _snapTraps = Array.Empty<TrapState>(); // process-scoped: scratch
        private static GeneratorState[] _snapGenerators = Array.Empty<GeneratorState>(); // process-scoped: scratch
        private static readonly List<Vector3> _proxyScanPositions = new List<Vector3>(8); // process-scoped: scratch
        private static readonly List<int> _snapStaleIntKeys = new List<int>(16); // process-scoped: scratch

        private static void CopyGrow<T>(List<T> src, ref T[] buf, out int count)
        {
            count = src.Count;
            if (count == 0)
                return;
            if (buf.Length < count)
                buf = new T[Math.Max(count, buf.Length == 0 ? count : buf.Length * 2)];
            for (int i = 0; i < count; i++)
                buf[i] = src[i];
        }

        /// <summary>Fill reusable proxy positions for door/trap/generator interest scans.</summary>
        private static List<Vector3> FillProxyScanPositions()
        {
            _proxyScanPositions.Clear();
            var net = ModRuntime.Network;
            if (net != null)
            {
                foreach (var proxy in net.GetAllProxies())
                {
                    if (proxy != null)
                        _proxyScanPositions.Add(proxy.transform.position);
                }
            }
            return _proxyScanPositions;
        }
    }
}
