using DWMPHorde;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Vanilla <c>waitToDamageAroundMe</c> only damages <see cref="Player.Instance"/>.
    /// With remotes present this is an AoE aura: every living body in falloff range
    /// takes the same vanilla formula; proxy hits relay via <see cref="ProxyDamagePatch"/>.
    /// Connected clients must not run the local presentation copy — that double-hits
    /// with host <c>DamagePlayer</c> when both bodies share the same aura.
    /// </summary>
    [HarmonyPatch(typeof(Character), "waitToDamageAroundMe")]
    public static class HostDamageAroundMePatch
    {
        private static bool Prefix(Character __instance)
        {
            var netRole = ModRuntime.Network;
            if (netRole == null || !netRole.IsConnected)
                return true;
            // Client presentation entities still start this routine in Character.Start;
            // host owns the aura via DamagePlayer / ProxyDamagePatch.
            if (netRole.Role == NetworkRole.Client)
                return false;
            if (netRole.Role != NetworkRole.Host)
                return true;
            if (!PlayerPositionManager.HasRemotePlayer)
                return true;
            if (__instance == null || !__instance.damagesAroundMe)
                return true;
            if (!__instance.alive || !__instance.gameObject.activeInHierarchy || Sync.NightVillage.IsHidden(__instance.gameObject))
                return false;

            float range = __instance.aroundMeDamageRange;
            if (range <= 0f)
                return false;

            Transform attacker = __instance.transform;
            string attackerScope = NightmareWorldPad.ScopeOf(attacker);
            int aroundDmg = __instance.aroundMeDamage;

            // Host body — same formula and shake/noise as vanilla.
            Player host = Player.Instance;
            if (host != null && host.alive && host._transform != null
                && NightmareWorldPad.ScopeOf(host._transform) == attackerScope)
            {
                float hostDist = Core.trueDistance(host._transform.position, attacker.position);
                if (hostDist <= range)
                {
                    float hostFalloff = (range / 2f - hostDist) / range;
                    if (hostFalloff > 0f)
                    {
                        host.getHit(
                            (float)aroundDmg * hostFalloff,
                            attacker,
                            CanCutInHalf: false,
                            byPlayer: false,
                            canInterrupt: false,
                            normalHit: false);
                    }
                    Singleton<CamMain>.Instance.shake(0.3f, (float)aroundDmg * hostFalloff);
                    Singleton<UI>.Instance.tweenNoise(
                        Mathf.Clamp(range / 4f / hostDist, 0.2f, 0.6f));
                }
            }

            // Every remote in falloff range (explosion-style multi-body), not just nearest.
            var net = ModRuntime.Network;
            if (net == null)
                return false;

            foreach (var proxy in net.GetAllProxies())
            {
                if (proxy == null || !Spectator.SpectatorModeController.IsPresent(proxy))
                    continue;
                if (NightmareWorldPad.ScopeOf(proxy.transform) != attackerScope)
                    continue;
                CharBase cb = proxy.CachedCharBase;
                if (cb == null || !cb.alive)
                    continue;
                if (DeathStateTracker.IsRemoteDown(proxy.PlayerId))
                    continue;

                float dist = Core.trueDistance(attacker.position, proxy.transform.position);
                if (dist > range)
                    continue;

                float falloff = (range / 2f - dist) / range;
                // Vanilla shakes and darkens the screen of a player anywhere in range (the host's
                // own above); that player's screen is on its own machine.
                ActorStoryFunctions.SendAuraShake(net, proxy.PlayerId, (float)aroundDmg * falloff,
                    Mathf.Clamp(range / 4f / Mathf.Max(dist, 0.01f), 0.2f, 0.6f));
                if (falloff <= 0f)
                    continue;

                // ProxyDamagePatch forwards CharBase.getHit → DamagePlayer to the peer.
                cb.getHit(
                    (float)aroundDmg * falloff,
                    attacker,
                    CanCutInHalf: false,
                    byPlayer: false,
                    canInterrupt: false,
                    normalHit: false);
            }

            return false;
        }
    }
}
