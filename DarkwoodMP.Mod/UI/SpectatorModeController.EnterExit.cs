using System.Collections.Generic;
using System.Linq;
using DWMPHorde;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using UnityEngine;
using DWMPHorde.Logging;

namespace DWMPHorde.Spectator
{
    public sealed partial class SpectatorModeController : MonoBehaviour
    {

        private void StartSpectate(Transform remoteTransform)
        {
            var player = Player.Instance;
            if (player == null) return;

            var cam = Singleton<CamMain>.Instance;
            if (cam == null) return;

            EnterSpectate(remoteTransform, player, cam);
        }

        private void SwitchToTarget(Transform newTarget)
        {
            _followTarget = newTarget;

            var cam = Singleton<CamMain>.Instance;
            if (cam != null)
                cam.followTarget = newTarget;

            // Listen + cull from new target immediately
            SyncAudioListener();
            EnsureTargetGridLoaded(newTarget.position, FollowTargetGridName);
            _lastGridRefreshPos = newTarget.position;
            _lastGridRefreshName = FollowTargetGridName;
            _nextGridRefreshAt = Time.unscaledTime + 0.5f;

            // Teleport player to new target (a living player's body stays where it stands)
            var player = Player.Instance;
            if (player != null && _bodyMoved)
            {
                Vector3 tpPos = newTarget.position;
                tpPos.y = player._transform.position.y;
                player._transform.position = tpPos;
                if (player.Rigidbody != null)
                    player.Rigidbody.position = tpPos;
            }

            // Update vision controller for new proxy
            if (_proxyVision != null)
            {
                _proxyVision.SetAllVisionDisabled();
                _proxyVision = null;
            }
            var proxyGo = newTarget.gameObject;
            _proxyVision = PlayerVisionController.From(proxyGo);
            if (_proxyVision != null)
            {
                bool localFovLive = player != null && player.alive
                    && !DeathStateTracker.LocalNightDeath
                    && player.FOVLogic != null
                    && player.FOVLogic.gameObject.activeInHierarchy;
                if (localFovLive)
                {
                    _proxyVision.SetVisionConeEnabled(true);
                    _proxyVision.SyncFovConeFrom(player);
                    _proxyVision.SetFlashlightEnabled(PlayerVisionController.IsFlashlightActiveOn(player));
                }
                else
                {
                    _proxyVision.ApplySpectatorConeDefaults();
                }
                _proxyVision.EnsureVisionCircle();
            }
        }

        private void EnterSpectate(Transform remoteTransform, Player player, CamMain cam)
        {
            _followTarget = remoteTransform;
            _wasNoClip = player.noClipMode;

            cam.followTarget = remoteTransform;

            // A dead player's body goes under the watched player, hidden (its corpse lies where
            // it fell, PlayerCorpses). A living player's body stays where it stands, seen and
            // hittable by everyone, itself included; a hit ends the watching (Update).
            _bodyMoved = !LivingBody(player);
            _savedPlayerPosition = player._transform.position;
            _savedPlayerInvisible = player.invisible;
            _savedPlayerIgnoreMe = player.ignoreMe;
            _healthOnWatch = player.health;
            HideLocalExtraVision(player);
            if (_bodyMoved)
            {
                player.switchVisibilty(false);
                // Teleport player to target so game logic (audio triggers, AI proximity) uses correct position
                player.invisible = true;
                player.ignoreMe = true;
                Vector3 tpPos = remoteTransform.position;
                tpPos.y = player._transform.position.y;
                player._transform.position = tpPos;
                if (player.Rigidbody != null)
                    player.Rigidbody.position = tpPos;
            }

            // Move AudioListener to follow target so world SFX volume matches camera.
            BindAudioListener(player, remoteTransform.position);
            if (_bodyMoved)
            {
                // Vanilla Player.die fades all game audio out for 2.5 s until respawn; bring it
                // back promptly when entering spectator mode so the spectated player's world is audible.
                player.removeLowPass();
                Singleton<Controller>.Instance?.fadeAudio(fadeOut: false, 0.6f, musicToo: true);
            }

            var proxyGo = remoteTransform.gameObject;
            _proxyVision = PlayerVisionController.From(proxyGo);
            if (_proxyVision != null)
            {
                // Dead/night-death local FOV is inactive; SyncFovConeFrom would leave circle-only.
                if (player.alive && !DeathStateTracker.LocalNightDeath
                    && player.FOVLogic != null && player.FOVLogic.gameObject.activeInHierarchy)
                {
                    _proxyVision.SetVisionConeEnabled(true);
                    _proxyVision.SyncFovConeFrom(player);
                    _proxyVision.SetFlashlightEnabled(PlayerVisionController.IsFlashlightActiveOn(player));
                }
                else
                {
                    _proxyVision.ApplySpectatorConeDefaults();
                }
                _proxyVision.EnsureVisionCircle();
            }

            player.immobilise();
            if (_bodyMoved)
            {
                // Mute corpse/get-up SFX on the local body while cam follows a peer.
                MuteLocalPlayerAudio(player, mute: true);
                player.invulnerable = true;
                player.noClipMode = true;
            }

            // Load WorldGrid / cullables / outside pad around the spectated peer immediately.
            EnsureTargetGridLoaded(remoteTransform.position, FollowTargetGridName);
            _lastGridRefreshPos = remoteTransform.position;
            _lastGridRefreshName = FollowTargetGridName;
            _nextGridRefreshAt = Time.unscaledTime + 0.5f;

            if (Singleton<UI>.Instance != null)
                Singleton<UI>.Instance.hideVisibleUI();

            ModRuntime.LegacyInfo("[Spectate] Entered spectator mode");
        }

