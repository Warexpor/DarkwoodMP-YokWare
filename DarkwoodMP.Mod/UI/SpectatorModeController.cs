using System.Collections.Generic;
using System.Linq;
using DWMPHorde;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using UnityEngine;

namespace DWMPHorde.Spectator
{
    public sealed partial class SpectatorModeController : MonoBehaviour
    {
        private bool _wasNoClip;
        private Transform _followTarget;
        private PlayerVisionController _proxyVision;
        private Transform _audioListener;
        private Player _ccPlayer;
        private CharacterController _cachedCc;
        private Player _legsPlayer;
        private Renderer _cachedLegsRenderer;
        private Vector3 _savedAudioListenerPosition;
        private Quaternion _savedAudioListenerRotation;
        private Vector3 _savedPlayerPosition;
        private bool _savedPlayerInvisible;
        private bool _savedPlayerIgnoreMe;
        private int _spectateTargetIndex = -1;
        private float _nextGridRefreshAt; // reset-in: spectate enter/exit (throttles instant WorldGrid refresh while following)
        private Vector3 _lastGridRefreshPos;

        public static SpectatorModeController Instance { get; private set; }
        public bool IsSpectating => _spectateTargetIndex >= 0;
        /// <summary>Position of the spectated target, used by Harmony culling patch.</summary>
        public Vector3? FollowTargetPosition => _followTarget != null ? (Vector3?)_followTarget.position : null;
        internal Transform FollowTarget => _followTarget;

        /// <summary>
        /// While spectating, the body is made invisible here only so this machine's game leaves it
        /// alone; the others keep seeing the player as it was (it showed at 30% on their screens).
        /// </summary>
        internal bool? NetworkInvisibleOverride => IsSpectating ? (bool?)_savedPlayerInvisible : null;

        /// <summary>True when <paramref name="t"/> is the body this machine's spectator follows, or on it.</summary>
        internal static bool IsFollowing(Transform t)
        {
            SpectatorModeController spec = Instance;
            Transform target = spec != null && spec.IsSpectating ? spec._followTarget : null;
            return target != null && t != null && t.IsChildOf(target);
        }
        /// <summary>Original player position before spectating, used by network sync to avoid pushing the remote player.</summary>
        public Vector3? NetworkPositionOverride => _spectateTargetIndex >= 0 && _bodyMoved ? (Vector3?)_savedPlayerPosition : null;

        /// <summary>The local body went under the watched player (a dead spectator); a living one's stays put.</summary>
        private bool _bodyMoved;
        private float _healthOnWatch;

        /// <summary>Spectating with the local body moved under the watched player, hidden (a dead player).</summary>
        internal bool BodyMovedToTarget => IsSpectating && _bodyMoved;

        /// <summary>A living spectator: its body stands where it pressed F4.</summary>
        internal bool WatchingAlive => IsSpectating && !_bodyMoved;

        /// <summary>Where the local body stands while a living player watches (null otherwise).</summary>
        internal Vector3? WatcherBodyPosition
            => WatchingAlive && Player.Instance != null ? (Vector3?)Player.Instance._transform.position : null;

        private static bool LivingBody(Player player)
            => player != null && player.alive && !DeathStateTracker.LocalNightDeath && !FinalDreamsceneManager.IsLocalDead;

        /// <summary>
        /// A living spectator's body was hurt: back to it at once (the death path takes over a
        /// fatal hit, which sends a dead player back to watching).
        /// </summary>
        private bool WatcherHit()
        {
            Player player = Player.Instance;
            if (player == null)
                return false;
            if (player.health >= _healthOnWatch)
            {
                // Healing while watching raises the mark; only a drop below it ends the watch.
                _healthOnWatch = player.health;
                return false;
            }
            ModRuntime.LegacyInfo($"[Spectate] body hurt while watching ({_healthOnWatch:F0} → {player.health:F0}) — back to it");
            var cam = Singleton<CamMain>.Instance;
            if (!LivingBody(player) && cam != null)
            {
                // Killed: back to the body without touching the death state the death has just
                // set (a night death starts its own watch, a day death goes home as usual).
                ExitSpectate(player, cam);
                return true;
            }
            ExitAndRespawn(restorePosition: false);
            return true;
        }

