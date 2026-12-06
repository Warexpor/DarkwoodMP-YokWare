using System.Collections.Generic;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using DWMPHorde.Patches;
using DWMPHorde.Players;
using DWMPHorde.Spectator;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde
{
    /// <summary>
    /// Tracks death state for night-death coordination between host and clients.
    /// Handles: remote death tracking, morning advance when all players dead,
    /// morning release of night-dead peers when someone survives to dawn, and the
    /// coordinated party-wipe outcome on permadeath difficulties.
    /// </summary>
    public static partial class DeathStateTracker
    {
        /// <summary>
        /// Remote peer ids that count toward "everyone is dead" this night. Captured at the
        /// first death and raised by mid-night joins; a leaver is removed by id, so a peer
        /// that joined after the snapshot can never be subtracted twice.
        /// </summary>
        private static readonly HashSet<int> _nightParticipantIds = new HashSet<int>();
        private static bool _nightParticipantsCaptured;

        public static int TotalRemoteCount
        {
            get
            {
                if (_nightParticipantsCaptured)
                    return _nightParticipantIds.Count;
                var net = ModRuntime.Network;
                return net != null ? net.RemotePlayerCount : 0;
            }
        }

        public static bool LocalNightDeath { get; private set; }

        public static bool AllRemoteDead
        {
            get
            {
                int total = TotalRemoteCount;
                if (total <= 0)
                    return true;
                return RemoteNightDeathCount >= total;
            }
        }

        public static int RemoteNightDeathCount { get; private set; }

        private static readonly Dictionary<int, Vector3> _remoteDeathPositions = new Dictionary<int, Vector3>();

        /// <summary>
        /// Host: this night's dead peers by their lasting identity (Steam id or LAN install key),
        /// with where they fell. A peer that left and comes back the same night gets a new player
        /// id; by this it is down again instead of up and fighting.
        /// </summary>
        private static readonly Dictionary<string, KeyValuePair<Vector3, bool>> _nightDeadByIdentity =
            new Dictionary<string, KeyValuePair<Vector3, bool>>();

        public static bool AllDeadAtNight => LocalNightDeath && AllRemoteDead;

        public static Vector3 LocalDeathPosition { get; private set; }

        /// <summary>
        /// The local player went down inside the night window (not a one-life death by day, which
        /// is also held until morning). Only these deaths leave a body (<see cref="Players.PlayerCorpses"/>).
        /// </summary>
        public static bool LocalDiedInNightWindow { get; private set; }

        /// <summary>Remote peers whose night death fell inside the night window (see <see cref="LocalDiedInNightWindow"/>).</summary>
        private static readonly HashSet<int> _remoteDiedInNightWindow = new HashSet<int>();

        internal static bool RemoteDiedInNightWindow(int playerId) => _remoteDiedInNightWindow.Contains(playerId);

        internal static bool TryGetRemoteDeathPosition(int playerId, out Vector3 pos)
            => _remoteDeathPositions.TryGetValue(playerId, out pos);

        internal static IEnumerable<int> RemoteNightDeadIds => _remoteDeathPositions.Keys;

        public static bool LocalBagSynced { get; set; }

        public static bool PreventSpectator { get; set; }

        /// <summary>
        /// Controller.day when the local peer last died at night; -1 when none. Survives
        /// <see cref="Reset"/> (morning release resets before startAfterNight runs) and
        /// is only consumed by <see cref="ConsumeMorningRewardSkip"/>.
        /// </summary>
        private static int _localNightDeathDay = -1;

        /// <summary>
        /// Controller.day of the night this peer last went down in; -1 when none (host: until
        /// that morning's startAfterNight consumes it).
        /// </summary>
        public static int LocalNightDeathDay => _localNightDeathDay;

        private static bool _localPermadeathEligible;
        private static bool _localDeathEndsRunInVanilla;
        private static readonly HashSet<int> _remotePermadeathEligible = new HashSet<int>();

        /// <summary>Remote peers that were night-dead at the morning edge (host; no reward for them).</summary>
        private static readonly HashSet<int> _morningDeadIds = new HashSet<int>();
        private static int _morningDeadDay = -1;

        /// <summary>Host declared a permadeath party wipe; no morning until the outcome runs.</summary>
        public static bool PartyWipeDeclared { get; private set; }

        /// <summary>
        /// The party-wipe outcome ended (or died with its scene) without the normal reset: the
        /// declaration must not keep blocking saves, skipDay and the morning release.
        /// </summary>
        internal static void ClearPartyWipeDeclared() => PartyWipeDeclared = false;

        /// <summary>True while host is mid TryResolveNightMorning to avoid re-entry.</summary>
        private static bool _resolvingMorning;

        /// <summary>True from OnLocalNightDeath until Player.onDeath finishes its bag step and 1-frame DeathBagSpawn send.</summary>
        private static bool _localDeathBagPending;
        private static float _localDeathBagPendingUntil;
        private static int _localDeathBagReadyFrame;

        /// <summary>Host: remote playerId -> unscaledTime deadline waiting for that peer's night death bag to arrive.</summary>
        private static readonly Dictionary<int, float> _remoteDeathBagPendingUntil = new Dictionary<int, float>();
        private static bool _morningResolveScheduled;

        /// <summary>
        /// Host: the all-dead resolve set <c>Player.skippedDay</c>. The Postfix on
        /// <c>Controller.startDay</c> clears it once the day edge has read it, because
        /// <c>startDay</c> can run a frame after <c>skipDay</c>.
        /// </summary>
        private static bool _clearSkippedDayAfterStartDay;

        /// <summary>
        /// Host: when <see cref="TryResolveNightMorning"/> ran while the host's own
        /// <c>Player.onDeath</c> coroutine was mid-wait before its trailing <c>Save()</c>,
        /// hold that single trailing save until this unscaled deadline so the morning writes once.
        /// </summary>
        private static float _suppressTrailingOnDeathSaveUntil; // reset-in: ResetSession

        private const float LocalDeathBagWaitSeconds = 5.5f;
        private const float RemoteDeathBagWaitSeconds = 5.5f;
        private const float RemoteNoBagFadeWaitSeconds = 3.8f;
        private const float TrailingOnDeathSaveSuppressSeconds = 1.5f;

        /// <summary>
        /// Freeze (or raise) the remote-player set used for AllRemoteDead.
        /// First death captures the remote ids; a mid-night join adds its id so
        /// AllDeadAtNight still requires the new peer to die (or disconnect).
        /// </summary>
        public static void SnapshotNightParticipants()
        {
            var net = ModRuntime.Network;
            int before = _nightParticipantIds.Count;
            bool first = !_nightParticipantsCaptured;
            if (net != null)
            {
                foreach (RemotePlayerProxy proxy in net.GetAllProxies())
                {
                    if (proxy != null && proxy.PlayerId > 0 && proxy.PlayerId != net.LocalPlayerId)
                        _nightParticipantIds.Add(proxy.PlayerId);
                }
                foreach (int id in net.GetHandshakedPeerIds())
                {
                    if (id > 0 && id != net.LocalPlayerId)
                        _nightParticipantIds.Add(id);
                }
            }
            _nightParticipantsCaptured = true;

            if (first)
                ModLog.Event(LogCat.Death, $"Night participants snapshot: {_nightParticipantIds.Count} remotes");
            else if (_nightParticipantIds.Count > before)
                ModLog.Event(LogCat.Death,
                    $"Night participants raised {before} → {_nightParticipantIds.Count} (mid-night join)");
        }

        /// <summary>
        /// Local flags and position only. Spectator exits use this: leaving spectate says
        /// nothing about the other peers' deaths, so their bookkeeping must stay.
        /// <see cref="PreventSpectator"/> is cleared here too; a spectator exit sets it
        /// again after calling this.
        /// </summary>
        public static void ResetLocal()
        {
            LocalNightDeath = false;
            LocalDeathPosition = Vector3.zero;
            LocalDiedInNightWindow = false;
            LocalBagSynced = false;
            PreventSpectator = false;
            _localPermadeathEligible = false;
            _localDeathEndsRunInVanilla = false;
            _localDeathBagPending = false;
            _localDeathBagPendingUntil = 0f;
            _localDeathBagReadyFrame = 0;
            HostMorningReleaseTransport = false;
        }

        /// <summary>
        /// A night is over for everyone (all-dead morning, release, party-wipe outcome):
        /// <see cref="ResetLocal"/> plus every remote peer's death bookkeeping.
        /// </summary>
        public static void Reset()
        {
            ResetLocal();
            RemoteNightDeathCount = 0;
            _remoteDeathPositions.Clear();
            _remoteDiedInNightWindow.Clear();
            _remotePermadeathEligible.Clear();
            PartyWipeDeclared = false;
            _nightDeadByIdentity.Clear();
            _nightDeathCharacterByIdentity.Clear();
            _nightParticipantIds.Clear();
            _nightParticipantsCaptured = false;
            _resolvingMorning = false;
            _remoteDeathBagPendingUntil.Clear();
            _morningResolveScheduled = false;
            _clearSkippedDayAfterStartDay = false;
        }

        /// <summary>
        /// Host: consume the one-shot request to clear <c>Player.skippedDay</c> after the
        /// all-dead resolve set it. Called from the <c>Controller.startDay</c> Postfix.
        /// </summary>
        internal static bool ConsumeSkippedDayClear()
        {
            bool clear = _clearSkippedDayAfterStartDay;
            _clearSkippedDayAfterStartDay = false;
            return clear;
        }

        internal static bool IsSuppressingTrailingAllDeadSave()
            => _suppressTrailingOnDeathSaveUntil > 0f && Time.unscaledTime < _suppressTrailingOnDeathSaveUntil;

        /// <summary>
        /// Session / world boundary (network stop, chapter or save reload, start over):
        /// <see cref="Reset"/> plus the marks that deliberately survive it within one
        /// night, so a stale death from the old world cannot skip the next world's
        /// morning reward or hide a peer from its fan-out.
        /// </summary>
        public static void ResetSession()
        {
            Reset();
            _localNightDeathDay = -1;
            _hostMorningEdgeDay = -1;
            _lastHostClockTime = -1;
            _armDeathSaveSuppress = false;
            _suppressTrailingOnDeathSaveUntil = 0f;
            ClearMorningDeadMarks();
        }

        /// <summary>
        /// Vanilla <c>Player.onDeath</c> night gate: hard night, and either night or the
        /// 50 minutes before it. Host and client patches must agree with the body that
        /// decides whether <c>skipDay</c> runs.
        /// </summary>
        public static bool IsNightDeathWindow()
        {
            Controller ctrl = Singleton<Controller>.Instance;
            return ctrl != null && ctrl.isHardNight
                && (!Core.isDay() || (float)ctrl.CurrentTime > ctrl.nightTime - 50f);
        }

        /// <summary>
        /// This death keeps the player down until the next morning (spectating the living):
        /// a night death, or a one-life death (nightmare, or hard on the last life) at any hour
        /// in co-op. Vanilla ends a one-life run on the spot, day or night; in co-op the run
        /// ends only when the whole party is down (party wipe), so until then the player sits
        /// out like a night death instead of getting up again at home.
        /// </summary>
        public static bool IsDownUntilMorning(bool permadeathEligible, bool sharedDeath)
            => IsNightDeathWindow() || (sharedDeath && permadeathEligible);

        /// <param name="vanillaEndsRun">
        /// Vanilla's own permadeath outcome runs for this death (host with no ready peer, so
        /// the shared-death rewrite did not apply). The run is already ending locally, so
        /// this death must not also resolve a morning or declare a party wipe.
        /// </param>
        public static void OnLocalNightDeath(Vector3 pos, bool permadeathEligible = false,
            bool vanillaEndsRun = false)
        {
            SnapshotNightParticipants();
            LocalNightDeath = true;
            PreventSpectator = false;
            _localPermadeathEligible = permadeathEligible;
            _localDeathEndsRunInVanilla = vanillaEndsRun;
            Controller ctrl = Singleton<Controller>.Instance;
            _localNightDeathDay = ctrl != null ? ctrl.day : -1;
            LocalDeathPosition = pos;
            LocalDiedInNightWindow = IsNightDeathWindow();
            LocalBagSynced = false;
            _localDeathBagPending = LocalDiedInNightWindow;
            _localDeathBagPendingUntil = LocalDiedInNightWindow ? Time.unscaledTime + LocalDeathBagWaitSeconds : 0f;
            _localDeathBagReadyFrame = 0;
            _armDeathSaveSuppress = true;
            ModLog.Event(LogCat.Death, $"Local night death at {pos}");
        }

        /// <summary>
        /// Called by <see cref="NightBodyAlwaysDropsPatch"/> right after the bag step of
        /// <c>Player.onDeath</c> finishes. Keeps the pending latch for one extra frame so
        /// <c>DeathBagDropSyncPatch.SendNextFrame</c> broadcasts <c>DeathBagSpawn</c> before
        /// an all-dead morning resolve or save runs.
        /// </summary>
        internal static void OnLocalNightDeathBagStepDone()
        {
            if (!_localDeathBagPending)
                return;
            _localDeathBagPending = false;
            _localDeathBagPendingUntil = 0f;
            _localDeathBagReadyFrame = Time.frameCount + 1;
        }

        /// <summary>Host: a remote night-dead peer's death bag has arrived and been spawned locally.</summary>
        internal static void OnRemoteDeathBagArrived(int playerId)
        {
            if (playerId <= 0 || !_remoteDeathBagPendingUntil.Remove(playerId))
                return;
            if (AllDeadAtNight && !HasPendingDeathBags())
                TryResolveNightMorning("remote DeathBagSpawn");
        }

        /// <summary>
        /// True while the host or any night-dead peer is still inside <c>Player.onDeath</c>'s
        /// pre-bag delay (or its 1-frame <c>DeathBagSpawn</c> broadcast), so an all-dead morning
        /// resolve and save must wait.
        /// </summary>
        internal static bool HasPendingDeathBags()
        {
            float now = Time.unscaledTime;
            bool localPending = (_localDeathBagPending && now < _localDeathBagPendingUntil)
                || (_localDeathBagReadyFrame > 0 && Time.frameCount < _localDeathBagReadyFrame);
            bool remotePending = false;
            if (_remoteDeathBagPendingUntil.Count > 0)
            {
                foreach (float deadline in _remoteDeathBagPendingUntil.Values)
                {
                    if (now < deadline)
                    {
                        remotePending = true;
                        break;
                    }
                }
            }
            return NightDeathPolicy.ShouldDeferMorningResolveForBags(localPending, remotePending);
        }

        /// <summary>
        /// Host startAfterNight: true when this morning follows the host's own night
        /// death (vanilla passes withReward = !isAfterDeath, so no survival reward).
        /// One-shot per night; a stale mark from a missed morning is dropped.
        /// </summary>
        public static bool ConsumeMorningRewardSkip(int day)
        {
            if (_localNightDeathDay < 0) return false;
            bool skip = day == _localNightDeathDay + 1;
            if (day > _localNightDeathDay)
                _localNightDeathDay = -1;
            return skip;
        }

        /// <summary>Host: was this remote night-dead when the morning edge released everyone?</summary>
        public static bool WasNightDeadAtMorning(int playerId, int day)
            => _morningDeadDay == day && _morningDeadIds.Contains(playerId);

        public static void ClearMorningDeadMarks()
        {
            _morningDeadIds.Clear();
            _morningDeadDay = -1;
            RemoteRespawnSpawns.Clear();
        }

        public static void OnRemoteNightDeath(int playerId, Vector3 pos, bool permadeathEligible = false,
            bool hasDropBag = false, bool isReplay = false)
        {
            SnapshotNightParticipants();
            // The dead peer always counts, even before its proxy / handshake is visible here.
            if (playerId > 0)
                _nightParticipantIds.Add(playerId);
            if (_remoteDeathPositions.ContainsKey(playerId))
                return;
            _remoteDeathPositions[playerId] = pos;
            bool inNightWindow = IsNightDeathWindow();
            if (inNightWindow)
                _remoteDiedInNightWindow.Add(playerId);
            var net = ModRuntime.Network;
            if (!isReplay && inNightWindow && playerId > 0 && net != null && net.Role == NetworkRole.Host)
                _remoteDeathBagPendingUntil[playerId] = Time.unscaledTime
                    + (hasDropBag ? RemoteDeathBagWaitSeconds : RemoteNoBagFadeWaitSeconds);
            if (permadeathEligible)
                _remotePermadeathEligible.Add(playerId);
            string identity = IdentityOf(ModRuntime.Network, playerId);
            if (identity != null)
                _nightDeadByIdentity[identity] = new KeyValuePair<Vector3, bool>(pos, permadeathEligible);
            RemoteNightDeathCount = _remoteDeathPositions.Count;
            _armDeathSaveSuppress = true;
            ModLog.Event(LogCat.Death, $"Remote night death for player {playerId} (count={RemoteNightDeathCount}/{TotalRemoteCount})");
        }

        /// <summary>
        /// This remote is down: night-dead, or dead in the running dream (spectating until it
        /// ends). Nothing may target, hit or see it. Only the night death was checked: a dream's
        /// chompers kept biting a dead dreamer's stand-in, and the dead player's game took every bite.
        /// </summary>
        public static bool IsRemoteDown(int playerId)
            => IsRemoteNightDead(playerId) || Sync.FinalDreamsceneManager.IsRemoteDeadInDream(playerId);

        /// <summary>The local player is down (night death or dead in the dream).</summary>
        public static bool LocalDown => LocalNightDeath || Sync.FinalDreamsceneManager.IsLocalDead;

        /// <summary>True while this remote is still night-dead (until morning Reset).</summary>
        public static bool IsRemoteNightDead(int playerId)
        {
            return playerId > 0 && _remoteDeathPositions.ContainsKey(playerId);
        }

        private static bool _armDeathSaveSuppress;

        public static void OnLocalDayDeath()
        {
            LocalNightDeath = false;
            PreventSpectator = false;
            _armDeathSaveSuppress = true;
            ModLog.Event(LogCat.Death, "Local day death (normal respawn)");
        }

        public static void OnRemoteDayDeath(int playerId)
        {
            _armDeathSaveSuppress = true;
            _remoteDiedInNightWindow.Remove(playerId);
            _remoteDeathBagPendingUntil.Remove(playerId);
            RemoteRespawnSpawns.Remove(playerId);
            if (_remoteDeathPositions.Remove(playerId))
            {
                _remotePermadeathEligible.Remove(playerId);
                RemoteNightDeathCount = _remoteDeathPositions.Count;
                ModLog.Event(LogCat.Death, $"Remote day death for player {playerId} (count={RemoteNightDeathCount}/{TotalRemoteCount})");
            }
        }

        /// <summary>True once after a day death; SaveSyncPatch arms suppression after the first fan-out.</summary>
        public static bool ConsumeDeathSaveSuppressArm()
        {
            if (!_armDeathSaveSuppress) return false;
            _armDeathSaveSuppress = false;
            return true;
        }

        /// <summary>
        /// A remote peer left the session (host: transport drop; client: dropped from the
        /// gossiped roster). Forgets its night-death mark and its place in the night's
        /// participant set. Safe on every role; does not resolve anything.
        /// </summary>
        /// <returns>True when the leaver was night-dead.</returns>
        public static bool OnRemotePeerGone(int playerId)
        {
            if (playerId <= 0) return false;

            _remoteDiedInNightWindow.Remove(playerId);
            _remoteDeathBagPendingUntil.Remove(playerId);
            RemoteRespawnSpawns.Remove(playerId);
            bool wasNightDead = _remoteDeathPositions.Remove(playerId);
            // _nightDeadByIdentity keeps it: the same player rejoining this night is still down.
            _remotePermadeathEligible.Remove(playerId);
            _morningDeadIds.Remove(playerId);
            RemoteNightDeathCount = _remoteDeathPositions.Count;
            if (_nightParticipantsCaptured)
                _nightParticipantIds.Remove(playerId);
            return wasNightDead;
        }

        /// <returns>True when disconnect bookkeeping satisfies morning-resolve policy.</returns>
        public static bool OnRemoteDisconnected(int playerId)
        {
            if (playerId <= 0) return false;

            bool leaverWasNightDead = OnRemotePeerGone(playerId);

            ModLog.Event(LogCat.Death,
                $"Remote player {playerId} disconnected — night deaths " +
                $"(wasDead={leaverWasNightDead}, dead={RemoteNightDeathCount}/{TotalRemoteCount})");

            return NightDeathPolicy.ShouldResolveMorningOnDisconnect(
                LocalNightDeath,
                leaverWasNightDead,
                TotalRemoteCount,
                RemoteNightDeathCount);
        }

        /// <summary>
        /// Host morning edge: everybody is down and every death was permadeath-eligible
        /// (nightmare, or hard with lives spent — including a day one-life death, which
        /// spectates until morning instead of respawning). Release would just continue a
        /// run that vanilla had already ended, so the wipe runs instead.
        /// </summary>
        internal static bool ShouldWipeInsteadOfMorningRelease()
        {
            var net = ModRuntime.Network;
            if (net == null || !net.IsConnected || net.Role != NetworkRole.Host)
                return false;
            if (_resolvingMorning || PartyWipeDeclared || _localDeathEndsRunInVanilla)
                return false;
            if (!LocalNightDeath || !_localPermadeathEligible)
                return false;
            return PermadeathPolicy.MorningWipeApplies(
                localDownEligible: true,
                remoteDead: RemoteNightDeathCount,
                remoteEligibleDead: CountRemoteEligibleDeaths(),
                totalRemotes: TotalRemoteCount);
        }

        /// <summary>
        /// Host-only: if everyone relevant is dead at night, advance morning once.
        /// Used by death handlers and disconnect cleanup.
        /// </summary>
        public static bool TryResolveNightMorning(string reason)
        {
            if (_resolvingMorning || PartyWipeDeclared) return false;
            var net = ModRuntime.Network;
            // Role alone, not IsConnected: the leaver is already out of the transport when the
            // disconnect cleanup asks, and a host left alone and night-dead must still resolve.
            if (net == null || net.Role != NetworkRole.Host)
                return false;
            if (!LocalNightDeath || !AllDeadAtNight)
                return false;
            // Vanilla is already running its own permadeath outcome for the host: a second
            // one (party wipe video) or a skipDay under it would double / corrupt it.
            if (_localDeathEndsRunInVanilla)
                return false;

            if (PermadeathPolicy.PartyWipeEndsRun(
                    _localPermadeathEligible, RemoteNightDeathCount, CountRemoteEligibleDeaths()))
            {
                return DeclarePartyWipe(net, reason);
            }

            if (HasPendingDeathBags())
            {
                if (!_morningResolveScheduled)
                {
                    _morningResolveScheduled = true;
                    ModLog.Event(LogCat.Death, $"All dead at night — waiting for death bags before morning ({reason})");
                    net.StartCoroutine(WaitForDeathBagsThenResolve());
                }
                return false;
            }

            _resolvingMorning = true;
            try
            {
                ModLog.Event(LogCat.Death, $"All dead at night — resolving morning ({reason})");

                // Mark every dead peer for tomorrow's MorningReward fan-out before
                // ExitAndRespawn → Reset clears _remoteDeathPositions (vanilla: no reward after death).
                Controller wipeCtrl = Singleton<Controller>.Instance;
                _morningDeadIds.Clear();
                foreach (int id in _remoteDeathPositions.Keys)
                    _morningDeadIds.Add(id);
                _morningDeadDay = wipeCtrl != null ? wipeCtrl.day + 1 : -1;

                HostClearHomesOfMorningDead(net);

                net.Broadcast(NetMessageType.NightDeathState,
                    w => new NightDeathStateMessage { IsDead = true, AllDeadTrigger = true }.Serialize(w),
                    LiteNetLib.DeliveryMethod.ReliableOrdered);

                bool hostWasSpectating = SpectatorModeController.Instance != null
                    && SpectatorModeController.Instance.IsSpectating;
                if (hostWasSpectating)
                    SpectatorModeController.Instance.ExitAndRespawn(restorePosition: false);

                // Clear night-death state before transporting home and saving so
                // NightDeathTransportSuppressPatch and NightDeathSavePatch allow both.
                // Keep _resolvingMorning raised until finally so startDay's morning-release
                // hook does not send a duplicate NightDeathRelease.
                Reset();
                _resolvingMorning = true;

                Player hostPlayer = Player.Instance;
                if (hostWasSpectating && hostPlayer != null)
                {
                    try
                    {
                        var transport = AccessTools.Method(typeof(Player), "transportToHome");
                        if (transport != null)
                            transport.Invoke(hostPlayer, null);
                    }
                    catch (System.Exception ex)
                    {
                        ModRuntime.Log?.LogWarning("[Death] all-dead morning host transportToHome failed: " + ex.Message);
                    }
                }

                // startDay reads skippedDay when it decides to schedule its own Save, and it
                // can run a frame after skipDay while the host is still hitching. Keep the
                // flag set until startDay has read it; also clear it when Player.onDeath had
                // already raised it (host died last), so onDeath does not pause the torso for
                // 4 s or write a duplicate world save 0.5 s later.
                bool hostOnDeathPendingSave = hostPlayer != null && hostPlayer.skippedDay;
                if (hostPlayer != null)
                {
                    hostPlayer.skippedDay = true;
                    _clearSkippedDayAfterStartDay = true;
                }
                if (Singleton<Controller>.Instance != null)
                    Singleton<Controller>.Instance.skipDay();

                if (Singleton<SaveManager>.Instance != null)
                    Singleton<SaveManager>.Instance.Save(doJson: true);
                if (hostOnDeathPendingSave)
                    _suppressTrailingOnDeathSaveUntil = Time.unscaledTime + TrailingOnDeathSaveSuppressSeconds;

                return true;
            }
            finally
            {
                _resolvingMorning = false;
            }
        }

        private static System.Collections.IEnumerator WaitForDeathBagsThenResolve()
        {
            while (_morningResolveScheduled && AllDeadAtNight && HasPendingDeathBags())
                yield return new WaitForSecondsRealtime(0.15f);
            bool stillScheduled = _morningResolveScheduled;
            _morningResolveScheduled = false;
            if (stillScheduled && AllDeadAtNight)
                TryResolveNightMorning("death bags settled");
        }

        private static int CountRemoteEligibleDeaths()
        {
            int n = 0;
            foreach (int id in _remotePermadeathEligible)
            {
                if (_remoteDeathPositions.ContainsKey(id))
                    n++;
            }
            return n;
        }

        /// <summary>
        /// Shared lives: a dip just exhausted the pool, so this death ends the run for the
        /// whole party on the spot (host only; clients learn it from the PartyWipe fan-out).
        /// No-op when a wipe is already declared.
        /// </summary>
        internal static bool DeclareSharedLivesWipe(string reason)
        {
            var net = ModRuntime.Network as LanNetworkManager;
            if (net == null || net.Role != NetworkRole.Host || PartyWipeDeclared)
                return false;
            return DeclarePartyWipe(net, reason);
        }

        /// <summary>
        /// Every peer was night-dead and every death would have ended a vanilla run
        /// (nightmare, or hard with lives spent). Tell all peers and run the real
        /// permadeath outcome once, here included, instead of a shared morning.
        /// </summary>
        /// <returns>False when the outcome could not start (no player yet, or one already
        /// running); the declaration is withdrawn so morning, save and skipDay are not
        /// blocked by a wipe that never began.</returns>
        private static bool DeclarePartyWipe(LanNetworkManager net, string reason)
        {
            // Set first: the outcome's own Reset clears it, and a synchronous start must not
            // leave the flag behind. Withdrawn below if nothing started.
            PartyWipeDeclared = true;
            if (!PartyWipeOutcome.Begin("host party wipe"))
            {
                PartyWipeDeclared = false;
                ModLog.Event(LogCat.Death,
                    $"Party wipe declaration withdrawn — outcome not started ({reason})");
                return false;
            }

            ModLog.Event(LogCat.Death, $"Party wipe on permadeath difficulty — ending run for all peers ({reason})");
            net.Broadcast(NetMessageType.NightDeathState,
                w => new NightDeathStateMessage { IsDead = true, PartyWipe = true }.Serialize(w),
                LiteNetLib.DeliveryMethod.ReliableOrdered);
            return true;
        }

        /// <summary>
        /// Host, late join: tell <paramref name="targetPlayerId"/> who is night-dead right
        /// now. Each dead peer's own PlayerDied is replayed to the joiner wrapped in a
        /// RemotePlayerForward (original id = the dead peer), exactly as the host forwards
        /// it live, so the joiner's proxy pose and death bookkeeping match everyone else's.
        /// </summary>
        /// <summary>Host: each night-dead player's character as its death left it, by lasting identity. This night only.</summary>
        private static readonly Dictionary<string, string> _nightDeathCharacterByIdentity = new Dictionary<string, string>();

        /// <summary>Host: keep a night-dead player's post-death character for a rejoin before morning.</summary>
        public static void HostKeepNightDeathCharacter(LanNetworkManager net, int playerId, string json)
        {
            string identity = IdentityOf(net, playerId);
            if (identity == null || string.IsNullOrEmpty(json) || !_nightDeadByIdentity.ContainsKey(identity))
                return;
            _nightDeathCharacterByIdentity[identity] = json;
        }

        /// <summary>Host: the post-death character of a player who died this night, when one is kept.</summary>
        public static bool TryGetNightDeathCharacter(LanNetworkManager net, int playerId, out string json)
        {
            json = null;
            string identity = IdentityOf(net, playerId);
            return identity != null && _nightDeadByIdentity.ContainsKey(identity)
                && _nightDeathCharacterByIdentity.TryGetValue(identity, out json);
        }

        public static void HostSendNightDeathSnapshotTo(LanNetworkManager net, int targetPlayerId)
        {
            if (net == null || net.Role != NetworkRole.Host || targetPlayerId <= 0)
                return;
            HostResumeRejoinerDeath(net, targetPlayerId);
            if (!LocalNightDeath && _remoteDeathPositions.Count == 0)
                return;

            if (LocalNightDeath)
                SendDeathReplay(net, targetPlayerId, net.LocalPlayerId, LocalDeathPosition, _localPermadeathEligible);
            foreach (var kv in _remoteDeathPositions)
            {
                if (kv.Key == targetPlayerId)
                    continue;
                SendDeathReplay(net, targetPlayerId, kv.Key, kv.Value, _remotePermadeathEligible.Contains(kv.Key));
            }
        }

        /// <summary>A peer's lasting identity on the host (Steam id, else LAN install key), or null.</summary>
        private static string IdentityOf(LanNetworkManager net, int playerId)
        {
            if (net == null || net.Role != NetworkRole.Host || playerId <= 0)
                return null;
            if (net.TryGetSteamIdForPlayer(playerId, out ulong steamId) && steamId != 0)
                return "steam:" + steamId;
            if (net.TryGetStableClientKeyForPlayer(playerId, out string key) && !string.IsNullOrEmpty(key))
                return "lan:" + key;
            return null;
        }

        /// <summary>
        /// Host, a joiner's late-join step: a player who died this night, left and came back is
        /// down again until the morning. It spectates, the others see it dead, and it counts
        /// toward the all-dead morning as before it left.
        /// </summary>
        private static void HostResumeRejoinerDeath(LanNetworkManager net, int joinerId)
        {
            string identity = IdentityOf(net, joinerId);
            if (identity == null || !_nightDeadByIdentity.TryGetValue(identity, out KeyValuePair<Vector3, bool> death))
                return;
            if (_remoteDeathPositions.ContainsKey(joinerId))
                return;
            OnRemoteNightDeath(joinerId, death.Key, death.Value, hasDropBag: false, isReplay: true);
            Vector3 pos = death.Key;
            net.SendToPlayer(joinerId, NetMessageType.NightDeathState,
                w => new NightDeathStateMessage { IsDead = true, ResumeDead = true, PosX = pos.x, PosY = pos.y, PosZ = pos.z }.Serialize(w),
                LiteNetLib.DeliveryMethod.ReliableOrdered);
            foreach (int other in net.GetHandshakedPeerIds())
                if (other != joinerId && other != net.LocalPlayerId)
                    SendDeathReplay(net, other, joinerId, pos, death.Value);
            ModLog.Event(LogCat.Death, $"Rejoin: p{joinerId} died this night before leaving — down until morning");
        }

        private static void SendDeathReplay(LanNetworkManager net, int targetPlayerId, int deadPlayerId,
            Vector3 pos, bool permadeathEligible)
        {
            var died = new PlayerDiedMessage
            {
                PosX = pos.x,
                PosY = pos.y,
                PosZ = pos.z,
                IsNight = true,
                HasDropBag = false,
                PermadeathEligible = permadeathEligible
            };
            var innerWriter = new NetWriter();
            died.Serialize(innerWriter);
            byte[] inner = innerWriter.CopyData();
            var fwd = new RemotePlayerForwardMessage
            {
                OriginalPlayerId = deadPlayerId,
                InnerType = (byte)NetMessageType.PlayerDied,
                InnerPayload = inner
            };
            net.SendToPlayer(targetPlayerId, NetMessageType.RemotePlayerForward,
                w => fwd.Serialize(w), LiteNetLib.DeliveryMethod.ReliableOrdered);
            ModLog.Event(LogCat.Death, $"Late join: replayed night death of p{deadPlayerId} to p{targetPlayerId}");
        }
    }
}