        private void BindAudioListener(Player player, Vector3 worldPos)
        {
            _audioListener = player.transform.Find("AudioListener");
            if (_audioListener == null)
            {
                AudioListener al = player.GetComponentInChildren<AudioListener>(true);
                if (al != null)
                    _audioListener = al.transform;
            }
            if (_audioListener == null)
                return;

            _savedAudioListenerPosition = _audioListener.position;
            _savedAudioListenerRotation = _audioListener.rotation;
            _audioListener.SetParent(null);
            _audioListener.position = worldPos;
        }

        /// <summary>
        /// Local body is teleported under the spectated peer; corpse get-up / CharacterSounds
        /// would play at the camera. Disable while spectating.
        /// </summary>
        private static void MuteLocalPlayerAudio(Player player, bool mute)
        {
            if (player == null) return;
            try
            {
                CharacterSounds cs = player.GetComponent<CharacterSounds>();
                if (cs != null)
                {
                    if (mute)
                    {
                        try { cs.destroySounds(); } catch (System.Exception ex) { ModLog.Swallowed(ex); /* ok */ }
                        cs.enabled = false;
                    }
                    else
                    {
                        cs.enabled = true;
                    }
                }
                foreach (var src in player.GetComponentsInChildren<AudioSource>(true))
                {
                    if (src == null) continue;
                    if (mute)
                    {
                        src.Stop();
                        src.mute = true;
                    }
                    else
                    {
                        src.mute = false;
                    }
                }
            }
            catch (System.Exception ex)
            {
                ModLog.Swallowed(ex);
                ModRuntime.LegacyInfo($"[Spectate] MuteLocalPlayerAudio: {ex.Message}");
            }
        }

        private static void RefreshWorldGridAt(Vector3 pos)
        {
            try
            {
                var wg = Singleton<WorldGrid>.Instance;
                if (wg != null)
                    wg.refreshPosition(pos, instant: true, force: true);
            }
            catch (System.Exception ex)
            {
                ModLog.Swallowed(ex);
                // World not ready
            }
        }

        private void ExitSpectate(Player player, CamMain cam)
        {
            _spectateTargetIndex = -1;
            _followTarget = null;
            _lastGridRefreshName = null;
            ReleaseSpectatedOutsideLocation();

            cam.followTarget = null;

            if (_proxyVision != null)
            {
                _proxyVision.SetAllVisionDisabled();
                _proxyVision = null;
            }

            RestorePlayerPosition(player);
            RefreshWorldGridAt(player._transform.position);
            RestoreAudioListener(player);
            player.stopImmobilise();
            player.switchVisibilty(true);
            ShowLocalExtraVision(player);
            player.invulnerable = false;
            player.noClipMode = _wasNoClip;

            if (Singleton<UI>.Instance != null)
                Singleton<UI>.Instance.showVisibleUI();

            ModRuntime.LegacyInfo("[Spectate] Exited spectator mode");
        }