        public static void EnsureExists()
        {
            if (Instance != null) return;
            var go = new GameObject("SpectatorModeController");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<SpectatorModeController>();
        }

        /// <summary>Programmatically enter spectator mode, following the given target transform.</summary>
        public void ForceEnter(Transform target)
        {
            if (_spectateTargetIndex >= 0)
            {
                ForceExit();
            }

            var player = Player.Instance;
            if (player == null) return;

            var cam = Singleton<CamMain>.Instance;
            if (cam == null) return;

            EnterSpectate(target, player, cam);
            _spectateTargetIndex = 0;
        }

        /// <summary>
        /// Exit spectator mode and restore the local player to active state.
        /// <paramref name="restorePosition"/> false: keep the body where it is (caller
        /// sends it home, as vanilla <c>onDeath</c> does) but still restore the
        /// invisible / ignoreMe flags saved on entry.
        /// </summary>
        public void ExitAndRespawn(bool restorePosition = true)
        {
            if (_spectateTargetIndex < 0) return;

            var player = Player.Instance;
            if (player != null)
            {
                if (restorePosition)
                    RestorePlayerPosition(player);
                else
                {
                    player.invisible = _savedPlayerInvisible;
                    player.ignoreMe = _savedPlayerIgnoreMe;
                }
                player.switchVisibilty(true);
                ShowLocalExtraVision(player);
                if (player.immobilised)
                    player.stopImmobilise();
                player.invulnerable = false;
                player.noClipMode = false;
            }

            RestoreAudioListener(player);
            if (player != null)
                MuteLocalPlayerAudio(player, mute: false);

            var cam = Singleton<CamMain>.Instance;
            if (cam != null && player != null)
            {
                // Vanilla leaves followTarget null outside the epilogue cinematic: non-null
                // pins the camera to the target (CamMain.FixedUpdate) and kills edge-pan.
                cam.followTarget = null;
            }

            if (_proxyVision != null)
            {
                _proxyVision.SetAllVisionDisabled();
                _proxyVision = null;
            }

            if (Singleton<UI>.Instance != null)
                Singleton<UI>.Instance.showVisibleUI();

            _followTarget = null;
            _spectateTargetIndex = -1;

            // Local flags only: leaving spectate must not wipe the other peers' death
            // bookkeeping. Set PreventSpectator after the reset (the reset clears it).
            DeathStateTracker.ResetLocal();
            DeathStateTracker.PreventSpectator = true;

            ModRuntime.LegacyInfo("[Spectate] ExitAndRespawn — player restored");
        }

        /// <summary>Exit spectator mode without restoring the player position.
        /// Used when the dream ending has already teleported the player to the correct position.</summary>
        public void ExitWithoutPositionRestore()
        {
            if (_spectateTargetIndex < 0) return;
            _spectateTargetIndex = -1;
            _followTarget = null;

            var player = Player.Instance;
            if (player != null)
            {
                var cam = Singleton<CamMain>.Instance;
                // See ExitAndRespawn: followTarget must be null or edge-pan stays dead.
                if (cam != null)
                    cam.followTarget = null;
                if (player.immobilised)
                    player.stopImmobilise();
                player.invulnerable = false;
                player.noClipMode = false;
                player.switchVisibilty(true);
                ShowLocalExtraVision(player);
                player.invisible = _savedPlayerInvisible;
                player.ignoreMe = _savedPlayerIgnoreMe;
            }

            RestoreAudioListener(player);
            if (player != null)
                MuteLocalPlayerAudio(player, mute: false);

            if (_proxyVision != null)
            {
                _proxyVision.SetAllVisionDisabled();
                _proxyVision = null;
            }

            if (Singleton<UI>.Instance != null)
                Singleton<UI>.Instance.showVisibleUI();

            // Local flags only: leaving spectate must not wipe the other peers' death
            // bookkeeping. Set PreventSpectator after the reset (the reset clears it).
            DeathStateTracker.ResetLocal();
            DeathStateTracker.PreventSpectator = true;

            ModRuntime.LegacyInfo("[Spectate] ExitWithoutPositionRestore");
        }

