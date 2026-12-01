using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;
using DWMPHorde.Logging;

namespace DWMPHorde.Sync
{
    /// <summary>
    /// ShadowArmor health is host-authoritative (world Items + pos-keyed Character armor).
    /// The host broadcasts absolute state; a client only asks the host to apply the damage
    /// its own damageMe dealt (<see cref="ModeDamageRequest"/>) and never breaks an armor
    /// itself. <see cref="ShadowArmorStateMessage.Destroyed"/> carries the mode.
    /// </summary>
    internal static class ShadowArmorSyncHelpers
    {
        /// <summary>Host absolute state: alive with Health / MaxHealth.</summary>
        internal const byte ModeAlive = 0;
        /// <summary>Host absolute state: destroyed (apply die).</summary>
        internal const byte ModeDestroyed = 1;
        /// <summary>Client → host: Health is a damage amount to apply on the host's armor.</summary>
        internal const byte ModeDamageRequest = 2;

        internal static ShadowArmorStateMessage BuildMessage(ShadowArmor armor, bool destroyed)
        {
            Vector3 p = armor.transform.position;
            float maxHp = armor.maxHealth > 0f ? armor.maxHealth : 100f;
            // destHealth is the authority target; health lerps toward it in Update.
            float dest = Traverse.Create(armor).Field("destHealth").GetValue<float>();
            float hp = destroyed ? 0f : Mathf.Min(armor.health, dest);
            return new ShadowArmorStateMessage
            {
                PosX = Mathf.Round(p.x * 10f) / 10f,
                PosY = Mathf.Round(p.y * 10f) / 10f,
                PosZ = Mathf.Round(p.z * 10f) / 10f,
                Health = Mathf.Max(0f, hp),
                MaxHealth = maxHp,
                Destroyed = destroyed ? ModeDestroyed : ModeAlive,
                EntityId = WearerId(armor)
            };
        }

        /// <summary>The stable id of the creature wearing <paramref name="armor"/>, or 0.</summary>
        internal static short WearerId(ShadowArmor armor)
        {
            Character c = armor != null ? armor.GetComponentInParent<Character>() : null;
            return c != null ? CharacterTracker.GetStableId(c) : (short)0;
        }

        internal static bool IsSharedArmor(ShadowArmor armor)
            => armor != null && armor.GetComponentInParent<Player>() == null
                && armor.GetComponentInParent<Players.RemotePlayerProxy>() == null
                && !PersonalPads.Contains(armor.transform);

        /// <summary>A connected client's own (not network-applied) armor damage / break.</summary>
        internal static bool IsClientLocalAction(ShadowArmor armor)
        {
            var net = ModRuntime.Network;
            return net != null && net.IsConnected && net.Role == NetworkRole.Client
                && !LanNetworkManager.IsApplyingRemoteState && !TraverseHack.ApplyingFromNetwork
                && IsSharedArmor(armor);
        }

        internal static float ReadDestHealth(ShadowArmor armor)
            => Traverse.Create(armor).Field("destHealth").GetValue<float>();

