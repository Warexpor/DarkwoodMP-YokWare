using System;
using System.Collections.Generic;
using DWMPHorde;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Patches;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>Outside-location enter/exit, settle, and remote-proxy placement.</summary>
    internal sealed partial class LocationEnterExitNetHandlers
    {
        private readonly LanNetworkManager _net;

        /// <summary>Min gap between remote-driven createLocation calls (load pressure).</summary>
        private const float CreateLocationMinIntervalSec = 2.5f;
        private static float _nextCreateLocationAllowedAt;
        private static string _createLocationInFlight;
        /// <summary>Peers whose pad was missing; place proxy once ResolveOutsideLocation succeeds.</summary>
        private readonly HashSet<int> _pendingPlaceOnLocationResolve = new HashSet<int>();
        /// <summary>
        /// Host: a peer went pad to pad into a pad not made yet; the pad it left is checked for
        /// emptiness once it is placed in the new one (the heartbeat after that no longer knows it).
        /// </summary>
        private readonly Dictionary<int, string> _pendingLeave = new Dictionary<int, string>();
        /// <summary>
        /// Soft-reconnect ForceAnnounce while mid ol.loading / loadingGame (playerInOutsideLocation
        /// still false). Retry on settle / Tick flush — do not invent a pad name on the world map.
        /// </summary>
        private string _pendingForceAnnounceReason;
        /// <summary>Remote pads deferred because local OutsideLocations.loading.</summary>
        private readonly HashSet<string> _deferredCreateWhileLocalLoading =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal LocationEnterExitNetHandlers(LanNetworkManager net)
        {
            _net = net ?? throw new System.ArgumentNullException(nameof(net));
        }

        internal void HandleLocationEnter(LocationEnterMessage msg)
        {
            if (string.IsNullOrEmpty(msg.LocationName))
                return;

            int playerId = _net.Role == NetworkRole.Host
                ? _net.CurrentReceivePlayerId
                : (msg.PlayerId > 0 ? msg.PlayerId : _net.CurrentReceivePlayerId);
            if (playerId <= 0 || playerId == _net.LocalPlayerId)
                return;

            // During shared dream, strip vanilla *_done so proxies land on the live pad.
            string locName = msg.LocationName;
            if (Sync.DreamSyncManager.IsDreamActive && Sync.DreamSyncManager.IsDreamPadName(locName))
                locName = Sync.DreamSyncManager.CanonicalDreamLocationName(locName);

            var ol = Singleton<OutsideLocations>.Instance;
            if (ol == null) return;

            // *_done twin: prev may be "foo_done" while msg is "foo" (or vice versa) —
            // raw Equals treated that as first enter → re-place + light re-push thrash.
            bool firstEnterThisLoc = !_net.RemoteOutsideLocation.TryGetValue(playerId, out string prev)
                || !CoopWorldPresencePolicy.LocationNamesMatch(prev, locName);
            _net.RemoteOutsideLocation[playerId] = locName;

            // Heartbeats arrive every few seconds while a peer sits in a pad: only the
            // first enter gets a line, or the log + redact cost repeats for every visit.
            if (firstEnterThisLoc)
                ModRuntime.LegacyInfo($"[LocationSync] player {playerId} entered location: {locName}");

            // Prefer live non-_done location instance when both exist.
            Location loc = ResolveOutsideLocation(ol, locName);
            if (loc != null)
            {
                // The host keeps every pad a player is in running. A client activates only its
                // own pad: activating a pad another peer is in ran it here with nothing to
                // ever leave it again.
                if (_net.Role == NetworkRole.Host && playerId > 0)
                {
                    // The pad's on-enter events are this peer's arrival: credit them to it, so a
                    // personal step (items, recipes, a teleport) lands on it and not the host.
                    GeFireActorContext.Push(playerId);
                    try
                    {
                        bool wasEntered = loc.entered && loc.gameObject.activeInHierarchy;
                        EnsureEntered(loc);
                        // Already running for someone else: the entry's one-shots that never
                        // latched (the first visitor failed a requirement) still get this visitor.
                        if (wasEntered && firstEnterThisLoc)
                            FirePendingEnterOneShots(loc, playerId);
                    }
                    finally
                    {
                        GeFireActorContext.Pop();
                    }
                }
                else if (_net.Role == NetworkRole.Host || IsLocalIn(ol, locName))
                {
                    EnsureEntered(loc);
                }

                // Place the proxy on its first enter here (last PlayerState if it is in this pad,
                // else the pad's playerSpawn), after a deferred resolve, or when it is missing
                // (soft reconnect). Not on the ~1 Hz heartbeat: the place is a hard snap with
                // an Idle pose, so a peer in the same pad hitched once a second.
                // The local settle path re-places everyone after its own load.
                bool dreamLoc = Sync.DreamSyncManager.IsDreamLocationName(locName)
                    || (Sync.DreamSyncManager.IsDreamActive
                        && locName.StartsWith("dream_", StringComparison.OrdinalIgnoreCase));
                bool pendingPlace = _pendingPlaceOnLocationResolve.Remove(playerId);
                bool proxyMissing = !_net.RemoteProxies.TryGetValue(playerId, out var existingProxy)
                    || existingProxy == null;
                bool shouldPlace = firstEnterThisLoc || pendingPlace || proxyMissing;
                if (shouldPlace)
                    PlaceRemoteProxyInOutsideLocation(playerId, loc, preferLastKnown: true);

                // Pad to pad (vanilla transportToLocation(fromWorld: false) sends no exit): the
                // pad it came from may now be empty. After the place, so its proxy is off it.
                if (_net.Role == NetworkRole.Host && !string.IsNullOrEmpty(prev)
                    && !CoopWorldPresencePolicy.LocationNamesMatch(prev, locName))
                    TryLeaveUnoccupiedOutsideLocation(prev);
                if (_net.Role == NetworkRole.Host && _pendingLeave.TryGetValue(playerId, out string left))
                {
                    _pendingLeave.Remove(playerId);
                    if (!CoopWorldPresencePolicy.LocationNamesMatch(left, locName))
                        TryLeaveUnoccupiedOutsideLocation(left);
                }

                // Host never setGrid for a remote-only pad; wake that location's
                // WorldGrid nodes around remotes so bunker Cullables/AI run.
                if (_net.Role == NetworkRole.Host)
                    TryEnterLocationGridNearRemotes(locName);

                // Peer just got location geometry; re-push sticky lamp/gen state that
                // may have been applied (or dropped) while the grid was unloaded.
                // Also on pendingPlace / proxyMissing (soft-reconnect re-place) — not on
                // every localSameLoc heartbeat (that would thrash lights at ~1 Hz).
                // Fresh OutsideLocations.spawnLocation is a virgin prefab — late-join
                // barricade/door/padlock/Locked/fired-GE/interactive/construct/trap/
                // burn/chain/NPC bulk often ran before the pad existed. Replay those
                // snapshots (idempotent) the same way lights already do.
                if (_net.Role == NetworkRole.Host && playerId != _net.LocalPlayerId
                    && (firstEnterThisLoc || pendingPlace || proxyMissing))
                {
                    _net.ResyncWorldLightsForPeer(playerId);
                    if (!dreamLoc)
                        _net.ResyncOutsideLocationPadForPeer(playerId, loc);
                }
            }
            else
            {
                if (_net.Role == NetworkRole.Host && !string.IsNullOrEmpty(prev)
                    && !CoopWorldPresencePolicy.LocationNamesMatch(prev, locName))
                    _pendingLeave[playerId] = prev;
                // Dreams: LoadDreamSceneCoroutine owns the pad. createLocation here races
                // a second bunker (duplicated ambience and lights, wrong slot Y); only wait.
                bool dreamName = locName.StartsWith("dream_", StringComparison.OrdinalIgnoreCase)
                    || Sync.DreamSyncManager.IsDreamLocationName(locName);
                // An ordinary location entered by a player who already left the dream is created
                // as usual; only this machine's own dream entry holds it back.
                if (dreamName
                    || Core.EnteringDream
                    || (Dreams.Instance != null && Dreams.Instance.dreamPrepared && !Dreams.Instance.dreaming))
                {
                    if (firstEnterThisLoc)
                        _net.RemoteOutsideLocation.Remove(playerId);
                    _pendingPlaceOnLocationResolve.Remove(playerId);
                    ModRuntime.LegacyInfo(
                        $"[LocationSync] dream pad not ready yet, skip createLocation: {locName}");
                    return;
                }

                // Prefer grid wake for remote sim / split-map (CoopWorldPresencePolicy)
                // without stacking vanilla createLocation load+transport pressure when
                // N remotes enter different villages.
                if (_net.Role == NetworkRole.Host)
                    TryEnterLocationGridNearRemotes(locName);

                // Remember to place once the pad exists. Keep RemoteOutsideLocation so
                // CoopWorldPresencePolicy still sees the remote during defer (do not
                // Remove membership on rate-limit / loadingGame / client skip).
                if (firstEnterThisLoc)
                    _pendingPlaceOnLocationResolve.Add(playerId);

                // Clients must not createLocation for a remote peer — that is load+transport
                // of the LOCAL player. Host/local pad entry uses LocationTransport / doors.
                if (_net.Role != NetworkRole.Host)
                {
                    ModRuntime.LegacyInfo(
                        $"[LocationSync] client skip createLocation for remote pad: {locName}");
                    return;
                }

                if (Core.loadingGame)
                {
                    _deferredCreateWhileLocalLoading.Add(locName);
                    ModRuntime.LegacyInfo(
                        $"[LocationSync] skip createLocation (loadingGame): {locName}");
                    return;
                }

                // Soft-reconnect / mid-transfer sticky LocationEnter: OutsideLocations.loading
                // means local is already in prepare/transport. Stacking createLocation here
                // races a second spawn (unloadTextures + grid) during the loading screen.
                if (ol.loading)
                {
                    _deferredCreateWhileLocalLoading.Add(locName);
                    ModRuntime.LegacyInfo(
                        $"[LocationSync] defer createLocation (OutsideLocations.loading): {locName}");
                    return;
                }

                // Host already inside this pad (or about to settle): allow create.
                // Otherwise rate-limit so concurrent remote-only enters prefer grid wake.
                // Note: vanilla createLocation uses transportAfterSpawn:false — it does not
                // yank the host; pressure is load/grid only.
                bool localNeedsPad = ol.playerInOutsideLocation
                    && CoopWorldPresencePolicy.LocationNamesMatch(
                        ol.currentLocationName ?? "", locName);
                if (!localNeedsPad && !TryBeginRemoteLocationCreate(locName))
                {
                    ModRuntime.LegacyInfo(
                        $"[LocationSync] defer createLocation (rate-limit/grid prefer): {locName}");
                    return;
                }

                string createName = locName;
                ModRuntime.LegacyInfo($"[LocationSync] location not spawned, creating: {createName}");
                if (localNeedsPad)
                    NoteRemoteLocationCreate(createName);
                RemotePadSpawn.Spawn(ol, createName);
            }
        }


        /// <summary>
        /// Activate a pad a peer is in, once. Vanilla <c>Location.enter(force)</c> re-runs the
        /// whole activation every call: every creature in it is sent back to its waypoint
        /// (<c>returnToCurrentWaypoint</c>), its on-enter location events fire again and an
        /// activation already in progress is cut off. The ~1 Hz LocationEnter heartbeat called it
        /// every second, so on the host the AI around a client inside a bunker kept resetting.
        /// </summary>
        private static bool IsLocalIn(OutsideLocations ol, string locName)
        {
            if (ol == null || !ol.playerInOutsideLocation)
                return false;
            string local = Sync.DreamSyncManager.CanonicalDreamLocationName(ol.currentLocationName ?? "");
            return CoopWorldPresencePolicy.LocationNamesMatch(local, locName);
        }

        internal static void FirePendingEnterOneShots(Location loc, int playerId)
        {
            if (Core.loadingGame || loc.events == null)
                return;
            for (int i = 0; i < loc.events.Count; i++)
            {
                EventTriggers et = loc.events[i];
                if (et == null || et.eventTriggers == null)
                    continue;
                if (!et.gameObject.activeInHierarchy && !et.canFireIfInactive)
                    continue;
                bool checkedRequirements = false;
                for (int j = 0; j < et.eventTriggers.Count; j++)
                {
                    EventTrigger t = et.eventTriggers[j];
                    bool pending = t != null && !t.disabled && !t.multipleFire
                        && t.type == EventTrigger.Type.onEnterLocation
                        && (!t.fired
                            // A move or a hint that has not carried / shown to this player yet.
                            || (PerPlayerTransportOneShots.Qualifies(t.gameEvents)
                                && !PerPlayerTransportOneShots.Served(t.gameEvents.GetInstanceID(), playerId)));
                    if (!pending)
                        continue;
                    if (!checkedRequirements)
                    {
                        if (!(bool)EventTriggersRequirementsMet.Invoke(et, null))
                            break;
                        checkedRequirements = true;
                    }
                    // Only that trigger: firing the whole set re-ran its repeatable entry effects.
                    Singleton<Controller>.Instance.StartCoroutine(t.fire(EventTrigger.Type.onEnterLocation, "", et));
                }
            }
        }

        private static readonly System.Reflection.MethodInfo EventTriggersRequirementsMet =
            HarmonyLib.AccessTools.Method(typeof(EventTriggers), "requirementsMet");

        internal static void EnsureEntered(Location loc)
        {
            if (loc == null)
                return;
            if (loc.entered && loc.gameObject.activeInHierarchy)
                return;
            loc.enter(force: true);
        }

        private static bool TryBeginRemoteLocationCreate(string locName)
        {
            float now = Time.unscaledTime;
            if (!string.IsNullOrEmpty(_createLocationInFlight)
                && string.Equals(_createLocationInFlight, locName, StringComparison.OrdinalIgnoreCase)
                && now < _nextCreateLocationAllowedAt)
            {
                // Same pad already requested; wait for key / retry.
                return false;
            }
            if (now < _nextCreateLocationAllowedAt)
                return false;
            NoteRemoteLocationCreate(locName);
            return true;
        }

        private static void NoteRemoteLocationCreate(string locName)
        {
            _createLocationInFlight = locName;
            _nextCreateLocationAllowedAt = Time.unscaledTime + CreateLocationMinIntervalSec;
        }

        /// <summary>
        /// Pick live location by key; if dict value is a *_done GO during dream, prefer Dreams.dreamLocation.
        /// </summary>
        internal static Location ResolveOutsideLocation(OutsideLocations ol, string locName)
        {
            if (ol == null || string.IsNullOrEmpty(locName)) return null;

            if (Sync.DreamSyncManager.IsDreamActive)
            {
                var dreamLoc = Dreams.Instance != null ? Dreams.Instance.dreamLocation : null;
                if (dreamLoc != null && dreamLoc.gameObject != null)
                {
                    string dreamCanon = Sync.DreamSyncManager.CanonicalDreamLocationName(
                        dreamLoc.gameObject.name);
                    if (string.Equals(dreamCanon, locName, StringComparison.OrdinalIgnoreCase))
                        return dreamLoc;
                }

                // A dream's pad is only ever the live one: no fall through to spawnedLocations
                // or a global name lookup (a finished "_done" twin could be picked).
                if (Sync.DreamSyncManager.IsDreamPadName(locName))
                    return null;
                // An ordinary location: a player who already left the dream is in it.
            }

            if (ol.spawnedLocations != null && ol.spawnedLocations.ContainsKey(locName))
            {
                var loc = ol.spawnedLocations[locName];
                if (loc != null
                    && Sync.DreamSyncManager.IsDreamActive
                    && loc.gameObject != null
                    && loc.gameObject.name.EndsWith("_done", StringComparison.OrdinalIgnoreCase))
                {
                    // Live key maps to a renamed done instance; try a non-done object by name.
                    var live = GameObject.Find(locName);
                    if (live != null)
                    {
                        var liveLoc = live.GetComponent<Location>();
                        if (liveLoc != null) return liveLoc;
                    }
                }
                return loc;
            }

            // Dict may still key under *_done while peers send canonical name.
            string doneKey = locName + "_done";
            if (ol.spawnedLocations != null && ol.spawnedLocations.ContainsKey(doneKey)
                && !Sync.DreamSyncManager.IsDreamActive)
                return ol.spawnedLocations[doneKey];

            return null;
        }

        private void ResyncRemoteProxiesForOutsideLocation(string locationName)
        {
            var ol = Singleton<OutsideLocations>.Instance;
            if (ol == null) return;
            // Prefer ResolveOutsideLocation (canonical / *_done / dream-safe) over
            // ContainsKey-only — dict may key under a twin name while peers send canonical.
            Location loc = ResolveOutsideLocation(ol, locationName);
            if (loc == null) return;
            EnsureEntered(loc);

            // Peers known to be in this location (name-match strips *_done)
            foreach (var kvp in new List<KeyValuePair<int, string>>(_net.RemoteOutsideLocation))
            {
                if (!CoopWorldPresencePolicy.LocationNamesMatch(kvp.Value, locationName))
                    continue;
                PlaceRemoteProxyInOutsideLocation(kvp.Key, loc, preferLastKnown: true);
            }

            // Also any live peer with a recent position near the location (dict miss after race)
            if (loc.playerSpawn != null)
            {
                Vector3 spawn = loc.playerSpawn.transform.position;
                foreach (int peerId in _net.EnumeratePeerIds())
                {
                    if (peerId == _net.LocalPlayerId) continue;
                    if (_net.RemoteOutsideLocation.ContainsKey(peerId)) continue;
                    if (!PlayerPositionManager.TryGetRemote(peerId, out Vector3 pos, out _))
                        continue;
                    if ((pos - spawn).sqrMagnitude > 2500f * 2500f) continue;
                    _net.RemoteOutsideLocation[peerId] = locationName;
                    PlaceRemoteProxyInOutsideLocation(peerId, loc, preferLastKnown: true);
                }
            }
        }

        /// <summary>
        /// Soft-reconnect tears remote proxies but must not keep sticky membership —
        /// otherwise host SyncExistingLocationsTo LocationEnter sees firstEnter=false and
        /// skips PlaceRemoteProxyInOutsideLocation (proxy stays gone until a real exit/enter).
        /// </summary>
        internal void ClearMembershipForSoftReconnect()
        {
            int n = _net.RemoteOutsideLocation.Count;
            _net.RemoteOutsideLocation.Clear();
            _pendingPlaceOnLocationResolve.Clear();
            _pendingLeave.Clear();
            // Drop stale sticky from prior session; Handshake OK ForceAnnounce re-queues if needed.
            _pendingForceAnnounceReason = null;
            _deferredCreateWhileLocalLoading.Clear();
            if (n > 0)
                ModRuntime.LegacyInfo(
                    $"[LocationSync] soft reconnect cleared RemoteOutsideLocation x{n} (proxies destroyed — await LocationEnter re-place)");
        }

        /// <summary>
        /// Network stop: drop pending place/deferred-create/announce state and the createLocation
        /// throttle. These survived StopNetwork (the handlers live as long as the runtime object), so a
        /// peer id or pad name queued in one session was acted on in the next — placing a proxy for a
        /// different player or creating a pad nobody is in.
        /// Register <see cref="Reset"/> with NetworkResetRegistry in ModRuntime.
        /// </summary>
        public static void Reset()
        {
            _nextCreateLocationAllowedAt = 0f;
            _createLocationInFlight = null;
            ModRuntime.Network?.LocationEnterExitHandlers?.ResetForNetworkStop();
        }

        internal void ResetForNetworkStop()
        {
            _pendingPlaceOnLocationResolve.Clear();
            _pendingLeave.Clear();
            _pendingForceAnnounceReason = null;
            _deferredCreateWhileLocalLoading.Clear();
        }

        public bool IsAnyRemoteInOutsideLocation(string locationName)
        {
            if (string.IsNullOrEmpty(locationName)) return false;
            foreach (var kvp in _net.RemoteOutsideLocation)
            {
                if (CoopWorldPresencePolicy.LocationNamesMatch(kvp.Value, locationName))
                    return true;
            }
            return false;
        }

        private void TryLeaveUnoccupiedOutsideLocation(string locName)
        {
            if (_net.Role != NetworkRole.Host || string.IsNullOrEmpty(locName))
                return;
            // A dream's pad is torn down by the dream's end, never as an emptied location.
            if (Sync.DreamSyncManager.IsDreamPadName(locName))
                return;
            if (IsAnyRemoteInOutsideLocation(locName))
                return;

            var ol = Singleton<OutsideLocations>.Instance;
            if (ol == null) return;
            if (ol.playerInOutsideLocation
                && CoopWorldPresencePolicy.LocationNamesMatch(ol.currentLocationName ?? "", locName))
                return;

            Location loc = ResolveOutsideLocation(ol, locName);
            if (loc != null && loc.entered)
            {
                DialogHostApplyGuard.RunHostWorldFanout(() => loc.leave());
                ModRuntime.LegacyInfo(
                    $"[LocationSync] last remote left '{locName}' — host left location");
            }
        }
    }
}