        private void Awake()
        {
            Instance = this;
        }

        private void Update()
        {
            if (_spectateTargetIndex >= 0)
            {
                if (_followTarget == null || _followTarget.gameObject == null)
                {
                    // Night / dream death: retarget another living peer; never wipe death state
                    // just because a proxy despawned (disconnect) mid-spectate.
                    bool holdDeathSpectate = DeathStateTracker.LocalNightDeath
                        || FinalDreamsceneManager.IsLocalDead;
                    if (holdDeathSpectate && TryRetargetLivingProxy())
                        return;
                    if (holdDeathSpectate)
                    {
                        // Nobody left to follow: the host hands a night death to the morning
                        // resolve (it resolves only once every remaining peer is dead too).
                        // Otherwise hold for all-dead / host morning / dream end.
                        TryHandOffNoTargetToMorning();
                        return;
                    }
                    ForceExit();
                    return;
                }
                // If current target died, switch to next living proxy when possible.
                var cb = FollowTargetCharBase();
                if (cb != null && !cb.alive
                    && (DeathStateTracker.LocalNightDeath || FinalDreamsceneManager.IsLocalDead))
                {
                    if (TryRetargetLivingProxy())
                        return;
                    TryHandOffNoTargetToMorning();
                    if (!IsSpectating)
                        return;
                }
                SyncProxyVision();
                SyncAudioListener();
                if (_bodyMoved)
                    SyncPlayerPosition();
                else if (WatcherHit())
                    return;
                RefreshGridAtTarget();
            }

            if (!Input.GetKeyDown(KeyCode.F4))
                return;

            if (!CanUseSpectateKey())
                return;

            PressSpectateKey();
        }

        /// <summary>
        /// Keep WorldGrid loaded around the followed player while spectating. Vanilla already
        /// refreshes every half second around the local body, redirected to the target by
        /// SpectatorCullingPatch, but that pass is gradual: when the target covers ground fast
        /// the camera outruns it. This forces an instant refresh, at most every 2 s and only
        /// after the target moved a few hundred units, so following costs nothing standing still.
        /// Outside locations (bunker, village) are a different grid the local player never
        /// entered: those still need a transport, which this deliberately does not do.
        /// </summary>
        private void RefreshGridAtTarget()
        {
            if (_followTarget == null || Time.unscaledTime < _nextGridRefreshAt)
                return;
            Vector3 at = _followTarget.position;
            Vector3 d = at - _lastGridRefreshPos;
            if (d.x * d.x + d.z * d.z < 400f * 400f && _lastGridRefreshPos != Vector3.zero)
            {
                _nextGridRefreshAt = Time.unscaledTime + 2f;
                return;
            }
            _nextGridRefreshAt = Time.unscaledTime + 2f;
            _lastGridRefreshPos = at;
            try
            {
                var wg = Singleton<WorldGrid>.Instance;
                if (wg != null)
                    wg.refreshPosition(at, instant: true, force: true);
            }
            catch (System.Exception ex) { ModLog.Swallowed(ex); }
        }