        /// <summary>Host only: broadcast the armor's absolute state.</summary>
        internal static void SendState(ShadowArmor armor, bool destroyed, string reason)
        {
            if (ModRuntime.Network == null || !ModRuntime.Network.IsConnected
                || ModRuntime.Network.Role != NetworkRole.Host)
                return;
            if (LanNetworkManager.IsApplyingRemoteState || TraverseHack.ApplyingFromNetwork || !IsSharedArmor(armor))
                return;

            // Character-owned armor: still sync by pos for HP bar; do not touch
            // Character / entity combat authority on apply (handlers only set ShadowArmor).
            var msg = BuildMessage(armor, destroyed);
            ModRuntime.Network.Broadcast(NetMessageType.ShadowArmorState,
                w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
            ModRuntime.LegacyInfo(
                $"[ShadowArmorSync] send {reason} at ({msg.PosX:F1},{msg.PosZ:F1}) " +
                $"health={msg.Health:F1}/{msg.MaxHealth:F1} destroyed={destroyed}");
        }

        /// <summary>Client: ask the host to apply <paramref name="damage"/> to this armor.</summary>
        internal static void SendDamageRequest(ShadowArmor armor, float damage)
        {
            if (armor == null || !(damage > 0f)) return;
            Vector3 p = armor.transform.position;
            var msg = new ShadowArmorStateMessage
            {
                PosX = Mathf.Round(p.x * 10f) / 10f,
                PosY = Mathf.Round(p.y * 10f) / 10f,
                PosZ = Mathf.Round(p.z * 10f) / 10f,
                Health = damage,
                MaxHealth = armor.maxHealth,
                Destroyed = ModeDamageRequest,
                EntityId = WearerId(armor)
            };
            ModRuntime.Network.Broadcast(NetMessageType.ShadowArmorState,
                w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
            ModRuntime.LegacyInfo(
                $"[ShadowArmorSync] damage request {damage:F1} at ({msg.PosX:F1},{msg.PosZ:F1})");
        }
    }

    [HarmonyPatch(typeof(ShadowArmor), "Start")]
    internal static class NightmareCreatureArmorStartPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Postfix(ShadowArmor __instance)
        {
            Character wearer = __instance.GetComponentInParent<Character>();
            if (wearer == null)
                return;
            // The overhaul can attach armor after Character.init already cached the wearable.
            if (wearer.shadowArmor == null)
                wearer.shadowArmor = __instance;
            if (!Core.loadingGame && Core.worldGenFinished() && NetGuard.ConnectedHost(out _)
                && CharacterTracker.GetStableId(wearer) > 0)
                ShadowArmorSyncHelpers.SendState(__instance, destroyed: false, "creature spawn");
        }
    }

    /// <summary>Melee / light damageMe. Host broadcasts absolute state; a client sends the damage it dealt.</summary>
    [HarmonyPatch(typeof(ShadowArmor), "damageMe")]
    public static class ShadowArmorDamageMeSyncPatch
    {
        // __state: client's destHealth before the hit; -1 when this is not a client-local hit.
        private static bool Prefix(ShadowArmor __instance, bool __1, out float __state)
        {
            __state = -1f;
            if (__instance == null || !ShadowArmorSyncHelpers.IsClientLocalAction(__instance)) return true;
            // In both game editions, only the light and burn scan calls damageMe without a hit sound.
            // The host already runs that scan, including logic light from remote flashlights.
            if (!__1) return false;
            try { __state = Mathf.Max(0f, ShadowArmorSyncHelpers.ReadDestHealth(__instance)); }
            catch (System.Exception ex) { ModLog.Swallowed(ex); __state = -1f; }
            return true;
        }

        private static void Postfix(ShadowArmor __instance, float __state)
        {
            if (__instance == null) return;
            if (__state >= 0f)
            {
                float after;
                try { after = ShadowArmorSyncHelpers.ReadDestHealth(__instance); }
                catch (System.Exception ex) { ModLog.Swallowed(ex); return; }
                float dealt = __state - Mathf.Max(0f, after);
                if (dealt > 0f)
                    ShadowArmorSyncHelpers.SendDamageRequest(__instance, dealt);
                return;
            }
            // Nightmare melee can call die inside damageMe. That break already sent the final state.
            if (__instance.health > 0f)
                ShadowArmorSyncHelpers.SendState(__instance, destroyed: false, "damageMe");
        }
    }

    /// <summary>
    /// Armor break. A connected client never breaks an armor on its own: the host breaks it
    /// when its own health reaches 0 and broadcasts the destroyed state. Host Prefix captures
    /// the state so the Postfix can still read the transform.
    /// </summary>
    [HarmonyPatch(typeof(ShadowArmor), "die")]
    public static class ShadowArmorDieSyncPatch
    {
        private static bool Prefix(ShadowArmor __instance, out ShadowArmorStateMessage __state)
        {
            __state = default;
            if (__instance == null) return true;
            if (ShadowArmorSyncHelpers.IsClientLocalAction(__instance))
                return false;
            if (LanNetworkManager.IsApplyingRemoteState || TraverseHack.ApplyingFromNetwork
                || !ShadowArmorSyncHelpers.IsSharedArmor(__instance))
                return true;
            __state = ShadowArmorSyncHelpers.BuildMessage(__instance, destroyed: true);
            return true;
        }

