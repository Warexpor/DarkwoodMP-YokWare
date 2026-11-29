using DWMPHorde;
using DWMPHorde.Config;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// After any explosion runs on the host, damage remote proxies in the blast
    /// via targeted <see cref="NetMessageType.DamagePlayer"/> (never broadcast).
    ///
    /// Environmental blasts (barrels, gas) always hurt all players.
    /// Player-thrown explosives respect FriendlyFireEnabled for teammates, but
    /// the thrower always takes their own blast (vanilla self-damage).
    /// Host Player.Instance is already damaged by vanilla explode().
    /// </summary>
    [HarmonyPatch(typeof(Explodes), "explode")]
    public static class ExplosionFriendlyFirePatch
    {
        // Per-call state (not statics): chained explosions nest explode() inside explode().
        private struct State
        {
            public bool Host;
            public bool OrigAffectsPlayer;
        }

        // Vanilla explode() hurts Player.Instance directly (getHit, status effect, possible death),
        // and the proxy loop below cannot spare it. For an FF-off blast thrown by a remote
        // teammate the host player must not be hit at all, so vanilla is told not to affect the
        // player for this call instead of rolling back health afterwards (which could not undo the
        // hit reaction, the effect, or a death).
        private static void Prefix(Explodes __instance, ref State __state)
        {
            __state = default;
            // Nesting depth so an enemy throw's blast is not read as its direct hit.
            DefenderAttackContext.ExplodeDepth++;
            if (__instance == null) return;
            var net = ModRuntime.Network;
            if (net == null || net.Role != NetworkRole.Host || !net.IsConnected) return;

            __state.Host = true;
            __state.OrigAffectsPlayer = __instance.affectsPlayer;
            if (!__instance.affectsPlayer) return;

            Transform source = ResolveSpawnSource(__instance);
            if (!IsPlayerSourced(source, net)) return;
            bool ffEnabled = SessionSettings.FriendlyFireEnabled;
            if (ffEnabled) return;
            int throwerPlayerId = ResolveSourcePlayerId(source, net);
            if (throwerPlayerId > 0 && throwerPlayerId != net.LocalPlayerId)
            {
                __instance.affectsPlayer = false;
                ModRuntime.LegacyInfo("[ExplosionFF] FF-off remote throw: host player spared from blast");
            }
        }

        // Finalizer (not Postfix): affectsPlayer must be handed back even if explode throws.
        private static void Finalizer(Explodes __instance, State __state)
        {
            if (DefenderAttackContext.ExplodeDepth > 0)
                DefenderAttackContext.ExplodeDepth--;
            if (__state.Host && __instance != null)
                __instance.affectsPlayer = __state.OrigAffectsPlayer;
        }

        private static void Postfix(Explodes __instance, State __state)
        {
            if (!__state.Host) return;
            if (!NetGuard.Host(out var net)) return;
            if (!net.IsConnected) return;
            if (__instance == null) return;
            if (!__state.OrigAffectsPlayer) return;
            if (__instance.radius <= 0f || __instance.damage <= 0f) return;

            try
            {
                if (__instance.transform == null) return;
            }
            catch (System.Exception ex)
            {
                ModRuntime.Log?.LogWarning("[ExplosionFF] transform check failed: " + ex.Message);
                return;
            }

            Transform source = ResolveSpawnSource(__instance);
            bool playerSourced = IsPlayerSourced(source, net);
            int throwerPlayerId = playerSourced ? ResolveSourcePlayerId(source, net) : 0;
            bool ffEnabled = SessionSettings.FriendlyFireEnabled;

            Vector3 blastPos = __instance.transform.position;
            float radius = __instance.radius;
            float baseDamage = __instance.damage;
            SensorEffectWire[] blastEffects = __instance.hasEffect && __instance.effect != null
                ? SensorEffectCodec.ToWire(new System.Collections.Generic.List<InvItemEffect> { __instance.effect })
                : null;
            bool mutator14 = InstalledGame.IsNightmare && Core.currentProfile?.int4 == 14;
            if (mutator14)
            {
                var list = blastEffects != null
                    ? new System.Collections.Generic.List<SensorEffectWire>(blastEffects)
                    : new System.Collections.Generic.List<SensorEffectWire>(1);
                list.Add(new SensorEffectWire
                {
                    Type = (int)CharacterEffectType.speed,
                    Duration = 20f,
                    Modifier = 0.75f
                });
                blastEffects = list.ToArray();
            }

            foreach (var proxy in net.GetAllProxies())
            {
                if (proxy == null) continue;

                CharBase proxyCb = proxy.CachedCharBase;
                if (proxyCb != null && !proxyCb.alive)
                    continue;
                if (DeathStateTracker.IsRemoteDown(proxy.PlayerId))
                    continue;

                // Player-thrown: when FF is off, only the thrower takes proxy damage
                // (teammates are spared). Environmental blasts hit everyone.
                if (playerSourced && !ffEnabled && throwerPlayerId > 0 && proxy.PlayerId != throwerPlayerId)
                    continue;

                Transform proxyT = proxy.transform;
                // Vanilla falloff is on the flat distance (Core.trueDistance), not 3D.
                float dist = Core.trueDistance(blastPos, proxyT.position);
                if (dist > radius) continue;

                if (!Core.canSee(__instance.transform, proxyT)) continue;

                float falloff = (radius - dist) / radius;
                if (falloff <= 0f) continue;

                bool blastSweater = InstalledGame.IsNightmare
                    && (net.GetOrCreateState(proxy.PlayerId).NightmareFlags & PlayerStateMessage.NightmareFlagBlastSweater) != 0;
                float rnScale = InstalledGame.IsNightmare ? (blastSweater ? 0.45f : 0.70f) : 1f;
                int damage = Mathf.Max(1, Mathf.RoundToInt(baseDamage * rnScale * falloff));
                // Match peer attack clamp so griefy/exploding stacks stay bounded.
                int max = ModConfig.MaxPeerDamage != null ? ModConfig.MaxPeerDamage.Value : 200;
                if (max < 1) max = 1;
                if (damage > max) damage = max;

                Vector3 pos = proxyT.position;
                net.SendDamagePlayer(proxy.PlayerId, new DamagePlayerMessage
                {
                    Damage = damage,
                    AttackerPosX = pos.x,
                    AttackerPosY = pos.y,
                    AttackerPosZ = pos.z,
                    ShowRedScreen = true,
                    NormalHit = true,
                    CanInterrupt = true,
                    // Vanilla explode() also puts the blast's effect (burn, stun, ...) on the player.
                    Effects = blastEffects
                });
                if (mutator14)
                {
                    net.SendToPlayer(proxy.PlayerId, NetMessageType.PlayerSpecial,
                        w => new PlayerSpecialMessage { Method = NightmareBlastMutator14Method }.Serialize(w),
                        LiteNetLib.DeliveryMethod.ReliableOrdered);
                }
                ModRuntime.LegacyInfo(
                    $"[ExplosionFF] blast at {blastPos} → player {proxy.PlayerId} dmg={damage} " +
                    $"(playerSourced={playerSourced} ff={ffEnabled} thrower={throwerPlayerId})");
            }
        }

        internal const string NightmareBlastMutator14Method = "NightmareBlastMutator14";

        internal static void ApplyLocalMutator14BlastDrain()
        {
            Player p = Player.Instance;
            if (p?.Hotbar?.slots == null)
                return;
            for (int i = 0; i < p.Hotbar.slots.Count; i++)
            {
                InvItemClass item = p.Hotbar.slots[i]?.invItem;
                if (item?.baseClass != null && item.baseClass.hasDurability && !item.baseClass.isArmor
                    && item.durability > 0f && UnityEngine.Random.Range(0f, 1f) < 0.5f)
                    item.drainDurability(item.baseClass.maxDurability * 0.1f);
            }
        }

        internal static Transform ResolveSpawnSource(Explodes expl)
        {
            if (expl.objectThatSpawnedMe != null)
                return expl.objectThatSpawnedMe;
            ThrownItem ti = expl.GetComponent<ThrownItem>();
            if (ti != null && ti.objectThatSpawnedMe != null)
                return ti.objectThatSpawnedMe;
            return null;
        }

        internal static bool IsPlayerSourced(Transform source, LanNetworkManager net)
        {
            if (source == null) return false;
            if (Player.Instance != null)
            {
                Transform pt = Player.Instance.transform;
                if (source == pt || source.IsChildOf(pt))
                    return true;
            }
            return source.GetComponentInParent<RemotePlayerProxy>() != null;
        }

        internal static int ResolveSourcePlayerId(Transform source, LanNetworkManager net)
        {
            if (source == null || net == null) return 0;
            if (Player.Instance != null)
            {
                Transform pt = Player.Instance.transform;
                if (source == pt || source.IsChildOf(pt))
                    return net.LocalPlayerId;
            }
            RemotePlayerProxy proxy = source.GetComponentInParent<RemotePlayerProxy>();
            return proxy != null ? proxy.PlayerId : 0;
        }
    }
}