        /// <summary>F4: start spectating, step to the next player, or leave (pilot <c>spectate</c> too).</summary>
        internal void PressSpectateKey()
        {
            if (!NetGuard.Connected(out var net))
                return;

            // Prefer alive proxies, ordered by player ID for a stable F4 cycle.
            var targets = net.GetAllProxies()
                .Where(IsPresent)
                .OrderBy(p => p.PlayerId)
                .ToList();
            var alive = targets
                .Where(p => p.GetComponent<CharBase>()?.alive != false)
                .ToList();
            if (alive.Count > 0)
                targets = alive;

            if (targets.Count == 0)
                return;

            if (_spectateTargetIndex < 0)
            {
                StartSpectate(targets[0].transform);
                _spectateTargetIndex = 0;
            }
            else
            {
                // Step from where the followed player now is in the list: the list changes as
                // players die or leave, and a bare counter then skipped one or wrapped early.
                int cur = _followTarget != null ? targets.FindIndex(p => p.transform == _followTarget) : -1;
                _spectateTargetIndex = cur >= 0 ? cur + 1 : _spectateTargetIndex;
                if (_spectateTargetIndex >= targets.Count)
                {
                    // Night/dream death spectators should not auto-respawn via F4 wrap;
                    // only exit if local is actually allowed to leave spectator.
                    if (DeathStateTracker.LocalNightDeath || FinalDreamsceneManager.IsLocalDead)
                    {
                        _spectateTargetIndex = 0;
                        SwitchToTarget(targets[0].transform);
                        return;
                    }
                    ExitAndRespawn();
                    return;
                }
                SwitchToTarget(targets[_spectateTargetIndex].transform);
            }
        }

        /// <summary>
        /// A stand-in that is really here. One parked at <see cref="RemotePlayerProxy.AbsentPosition"/>
        /// (its player is in a dream or a copy of a place this player is not in) is no target: the
        /// camera showed the void and the spectator's body was pinned to the world origin.
        /// </summary>
        internal static bool IsPresent(RemotePlayerProxy p)
            => p != null && p.transform.position.y > RemotePlayerProxy.AbsentPosition.y * 0.5f;

        private Transform _cachedCharBaseTarget;
        private CharBase _cachedCharBase;

        /// <summary>CharBase of the follow target, looked up once per target.</summary>
        private CharBase FollowTargetCharBase()
        {
            if (_cachedCharBaseTarget != _followTarget)
            {
                _cachedCharBaseTarget = _followTarget;
                _cachedCharBase = _followTarget != null ? _followTarget.GetComponentInParent<CharBase>() : null;
            }
            return _cachedCharBase;
        }

        private float _nextNoTargetResolveAt;

        /// <summary>
        /// Host, night-dead, no living proxy to follow: ask the all-dead morning resolve
        /// (throttled). A client waits for the host's release / AllDeadTrigger instead.
        /// </summary>
        private void TryHandOffNoTargetToMorning()
        {
            if (!DeathStateTracker.LocalNightDeath || FinalDreamsceneManager.IsLocalDead)
                return;
            if (!NetGuard.Host(out var net))
                return;
            if (Time.unscaledTime < _nextNoTargetResolveAt)
                return;
            _nextNoTargetResolveAt = Time.unscaledTime + 1f;
            DeathStateTracker.TryResolveNightMorning("spectator: no living target");
        }

        /// <summary>
        /// F4 is a menu-less hotkey, so it needs the same state guards as the F3 manual-save
        /// window plus the states where moving the body under a peer would corrupt a
        /// transition: dialogue, dream entry/switch, cutscene.
        /// </summary>
        private static bool CanUseSpectateKey()
        {
            if (Core.mainMenu || Core.loadingGame || Core.forbidInputs || Core.EnteringDream)
                return false;
            // F4 typed into chat / the F2 menu must not start spectating.
            if (UiInputLock.IsHeld)
                return false;

            Player player = Player.Instance;
            if (player == null || player.inDialogue)
                return false;

            Controller ctrl = Singleton<Controller>.Instance;
            if (ctrl != null && ctrl.playingCutscene)
                return false;

            Dreams dreams = Singleton<Dreams>.Instance;
            if (dreams != null && (dreams.switchingDream || dreams.wantToDream || dreams.dreamPrepared))
                return false;

            return true;
        }