        private static void Postfix(ShadowArmor __instance, ShadowArmorStateMessage __state)
        {
            // Prefix left the mode at ModeAlive when skipped (remote apply / client / null).
            if (__state.Destroyed != ShadowArmorSyncHelpers.ModeDestroyed) return;
            if (ModRuntime.Network == null || !ModRuntime.Network.IsConnected
                || ModRuntime.Network.Role != NetworkRole.Host)
                return;

            ModRuntime.Network.Broadcast(NetMessageType.ShadowArmorState,
                w => __state.Serialize(w), DeliveryMethod.ReliableOrdered);
            ModRuntime.LegacyInfo(
                $"[ShadowArmorSync] send die at ({__state.PosX:F1},{__state.PosZ:F1})");
        }
    }

    /// <summary>
    /// Visual and state mirror for player-worn ShadowArmor (Reoccurring Nightmare specialAttack)
    /// on RemotePlayerProxy. Driven by PlayerStateMessage.ShadowArmorHealth so live peers and
    /// late-joiners see the particles and host combat/aggro checks see the wearer's armor HP.
    /// </summary>
    internal static class NightmarePlayerShadowArmorSync
    {
        private static readonly AccessTools.FieldRef<ShadowArmor, float> DestHealthRef =
            AccessTools.FieldRefAccess<ShadowArmor, float>("destHealth"); // process-scoped: cached reflection handle

        internal static void SyncProxyArmor(Players.RemotePlayerProxy proxy, float armorHealth)
        {
            if (proxy == null || !InstalledGame.NightmareCoopEnabled)
                return;

            ShadowArmor existing = proxy.GetComponent<ShadowArmor>();
            if (armorHealth > 0f)
            {
                if (existing == null)
                {
                    bool prev = TraverseHack.GetExplicitFlag();
                    TraverseHack.SetExplicitFlag(true);
                    try
                    {
                        existing = proxy.gameObject.AddComponent<ShadowArmor>();
                        existing.maxHealth = Mathf.Max(100f, armorHealth);
                        existing.health = armorHealth;
                        DestHealthRef(existing) = armorHealth;
                    }
                    finally
                    {
                        TraverseHack.SetExplicitFlag(prev);
                    }
                }
                else
                {
                    existing.health = armorHealth;
                    DestHealthRef(existing) = armorHealth;
                }

                if (proxy.CachedCharBase != null)
                    proxy.CachedCharBase.shadowArmor = existing;
            }
            else if (existing != null)
            {
                ClearProxyArmor(proxy, existing);
            }
        }

        private static void ClearProxyArmor(Players.RemotePlayerProxy proxy, ShadowArmor armor)
        {
            try
            {
                if (armor.damageAO != null)
                {
                    armor.damageAO.Stop(0.5f);
                    armor.damageAO = null;
                }
                if (armor.damageGO != null)
                {
                    UnityEngine.Object.Destroy(armor.damageGO);
                    armor.damageGO = null;
                }
                if (armor.effectGO != null)
                {
                    UnityEngine.Object.Destroy(armor.effectGO);
                    armor.effectGO = null;
                }
                if (proxy.CachedCharBase != null && proxy.CachedCharBase.shadowArmor == armor)
                    proxy.CachedCharBase.shadowArmor = null;
                UnityEngine.Object.Destroy(armor);
            }
            catch (System.Exception ex)
            {
                ModLog.Swallowed(ex);
            }
        }
    }

    [HarmonyPatch(typeof(ShadowArmor), nameof(ShadowArmor.checkIfInLight))]
    internal static class NightmareProxyShadowArmorLightSuppressPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(ShadowArmor __instance)
            => __instance == null || __instance.GetComponent<Players.RemotePlayerProxy>() == null;
    }

    [HarmonyPatch(typeof(ShadowArmor), nameof(ShadowArmor.Update))]
    internal static class NightmareProxyShadowArmorUpdateSuppressPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(ShadowArmor __instance)
            => __instance == null || __instance.GetComponent<Players.RemotePlayerProxy>() == null;
    }
}
