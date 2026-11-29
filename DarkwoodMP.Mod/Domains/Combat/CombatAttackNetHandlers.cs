using System;
using System.Collections.Generic;
using DWMPHorde;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>
    /// Host-authoritative attack / damage / friendly-fire message handlers.
    /// </summary>
    internal sealed partial class CombatAttackNetHandlers
    {
        private readonly LanNetworkManager _net;

        // Same-frame double delivery from ProxyDamage and collision is not a multi-pellet window.
        // Keep this debounce short enough to preserve rapid shotgun pellets.
        private readonly Dictionary<string, float> _ffDebounce = new Dictionary<string, float>();
        private readonly HashSet<(int Player, uint Swing, int Target)> _meleeContacts = new();
        private readonly Queue<((int Player, uint Swing, int Target) Contact, float Expiry)> _meleeContactOrder = new();
        private const float FriendlyFireDebounceSec = 0.02f;

        internal CombatAttackNetHandlers(LanNetworkManager net)
        {
            _net = net ?? throw new ArgumentNullException(nameof(net));
        }

        internal void Reset()
        {
            _ffDebounce.Clear();
            _budgets.Clear();
            _meleeContacts.Clear();
            _meleeContactOrder.Clear();
        }

        /// <summary>
        /// Per-message anti-grief clamp; the per-peer token bucket (<see cref="TryConsumeBudget"/>)
        /// caps sustained rate without dropping legitimate shotgun / multi-ray bursts.
        /// </summary>
        internal int SanitizePeerDamage(int reported, string context)
        {
            int max = Config.ModConfig.MaxPeerDamage != null ? Config.ModConfig.MaxPeerDamage.Value : 200;
            if (max < 1) max = 1;
            if (reported < 0) reported = 0;
            if (reported > max)
            {
                EntitySyncLog.Damage("[DmgClamp] " + context + " " + reported + " → " + max);
                return max;
            }
            return reported;
        }

        internal void HandlePlayerAttack(PlayerAttackMessage msg)
        {
            if (_net.Role != NetworkRole.Host)
            {
                EntitySyncLog.CombatTrace("atk:role",
                    "[Attack] rejected: not host role=" + _net.Role, 5f);
                return;
            }

            int playerId = _net.CurrentReceivePlayerId;
            if (!CombatAuthorityPolicy.IsFinitePosition(
                    msg.AttackerPosX, msg.AttackerPosY, msg.AttackerPosZ)
                || !CombatAuthorityPolicy.IsFinitePosition(
                    msg.TargetPosX, msg.TargetPosY, msg.TargetPosZ)
                || string.IsNullOrEmpty(msg.TargetName))
            {
                ModLog.WarnRate(LogCat.Combat, "atk-malformed",
                    "[HandlePlayerAttack] rejected malformed position/target");
                return;
            }

            RemotePlayerProxy attackingProxy = _net.GetProxy(playerId);
            if (attackingProxy == null)
            {
                ModLog.WarnRate(LogCat.Combat, "atk-noproxy:" + playerId,
                    "[HandlePlayerAttack] rejected: no authoritative proxy for player " + playerId);
                return;
            }

            if (!AttackerCanFight(playerId, attackingProxy, out string cannotFight))
            {
                ModLog.WarnRate(LogCat.Combat, "atk-cannot:" + playerId,
                    "[HandlePlayerAttack] rejected: p" + playerId + " is " + cannotFight);
                return;
            }

            // The host proxy is authoritative; do not use a client-supplied
            // origin for target range checks or damage attribution.
            Vector3 attackPos = attackingProxy.transform.position;
            Vector3 targetPos = new Vector3(msg.TargetPosX, msg.TargetPosY, msg.TargetPosZ);
            if (!CombatAuthorityPolicy.IsWithinRange(
                    msg.AttackerPosX, msg.AttackerPosY, msg.AttackerPosZ,
                    attackPos.x, attackPos.y, attackPos.z,
                    GameplayConstants.MaxAttackerPositionDrift))
            {
                ModLog.WarnRate(LogCat.Combat, "atk-range:" + playerId,
                    "[HandlePlayerAttack] rejected attacker position outside authoritative range for p"
                    + playerId);
                return;
            }

            Character target = ResolvePlayerAttackTarget(msg, attackPos, targetPos);
            if (target == null)
            {
                EntitySyncLog.Damage(
                    "[Attack] target null nameHash=" + msg.TargetNameHash
                    + " name='" + msg.TargetName + "' tPos=" + targetPos);
                return;
            }

            if (!target.alive)
            {
                EntitySyncLog.CombatTrace("atk:dead",
                    "[Attack] target already dead " + target.name
                    + "(id=" + CharacterTracker.GetStableId(target) + ")", 1f);
                return;
            }

            if (target.transform == attackingProxy.transform)
                return;

            float maxRange = msg.IsMelee
                ? GameplayConstants.MaxPlayerMeleeAttackRange
                : GameplayConstants.MaxPlayerRangedAttackRange;
            if (InstalledGame.IsNightmare && msg.IsMelee
                && (_net.GetOrCreateState(playerId).NightmareFlags & PlayerStateMessage.NightmareFlagDoubleEdgeShovel) != 0)
            {
                maxRange *= 1.28f;
            }
            float distSq = Vector3.SqrMagnitude(target.transform.position - attackPos);
            if (distSq > maxRange * maxRange)
            {
                EntitySyncLog.Damage(
                    "[Attack] too far dist=" + Mathf.Sqrt(distSq).ToString("F1")
                    + " > " + maxRange + (msg.IsMelee ? " (melee)" : "") + " target=" + target.name);
                return;
            }

            int damage = SanitizePeerDamage(msg.Damage, "HandlePlayerAttack");
            if (damage <= 0) return;
            var contact = (playerId, msg.MeleeSwingId, target.GetInstanceID());
            bool trackContact = InstalledGame.IsNightmare && msg.IsMelee && msg.MeleeSwingId != 0;
            if (trackContact && !TryNoteMeleeContact(contact))
                return;
            if (!TryConsumeBudget(playerId, damage, "HandlePlayerAttack"))
                return;

            // Wake a host-culled target only for a hit that passed every check above (in range).
            if (!target.gameObject.activeSelf)
                target.gameObject.SetActive(true);
            if (!target.enabled)
                target.enabled = true;

            Transform attackerT = attackingProxy.transform;

            float hpBefore = target.Health;
            bool pinned = false;
            HostApplyGuard.Run(() =>
            {
                // byPlayer (a player's hit: aggro, saturation, kill count) but not the bar: vanilla
                // shows it to the player who hit, which is the client (it shows its own). Here it
                // popped up on the host's screen for a hit far away; a bar the host already has
                // on this target is refreshed below, as vanilla refreshes it.
                // The client's canInterrupt / normalHit, as its vanilla call had them: a quick
                // swing does not knock a dog over (only a fully charged one does, as for the host).
                using (var weapon = new Patches.NightmareAttackWeaponPatch.RemoteWeaponScope(msg))
                {
                    ApplyNightmareFlamingContact(target, msg);
                    target.getHit(damage, attackerT, msg.CanCutInHalf, byPlayer: true, canInterrupt: msg.CanInterrupt,
                        normalHit: msg.NormalHit, dontShowHealthBar: true);
                    SensorEffectCodec.Apply(target.effects, msg.Effects, "HandlePlayerAttack");
                    pinned = TryApplyNightmarePitchforkPin(target, attackerT, msg);
                }
                HealthBarRefresh.IfShowing(target.gameObject);
            });

            if (pinned)
                _net.SendToPlayer(playerId, NetMessageType.NightmareMeleePin, w => w.Put(msg.MeleeSwingId),
                    DeliveryMethod.ReliableOrdered);

            EntitySyncLog.Damage(
                "[Attack] p" + playerId + " → " + target.name
                + "(id=" + CharacterTracker.GetStableId(target) + ") dmg=" + damage
                + " hp " + hpBefore.ToString("F0") + "→" + target.Health.ToString("F0")
                + " alive=" + target.alive
                + " clip=" + (target.clipToPlay ?? ""));
        }

        private bool TryNoteMeleeContact((int Player, uint Swing, int Target) contact)
        {
            float now = Time.unscaledTime;
            while (_meleeContactOrder.Count > 0 && _meleeContactOrder.Peek().Expiry <= now)
                _meleeContacts.Remove(_meleeContactOrder.Dequeue().Contact);
            if (!_meleeContacts.Add(contact))
                return false;
            _meleeContactOrder.Enqueue((contact, now + 10f));
            return true;
        }

        private static void ApplyNightmareFlamingContact(Character target, PlayerAttackMessage msg)
        {
            if (!InstalledGame.IsNightmare || !msg.IsMelee || !msg.FlamingContact || target.effects == null)
                return;
            bool hardened = Array.IndexOf(msg.WeaponUpgrades ?? Array.Empty<string>(), "itemUpgrade_hardened") >= 0;
            if (UnityEngine.Random.value < (hardened ? 0.225f : 0.10f))
            {
                target.effects.activate(new InvItemEffect
                {
                    type = CharacterEffectType.burn,
                    duration = 10f,
                    modifier = 0.175f,
                    interval = 0.1f
                });
            }
        }

        private static bool TryApplyNightmarePitchforkPin(Character target, Transform attacker, PlayerAttackMessage msg)
        {
            if (!InstalledGame.IsNightmare || !msg.IsMelee || msg.MeleeSwingId == 0 || msg.WeaponType != "pitchfork"
                || (msg.NightmareAttackFlags & 4) != 0 || !(msg.ContactDurability >= 200f)
                || (msg.ContactLayer != 0 && msg.ContactLayer != 15)
                || (target.gameObject.layer != msg.ContactLayer && target.hitCollider?.gameObject.layer != msg.ContactLayer))
                return false;

            bool stuck = UnityEngine.Random.value < 0.85f;
            foreach (string upgrade in msg.WeaponUpgrades ?? Array.Empty<string>())
                if (upgrade == "itemUpgrade_shovel_doubleEdge" && UnityEngine.Random.value < 0.375f)
                    stuck = false;
            if (!stuck)
                return false;

            if (target.diesOnBeartrap)
            {
                target.getHit(100f, attacker, canCutInHalf: true, byPlayer: true, canInterrupt: true,
                    dontShowHealthBar: true);
            }
            else
            {
                target.effects?.activate(new InvItemEffect
                {
                    type = CharacterEffectType.immobilise,
                    duration = 8.5f + UnityEngine.Random.value,
                    interval = 0.25f,
                    modifier = 0.5f
                });
                target.getHit(8f, attacker, canCutInHalf: true, byPlayer: true, canInterrupt: true,
                    dontShowHealthBar: true);
                target.inBearTrap = true;
                target.startingInBearTrap = true;
            }
            return true;
        }

        /// <summary>
        /// Resolve client hit to a host Character: stable id first, then position+name
        /// (unsynced phantoms), then closest-by-name capped to match radius.
        /// </summary>
        private static Character ResolvePlayerAttackTarget(PlayerAttackMessage msg, Vector3 attackPos, Vector3 targetPos)
        {
            Character target = null;

            if (msg.TargetNameHash != 0)
            {
                target = CharacterTracker.FindByStableId(msg.TargetNameHash);
                if (target != null && AttackTargetNameMatches(target, msg.TargetName))
                    return target;
            }

            if (string.IsNullOrEmpty(msg.TargetName))
                return null;

            // A stale id must not leap to another wolf tens of meters away.
            // Unsynced hits (id 0) still use the wider name match.
            bool staleId = msg.TargetNameHash != 0;
            float matchR = staleId ? 12f : GameplayConstants.PlayerAttackNameMatchRadius;
            target = CharacterTracker.FindByPositionAndName(targetPos, msg.TargetName, matchR);
            if (target != null)
                return target;
            if (staleId)
                return null;

            // Wider ring still anchored at targetPos (not map-wide closest name).
            target = CharacterTracker.FindByPositionAndName(targetPos, msg.TargetName, matchR * 2.5f);
            if (target != null)
                return target;

            // Last resort: closest by name, but only if within match radius of reported pos.
            Character loose = CharacterTracker.FindClosestByName(msg.TargetName, targetPos);
            if (loose != null)
            {
                float dx = loose.transform.position.x - targetPos.x;
                float dz = loose.transform.position.z - targetPos.z;
                float dSq = dx * dx + dz * dz;
                if (dSq <= (matchR * 3f) * (matchR * 3f))
                    return loose;
            }

            return null;
        }

        private static bool AttackTargetNameMatches(Character target, string reportedName)
        {
            if (target == null || string.IsNullOrEmpty(reportedName))
                return false;
            string have = target.name ?? "";
            if (have.EndsWith("(Clone)", StringComparison.Ordinal))
                have = have.Substring(0, have.Length - 7);
            string want = reportedName;
            if (want.EndsWith("(Clone)", StringComparison.Ordinal))
                want = want.Substring(0, want.Length - 7);
            return string.Equals(have, want, StringComparison.OrdinalIgnoreCase);
        }

        internal void HandleDamagePlayer(DamagePlayerMessage msg)
        {
            // Targeted delivery only (SendToPlayer). FF / environmental gates are
            // enforced by senders (ProxyDamagePatch vs ExplosionFriendlyFirePatch).
            if (_net.Role != NetworkRole.Client) return;
            if (DeathStateTracker.LocalDown) return; // already dead (night or dream) — ignore late hits
            Player local = Player.Instance;
            if (local == null || !local.alive) return;

            int damage = SanitizePeerDamage(msg.Damage, "DamagePlayer");
            if (damage <= 0) return;

            EntitySyncLog.Damage(
                "[DamagePlayer] local took " + damage
                + " cut=" + msg.CanCutInHalf + " interrupt=" + msg.CanInterrupt
                + (msg.ShadowHit ? " shadow" : ""));
            if (msg.ShadowHit)
            {
                // Vanilla MeleeSensor with shadowSensor: flat, no armor, no interrupt.
                local.getHitByShadow(damage);
                SensorEffectCodec.Apply(local.effects, msg.Effects, "DamagePlayer");
                return;
            }
            // The victim's own getHit blood (none on a block) is the one splat everyone sees.
            Patches.HitscanBloodPatch.OwnHitDepth++;
            try
            {
                local.getHit(
                    damage,
                    null,
                    msg.CanCutInHalf,
                    byPlayer: false,
                    canInterrupt: msg.CanInterrupt,
                    normalHit: msg.NormalHit,
                    showRedScreen: msg.ShowRedScreen);
            }
            finally { Patches.HitscanBloodPatch.OwnHitDepth--; }
            // Vanilla MeleeSensor: after getHit, each sensor effect goes to Player.effects.activate.
            SensorEffectCodec.Apply(local.effects, msg.Effects, "DamagePlayer");
        }

        internal void HandleFriendlyFire(FriendlyFireMessage msg)
        {
            if (_net.Role != NetworkRole.Host) return;
            // FriendlyFire is Forwardable: every reject below also stops the raw relay.
            if (!SessionSettings.FriendlyFireEnabled)
            {
                _net.SuppressRelay();
                return;
            }

            int atkPlayerId = _net.CurrentReceivePlayerId;
            if (!CombatAuthorityPolicy.IsValidPlayerId(atkPlayerId)
                || (msg.AttackerPlayerId > 0 && msg.AttackerPlayerId != atkPlayerId))
            {
                RejectClientHit("ff-spoof:" + atkPlayerId,
                    "[FriendlyFire] rejected spoofed attacker id claimed="
                    + msg.AttackerPlayerId + " received=" + atkPlayerId);
                return;
            }

            int victimPlayerId = msg.VictimPlayerId;
            if (!CombatAuthorityPolicy.IsValidPlayerId(victimPlayerId)
                || !CombatAuthorityPolicy.IsFinitePosition(
                    msg.AttackerPosX, msg.AttackerPosY, msg.AttackerPosZ))
            {
                RejectClientHit("ff-malformed:" + atkPlayerId,
                    "[FriendlyFire] rejected malformed victim/position");
                return;
            }

            RemotePlayerProxy attackingProxy = _net.GetProxy(atkPlayerId);
            if (attackingProxy == null)
            {
                RejectClientHit("ff-noproxy:" + atkPlayerId,
                    "[FriendlyFire] rejected: no authoritative attacker proxy for p" + atkPlayerId);
                return;
            }

            if (!AttackerCanFight(atkPlayerId, attackingProxy, out string cannotFight))
            {
                RejectClientHit("ff-cannot:" + atkPlayerId,
                    "[FriendlyFire] rejected: p" + atkPlayerId + " is " + cannotFight);
                return;
            }

            // Use the host proxy for the actual attacker position. The reported
            // origin is only accepted as a bounded sanity check.
            Vector3 atkPos = attackingProxy.transform.position;
            if (!CombatAuthorityPolicy.IsWithinRange(
                    msg.AttackerPosX, msg.AttackerPosY, msg.AttackerPosZ,
                    atkPos.x, atkPos.y, atkPos.z,
                    GameplayConstants.MaxAttackerPositionDrift))
            {
                RejectClientHit("ff-range:" + atkPlayerId,
                    "[FriendlyFire] rejected attacker position outside authoritative range for p"
                    + atkPlayerId);
                return;
            }

            bool victimIsHost = victimPlayerId == _net.LocalPlayerId;
            RemotePlayerProxy victimProxyForRange = victimIsHost ? null : _net.GetProxy(victimPlayerId);
            if (!victimIsHost && victimProxyForRange == null)
            {
                RejectClientHit("ff-victim:" + victimPlayerId,
                    "[FriendlyFire] rejected unknown victim player " + victimPlayerId);
                return;
            }

            // Never apply FF to self (attacker == victim) from a bad packet.
            if (victimPlayerId == atkPlayerId)
            {
                _net.SuppressRelay();
                return;
            }

            Transform victimT = victimIsHost
                ? (Player.Instance != null ? Player.Instance.transform : null)
                : victimProxyForRange.transform;
            if (victimT != null)
            {
                float maxFf = GameplayConstants.MaxPlayerRangedAttackRange;
                if (Vector3.SqrMagnitude(victimT.position - atkPos) > maxFf * maxFf)
                {
                    RejectClientHit("ff-far:" + atkPlayerId,
                        "[FriendlyFire] rejected: victim p" + victimPlayerId + " out of range of p" + atkPlayerId);
                    return;
                }
            }

            // Night-dead victim: ignore further FF.
            if ((victimPlayerId > 0 && DeathStateTracker.IsRemoteDown(victimPlayerId))
                || ((victimPlayerId == _net.LocalPlayerId || victimPlayerId == 0) && DeathStateTracker.LocalDown))
            {
                _net.SuppressRelay();
                return;
            }

            int damage = SanitizePeerDamage(msg.Damage, "FriendlyFire");
            if (damage <= 0)
            {
                _net.SuppressRelay();
                return;
            }

            // Debounce only identical same-frame doubles (key includes damage).
            string debounceKey = atkPlayerId + "_" + victimPlayerId + "_" + damage;
            float now = Time.time;
            if (_ffDebounce.TryGetValue(debounceKey, out float last) && now - last < FriendlyFireDebounceSec)
            {
                _net.SuppressRelay();
                EntitySyncLog.CombatTrace("ff:deb",
                    "[FriendlyFire] debounced atk=" + atkPlayerId + "→vic=" + victimPlayerId
                    + " dmg=" + damage, 1f);
                return;
            }

            if (!TryConsumeBudget(atkPlayerId, damage, "FriendlyFire"))
            {
                _net.SuppressRelay();
                return;
            }
            _ffDebounce[debounceKey] = now;

            Transform atkTransform = attackingProxy.transform;

            if (victimIsHost)
            {
                Player host = Player.Instance;
                if (host == null) return;
                // The host's own getHit blood goes to everyone (one splat, none on a block).
                Patches.HitscanBloodPatch.OwnHitDepth++;
                try
                {
                    host.getHit(damage, atkTransform, msg.CanCutInHalf, byPlayer: true,
                        canInterrupt: msg.CanInterrupt, normalHit: msg.NormalHit);
                }
                finally { Patches.HitscanBloodPatch.OwnHitDepth--; }
                SensorEffectCodec.Apply(host.effects, msg.Effects, "FriendlyFire");
                EntitySyncLog.Damage(
                    "[FriendlyFire] host took " + damage + " from p" + atkPlayerId);
            }
            else
            {
                EntitySyncLog.Damage(
                    "[FriendlyFire] forward " + damage + " from p" + atkPlayerId
                    + " → victim p" + victimPlayerId);
                _net.SendToPlayer(victimPlayerId, NetMessageType.DamagePlayer, w =>
                {
                    new DamagePlayerMessage
                    {
                        Damage = damage,
                        AttackerPosX = atkPos.x,
                        AttackerPosY = atkPos.y,
                        AttackerPosZ = atkPos.z,
                        CanCutInHalf = msg.CanCutInHalf,
                        ShowRedScreen = true,
                        NormalHit = msg.NormalHit,
                        CanInterrupt = msg.CanInterrupt,
                        Effects = msg.Effects
                    }.Serialize(w);
                }, DeliveryMethod.ReliableOrdered);
            }
        }
    }
}