        private void SyncProxyVision()
        {
            if (_proxyVision == null)
                return;

            var player = Player.Instance;
            // Dead local player has FOV lights off (switchVisibilty); copying them kills the cone.
            // Use spectator defaults for cone shape; flashlight stays network-driven on the proxy.
            bool localFovLive = player != null && player.alive
                && !DeathStateTracker.LocalNightDeath
                && player.FOVLogic != null
                && player.FOVLogic.gameObject.activeInHierarchy;

            if (localFovLive)
            {
                _proxyVision.CopyFovValuesFrom(player);
                _proxyVision.SetVisionConeEnabled(true);
                // Only mirror local flashlight when F4-spectating while alive.
                _proxyVision.SetFlashlightEnabled(PlayerVisionController.IsFlashlightActiveOn(player));
            }
            else
            {
                _proxyVision.ApplySpectatorConeDefaults();
                // Leave proxy flashlight as set by continuous light sync (host's torch/flash).
            }
            // Cone + ambient circle every frame (HideLocalExtraVision / bad copy can drop circle).
            _proxyVision.EnsureVisionCircle();
        }

        private void SyncAudioListener()
        {
            if (_audioListener == null || _followTarget == null) return;
            _audioListener.position = _followTarget.position;
            _audioListener.rotation = _followTarget.rotation;
        }

        private void SyncPlayerPosition()
        {
            var player = Player.Instance;
            if (player == null || _followTarget == null) return;

            Vector3 targetPos = _followTarget.position;
            Vector3 pos = player._transform.position;
            pos.x = targetPos.x;
            pos.z = targetPos.z;
            player._transform.position = pos;
            if (player.Rigidbody != null)
                player.Rigidbody.position = pos;

            // Toggle CharacterController so Unity re-evaluates trigger overlaps.
            // Without this, teleporting via direct position assignment skips
            // OnTriggerEnter/OnTriggerExit for room/area volumes, causing the
            // game to play the wrong ambient (e.g. outdoor sounds when inside).
            if (_ccPlayer != player || _cachedCc == null)
            {
                _ccPlayer = player;
                _cachedCc = player != null ? player.GetComponent<CharacterController>() : null;
            }
            var cc = _cachedCc;
            if (cc != null && cc.enabled)
            {
                cc.enabled = false;
                cc.enabled = true;
            }

            // Vanilla keeps running on the hidden body (the death coroutine revived it
            // and cleared forbidInputs): getMoveSpeed re-enables the legs renderer
            // whenever the frozen walking flag is set, planting ghost legs under the
            // camera that vanilla only shows while fully standing. Pin it off while the
            // body rides under the target; exits restore it via switchVisibilty(true).
            if (_legsPlayer != player || _cachedLegsRenderer == null)
            {
                _legsPlayer = player;
                _cachedLegsRenderer = player != null && player.legs != null
                    ? player.legs.GetComponent<Renderer>()
                    : null;
            }
            if (_cachedLegsRenderer != null && _cachedLegsRenderer.enabled)
                _cachedLegsRenderer.enabled = false;
        }

        private static void HideLocalExtraVision(Player player)
        {
            Transform t = player.transform;
            SetActiveIfExists(t, "PlayerFOVLight", false);
            SetActiveIfExists(t, "PlayerFOVLightDot", false);
        }

        private static void ShowLocalExtraVision(Player player)
        {
            Transform t = player.transform;
            SetActiveIfExists(t, "PlayerFOVLight", true);
            SetActiveIfExists(t, "PlayerFOVLightDot", true);
        }

        private static void SetActiveIfExists(Transform root, string name, bool active)
        {
            Transform child = root.Find(name);
            if (child != null)
                child.gameObject.SetActive(active);
        }
    }
}
