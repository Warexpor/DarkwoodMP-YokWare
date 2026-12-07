using System;
using System.Collections.Generic;
using DWMPHorde.Spectator;
using UnityEngine;
using DWMPHorde.Logging;

namespace DWMPHorde.Audio
{
    /// <summary>
    /// Shared multiplayer audio helpers: listen position, distance culling,
    /// clip resolution, and send-side rate limiting.
    /// </summary>
    public static class LocalAudioService
    {
        // Peer SFX cull + Unity spatial falloff (player footsteps/guns/equip, entity, MOS).
        // 500 was tight for hideout↔yard; +30% so peers stay audible a bit farther.
        public const float DefaultMaxAudioDistance = 650f;
        public const float DefaultMinSpatialDistance = 30f;
        public const float DefaultMaxSpatialDistance = 650f;
        /// <summary>Peer hear gate: stay open until exit band so boundary walking does not flicker Play on/off.</summary>
        public const float PeerHearHysteresis = 40f;
        public const float ForwardMinIntervalSec = 0.08f;

        private static readonly Dictionary<string, float> _lastForwardTime =
            new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Per-peer sticky hear gate (enter at max, exit at max+hysteresis).</summary>
        private static readonly Dictionary<int, bool> _peerHearOpen = new Dictionary<int, bool>(8);

        /// <summary>
        /// Where the local player is listening from (spectator target when spectating).
        /// </summary>
        public static Vector3 GetListenPosition()
        {
            var spec = SpectatorModeController.Instance;
            if (spec != null && spec.IsSpectating && spec.FollowTargetPosition.HasValue)
                return spec.FollowTargetPosition.Value;

            Player local = Player.Instance;
            if (local != null)
            {
                if (local._transform != null)
                    return local._transform.position;
                return local.transform.position;
            }

            if (Camera.main != null)
                return Camera.main.transform.position;

            return Vector3.zero;
        }

        public static float DistanceToListener(Vector3 worldPosition)
        {
            return Vector3.Distance(GetListenPosition(), worldPosition);
        }

