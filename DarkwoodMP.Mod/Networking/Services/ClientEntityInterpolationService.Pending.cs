using DWMPHorde.Audio;
using DWMPHorde.Logging;
using DWMPHorde.Sync;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>Budgeted pending host-ID match / timeout resolve (LateUpdate).</summary>
    public static partial class ClientEntityInterpolationService
    {
        private static void TickPendingMatches(float now)
        {
            // 1. Retry pending matches (budgeted). Dense nights used to walk
            // O(pending × tracker) every LateUpdate and FoT-storm on timeout.
            int pendingCount = _pendingMatches.Count;
            if (pendingCount > 0)
            {
                // Cheap cull first (no tracker walk).
                Vector3 listen = LocalAudioService.GetListenPosition();
                for (int i = pendingCount - 1; i >= 0; i--)
                {
                    if (!IsInClientInterest(_pendingMatches[i].Position, listen, false))
                        _pendingMatches.RemoveAt(i);
                }
                pendingCount = _pendingMatches.Count;
            }
            if (pendingCount == 0)
                return;

            // The local world or a location is still loading: the copy may not exist yet. Wait,
            // and give it the full retry once loading is over.
            bool loading = IsLocalWorldLoading();

            int nPendingChars = CharacterTracker.CopyAll(out Character[] pendingChars);
            int tightDone = 0;
            int timeoutDone = 0;
            int scanned = 0;
            int i0 = _pendingScanCursor;
            if (i0 < 0 || i0 >= pendingCount)
                i0 = 0;
            int idx = i0;
            int initial = pendingCount;

            while (scanned < initial && _pendingMatches.Count > 0)
            {
                if (idx >= _pendingMatches.Count)
                    idx = 0;
                PendingEntry p = _pendingMatches[idx];
                scanned++;

                if (_hostSyncedIds.Contains(p.HostId))
                {
                    if (EntitySyncLog.On)
                        EntitySyncLog.Trace("pend:drop",
                            "[ClientPending] drop already-synced " + p.EntityName
                            + "(id=" + p.HostId + ")", 2f);
                    _pendingMatches.RemoveAt(idx);
                    continue;
                }

                if (loading)
                {
                    p.TimeAdded = now;
                    _pendingMatches[idx] = p;
                }

                bool timedOut = !loading && now - p.TimeAdded > PendingMatchTimeout;
                if (timedOut)
                {
                    if (timeoutDone >= PendingTimeoutResolvesPerFrame)
                    {
                        idx++;
                        if (tightDone >= PendingTightRetriesPerFrame)
                            break;
                        continue;
                    }
                    timeoutDone++;
                    ResolvePendingTimeout(p, pendingChars, nPendingChars, now);
                    _pendingMatches.RemoveAt(idx);
                    continue;
                }

                // Pre-timeout match: the save twin (it may have just loaded), else a body at the
                // host position that is not another body's save twin.
                if (tightDone >= PendingTightRetriesPerFrame)
                {
                    idx++;
                    if (timeoutDone >= PendingTimeoutResolvesPerFrame)
                        break;
                    continue;
                }
                tightDone++;

                Character c = FindSaveTwin(p.HostId, p.SaveId, p.EntityName, p.Position);
                string how = "save-id";
                if (c == null)
                {
                    _matchHostId = p.HostId;
                    _matchHostAlive = p.Alive;
                    c = CharacterTracker.FindByPositionAndNameIn(
                        pendingChars, nPendingChars, p.Position, p.EntityName, MatchRadius, _hostSyncedIds,
                        RejectOtherSaveTwin);
                    how = "tight";
                }
                if (c != null)
                {
                    AdoptPending(c, p, now, snapToHost: how == "save-id", how);
                    _pendingMatches.RemoveAt(idx);
                    continue;
                }

                idx++;
            }

            _pendingScanCursor = _pendingMatches.Count == 0
                ? 0
                : (idx % _pendingMatches.Count);
        }

        /// <summary>
        /// The pending wait is over: the save twin, then the old by-name fallbacks (a save body
        /// asleep near the host position, the closest of that name, the one story character of
        /// that name), each skipping other bodies' save twins; else a phantom.
        /// </summary>
        private static void ResolvePendingTimeout(PendingEntry p, Character[] chars, int nChars, float now)
        {
            Character twin = FindSaveTwin(p.HostId, p.SaveId, p.EntityName, p.Position);
            if (twin != null)
            {
                AdoptPending(twin, p, now, snapToHost: true, "save-id");
                return;
            }

            _matchHostId = p.HostId;
            _matchHostAlive = p.Alive;
            Character inactive = FindInactiveCharacter(p.EntityName, p.Position, MatchRadius * 2f);
            if (inactive != null)
            {
                AdoptPending(inactive, p, now, snapToHost: false, "activated");
                return;
            }

            _matchHostId = p.HostId;
            _matchHostAlive = p.Alive;
            Character closest = CharacterTracker.FindClosestByName(
                p.EntityName, p.Position, _hostSyncedIds, RejectOtherSaveTwin);
            if (closest != null)
            {
                float claimDx = closest.transform.position.x - p.Position.x;
                float claimDz = closest.transform.position.z - p.Position.z;
                if (claimDx * claimDx + claimDz * claimDz <= MatchRadius * MatchRadius)
                {
                    AdoptPending(closest, p, now, snapToHost: false, "claimed");
                    return;
                }
            }

            _matchHostId = p.HostId;
            _matchHostAlive = p.Alive;
            Character sole = FindSoleUnmapped(chars, nChars, p.EntityName);
            if (sole != null && SamePresentationWorld(sole.transform.position, p.Position))
            {
                AdoptPending(sole, p, now, snapToHost: true, "adopted sole");
                return;
            }

            Character spawned = SpawnEntityLocally(p.EntityName, p.PrefabPath, p.Position, p.RotY);
            if (spawned == null)
                return;
            // A pack twin the close match missed (frozen local beyond 25m, or a second
            // same-name body the sole rule refused) would stay as a second copy next to
            // this phantom. Put away the nearest unmapped same-name body so one host
            // dog/rabbit shows once here.
            try
            {
                Character dup = null;
                float bestSq = 50f * 50f;
                for (int di = 0; di < nChars; di++)
                {
                    Character cand = chars[di];
                    if (cand == null || cand == spawned)
                        continue;
                    if (CharacterTracker.TryGetStableId(cand, out short dsid) && dsid != 0)
                        continue;
                    string cname = cand.name;
                    if (cname == null || cname.Contains("Player"))
                        continue;
                    if (!CharacterTracker.BaseNameEquals(cname, p.EntityName))
                        continue;
                    _matchHostId = p.HostId;
                    _matchHostAlive = p.Alive;
                    if (RejectOtherSaveTwin(cand))
                        continue;
                    Vector3 cp = cand.transform.position;
                    if (!SamePresentationWorld(cp, p.Position))
                        continue;
                    // Do not steal another pending row's target: a nearby same-name row may
                    // still claim this body by position.
                    bool otherRowClaims = false;
                    for (int qi = 0; qi < _pendingMatches.Count; qi++)
                    {
                        var q = _pendingMatches[qi];
                        if (q.HostId == p.HostId)
                            continue;
                        if (!CharacterTracker.BaseNameEquals(q.EntityName, p.EntityName))
                            continue;
                        float qdx = cp.x - q.Position.x;
                        float qdz = cp.z - q.Position.z;
                        if (qdx * qdx + qdz * qdz <= MatchRadius * MatchRadius)
                        {
                            otherRowClaims = true;
                            break;
                        }
                    }
                    if (otherRowClaims)
                        continue;
                    float dx = cp.x - p.Position.x;
                    float dz = cp.z - p.Position.z;
                    float dsq = dx * dx + dz * dz;
                    if (dsq < bestSq)
                    {
                        bestSq = dsq;
                        dup = cand;
                    }
                }
                if (dup != null && dup.gameObject != null && dup.gameObject.activeSelf && dup.alive)
                {
                    // Deactivation never stops audio: quiet its loop first or a 2D
                    // bed drones on under the phantom.
                    EntityLoopSync.Stop(dup);
                    dup.gameObject.SetActive(false);
                    if (EntitySyncLog.On)
                        EntitySyncLog.Event(() => "[ClientPending] hid duplicate " + p.EntityName + " for phantom id=" + p.HostId);
                }
            }
            catch (System.Exception ex) { ModLog.Swallowed(ex); }
            CharacterTracker.AssignId(spawned, p.HostId);
            ApplyHostLook(spawned, p.HostId);
            _hostSyncedIds.Add(p.HostId);
            _everHostSyncedIds.Add(p.HostId);
            _spawnedPhantomIds.Add(p.HostId);
            EnsureEntityAwake(spawned);
            spawned.transform.position = p.Position;
            LogPending("phantom spawn", p, " clip=" + (p.Clip ?? ""));
            StartDrivingPending(spawned, p, now, p.Position, p.RotY);
        }

        /// <summary>
        /// A local body is the copy of a pending host id. <paramref name="snapToHost"/>: put it at
        /// the host pose now (a save twin can be anywhere its save left it); otherwise it blends
        /// from where it stands.
        /// </summary>
        private static void AdoptPending(Character c, PendingEntry p, float now, bool snapToHost, string how)
        {
            BindHostId(c, p.HostId);
            LogPending(how, p, null);
            if (snapToHost)
            {
                c.transform.position = p.Position;
                c.transform.rotation = Quaternion.Euler(90f, p.RotY, 0f);
                StartDrivingPending(c, p, now, p.Position, p.RotY);
            }
            else
            {
                StartDrivingPending(c, p, now, c.transform.position, EntityStateBroadcastService.ReadYaw2D(c.transform));
            }
        }

        /// <summary>Kept apart so the callers allocate no closure over the row when the log is off.</summary>
        private static void LogPending(string how, PendingEntry p, string tail)
        {
            if (!EntitySyncLog.On && !ModLog.IsEvent(LogCat.Entity))
                return;
            EntitySyncLog.Event("[ClientPending] " + how + " " + p.EntityName + "(id=" + p.HostId
                + " save=" + p.SaveId + ")" + tail);
        }

        private static void StartDrivingPending(Character c, PendingEntry p, float now, Vector3 shownPos, float shownRotY)
        {
            if (!_states.TryGetValue(p.HostId, out var state))
            {
                state = new EntityInterpState { isFirst = true };
                _states[p.HostId] = state;
            }
            state.staleSince = 0f;
            _displayPositions[p.HostId] = shownPos;
            _displayRotations[p.HostId] = shownRotY;
            state.isFirst = false;
            state.previousPosition = shownPos;
            state.previousRotY = shownRotY;
            state.targetPosition = p.Position;
            state.targetRotY = p.RotY;
            state.arrivalTime = now;
            state.hasTarget = true;
            state.alive = p.Alive;
            NightmarePoisonTint.Apply(c, p.PoisonTint);
            ApplyAuthoritativeBody(c, p.HostId, p.Alive, p.Downed, p.HealthPct, p.Clip, p.ClipFrame, state,
                p.HostTime, p.Animating, p.FlareSlowed);
        }

        /// <summary>
        /// The one save body with this name that the host has not tagged yet.
        /// Story characters are unique, so this is that character. Packs of the
        /// same enemy return null and stay on the close-range match.
        /// </summary>
        private static Character FindSoleUnmapped(Character[] chars, int count, string entityName)
        {
            if (chars == null || count <= 0 || string.IsNullOrEmpty(entityName))
                return null;

            Character sole = null;
            for (int i = 0; i < count; i++)
            {
                Character c = chars[i];
                if (c == null) continue;
                // A body the host already tagged (any id) is not unmapped. Checked before the
                // name: Unity's name getter allocates per read, so it is read once, last.
                if (CharacterTracker.TryGetStableId(c, out short sid)
                    && (_hostSyncedIds.Contains(sid) || sid != 0))
                    continue;
                // The local player and remote proxies ("RemotePlayer" contains "Player").
                string cname = c.name;
                if (cname.Contains("Player"))
                    continue;
                if (!CharacterTracker.BaseNameEquals(cname, entityName))
                    continue;
                if (RejectOtherSaveTwin(c))
                    continue;
                if (sole != null)
                    return null;
                sole = c;
            }
            return sole;
        }

        /// <summary>
        /// Dream pad and overworld share NPC names. A sole name match is only
        /// the same character when both positions sit in the same place.
        /// </summary>
        /// <summary>Pilot: the pending host ids and, for each, the local bodies of that name and why they do not match.</summary>
        internal static string DebugPending()
        {
            var sb = new System.Text.StringBuilder();
            Character[] all = WorldQueryHelper.GetCachedSceneComponents<Character>();
            foreach (PendingEntry p in _pendingMatches)
            {
                sb.Append(" | id=").Append(p.HostId).Append(' ').Append(p.EntityName).Append(" save=").Append(p.SaveId)
                    .Append(" prefab=").Append(p.PrefabPath ?? "-").Append(" age=").Append((Time.time - p.TimeAdded).ToString("0.0"));
                foreach (Character c in Resources.FindObjectsOfTypeAll<Character>())
                {
                    if (c == null || !c.gameObject.scene.IsValid() || !CharacterTracker.BaseNameEquals(c.name, p.EntityName))
                        continue;
                    _matchHostId = p.HostId;
                    _matchHostAlive = p.Alive;
                    CharacterTracker.TryGetStableId(c, out short sid);
                    bool inCache = System.Array.IndexOf(all, c) >= 0;
                    sb.Append(" [local d=").Append(Vector3.Distance(c.transform.position, p.Position).ToString("0"))
                        .Append(" active=").Append(c.gameObject.activeInHierarchy).Append(" sid=").Append(sid)
                        .Append(" save=").Append(SaveIdOf(c)).Append(" reject=").Append(RejectOtherSaveTwin(c))
                        .Append(" cached=").Append(inCache).Append(']');
                }
            }
            return sb.Length == 0 ? " none" : sb.ToString();
        }

        private static bool SamePresentationWorld(Vector3 bodyPos, Vector3 hostPos)
        {
            Transform dreamTf = DreamSyncManager.GetDreamLocationTransform();
            if ((DreamSyncManager.IsLocalDreamActive || DreamSession.IsActive) && dreamTf == null)
                return false;
            if (dreamTf == null)
                return true;
            bool bodyInDream = DreamSyncManager.IsInPadSlot(dreamTf, bodyPos);
            bool hostInDream = DreamSyncManager.IsInPadSlot(dreamTf, hostPos);
            return bodyInDream == hostInDream;
        }
    }
}
