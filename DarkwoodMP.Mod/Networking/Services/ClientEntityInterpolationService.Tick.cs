using System.Collections.Generic;
using DWMPHorde.Audio;
using DWMPHorde.Sync;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>
    /// Per-frame entity interpolation / pending-match / stale cleanup
    /// (split from the main service for ownership).
    /// </summary>
    public static partial class ClientEntityInterpolationService
    {
        public static void TickLateUpdate()
        {
            float now = Time.time;
            float dt = Time.deltaTime;

            TickPendingMatches(now);
            TickDrivenContacts(now);

            // 2. Update interpolation + track stale entities
            _staleKeys.Clear();
            _stateKeys.Clear();
            _stateKeys.AddRange(_states.Keys);

            bool haveClock = _hostClock.HasEstimate;
            float hostNow = haveClock ? _hostClock.ToHost(LocalNow()) : 0f;
            float margin = _jitter.Margin;
            float blendKeep = dt > 0f ? Mathf.Exp(-dt / BlendTau) : 1f;
            // The listener does not move while the bodies are posed: read it once per frame.
            Vector3 listen = LocalAudioService.GetListenPosition();

            for (int si = 0; si < _stateKeys.Count; si++)
            {
                short id = _stateKeys[si];
                EntityInterpState state = _states[id];

                // No snapshot for a while: the host is not sending this body (out of its range,
                // a dream, a pause). It keeps its last pose; the interp record goes after the hold.
                // If the body is right here but the host has been silent for 5s, the host no
                // longer has it (despawn without an explicit message, e.g. a pack dog or rabbit
                // the host culled while we stayed near). Keep the last pose only for far bodies
                // the host may resume; put away a nearby stale body so it does not sit as a
                // second copy next to the host's real one.
                if (!state.hasTarget && state.staleSince > 0f && now - state.staleSince > PhantomCleanupDelay)
                {
                    Character gone = CharacterTracker.FindByStableId(id);
                    if (gone != null && gone.alive && gone.gameObject != null
                        && gone.gameObject.activeSelf
                        && gone.GetComponent<Item>() == null)
                    {
                        bool fleeing = state.fleeing;
                        bool nearHere = IsInClientInterest(gone.transform.position, false);
                        if (fleeing || nearHere)
                        {
                            // Deactivation never stops audio: quiet its loop first or a
                            // 2D bed drones on while put away. A later snapshot restarts
                            // it if the body is driven again.
                            EntityLoopSync.Stop(gone);
                            gone.gameObject.SetActive(false);
                        }
                    }
                    _staleKeys.Add(id);
                    _displayPositions.Remove(id);
                    _displayRotations.Remove(id);
                    continue;
                }

                Character tracked = CharacterTracker.FindByStableId(id);
                if (tracked == null)
                {
                    _staleKeys.Add(id);
                    _displayPositions.Remove(id);
                    _displayRotations.Remove(id);
                    _hostSyncedIds.Remove(id);
                    _spawnedPhantomIds.Remove(id);
                    continue;
                }

                float elapsed = now - state.arrivalTime;
                // The host skips a body that does not change: nothing new means resting.
                if (state.hasTarget && elapsed > MaxInterpDelay)
                {
                    state.hasTarget = false;
                    state.staleSince = now;
                }

                Vector3 shownPos;
                float shownRot;
                if (state.Timeline.Count > 0 && haveClock)
                {
                    bool near = IsNearBand(state.targetPosition, listen);
                    float want = TargetDelay(state, near, margin);
                    float slew = (want > state.delay ? DelayGrowPerSec : DelayShrinkPerSec) * Time.unscaledDeltaTime;
                    state.delay = state.delay <= 0f ? want : Mathf.MoveTowards(state.delay, want, slew);
                    float renderTime = hostNow - state.delay;

                    TimelinePoseKind kind = state.Timeline.Sample(renderTime, state.interval, out TimelineSample pose);
                    Vector3 raw = new Vector3(pose.X, pose.Y, pose.Z);
                    float newestT = state.Timeline.Newest.T;
                    if (state.hasRendered)
                    {
                        if (state.Timeline.HasCutIn(state.lastRenderT, renderTime))
                        {
                            // A teleport: the jump is the host's, nothing to smooth.
                            state.blendErr = Vector3.zero;
                            state.blendRotErr = 0f;
                        }
                        else if (newestT != state.lastNewestT
                            && (state.lastKind == TimelinePoseKind.Coasting || state.lastKind == TimelinePoseKind.Holding))
                        {
                            // New data replaced a coast or hold: the difference to what the new
                            // samples say for last frame fades out instead of jumping.
                            state.Timeline.Sample(state.lastRenderT, state.interval, out TimelineSample redo);
                            state.blendErr += state.lastRaw - new Vector3(redo.X, redo.Y, redo.Z);
                            state.blendRotErr = Mathf.DeltaAngle(redo.RotY, state.lastRawRotY + state.blendRotErr);
                        }
                    }
                    state.blendErr *= blendKeep;
                    if (state.blendErr.sqrMagnitude < 0.0001f)
                        state.blendErr = Vector3.zero;
                    state.blendRotErr *= blendKeep;
                    if (Mathf.Abs(state.blendRotErr) < 0.05f)
                        state.blendRotErr = 0f;
                    state.lastRaw = raw;
                    state.lastRawRotY = pose.RotY;
                    state.lastRenderT = renderTime;
                    state.lastKind = kind;
                    state.lastNewestT = newestT;
                    state.hasRendered = true;

                    shownPos = raw + state.blendErr;
                    shownRot = pose.RotY + state.blendRotErr;
                    PresentTimelineClip(tracked, id, state, renderTime);
                    ReplayFinishedClip(tracked, state, renderTime);
                    if (state.hasTarget)
                        NoteFrameKind(state, kind);
                }
                else if (elapsed > MaxInterpDelay)
                {
                    shownPos = state.targetPosition;
                    shownRot = state.targetRotY;
                }
                else if (elapsed > SnapshotInterval)
                {
                    // Short coast, then sit on the host spot. A full extra step
                    // slid past the enemy; a hard hold made the chase stop-go.
                    float extrapT = Mathf.Min(elapsed - SnapshotInterval, 0.08f);
                    Vector3 step = state.targetPosition - state.previousPosition;
                    Vector3 lead = step * (extrapT / SnapshotInterval);
                    float cap = step.magnitude * 0.35f;
                    if (lead.sqrMagnitude > cap * cap && cap > 0.001f)
                        lead *= cap / lead.magnitude;
                    shownPos = state.targetPosition + lead;
                    shownRot = state.targetRotY;
                }
                else
                {
                    float t = elapsed / SnapshotInterval;
                    float smoothT = t * t * (3f - 2f * t);
                    shownPos = Vector3.Lerp(state.previousPosition, state.targetPosition, smoothT);
                    shownRot = Mathf.LerpAngle(state.previousRotY, state.targetRotY, smoothT);
                }
                _displayPositions[id] = shownPos;
                _displayRotations[id] = shownRot;

                // Written every frame while the body is driven, resting ones too: unpinned, the
                // local player shoved a non-kinematic body that then snapped back at the resync.
                Rigidbody rbPos = state.CachedRb;
                if (rbPos == null || rbPos.gameObject != tracked.gameObject)
                {
                    rbPos = tracked.GetComponent<Rigidbody>();
                    state.CachedRb = rbPos;
                }
                WriteShownPose(tracked, rbPos, shownPos, shownRot);
                PresentCharacterFrame(tracked, state, rbPos, dt);
            }

            for (int i = 0; i < _staleKeys.Count; i++)
            {
                if (_states.TryGetValue(_staleKeys[i], out EntityInterpState gone))
                    ReleaseDrivenBody(gone.CachedRb);
                _states.Remove(_staleKeys[i]);
            }
            MaybeReportTimelineStats(now);

            // 3. Clean up unmatched client-only entities (rate-limited).
            // Only cull inside client interest. Far save NPCs must stay so claim can
            // map them when the player walks up (host streams at EntityActivationRange).
            if (!_receivedFirstSnapshot) return;
            if (now - _firstSnapshotTime < UnmatchedCleanupDelay) return;
            if (now < _nextUnmatchedCleanupTime) return;
            _nextUnmatchedCleanupTime = now + UnmatchedCleanupInterval;

            Player localPlayer = Player.Instance;
            int nChars = CharacterTracker.CopyAll(out Character[] allChars);
            for (int i = 0; i < nChars; i++)
            {
                Character c = allChars[i];
                // Never the local player. The cheap tests come first: Unity's name getter
                // allocates per read, so a body's name is read once, and only when needed.
                if (c == null || c == localPlayer)
                    continue;
                bool hasId = CharacterTracker.TryGetStableId(c, out short sid);

                if (!IsInClientInterest(c.transform.position, listen, false))
                {
                    // Outside interest: hide unmapped / never-host-synced locals (look like roamers).
                    // A resident of a dream or location scene is not a roamer: the scene shows and
                    // puts away its own characters (Location.activateCharacters), and one beyond this
                    // range can still be on screen. Hidden here, the grave and church dreams' corpses
                    // (whose death starts the chompers and the music), their ravens, the bunker
                    // dream's talking door and the Doctor dream's chickens were gone for the whole
                    // dream on every client.
                    if ((!hasId || !_everHostSyncedIds.Contains(sid))
                        && c.gameObject.activeSelf
                        && !OnLocationPad(c.transform)
                        && (Player.Instance == null || c.gameObject != Player.Instance.gameObject)
                        && !c.name.Contains("RemotePlayer"))
                    {
                        c.gameObject.SetActive(false);
                    }
                    continue;
                }

                // A body with a host id is the host's to show or put away.
                if (hasId)
                    continue;

                // Save bodies with no host id stay in the world. If the host is
                // already driving another body of the same name, hide this twin
                // so the player sees one enemy. Do not delete it. Never a remote player's stand-in.
                string name = c.name;
                if (name.Contains("RemotePlayer"))
                    continue;
                if (!c.gameObject.activeSelf)
                    continue;
                if (HasSyncedTwin(c, name, allChars, nChars))
                {
                    c.gameObject.SetActive(false);
                    continue;
                }
                // No host id and no synced twin in range: nothing drives this live body —
                // client AI is suppressed and no snapshots carry it — so it would sit frozen
                // forever while the host never had it (a pre-handshake / link-flap /
                // runtime-pad leftover, e.g. the ghost rabbits). Hide it like a twin, unless
                // a pending host entry is about to claim it. Matchers still find hidden
                // bodies (save-twin, inactive and closest-by-name all see them) and adoption
                // reactivates through the next snapshot. Corpses keep existing behavior.
                if (c.alive && !HasPendingClaim(name, c.transform.position))
                    c.gameObject.SetActive(false);
            }
        }

        /// <summary>
        /// A scene resident of a pad built far from the player (the dream pad, an outside
        /// location): not a roamer of the open world, which stays put away.
        /// </summary>
        private static bool OnLocationPad(Transform t)
        {
            if (Sync.DreamSyncManager.IsOnDreamPad(t))
                return true;
            OutsideLocations ol = Singleton<OutsideLocations>.Instance;
            return ol != null && t.IsChildOf(ol.transform);
        }

        /// <summary>
        /// Interpolation setting each driven body had before the client took it over; handed back
        /// when it stops being driven. Keyed by the body: a session reset forgets the ids, not this.
        /// </summary>
        private static readonly Dictionary<Rigidbody, RigidbodyInterpolation> _drivenInterpolation = new Dictionary<Rigidbody, RigidbodyInterpolation>(32); // process-scoped: keyed by body, restored by ReleaseDrivenBody / ReleaseAllDrivenBodies
        private static readonly List<Rigidbody> _drivenScratch = new List<Rigidbody>(16); // process-scoped: scratch buffer, cleared before each use

        /// <summary>
        /// Put a host-driven body at its rendered pose this frame. Rigidbody.MovePosition on these
        /// non-kinematic bodies only moved them at the next physics step (100 Hz), so a creature
        /// stepped 2-3 rendered frames at a time while the pose was sampled every frame. The
        /// transform is written for the frame being drawn and the body for physics (the player's
        /// collisions and hits test it); its velocity stays zero, the host owns the motion. Rigidbody
        /// interpolation would overwrite the written transform with an older physics pose on the
        /// next frame, so it is off while the client drives the body.
        /// </summary>
        /// <summary>
        /// Render delay a body needs: its send interval (the wait for the next sample) plus the
        /// stream's lateness margin, so the rendered moment stays behind the newest sample.
        /// </summary>
        private static float TargetDelay(EntityInterpState state, bool near, float margin)
        {
            float want = state.interval + margin + DelaySafety;
            return near
                ? Mathf.Clamp(want, NearDelayMin, NearDelayMax)
                : Mathf.Clamp(want, FarDelayMin, FarDelayMax);
        }

        private static void WriteShownPose(Character c, Rigidbody rb, Vector3 pos, float rotY)
        {
            Transform t = c.transform;
            // Top-down 2.5D characters always sit at X=90 (vanilla Character.cs). Reading and
            // rewriting t.eulerAngles hits Euler gimbal lock at X=90 and injects non-zero Z roll,
            // causing double-turns and flips on clients. Build the quaternion directly instead.
            Quaternion rot = Quaternion.Euler(90f, rotY, 0f);
            if (rb != null)
            {
                if (rb.interpolation != RigidbodyInterpolation.None)
                {
                    if (!_drivenInterpolation.ContainsKey(rb))
                    {
                        if (_drivenInterpolation.Count >= 256)
                            PruneDrivenInterpolation();
                        _drivenInterpolation[rb] = rb.interpolation;
                    }
                    rb.interpolation = RigidbodyInterpolation.None;
                }
                rb.position = pos;
                rb.rotation = rot;
                if (!rb.isKinematic)
                {
                    if (rb.velocity != Vector3.zero)
                        rb.velocity = Vector3.zero;
                    if (rb.angularVelocity != Vector3.zero)
                        rb.angularVelocity = Vector3.zero;
                }
            }
            t.SetPositionAndRotation(pos, rot);
        }

        /// <summary>The client stopped driving this body: give it back its own interpolation.</summary>
        private static void ReleaseDrivenBody(Rigidbody rb)
        {
            if (ReferenceEquals(rb, null) || !_drivenInterpolation.TryGetValue(rb, out RigidbodyInterpolation was))
                return;
            _drivenInterpolation.Remove(rb);
            if (rb != null)
                rb.interpolation = was;
        }

        /// <summary>Host promotion: every driven body goes back to its own settings before vanilla runs it.</summary>
        internal static void ReleaseAllDrivenBodies()
        {
            foreach (var kv in _drivenInterpolation)
            {
                if (kv.Key != null)
                    kv.Key.interpolation = kv.Value;
            }
            _drivenInterpolation.Clear();
        }

        private static readonly HashSet<Rigidbody> _activeDrivenRbsScratch = new HashSet<Rigidbody>(); // process-scoped: scratch for PruneDrivenInterpolation

        private static void PruneDrivenInterpolation()
        {
            _drivenScratch.Clear();
            _activeDrivenRbsScratch.Clear();
            foreach (EntityInterpState st in _states.Values)
            {
                if (st != null && st.CachedRb != null)
                    _activeDrivenRbsScratch.Add(st.CachedRb);
            }
            foreach (var kv in _drivenInterpolation)
            {
                if (kv.Key == null || !_activeDrivenRbsScratch.Contains(kv.Key))
                    _drivenScratch.Add(kv.Key);
            }
            for (int i = 0; i < _drivenScratch.Count; i++)
            {
                Rigidbody rb = _drivenScratch[i];
                if (rb != null && _drivenInterpolation.TryGetValue(rb, out RigidbodyInterpolation was))
                    rb.interpolation = was;
                _drivenInterpolation.Remove(rb);
            }
            _drivenScratch.Clear();
            _activeDrivenRbsScratch.Clear();
        }

        private const float TwinRadiusSq = 600f * 600f;

        /// <summary><paramref name="name"/>: <paramref name="c"/>'s name, read once by the caller.</summary>
        private static bool HasSyncedTwin(Character c, string name, Character[] allChars, int count)
        {
            if (c == null || allChars == null || string.IsNullOrEmpty(name)) return false;
            if (name.Length == CloneSuffixLength && name.EndsWith("(Clone)", System.StringComparison.Ordinal))
                return false;
            Vector3 cPos = c.transform.position;
            for (int i = 0; i < count; i++)
            {
                Character other = allChars[i];
                if (other == null || other == c) continue;
                // A twin is a second body of the same thing at the same place. By name alone a
                // dream pad's residents were "twins" of the world's (its ravens, the grave and
                // church corpses, the bunker's talking door all have namesakes in the overworld),
                // and each client hid them for the whole dream. Place and host id before the name:
                // Unity's name getter allocates per read.
                Vector3 d = other.transform.position - cPos;
                if (d.x * d.x + d.z * d.z > TwinRadiusSq)
                    continue;
                if (!CharacterTracker.TryGetStableId(other, out short sid))
                    continue;
                if (!_hostSyncedIds.Contains(sid) && !_spawnedPhantomIds.Contains(sid))
                    continue;
                if (CharacterTracker.BaseNameEquals(other.name, name))
                    return true;
            }
            return false;
        }

        private const int CloneSuffixLength = 7; // "(Clone)"

        /// <summary>An unresolved host entry of this name nearby: about to claim this body, leave it be.</summary>
        private static bool HasPendingClaim(string name, Vector3 pos)
        {
            for (int i = 0; i < _pendingMatches.Count; i++)
            {
                PendingEntry p = _pendingMatches[i];
                if (!CharacterTracker.BaseNameEquals(p.EntityName, name))
                    continue;
                Vector3 d = p.Position - pos;
                if (d.x * d.x + d.z * d.z <= TwinRadiusSq)
                    return true;
            }
            return false;
        }

    }
}
