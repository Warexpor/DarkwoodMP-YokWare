using DWMPHorde;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

/// <summary>
/// Forwards damage received by the remote proxy (RemotePlayerProxy CharBase.getHit)
/// to the actual player on the other peer. Host sends DamagePlayerMessage,
/// client sends FriendlyFireMessage.
/// </summary>
namespace DWMPHorde.Patches
{
    /// <summary>Forwards damage from the remote proxy (on either host or client) to the other peer via DamagePlayer/FriendlyFire message.</summary>
    [HarmonyPatch(typeof(CharBase), "getHit",
        typeof(float), typeof(Transform),
        typeof(bool), typeof(bool), typeof(bool),
        typeof(bool), typeof(bool), typeof(bool), typeof(bool))]
    public static class ProxyDamagePatch
    {
        private static bool Prefix(CharBase __instance, object[] __args)
        {
            float damage = (float)__args[0];
            Transform attackerTransform = (Transform)__args[1];
            bool CanCutInHalf = (bool)__args[2];
            bool byPlayer = (bool)__args[3];
            bool canInterrupt = __args.Length > 4 && (bool)__args[4];
            bool normalHit = __args.Length <= 5 || (bool)__args[5];
            bool showRedScreen = __args.Length > 6 && (bool)__args[6];

            RemotePlayerProxy proxy = __instance.GetComponent<RemotePlayerProxy>();
            var net = ModRuntime.Network;
            if (proxy == null)
            {
                // The local player in someone else's fire, friendly fire off.
                if (net != null && net.IsConnected && FlameOriginContext.Hitting >= 0
                    && Player.Instance != null && __instance.gameObject == Player.Instance.gameObject
                    && FlameOriginContext.SparedByFriendlyFire(net.LocalPlayerId))
                    return false;
                return true;
            }

            if (net == null || net.Role == NetworkRole.Offline) return true;

            // Night-dead or absent/different-pad peer: never forward damage to a parked proxy.
            if (DeathStateTracker.IsRemoteDown(proxy.PlayerId))
                return false;
            if (!Spectator.SpectatorModeController.IsPresent(proxy))
                return false;
            if (attackerTransform != null
                && NightmareWorldPad.ScopeOf(attackerTransform) != NightmareWorldPad.ScopeOf(proxy.transform))
                return false;
            CharBase proxyCb = proxy.CachedCharBase;
            if (proxyCb != null && !proxyCb.alive)
                return false;

            // Host enemy throw landing on this stand-in: that player's own client re-creates
            // the throw and decides the direct hit (EnemyAttack). Its blast stays host-decided.
            if (net.Role == NetworkRole.Host && DefenderAttackContext.IsHostThrownDirectHit)
                return false;

            // Player-sourced vs AI/env:
            // - Melee: byPlayer=true (MeleeSensor)
            // - Player projectile: attackerTransform null + player bullet flag
            //   (Bullet.onCollide hardcodes byPlayer=false; player bullets leave objectThatSpawnedMe null)
            // - AI melee: byPlayer=false, attackerTransform = enemy (NOT player FF)
            // Do NOT treat all null-attacker hits as FF — that blocked env damage when FF off.
            bool isPlayerProjectile = !byPlayer && attackerTransform == null
                && TraverseHack.IsInsidePlayerBulletCollision;
            bool isPlayerRoot = attackerTransform != null && Player.Instance != null
                && (attackerTransform == Player.Instance.transform
                    || attackerTransform.IsChildOf(Player.Instance.transform));
            bool isProxyAttacker = attackerTransform != null
                && attackerTransform.GetComponentInParent<RemotePlayerProxy>() != null;
            bool isPlayerSourced = byPlayer || isPlayerProjectile || isPlayerRoot || isProxyAttacker;
            // Fire contact claims byPlayer for every flame: decide by who started that fire.
            if (FlameOriginContext.Hitting >= 0)
                isPlayerSourced = FlameOriginContext.Hitting > 0 && FlameOriginContext.Hitting != proxy.PlayerId;

            if (isPlayerSourced && !SessionSettings.FriendlyFireEnabled)
            {
                EntitySyncLog.Damage(
                    "[ProxyDmg] FF off — block " + damage + " on proxy p" + proxy.PlayerId);
                return false;
            }

            // Player FF / bullets: force red screen. AI AoE keeps caller's showRedScreen
            // (vanilla damagesAroundMe uses normalHit=false, showRed=false).
            if (isPlayerSourced)
                showRedScreen = true;

            Vector3 atkPos = attackerTransform != null
                ? attackerTransform.position
                : proxy.transform.position;
            int dmg = Mathf.Max(1, Mathf.RoundToInt(damage));
            int attackerId = ProxyCombatRelay.ResolveAttackerPlayerId(attackerTransform, net.LocalPlayerId);
            ProxyCombatRelay.MarkGetHitRelay(attackerId, proxy.PlayerId);

            if (net.Role == NetworkRole.Host)
            {
                net.SendToPlayer(proxy.PlayerId, NetMessageType.DamagePlayer, w =>
                {
                    new DamagePlayerMessage
                    {
                        Damage = dmg,
                        AttackerPosX = atkPos.x,
                        AttackerPosY = atkPos.y,
                        AttackerPosZ = atkPos.z,
                        CanCutInHalf = CanCutInHalf,
                        ShowRedScreen = showRedScreen,
                        NormalHit = normalHit,
                        CanInterrupt = canInterrupt
                    }.Serialize(w);
                }, DeliveryMethod.ReliableOrdered);

                EntitySyncLog.Damage(
                    "[ProxyDmg] host→client p" + proxy.PlayerId + " dmg=" + dmg
                    + " playerSourced=" + isPlayerSourced + " normalHit=" + normalHit
                    + " atk=" + (attackerTransform != null ? attackerTransform.name : "-")
                    + (FlameOriginContext.Hitting >= 0 ? " flame=" + FlameOriginContext.Hitting : ""));
            }
            else
            {
                int localId = net.LocalPlayerId;
                net.Send(NetMessageType.FriendlyFire, w =>
                {
                    new FriendlyFireMessage
                    {
                        Damage = dmg,
                        AttackerPosX = atkPos.x,
                        AttackerPosY = atkPos.y,
                        AttackerPosZ = atkPos.z,
                        CanCutInHalf = CanCutInHalf,
                        AttackerPlayerId = localId,
                        VictimPlayerId = proxy.PlayerId,
                        CanInterrupt = canInterrupt,
                        NormalHit = normalHit
                    }.Serialize(w);
                }, DeliveryMethod.ReliableOrdered);

                EntitySyncLog.Damage(
                    "[ProxyDmg] client→host FF victim=p" + proxy.PlayerId + " dmg=" + dmg
                    + " atk=p" + localId);
            }

            return false;
        }
    }
}
