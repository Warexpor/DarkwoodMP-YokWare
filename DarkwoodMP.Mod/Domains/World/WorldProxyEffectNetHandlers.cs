using System;
using System.Collections.Generic;
using DWMPHorde;
using DWMPHorde.Audio;
using DWMPHorde.Logging;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>Remote proxy footstep / effect-sync / sound / scare handlers.</summary>
    internal sealed class WorldProxyEffectNetHandlers
    {
        private readonly LanNetworkManager _net;

        internal WorldProxyEffectNetHandlers(LanNetworkManager net)
        {
            _net = net ?? throw new System.ArgumentNullException(nameof(net));
        }

        private static bool HasFlatFoot(RemotePlayerProxy proxy)
            => proxy != null && (proxy.RemoteSkills.Contains("flatfoot") || proxy.RemoteSkills.Contains("lessHealth1"));

        internal void HandleProxyFootstep(int playerId, bool running)
        {
            if (!_net.RemoteProxies.TryGetValue(playerId, out var proxy)) return;
            Transform proxyT = proxy.transform;
            float range = running ? 350f : 150f;
            if (InstalledGame.IsNightmare)
            {
                bool flatFoot = HasFlatFoot(proxy);
                range = running ? NightmareCampaignPolicy.RunFootstepAlertRange(true, flatFoot) : 90f;
            }
            // Vanilla Player footsteps alert nobody while invisible (chameleon / ninja), and a
            // walking step alerts nobody while aiming (Player FootHitGround: !aiming && !invisible).
            bool aiming = _net.RemotePlayers.TryGetValue(playerId, out RemotePlayerState st) && st.Aiming;
            CharBase cb = proxy.CachedCharBase;
            if ((cb == null || !cb.invisible) && (running || !aiming))
                Character.alertInArea(proxyT.position, range, false, 1f);
            PlayProxyFootstepSound(proxy, running, aiming);
        }

        /// <summary>
        /// Vanilla <c>Player.setInvisible</c> for a peer: going invisible makes everything attacking
        /// it stop, and the body shows at 30% alpha.
        /// </summary>
        private static void ApplyInvisible(RemotePlayerProxy proxy, bool invisible)
        {
            Transform proxyT = proxy.transform;
            if (invisible && ModRuntime.Network != null && ModRuntime.Network.Role == NetworkRole.Host)
            {
                Character[] all;
                int n = CharacterTracker.CopyAll(out all);
                for (int i = 0; i < n; i++)
                {
                    Character c = all[i];
                    if (c != null && (c.target == proxyT || c.superTarget == proxyT))
                        c.stopAttacking(proxyT);
                }
            }
            Color tint = new Color(1f, 1f, 1f, invisible ? 0.3f : 1f);
            tk2dBaseSprite torso = proxyT.GetComponent<tk2dBaseSprite>();
            if (torso != null)
                torso.color = tint;
            Transform legs = proxyT.Find("PlayerLegs");
            tk2dBaseSprite legsSprite = legs != null ? legs.GetComponent<tk2dBaseSprite>() : null;
            if (legsSprite != null)
                legsSprite.color = tint;
        }

        private int _lastEffectFlags = -1;
        private string _lastSkills;
        private readonly List<string> _cachedSkillNames = new List<string>(16);
        private string _cachedSkillsJoined = "";
        private readonly System.Text.StringBuilder _skillsSb = new System.Text.StringBuilder(128);
        private bool _lastHasHome;
        private Vector3 _lastHome;
        /// <summary>PlayerEffectSync arrived before proxy existed (late join / pad race).</summary>
        private readonly Dictionary<int, PlayerEffectSyncMessage> _pendingPlayerEffects =
            new Dictionary<int, PlayerEffectSyncMessage>();

        /// <summary>Clear cached outbound state on session reset / soft reconnect / migration so the first tick re-publishes.</summary>
        internal void ResetSendCache()
        {
            _lastEffectFlags = -1;
            _lastSkills = null;
            _lastHasHome = false;
            _lastHome = Vector3.zero;
        }

        internal void ClearPendingPlayerEffects() => _pendingPlayerEffects.Clear();

        internal void ClearPendingPlayerEffectsFor(int playerId)
        {
            if (playerId > 0)
                _pendingPlayerEffects.Remove(playerId);
        }

        /// <summary>Apply stashed effect state right after <see cref="WorldProxyLifecycleNetHandlers.EnsureRemoteProxy"/>.</summary>
        internal void FlushPendingPlayerEffects(int playerId)
        {
            if (playerId <= 0 || !_pendingPlayerEffects.TryGetValue(playerId, out PlayerEffectSyncMessage pending))
                return;
            _pendingPlayerEffects.Remove(playerId);
            int prevRecv = _net.CurrentReceivePlayerId;
            _net.AssignCurrentReceivePlayerId(playerId);
            try { HandlePlayerEffectSync(pending); }
            finally { _net.AssignCurrentReceivePlayerId(prevRecv); }
        }

        internal string ReadLearnedSkillNamesCached(Player local)
        {
            if (local.skills == null || local.skills.skills == null || local.skills.skills.Count == 0)
            {
                if (_cachedSkillNames.Count > 0)
                {
                    _cachedSkillNames.Clear();
                    _cachedSkillsJoined = "";
                }
                return "";
            }
            var list = local.skills.skills;
            int valid = 0;
            bool same = true;
            for (int i = 0; i < list.Count; i++)
            {
                PlayerSkill sk = list[i];
                if (sk == null || sk.gameObject == null)
                    continue;
                if (same && (valid >= _cachedSkillNames.Count
                    || !string.Equals(_cachedSkillNames[valid], sk.gameObject.name, StringComparison.Ordinal)))
                    same = false;
                valid++;
            }
            if (same && valid == _cachedSkillNames.Count)
                return _cachedSkillsJoined;

            _cachedSkillNames.Clear();
            _skillsSb.Clear();
            for (int i = 0; i < list.Count; i++)
            {
                PlayerSkill sk = list[i];
                if (sk == null || sk.gameObject == null)
                    continue;
                string n = sk.gameObject.name;
                _cachedSkillNames.Add(n);
                if (_skillsSb.Length > 0)
                    _skillsSb.Append('|');
                _skillsSb.Append(n);
            }
            _cachedSkillsJoined = _skillsSb.ToString();
            return _cachedSkillsJoined;
        }

        internal static string LearnedSkillNames(Player local)
        {
            if (local.skills == null || local.skills.skills == null || local.skills.skills.Count == 0)
                return "";
            var sb = new System.Text.StringBuilder(128);
            for (int i = 0; i < local.skills.skills.Count; i++)
            {
                PlayerSkill sk = local.skills.skills[i];
                if (sk == null || sk.gameObject == null)
                    continue;
                if (sb.Length > 0)
                    sb.Append('|');
                sb.Append(sk.gameObject.name);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Every tick: a change (ward, ninja, forest skills, ignoreMe, health/darkness, home) goes out
        /// immediately. Late joiners receive sticky snapshots once on join instead of a 2 s global keepalive.
        /// </summary>
        internal void SendPlayerEffects(bool periodicCheck, int targetPlayerId = -1)
        {
            Player local = Player.Instance;
            if (local == null) return;

            bool forceToTarget = targetPlayerId > 0;
            if (periodicCheck && !forceToTarget)
                Patches.PartyHomeMoves.CheckLocalHome(_net);

            CharBase localCb = local;
            var msg = new PlayerEffectSyncMessage
            {
                HasShadowWard = local.effects != null
                    && local.effects.hasEffectType(CharacterEffectType.shadowWard),
                HasForestSpiritWard = local.effects != null
                    && local.effects.hasEffectType(CharacterEffectType.forestSpiritWard),
                FriendOfTheForest = local.skills != null && local.skills.FriendOfTheForest,
                EnemyOfTheForest = local.skills != null && local.skills.EnemyOfTheForest,
                Invisible = Spectator.SpectatorModeController.Instance?.NetworkInvisibleOverride ?? local.invisible,
                IgnoreMe = local.ignoreMe,
                Poisoned = localCb != null && localCb.poisoned,
                Bleeding = localCb != null && localCb.bleeding,
                Burning = local.GetComponent<Burn>() != null,
                BurnSpecial = local.effects != null && local.effects.hasEffectType(CharacterEffectType.burnSpecial),
                InEpilogue = EpilogueNetHandlers.IsLocalInEpilogue(),
                InPrologue = Sync.PersonalPrologue.LocalInPrologue,
                Spectating = Spectator.SpectatorModeController.Instance != null
                    && Spectator.SpectatorModeController.Instance.IsSpectating
            };
            float maxHp = local.maxHealth > 0f ? local.maxHealth : 1f;
            // A player down until morning (or dead in a dream) spectates with a body the spectator
            // restored to full: it reported full health, which "the player's health" story checks
            // and the desync check read for a dead player.
            bool down = DeathStateTracker.LocalNightDeath || Sync.FinalDreamsceneManager.IsLocalDead;
            msg.HealthPct = down ? (byte)0
                : (byte)Mathf.Clamp(Mathf.RoundToInt(local.health / maxHp * 100f), 0, 100);
            msg.DarknessPct = (byte)Mathf.Clamp(Mathf.RoundToInt(local.darknessCounter * 100f), 0, 100);
            string skills = ReadLearnedSkillNamesCached(local);
            bool skillsChanged = !string.Equals(skills, _lastSkills, System.StringComparison.Ordinal);
            ExperienceMachine home = local.experienceMachine;
            Vector3 homePos = home != null ? home.transform.position : Vector3.zero;
            msg.HasHome = home != null;
            msg.HomeX = homePos.x;
            msg.HomeY = homePos.y;
            msg.HomeZ = homePos.z;
            bool homeChanged = msg.HasHome != _lastHasHome || (homePos - _lastHome).sqrMagnitude > 0.01f;
            // A move says where it left: a peer that never had this player's old home (its proxy
            // was new, it joined since) still knows who lived there.
            if (!forceToTarget && homeChanged && Patches.OvenHomes.ConsumeMovedHome() && _lastHasHome && msg.HasHome)
            {
                msg.MovedHome = true;
                msg.FromX = _lastHome.x;
                msg.FromY = _lastHome.y;
                msg.FromZ = _lastHome.z;
                if (!msg.InPrologue && !msg.InEpilogue)
                    Patches.PartyHomeMoves.Record(_lastHome, homePos);
            }
            if (!forceToTarget)
            {
                _lastHasHome = msg.HasHome;
                _lastHome = homePos;
            }
            int flags = msg.Flags | (msg.Flags2 << 8) | (msg.HealthPct << 16) | (msg.DarknessPct << 24);
            if (!forceToTarget && flags == _lastEffectFlags && !skillsChanged && !homeChanged)
                return;
            if (!forceToTarget)
            {
                _lastEffectFlags = flags;
                _lastSkills = skills;
            }
            // Always carry the full skill list on state changes so the host's sticky snapshot
            // and pre-proxy pending cache never overwrite a player's skills with an empty delta.
            msg.HasSkills = true;
            msg.Skills = skills;
            if (forceToTarget)
                _net.SendToPlayer(targetPlayerId, NetMessageType.PlayerEffectSync, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
            else
                _net.Broadcast(NetMessageType.PlayerEffectSync, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered, skipLoadingPeers: _net.Role == NetworkRole.Host);
        }

        internal void HandlePlayerEffectSync(PlayerEffectSyncMessage msg)
        {
            int playerId = _net.CurrentReceivePlayerId;
            RemotePlayerProxy proxy = _net.GetProxy(playerId);
            if (proxy == null)
            {
                if (playerId > 0)
                    _pendingPlayerEffects[playerId] = msg;
                return;
            }

            proxy.RemoteHasShadowWard = msg.HasShadowWard;
            proxy.RemoteHasForestSpiritWard = msg.HasForestSpiritWard;
            proxy.RemoteHasFriendOfTheForest = msg.FriendOfTheForest;
            proxy.RemoteHasEnemyOfTheForest = msg.EnemyOfTheForest;
            proxy.RemotePoisoned = msg.Poisoned;
            proxy.RemoteBleeding = msg.Bleeding;
            proxy.RemoteHomeOven = msg.HasHome ? new Vector3(msg.HomeX, msg.HomeY, msg.HomeZ) : (Vector3?)null;
            if (msg.MovedHome && msg.HasHome)
            {
                Vector3 from = new Vector3(msg.FromX, msg.FromY, msg.FromZ);
                Vector3 to = proxy.RemoteHomeOven.Value;
                bool inStory = msg.InPrologue || msg.InEpilogue;
                if (!inStory)
                    Patches.PartyHomeMoves.Record(from, to);
                Patches.OvenHomes.FollowPeerMove(from, to, inStory);
            }
            proxy.RemoteInEpilogue = msg.InEpilogue;
            proxy.RemoteInPrologue = msg.InPrologue;
            proxy.RemoteSpectating = msg.Spectating;
            bool healthChanged = proxy.RemoteHealthPct != msg.HealthPct;
            proxy.RemoteHealthPct = msg.HealthPct;
            if (healthChanged)
                DWMPHorde.Patches.PeerHealthBarHoverPatch.RefreshIfShowing(proxy);
            proxy.RemoteDarknessPct = msg.DarknessPct;
            if (msg.HasSkills)
            {
                proxy.RemoteSkills.Clear();
                if (!string.IsNullOrEmpty(msg.Skills))
                {
                    string[] names = msg.Skills.Split('|');
                    for (int i = 0; i < names.Length; i++)
                        proxy.RemoteSkills.Add(names[i]);
                }
            }

            CharBase cb = proxy.CachedCharBase;
            if (cb != null)
            {
                if (msg.Invisible != cb.invisible)
                    ApplyInvisible(proxy, msg.Invisible);
                cb.invisible = msg.Invisible;
                cb.ignoreMe = msg.IgnoreMe;
                // Visual flags only; DoT stays local on the owning player.
                cb.poisoned = msg.Poisoned;
                cb.bleeding = msg.Bleeding;
            }
            // A joiner, or a missed burn message: converge on the owner's fire.
            CombatFxGasBurnNetHandlers.ApplyProxyBurn(proxy, playerId, msg.Burning, msg.BurnSpecial, 0f);
        }

        /// <summary>
        /// Plays a 3D-positioned footstep sound at the proxy's transform.
        /// Player footstep AudioItems are authored 2D for local steps. Force spatialBlend
        /// and linear rolloff so peers do not sound like the listener's own feet, while distance
        /// fades via AudioSource.maxDistance instead of a hard IsNearListener cull.
        /// Out of hear range, do not play at all. This avoids allocating AudioObjects
        /// for distant footsteps.
        /// Gate matches maxDistance / AudioSuppression (DefaultMaxSpatialDistance).
        /// </summary>
        internal static void PlayProxyFootstepSound(RemotePlayerProxy proxy, bool running, bool aiming)
        {
            Transform proxyT = proxy.transform;
            if (proxyT == null) return;
            if (!LocalAudioService.IsNearListenerPeerBand(
                    proxyT.position, LocalAudioService.DefaultMaxSpatialDistance))
                return;

            Player local = Player.Instance;
            if (local == null) return;

            CharacterSounds cs = local.GetComponent<CharacterSounds>();
            if (cs == null) return;

            CharBase proxyCB = proxy.CachedCharBase;
            if (proxyCB != null)
                proxyCB.checkGround();
            GroundType gt = proxyCB != null ? proxyCB.groundType : GroundType.grass;

            string soundID = null;
            switch (gt)
            {
                case GroundType.grass: soundID = cs.footstepGrass; break;
                case GroundType.wood: soundID = cs.footstepWood; break;
                case GroundType.tiles: soundID = cs.footstepTiles; break;
                case GroundType.bridge: soundID = cs.footstepBridge; break;
                case GroundType.rug: soundID = cs.footstepCarpet; break;
                case GroundType.water: soundID = cs.footstepWater; break;
                case GroundType.infection: soundID = cs.footstepInfection; break;
                default: soundID = cs.footstepGrass; break;
            }

            // Vanilla Player: playFootHitGround(1.5) running, (0.5) aiming, () walking.
            // RN: running 1.4 (or 1.6 with Flat Foot / LessHealth1).
            float volumeModifier = running
                ? NightmareCampaignPolicy.RunFootstepVolumeModifier(InstalledGame.IsNightmare, HasFlatFoot(proxy))
                : (aiming ? 0.5f : 1f);
            float vol = cs.footstepVolume * volumeModifier;

            // Local playback of a remote peer's steps must not re-enter AudioController
            // forward patches (ForwardWorldObjectSound would echo feet back to the runner
            // → doubled footsteps on the client).
            // Use explicit flag (same pattern as NetworkApplyGuard) — ApplyingFromNetwork
            // getter ORs NetworkApplyGuard.IsActive and must not be used as prev/restore.
            bool prevNet = TraverseHack.GetExplicitFlag();
            TraverseHack.SetExplicitFlag(true);
            try
            {
                if (!string.IsNullOrEmpty(soundID))
                    PlayProxyOneShot(soundID, proxyT, vol);

                PlayProxyOneShot("walk_clothes_noises", proxyT, vol);

                if (UnityEngine.Random.Range(0f, 1f) > 1f - cs.footHitGroundSoundChance)
                {
                    string addSound = gt == GroundType.wood ? "footsteps_wood_add" : "footstep_branches_add";
                    PlayProxyOneShot(addSound, proxyT, volumeModifier);
                }
            }
            finally
            {
                TraverseHack.SetExplicitFlag(prevNet);
            }
        }

        /// <summary>
        /// The stand-in has no CharacterSounds tick: refresh its ground before a play parented to
        /// it, so AudioController reads the current CharBase.isInside (indoor reverb).
        /// </summary>
        internal static void RefreshStandInGround(RemotePlayerProxy proxy)
        {
            CharBase cb = proxy != null ? proxy.CachedCharBase : null;
            if (cb == null) return;
            try { cb.checkGround(); }
            catch (Exception ex) { ModLog.Swallowed(ex); /* stand-in torn down mid-frame */ }
        }

        /// <summary>
        /// A peer's sound on its stand-in: fully 3D, linear out to the range the game gives this
        /// id (its prefab's when not overridden; the peer range for a 2D-authored id), the same
        /// range the PlayerAudio hear gate uses.
        /// </summary>
        internal static void ApplyStandInRolloff(AudioSource src, string soundId)
        {
            if (src == null) return;
            src.spatialBlend = 1f;
            src.rolloffMode = AudioRolloffMode.Linear;
            AudioItem item = !string.IsNullOrEmpty(soundId) ? AudioController.GetAudioItem(soundId) : null;
            float itemMin = (item != null && item.overrideAudioSourceSettings)
                ? item.audioSource_MinDistance : LocalAudioService.DefaultMinSpatialDistance;
            src.minDistance = Mathf.Max(itemMin, LocalAudioService.DefaultMinSpatialDistance);
            src.maxDistance = Mathf.Max(LocalAudioService.SpatialMaxDistance(soundId), 100f);
        }

        /// <summary>Force 3D rolloff on player-authored (often 2D) clips played at a proxy.</summary>
        internal static void ForceSpatialProxyOneShot(AudioSource src, string soundId)
        {
            if (src == null) return;
            src.spatialBlend = 1f;
            src.rolloffMode = AudioRolloffMode.Linear;
            AudioItem item = !string.IsNullOrEmpty(soundId) ? AudioController.GetAudioItem(soundId) : null;
            float itemMin = (item != null && item.overrideAudioSourceSettings)
                ? item.audioSource_MinDistance : LocalAudioService.DefaultMinSpatialDistance;
            float itemMax = (item != null && item.overrideAudioSourceSettings)
                ? item.audioSource_MaxDistance : LocalAudioService.DefaultMaxSpatialDistance;
            // Closer near-field than guns so steps attenuate across a room; silence at
            // DefaultMaxSpatialDistance (same as Play gate + AudioSuppression).
            src.minDistance = Mathf.Clamp(itemMin, 8f, 40f);
            src.maxDistance = Mathf.Clamp(itemMax, 80f, LocalAudioService.DefaultMaxSpatialDistance);
        }

        /// <summary>
        /// Other players' movement (steps, clothes, dodge and landing steps) a little under their
        /// other sounds, so this player's own steps stay in front (config PeerMovementVolume).
        /// </summary>
        internal static float PeerMovementVolume
            => Config.ModConfig.PeerMovementVolume != null ? Mathf.Clamp01(Config.ModConfig.PeerMovementVolume.Value) : 1f;

        /// <summary>A peer's one-shot at its stand-in, 3D from its first moment (<see cref="PeerSpatialPlay"/>).</summary>
        private static void PlayProxyOneShot(string soundId, Transform at, float volume)
        {
            // A spectator hears the player it follows as that player hears its own steps.
            if (!Spectator.SpectatorModeController.IsFollowing(at))
                volume *= PeerMovementVolume;
            PeerSpatialPlay.Play(() => AudioController.Play(soundId, at, volume),
                src => ForceSpatialProxyOneShot(src, soundId));
        }

        internal void HandlePlayerSound(PlayerSoundMessage msg)
        {
            if (_net.Role != NetworkRole.Host) return;
            int playerId = _net.CurrentReceivePlayerId;
            RemotePlayerProxy proxy = _net.GetProxy(playerId);
            if (proxy == null) return;

            Transform proxyT = proxy.transform;
            Vector3 proxyPos = proxyT.position;
            float range = msg.Range;
            if (msg.Gunshot)
            {
                InvItem weapon = Singleton<ItemsDatabase>.Instance?.getItem(msg.FirearmType, instantiate: false);
                if (weapon == null || !weapon.isFirearm)
                    return;
                range = NightmareCampaignPolicy.FirearmAlertRange(weapon.attackSoundRange, InstalledGame.IsNightmare,
                    msg.Silenced, weapon.projectileAmount, weapon.clipSize);
            }

            // Vanilla Character.alertInArea, as for the local player's own sounds. Characters culled
            // out of the world (inactive) do not hear, exactly as they would not for the host.
            Character.alertInArea(proxyPos, range, msg.DangerousSound, msg.Volume, msg.Gunshot);
        }

        internal void HandlePlayerScare(PlayerScareMessage msg)
        {
            if (_net.Role != NetworkRole.Host)
            {
                // Host relay of a peer's scary face: the effect only.
                if (msg.ScaryFace && _net.RemoteProxies.TryGetValue(msg.CasterId, out var caster) && caster != null)
                    Core.AddPrefab("FX/skills/scaryface_prefab", caster.transform.position, Quaternion.Euler(90f, 0f, 0f), null);
                return;
            }
            int playerId = _net.CurrentReceivePlayerId;
            RemotePlayerProxy proxy = _net.GetProxy(playerId);
            if (proxy == null) return;

            Transform proxyT = proxy.transform;
            if (!msg.ScaryFace)
            {
                // The client's aim scare is always 350 (ClientAimScarePatch).
                Character.scareInArea(proxyT.position, Mathf.Min(msg.Range, 350f));
                return;
            }

            // Vanilla PlayerSkill.activate "scaryFace" around the caster's body.
            Vector3 pos = proxyT.position;
            Collider[] buf = WorldQueryHelper.SharedOverlapBuf;
            int hits = Physics.OverlapSphereNonAlloc(pos, 500f, buf);
            for (int i = 0; i < hits; i++)
            {
                Collider col = buf[i];
                if (col == null || col.gameObject.layer != 11 && col.gameObject.layer != 21)
                    continue;
                Character c = col.gameObject.GetComponent<Character>();
                if (c != null && c.GetComponent<NPC>() == null)
                    c.runAway(pos);
            }
            Core.AddPrefab("FX/skills/scaryface_prefab", pos, Quaternion.Euler(90f, 0f, 0f), null);
            var relay = new PlayerScareMessage { ScaryFace = true, CasterId = (short)playerId };
            _net.SendToAllExcept(playerId, NetMessageType.PlayerScare, w => relay.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

    }
}