        public void ForceExit()
        {
            bool holdNightDeath = DeathStateTracker.LocalNightDeath && !DeathStateTracker.AllDeadAtNight;

            _spectateTargetIndex = -1;
            _followTarget = null;
            _lastGridRefreshName = null;
            ReleaseSpectatedOutsideLocation();

            var player = Player.Instance;
            if (player != null)
            {
                var cam = Singleton<CamMain>.Instance;
                // Null, not the player: vanilla only sets followTarget for the epilogue
                // cinematic, and non-null pins the camera and kills edge-pan (CamMain).
                if (cam != null)
                    cam.followTarget = null;

                if (player.immobilised)
                    player.stopImmobilise();

                player.invulnerable = false;
                player.noClipMode = false;

                if (player.alive)
                {
                    player.switchVisibilty(true);
                    ShowLocalExtraVision(player);
                }

                RestorePlayerPosition(player);
                RestoreAudioListener(player);
                // EnterSpectate muted the local body; every other exit path unmutes it.
                MuteLocalPlayerAudio(player, mute: false);
            }

            if (_proxyVision != null)
            {
                _proxyVision.SetAllVisionDisabled();
                _proxyVision = null;
            }

            if (Singleton<UI>.Instance != null)
                Singleton<UI>.Instance.showVisibleUI();

            if (holdNightDeath)
            {
                // Keep LocalNightDeath: the host morning release (startDay) frees this peer.
                DeathStateTracker.PreventSpectator = false;
                ModRuntime.LegacyInfo("[Spectate] Force exited but holding night-death state");
                return;
            }

            DeathStateTracker.ResetLocal();
            DeathStateTracker.PreventSpectator = true;

            ModRuntime.LegacyInfo("[Spectate] Force exited (follow target lost)");
        }

        /// <summary>Switch camera to the lowest-PlayerId living remote proxy (zero-allocation scan).</summary>
        private bool TryRetargetLivingProxy()
        {
            if (!NetGuard.Connected(out var net)) return false;

            bool dreamDead = FinalDreamsceneManager.IsLocalDead;
            RemotePlayerProxy best = null;
            int bestId = int.MaxValue;
            foreach (RemotePlayerProxy p in net.GetAllProxies())
            {
                if (!IsPresent(p) || p.PlayerId >= bestId)
                    continue;
                CharBase cb = p.CachedCharBase ?? p.GetComponent<CharBase>();
                if (cb != null && !cb.alive)
                    continue;
                if (dreamDead && (!FinalDreamsceneManager.IsLiveRemoteDreamer(p.PlayerId)
                    || DreamExit.HasLeft(p.PlayerId)))
                    continue;
                best = p;
                bestId = p.PlayerId;
            }
            if (best == null) return false;

            Transform t = best.transform;
            if (_followTarget == t) return true;

            if (_spectateTargetIndex < 0)
                ForceEnter(t);
            else
                SwitchToTarget(t);

            _spectateTargetIndex = 0;
            ModRuntime.LegacyInfo($"[Spectate] Retargeted to living player {best.PlayerId}");
            return true;
        }

        private void RestorePlayerPosition(Player player)
        {
            player.invisible = _savedPlayerInvisible;
            player.ignoreMe = _savedPlayerIgnoreMe;
            // A living spectator's body never left (and may have been knocked aside since).
            if (!_bodyMoved)
                return;
            player._transform.position = _savedPlayerPosition;
            if (player.Rigidbody != null)
                player.Rigidbody.position = _savedPlayerPosition;
        }

        private void RestoreAudioListener(Player player)
        {
            if (_audioListener != null)
            {
                if (player != null)
                {
                    // Re-parent under player and reset local pose (don't leave world offset stuck).
                    _audioListener.SetParent(player.transform, false);
                    _audioListener.localPosition = Vector3.zero;
                    _audioListener.localRotation = Quaternion.identity;
                }
                else
                {
                    _audioListener.position = _savedAudioListenerPosition;
                    _audioListener.rotation = _savedAudioListenerRotation;
                }
            }
            _audioListener = null;
        }
    }
}
