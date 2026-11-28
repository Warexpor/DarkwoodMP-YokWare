using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Host-authoritative timed clock holds for Reoccurring Nightmare's intentional timeFreeze
    /// sources (Navigator skill, qualifying mushrooms, Mutator 8 streak), distinct from
    /// morning freeze and personal holds like the Wolf's trap.
    /// </summary>
    internal static class NightmareClockHold
    {
        internal const string MessagePrefix = "NightmareClockHold:";

        private static readonly Dictionary<int, float> HostHolds = new Dictionary<int, float>(4); // reset-in: Reset
        private static readonly List<int> StaleIds = new List<int>(4); // process-scoped: scratch
        private static bool _localHoldActive; // reset-in: Reset
        private static int _intentionalScopeDepth; // process-scoped: unwound in Finalizer

        internal static void Reset()
        {
            HostHolds.Clear();
            StaleIds.Clear();
            _localHoldActive = false;
            _intentionalScopeDepth = 0;
        }

        internal static void BeginIntentionalScope() => _intentionalScopeDepth++;

        internal static void EndIntentionalScope()
        {
            if (_intentionalScopeDepth > 0)
                _intentionalScopeDepth--;
        }

        internal static bool InIntentionalScope => _intentionalScopeDepth > 0;

        internal static void OnLocalActivated(float duration)
        {
            if (!InstalledGame.NightmareCoopEnabled)
                return;
            float clamped = Mathf.Clamp(duration, 1f, NightmareCampaignPolicy.MaxClockHoldSeconds);
            _localHoldActive = true;
            if (NetGuard.ConnectedHost(out LanNetworkManager hostNet))
            {
                HostHolds[hostNet.LocalPlayerId] = Time.unscaledTime + clamped;
                return;
            }
            LanNetworkManager net = ModRuntime.Network;
            if (net != null && net.Role == NetworkRole.Client && net.IsConnected)
            {
                var msg = new PlayerSpecialMessage
                {
                    Method = MessagePrefix + clamped.ToString("0.##", CultureInfo.InvariantCulture)
                };
                net.Send(NetMessageType.PlayerSpecial, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
            }
        }

        internal static void OnLocalRemoved()
        {
            if (!_localHoldActive)
                return;
            _localHoldActive = false;
            if (NetGuard.ConnectedHost(out LanNetworkManager hostNet))
            {
                HostHolds.Remove(hostNet.LocalPlayerId);
                return;
            }
            LanNetworkManager net = ModRuntime.Network;
            if (net != null && net.Role == NetworkRole.Client && net.IsConnected)
            {
                var msg = new PlayerSpecialMessage { Method = MessagePrefix + "0" };
                net.Send(NetMessageType.PlayerSpecial, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
            }
        }

        internal static bool HandleClientMessage(LanNetworkManager net, string method)
        {
            if (net == null || net.Role != NetworkRole.Host || !InstalledGame.NightmareCoopEnabled
                || method == null || !method.StartsWith(MessagePrefix, StringComparison.Ordinal))
                return false;
            int sender = net.CurrentReceivePlayerId;
            if (sender <= 0 || !net.IsPeerReadyForGameplay(sender))
                return true;
            string payload = method.Substring(MessagePrefix.Length);
            if (!NightmareCampaignPolicy.TryParseClockHoldSeconds(payload, out float seconds))
                return true;
            if (seconds <= 0f)
            {
                HostHolds.Remove(sender);
                return true;
            }
            RemotePlayerProxy proxy = net.GetProxy(sender);
            if (proxy == null || proxy.CachedCharBase?.alive != true)
                return true;
            HostHolds[sender] = Time.unscaledTime + seconds;
            return true;
        }

        internal static bool HasActiveHold()
        {
            if (!InstalledGame.NightmareCoopEnabled || HostHolds.Count == 0
                || !NetGuard.ConnectedHost(out LanNetworkManager net))
                return false;
            float now = Time.unscaledTime;
            StaleIds.Clear();
            foreach (var kvp in HostHolds)
            {
                bool alive;
                if (kvp.Key == net.LocalPlayerId)
                {
                    Player local = Player.Instance;
                    alive = local != null && local.alive && !DeathStateTracker.LocalNightDeath
                        && local.effects != null && local.effects.hasEffectType(CharacterEffectType.timeFreeze);
                }
                else
                {
                    RemotePlayerProxy proxy = net.GetProxy(kvp.Key);
                    alive = net.IsPeerReadyForGameplay(kvp.Key) && proxy != null
                        && proxy.CachedCharBase?.alive == true && !DeathStateTracker.IsRemoteDown(kvp.Key);
                }
                if (!alive || !NightmareCampaignPolicy.IsClockHoldActive(kvp.Value, now))
                    StaleIds.Add(kvp.Key);
            }
            for (int i = 0; i < StaleIds.Count; i++)
                HostHolds.Remove(StaleIds[i]);
            StaleIds.Clear();
            return HostHolds.Count > 0;
        }
    }

    [HarmonyPatch(typeof(PlayerSkill), nameof(PlayerSkill.activate))]
    internal static class NightmareNavigatorScopePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(PlayerSkill __instance, out bool __state)
        {
            __state = __instance != null && __instance.gameObject.name == "navigator";
            if (__state)
                NightmareClockHold.BeginIntentionalScope();
        }

        private static Exception Finalizer(bool __state, Exception __exception)
        {
            if (__state)
                NightmareClockHold.EndIntentionalScope();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(InvItemClass), nameof(InvItemClass.use), typeof(bool))]
    internal static class NightmareMushroomFreezeScopePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(InvItemClass __instance, out bool __state)
        {
            __state = __instance?.baseClass != null && __instance.baseClass.isExpItem;
            if (__state)
                NightmareClockHold.BeginIntentionalScope();
        }

        private static Exception Finalizer(bool __state, Exception __exception)
        {
            if (__state)
                NightmareClockHold.EndIntentionalScope();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.getHit),
        new[] { typeof(float), typeof(Transform), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool) })]
    internal static class NightmareMutator8FreezeScopePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(out bool __state)
        {
            __state = Core.currentProfile?.int4 == 8 && !ClientWorldHelper.IsClient;
            if (__state)
                NightmareClockHold.BeginIntentionalScope();
        }

        private static Exception Finalizer(bool __state, Exception __exception)
        {
            if (__state)
                NightmareClockHold.EndIntentionalScope();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(CharacterEffects), nameof(CharacterEffects.activate), typeof(InvItemEffect))]
    internal static class NightmareClockHoldActivatePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Postfix(CharacterEffects __instance, InvItemEffect __0)
        {
            if (!NightmareClockHold.InIntentionalScope || __0 == null || __0.type != CharacterEffectType.timeFreeze)
                return;
            Player player = Player.Instance;
            if (player == null || __instance != player.effects)
                return;
            NightmareClockHold.OnLocalActivated(__0.duration);
        }
    }

    [HarmonyPatch(typeof(CharacterEffect), nameof(CharacterEffect.remove))]
    internal static class NightmareClockHoldRemovePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(CharacterEffect __instance)
        {
            if (__instance == null || __instance.type != CharacterEffectType.timeFreeze)
                return;
            Player player = Player.Instance;
            if (player == null || __instance.gameObject != player.gameObject)
                return;
            NightmareClockHold.OnLocalRemoved();
        }
    }

    /// <summary>
    /// Suppresses client-side Talking Tree burning-villager spawns in waitToSpawnCharacter
    /// and routes host spawns to an eligible living overworld player when the host is away.
    /// </summary>
    [HarmonyPatch]
    internal static class NightmareWaitToSpawnCharacterPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static MethodBase TargetMethod()
            => AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(CharacterSpawner), "waitToSpawnCharacter"));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo spawnAround = AccessTools.Method(typeof(CharacterSpawner), nameof(CharacterSpawner.spawnCharacterAround));
            MethodInfo replacement = AccessTools.Method(typeof(NightmareWaitToSpawnCharacterPatch), nameof(SpawnBurningVillager));
            int matches = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(spawnAround))
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = replacement;
                matches++;
            }
            if (matches != 1)
                throw new InvalidOperationException("Nightmare waitToSpawnCharacter expected 1 spawnCharacterAround, found " + matches);
            return code;
        }

        private static Character SpawnBurningVillager(CharacterSpawner spawner, GameObject destGO, Vector3 offset,
            float distance, string type, bool nocturnal, bool attackPlayer, bool relentlessPursuit, bool canSpawnInside)
        {
            if (ClientWorldHelper.IsClient || NightmareClockHold.HasActiveHold())
                return null;
            GameObject target = destGO;
            bool remote = false;
            if (NetGuard.ConnectedHost(out LanNetworkManager net) && !HostSharedClockPatch.LocalInOpenWorld())
            {
                RemotePlayerProxy chosen = null;
                int count = 0;
                foreach (RemotePlayerProxy proxy in net.GetAllProxies())
                {
                    if (NightmareDarkDayAuthorityPatch.IsOverworldPeer(net, proxy)
                        && !proxy.RemoteInEpilogue
                        && UnityEngine.Random.Range(0, ++count) == 0)
                        chosen = proxy;
                }
                if (chosen == null)
                    return null;
                target = chosen.gameObject;
                remote = true;
            }
            Character spawned = spawner.spawnCharacterAround(target, offset, distance, type, nocturnal,
                attackPlayer && !remote, relentlessPursuit, canSpawnInside);
            if (spawned != null && remote && attackPlayer)
                PlayerTargetArbiter.Commit(spawned, target.transform, "Nightmare burning villager");
            return spawned;
        }
    }
}