        /// <summary>
        /// XZ distance — Darkwood player Y is often ~-1984 while NPC Y can differ by thousands;
        /// 3D culls silently drop EntitySound (death/flee) even when the mob is next to the client.
        /// </summary>
        public static float DistanceToListenerXz(Vector3 worldPosition)
        {
            Vector3 listen = GetListenPosition();
            float dx = worldPosition.x - listen.x;
            float dz = worldPosition.z - listen.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        public static bool IsNearListener(Vector3 worldPosition, float maxDistance = DefaultMaxAudioDistance)
        {
            return DistanceToListener(worldPosition) <= maxDistance;
        }

        public static bool IsNearListenerXz(Vector3 worldPosition, float maxDistance = DefaultMaxAudioDistance)
        {
            return DistanceToListenerXz(worldPosition) <= maxDistance;
        }

        /// <summary>
        /// Peer world SFX gate with XZ + hysteresis. Enter at <paramref name="maxDistance"/>,
        /// exit at max+<see cref="PeerHearHysteresis"/>; stops footstep Play flicker at the edge.
        /// </summary>
        public static bool IsPeerAudioInRange(int peerId, Vector3 worldPosition, float maxDistance = DefaultMaxAudioDistance)
        {
            float d = DistanceToListenerXz(worldPosition);
            bool open = _peerHearOpen.TryGetValue(peerId, out bool was) && was;
            if (open)
            {
                if (d > maxDistance + PeerHearHysteresis)
                    open = false;
            }
            else if (d <= maxDistance)
            {
                open = true;
            }
            _peerHearOpen[peerId] = open;
            return open;
        }

        /// <summary>Stateless peer/world gate: XZ with exit band (suppression path without peer id).</summary>
        public static bool IsNearListenerPeerBand(Vector3 worldPosition, float maxDistance = DefaultMaxAudioDistance)
        {
            return DistanceToListenerXz(worldPosition) <= maxDistance + PeerHearHysteresis;
        }

        public static void ForgetPeer(int peerId)
        {
            if (peerId > 0)
                _peerHearOpen.Remove(peerId);
        }

        public static void ResetPeerHearGates()
        {
            _peerHearOpen.Clear();
        }

        /// <summary>
        /// True if the local listener OR any remote proxy is within range (XZ).
        /// Host send-side cull for EntitySound: do not drop SFX when only a client is near the mob (3+).
        /// </summary>
        public static bool IsNearAnyListener(Vector3 worldPosition, float maxDistance = DefaultMaxAudioDistance)
        {
            if (IsNearListenerXz(worldPosition, maxDistance))
                return true;

            var net = ModRuntime.Network as Networking.LanNetworkManager;
            if (net == null || !net.IsConnected)
                return false;

            float maxSq = maxDistance * maxDistance;
            foreach (var proxy in net.GetAllProxies())
            {
                if (proxy == null) continue;
                Vector3 p = proxy.transform.position;
                float dx = p.x - worldPosition.x;
                float dz = p.z - worldPosition.z;
                if (dx * dx + dz * dz <= maxSq)
                    return true;
            }
            return false;
        }

        public static bool IsNearListener(Component targetComponent, float maxDistance = DefaultMaxAudioDistance)
        {
            if (targetComponent == null) return false;
            return IsNearListener(targetComponent.transform.position, maxDistance);
        }

        /// <summary>Legacy name — near listen position (spectator-aware).</summary>
        public static bool IsNearLocalPlayer(Vector3 worldPosition, float maxDistance = DefaultMaxAudioDistance)
            => IsNearListener(worldPosition, maxDistance);

        public static bool IsNearLocalPlayer(Component targetComponent, float maxDistance = DefaultMaxAudioDistance)
            => IsNearListener(targetComponent, maxDistance);

        /// <summary>
        /// Rate-limit outbound audio forwards per sound id (stops never call this).
        /// </summary>
        public static bool TryAllowForward(string soundId)
        {
            if (string.IsNullOrEmpty(soundId))
                return false;

            float now = Time.unscaledTime;
            if (_lastForwardTime.TryGetValue(soundId, out float last) && now - last < ForwardMinIntervalSec)
                return false;

            _lastForwardTime[soundId] = now;
            return true;
        }

        public static void ResetRateLimits()
        {
            _lastForwardTime.Clear();
        }

        /// <summary>
        /// Vanilla <c>Player.getHit</c> plays these parentless (2D SP feedback).
        /// Peers must hear them as spatial SFX at the victim proxy — never as a
        /// second local hit on their own character.
        /// </summary>
        public static bool IsPlayerHitFeedbackSound(string audioID)
        {
            if (string.IsNullOrEmpty(audioID))
                return false;
            if (string.Equals(audioID, "player_melee_hit", StringComparison.OrdinalIgnoreCase))
                return true;
            // Blocked hit (stamina absorbed)
            if (string.Equals(audioID, "door_hit_metal", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(audioID, "shadow_hit", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        /// <summary>
        /// Intentional no-parent <c>Play(string)</c> sounds that should still reach peers
        /// (e.g. molotov lighting). Everything else is local-only.
        /// </summary>
        public static bool IsAllowlistedNoParentSound(string audioID)
        {
            if (string.IsNullOrEmpty(audioID))
                return false;

            // Fixed co-op presence one-shots (vanilla often uses parentless Play(string)).
            // Note: UI_selectItem (hotbar slot click) is intentionally NOT shared —
            // peers still hear get/hide when the item is actually pulled out.
            if (IsPlayerHitFeedbackSound(audioID))
                return true;
            if (string.Equals(audioID, "door_locked", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(audioID, "close_drawer", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(audioID, "open_drawer", StringComparison.OrdinalIgnoreCase))
                return true;

            // Deliberate player-held one-shots without a parent Transform.
            if (audioID.IndexOf("molotov", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("lighter", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("aimSound", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("aim_sound", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("zippo", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("flare_ignite", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            // Match held item's configured SFX (attack/reload/empty/aim/get/hide/activate…).
            if (IsCurrentItemActionSound(audioID))
                return true;

            // Weapon/item equip while switching (getSound / hideSound are Play(string) only).
            if (IsPlayerItemSwitchSoundContext())
                return true;

            return false;
        }

        /// <summary>
        /// A player's step: the ground footstep, its wood / branch add-on and the clothes rustle
        /// (vanilla <c>CharacterSounds.playFootHitGround</c>).
        /// </summary>
        public static bool IsPlayerStepSound(string audioID)
        {
            if (string.IsNullOrEmpty(audioID))
                return false;
            return audioID.IndexOf("foot", StringComparison.OrdinalIgnoreCase) >= 0
                || audioID.IndexOf("walk_clothes", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Flashlight / torch / lighter toggles — network as spatial at proxy with reverb.
        /// </summary>
        public static bool IsRemotePlayerSpatialToolSound(string audioID)
        {
            if (string.IsNullOrEmpty(audioID))
                return false;
            if (audioID.IndexOf("flash", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("activate", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("deactivate", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("switch", StringComparison.OrdinalIgnoreCase) >= 0
                && audioID.IndexOf("light", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("zippo", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("lighter", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("click", StringComparison.OrdinalIgnoreCase) >= 0
                && (audioID.IndexOf("light", StringComparison.OrdinalIgnoreCase) >= 0
                    || audioID.IndexOf("flash", StringComparison.OrdinalIgnoreCase) >= 0
                    || audioID.IndexOf("torch", StringComparison.OrdinalIgnoreCase) >= 0))
                return true;
            return false;
        }

        /// <summary>
        /// Equip pull-out / put-away and bag get / hide one-shots (<c>get_item_01_player</c>, an
        /// item's getSound / hideSound). A peer hears them on the player's stand-in like any other
        /// player sound; this only tells the dream forward that PlayerAudio already carries them.
        /// </summary>
        public static bool IsEquipGetHideSound(string audioID)
        {
            if (string.IsNullOrEmpty(audioID))
                return false;
            if (IsPlayerHitFeedbackSound(audioID))
                return false;

            // Equip put-away / pull-out one-shots (parentless in vanilla).
            if (audioID.StartsWith("get_", StringComparison.OrdinalIgnoreCase)
                || audioID.StartsWith("hide_", StringComparison.OrdinalIgnoreCase)
                || audioID.IndexOf("getSound", StringComparison.OrdinalIgnoreCase) >= 0
                || audioID.IndexOf("hideSound", StringComparison.OrdinalIgnoreCase) >= 0
                || audioID.IndexOf("_get", StringComparison.OrdinalIgnoreCase) >= 0
                || audioID.IndexOf("_hide", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            // Live item fields: the held item's get / hide.
            if (IsCurrentItemActionSound(audioID))
            {
                Player p = Player.Instance;
                if (p != null && !InvItemClass.isNull(p.currentItem) && p.currentItem.baseClass != null)
                {
                    InvItem b = p.currentItem.baseClass;
                    if (IdEquals(audioID, b.getSound) || IdEquals(audioID, b.hideSound))
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// The local player's gunshot: the held firearm's attack sound. Peers play it from
        /// PlayerFiredWeapon (at the shot's pose, every shot); forwarding the shooter's own play
        /// as well (the fire clip's Attack1Sound frame plays it on the player) doubled every
        /// shot and its echo tail on the other screens.
        /// </summary>
        public static bool IsCurrentFirearmShotSound(string audioID)
        {
            if (string.IsNullOrEmpty(audioID))
                return false;
            Player p = Player.Instance;
            if (p == null || InvItemClass.isNull(p.currentItem) || p.currentItem.baseClass == null)
                return false;
            InvItem b = p.currentItem.baseClass;
            return b.isFirearm && IdEquals(audioID, b.attackSound);
        }

        /// <summary>
        /// True if audioID matches a non-empty SFX field on the local player's current item.
        /// Covers parentless Play(attackSound/reloadSound/…) for all weapons without a name list.
        /// </summary>
        public static bool IsCurrentItemActionSound(string audioID)
        {
            if (string.IsNullOrEmpty(audioID))
                return false;

            Player p = Player.Instance;
            if (p == null || InvItemClass.isNull(p.currentItem) || p.currentItem.baseClass == null)
                return false;

            InvItem b = p.currentItem.baseClass;
            return IdEquals(audioID, b.attackSound)
                || IdEquals(audioID, b.reloadSound)
                || IdEquals(audioID, b.emptyClipSound)
                || IdEquals(audioID, b.aimSound)
                || IdEquals(audioID, b.aimReturnSound)
                || IdEquals(audioID, b.getSound)
                || IdEquals(audioID, b.hideSound)
                || IdEquals(audioID, b.activateSound)
                || IdEquals(audioID, b.deactivateSound);
        }

        private static bool IdEquals(string audioID, string field)
        {
            return !string.IsNullOrEmpty(field)
                && string.Equals(audioID, field, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// True while the local player is mid hotbar/equip anim — getSound/hideSound
        /// play via parentless Play(string) and should reach peers.
        /// </summary>
        public static bool IsPlayerItemSwitchSoundContext()
        {
            Player p = Player.Instance;
            if (p == null) return false;
            return p.switchingItem || p.hidingItem;
        }

        /// <param name="suppressFootsteps">
        /// When true (player-origin sounds), block footstep IDs; remotes use
        /// HandleProxyFootstep. When false (enemy/world), footsteps are network-audible.
        /// </param>
        public static bool IsPersonalOrUiSound(string audioID, bool suppressFootsteps = true)
        {
            if (string.IsNullOrEmpty(audioID))
                return true;
            // UI_selectItem and other UI_* stay local (hotbar click / menus).
            if (audioID.StartsWith("UI_", StringComparison.OrdinalIgnoreCase))
                return true;
            if (suppressFootsteps && audioID.IndexOf("foot", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("walk_clothes", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("player_low_health", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("player_tired", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return false;
        }

        private struct Audibility
        {
            public bool Known;
            public bool Spatial;
            public float MaxDistance;
            public bool Loop;
        }

        /// <summary>Per id: how the game itself plays it (AudioItem + its AudioObject prefab).</summary>
        private static readonly Dictionary<string, Audibility> _audibility = new Dictionary<string, Audibility>(StringComparer.OrdinalIgnoreCase); // process-scoped: asset data cache

        /// <summary>
        /// The game's own settings for this id: whether its source is 3D and how far it carries
        /// (<c>AudioController.GetAudioItemMaxDistance</c>: the item's override, else its AudioObject
        /// prefab's AudioSource), and whether it loops.
        /// </summary>
        private static Audibility GetAudibility(string audioID)
        {
            if (string.IsNullOrEmpty(audioID))
                return default;
            if (_audibility.TryGetValue(audioID, out Audibility cached))
                return cached;
            Audibility a = default;
            try
            {
                AudioItem item = AudioController.GetAudioItem(audioID);
                if (item == null)
                    return default; // unknown here or audio not ready: not cached, asked again later
                GameObject prefab = item.AudioObjectPrefab != null
                    ? item.AudioObjectPrefab
                    : item.category != null ? item.category.GetAudioObjectPrefab() : null;
                AudioSource src = prefab != null ? prefab.GetComponent<AudioSource>() : null;
                if (src == null)
                    return default;
                a.Known = true;
                // Any 3D share means the source rolls off out to its max distance. The loud NPC
                // prefab (AO_loud_NPCs_3d: dog bark, attack, defensive loop) blends by a curve,
                // 2D at the source and 3D from ~190 out to 1500; spatialBlend reads the curve's
                // start (0), and the old >= 0.99 test made it a 2D sound capped at 650.
                a.Spatial = FarSpatialBlend(src) > 0f;
                a.MaxDistance = item.overrideAudioSourceSettings ? item.audioSource_MaxDistance : src.maxDistance;
                a.Loop = item.Loop != AudioItem.LoopMode.DoNotLoop;
            }
            catch (Exception ex)
            {
                ModLog.Swallowed(ex);
                return default;
            }
            _audibility[audioID] = a;
            return a;
        }

        /// <summary>
        /// The source's largest spatial blend: its spatial-blend curve when it has one (Unity
        /// evaluates it over distance / maxDistance), else the flat <c>spatialBlend</c>.
        /// </summary>
        private static float FarSpatialBlend(AudioSource src)
        {
            float blend = src.spatialBlend;
            AnimationCurve curve = src.GetCustomCurve(AudioSourceCurveType.SpatialBlend);
            Keyframe[] keys = curve != null ? curve.keys : null;
            if (keys != null)
            {
                for (int i = 0; i < keys.Length; i++)
                    blend = Mathf.Max(blend, keys[i].value);
            }
            return blend;
        }

        /// <summary>
        /// How far from the listener this sound is worth playing: a sound with any 3D share as
        /// far as the game lets it carry (never less than the peer range, which peer sounds are
        /// spatialized to); a fully 2D sound has no falloff of its own, so the peer range.
        /// </summary>
        public static float AudibleRange(string audioID)
        {
            Audibility a = GetAudibility(audioID);
            if (a.Known && a.Spatial)
                return Mathf.Max(a.MaxDistance, DefaultMaxAudioDistance);
            return DefaultMaxAudioDistance;
        }

        /// <summary>A sound with any 3D share (it rolls off to silence at its own max distance).</summary>
        public static bool IsSpatial(string audioID)
        {
            Audibility a = GetAudibility(audioID);
            return a.Known && a.Spatial;
        }

        /// <summary>
        /// Inside the area vanilla keeps awake around the listener (<c>WorldGrid.refreshNodes</c>: a
        /// box of (screen + 500 * resolution modifier) / cameraZoom each way, about 2400 x 1600 at
        /// 1080p, by whole nodes, so plus half a node). A fully 2D sound has no falloff: vanilla
        /// plays it at full volume from anything awake in this box, wherever it stands.
        /// </summary>
        public static bool InVanillaAwakeArea(Vector3 worldPosition)
        {
            Vector3 listen = GetListenPosition();
            float mod = Mathf.Max(Core.ResolutionWidthModifier, Core.ResolutionHeightModifier);
            Controller ctrl = Singleton<Controller>.Instance;
            float zoom = ctrl != null && ctrl.cameraZoom > 0f ? ctrl.cameraZoom : 1f;
            WorldGrid grid = Singleton<WorldGrid>.Instance;
            float halfNode = grid != null ? grid.distance * 0.5f : 0f;
            float bx = (Screen.width + 500f * mod) / zoom + halfNode;
            float bz = (Screen.height + 500f * mod) / zoom + halfNode;
            return Mathf.Abs(worldPosition.x - listen.x) <= bx && Mathf.Abs(worldPosition.z - listen.z) <= bz;
        }

        /// <summary>
        /// A world (not a peer's own) sound at <paramref name="worldPosition"/> would reach this
        /// listener in vanilla: a 3D one within its own carry, a fully 2D one from anywhere in the
        /// area vanilla keeps awake around the player.
        /// </summary>
        public static bool WorldSoundAudible(string audioID, Vector3 worldPosition)
        {
            return IsSpatial(audioID)
                ? IsNearListenerPeerBand(worldPosition, AudibleRange(audioID))
                : InVanillaAwakeArea(worldPosition);
        }

        /// <summary>
        /// A 3D loop: it keeps playing while the listener moves, and its own rolloff silences it
        /// far away, as in vanilla. Culling it at start left it silent for good once the listener
        /// walked up (a fire or generator started out of range never became audible).
        /// </summary>
        public static bool IsSpatialLoop(string audioID)
        {
            Audibility a = GetAudibility(audioID);
            return a.Known && a.Spatial && a.Loop;
        }

        /// <summary>Source max distance the game would use for this id (peer range when 2D or unknown).</summary>
        public static float SpatialMaxDistance(string audioID)
        {
            Audibility a = GetAudibility(audioID);
            return a.Known && a.Spatial ? a.MaxDistance : DefaultMaxSpatialDistance;
        }

        /// <summary>True when the AudioItem loops (anything but DoNotLoop).</summary>
        public static bool IsLoopingItem(string audioID)
        {
            if (string.IsNullOrEmpty(audioID))
                return false;
            try
            {
                AudioItem item = AudioController.GetAudioItem(audioID);
                return item != null && item.Loop != AudioItem.LoopMode.DoNotLoop;
            }
            catch (Exception ex)
            {
                ModLog.Swallowed(ex);
                return false; // audio system not ready
            }
        }

        /// <summary>
        /// World ambients/loops that vanilla parents to <see cref="Player"/> only so the
        /// listener carries them (SoundArea onlyOneInstance, RandomWorldSounds global,
        /// forest outside beds). Must stay local; networking them makes the remote
        /// player hear forest ambients from the host proxy position.
        /// </summary>
        public static bool IsWorldAmbientLocalOnly(string audioID)
        {
            if (string.IsNullOrEmpty(audioID))
                return true;

            if (audioID.IndexOf("ambient", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("ambience", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (audioID.IndexOf("outside", StringComparison.OrdinalIgnoreCase) >= 0
                && audioID.IndexOf("sound", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            try
            {
                AudioItem item = AudioController.GetAudioItem(audioID);
                if (item == null)
                    return false;

                // Forest / day-night beds are tagged isOutsideSound and parented to Player.
                if (item.isOutsideSound)
                    return true;

                // Continuous loops parented to Player are almost always world/area ambience
                // (fire, banshee, forest). One-shots (attacks, hits) use DoNotLoop.
                if (item.Loop != AudioItem.LoopMode.DoNotLoop)
                    return true;

                if (item.category != null && !string.IsNullOrEmpty(item.category.Name))
                {
                    string cat = item.category.Name;
                    if (cat.IndexOf("ambient", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                    if (cat.IndexOf("ambi", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                    if (cat.IndexOf("music", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            catch (Exception ex)
            {
                ModLog.Swallowed(ex);
            // Audio system not ready; do not block (fail open for real player SFX).
            }

            return false;
        }
    }
}
