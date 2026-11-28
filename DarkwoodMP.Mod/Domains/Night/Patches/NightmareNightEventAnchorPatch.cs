using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>Keep the overhaul's night rolls when a peer is home and the host is away.</summary>
    [HarmonyPatch(typeof(NightScenario), "checkFrequencies")]
    internal static class NightmareNightEventAnchorPatch
    {
        private struct Anchor
        {
            internal bool Active;
            internal Location Location;
            internal RemotePlayerProxy Proxy;
            internal ExperienceMachine Oven;
        }

        private static Anchor _anchor; // process-scoped: restored by the finalizer
        private static readonly List<KeyValuePair<Location, int>> Anchors = new List<KeyValuePair<Location, int>>(4); // process-scoped: cleared in Prefix

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(out Anchor __state)
        {
            __state = _anchor;
            _anchor = default;
            if (!NetGuard.ConnectedHost(out var net) || LanNetworkManager.IsApplyingRemoteState || Core.isDay())
                return;
            var host = Player.Instance;
            if (host == null || (host.alive && !DeathStateTracker.LocalNightDeath && NightEventAnchor.HostUsesVanilla()))
                return;

            // With no occupied area, the original location gate should return, including when
            // the host is inside an outside-location pad.
            _anchor.Active = true;
            try
            {
                NightEventAnchor.Collect(Anchors);
                foreach (var entry in Anchors)
                {
                    RemotePlayerProxy proxy = net.GetProxy(entry.Value);
                    if (proxy == null || DeathStateTracker.IsRemoteDown(entry.Value))
                        continue;
                    _anchor.Location = entry.Key;
                    _anchor.Proxy = proxy;
                    if (proxy.RemoteHomeOven.HasValue)
                        _anchor.Oven = WorldQueryHelper.FindNearest<ExperienceMachine>(proxy.RemoteHomeOven.Value, 2f);
                    break;
                }
            }
            finally { Anchors.Clear(); }
        }

        private static void Finalizer(Anchor __state) => _anchor = __state;

        private static Location LocationForEvent(WhereAmI area)
            => _anchor.Active ? _anchor.Location : area.location;

        private static Transform TransformForEvent(Player player)
            => _anchor.Proxy != null ? _anchor.Proxy.transform : player.transform;

        private static Transform CachedTransformForEvent(Player player)
            => _anchor.Proxy != null ? _anchor.Proxy.transform : player._transform;

        private static GameObject BodyForEvent(Player player)
            => _anchor.Proxy != null ? _anchor.Proxy.gameObject : player.gameObject;

        private static ExperienceMachine OvenForEvent(Player player)
            => _anchor.Active ? _anchor.Oven : player.experienceMachine;

        private static bool IsInsideForEvent(CharBase player)
            => _anchor.Proxy != null
                ? Ground.getGround(_anchor.Proxy.transform.position)?.isInside == true
                : player.isInside;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            Replace(code, AccessTools.Field(typeof(WhereAmI), nameof(WhereAmI.location)), nameof(LocationForEvent), 21);
            Replace(code, AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform)), nameof(TransformForEvent), 9, true);
            Replace(code, AccessTools.PropertyGetter(typeof(Component), nameof(Component.gameObject)), nameof(BodyForEvent), 33, true);
            Replace(code, AccessTools.Field(typeof(Player), nameof(Player._transform)), nameof(CachedTransformForEvent), 7, true);
            Replace(code, AccessTools.Field(typeof(Player), nameof(Player.experienceMachine)), nameof(OvenForEvent), 4, true);
            Replace(code, AccessTools.Field(typeof(CharBase), nameof(CharBase.isInside)), nameof(IsInsideForEvent), 1, true);
            return code;
        }

        private static void Replace(List<CodeInstruction> code, MemberInfo original, string replacement, int expected,
            bool directlyFromPlayer = false)
        {
            var localPlayer = AccessTools.PropertyGetter(typeof(Player), nameof(Player.Instance));
            var hook = AccessTools.Method(typeof(NightmareNightEventAnchorPatch), replacement);
            int count = 0;
            for (int i = 1; i < code.Count; i++)
            {
                if (!Equals(code[i].operand, original) || (directlyFromPlayer && !code[i - 1].Calls(localPlayer)))
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = hook;
                count++;
            }
            if (count != expected)
                throw new InvalidOperationException($"Reoccurring Nightmare night event hook {replacement} matched {count}, expected {expected}.");
        }
    }

    /// <summary>
    /// NIGHT-25: Wolfman night departure checks whether any living player in the hideout
    /// has line of sight to him, not only the host.
    /// </summary>
    [HarmonyPatch(typeof(NightScenario), nameof(NightScenario.fireEvent))]
    internal static class NightmareWolfmanDeparturePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool AnyPlayerSeesWolf(Player host, Transform wolf, bool canBeFarAway, int radius)
        {
            if (host != null && host.isInSight(wolf, canBeFarAway, radius))
                return true;
            if (wolf == null || !NetGuard.ConnectedHost(out LanNetworkManager net))
                return false;
            float maxDist = radius > 0 ? radius : (canBeFarAway ? 1200f : 600f);
            foreach (RemotePlayerProxy proxy in net.GetAllProxies())
            {
                if (proxy == null || !net.IsPeerReadyForGameplay(proxy.PlayerId)
                    || proxy.CachedCharBase?.alive != true || DeathStateTracker.IsRemoteNightDead(proxy.PlayerId))
                    continue;
                if (Core.trueDistance(proxy.transform.position, wolf.position) <= maxDist)
                    return true;
            }
            return false;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo isInSight = AccessTools.Method(typeof(Player), nameof(Player.isInSight),
                new[] { typeof(Transform), typeof(bool), typeof(int) });
            MethodInfo replacement = AccessTools.Method(typeof(NightmareWolfmanDeparturePatch), nameof(AnyPlayerSeesWolf));
            int matches = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(isInSight))
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = replacement;
                matches++;
            }
            if (matches != 1)
                throw new InvalidOperationException("Nightmare NightScenario.fireEvent expected 1 isInSight, found " + matches);
            return code;
        }
    }
}
