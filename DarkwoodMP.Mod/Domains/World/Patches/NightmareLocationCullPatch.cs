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
    [HarmonyPatch]
    internal static class NightmareLocationCullPatch
    {
        private const float NativeKeepRange = 1400f;

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Location), nameof(Location.activateCharacters));
            yield return AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(Location), nameof(Location.activateOverTime)));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = new List<CodeInstruction>(instructions);
            var native = AccessTools.Method(typeof(Core), nameof(Core.trueDistance), new[] { typeof(Transform), typeof(Transform) });
            var replacement = AccessTools.Method(typeof(NightmareLocationCullPatch), nameof(DistanceToParty));
            int matches = 0;
            for (int i = 0; i + 1 < code.Count; i++)
            {
                if (!code[i].Calls(native) || !Equals(code[i + 1].operand, NativeKeepRange))
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = replacement;
                matches++;
            }
            if (matches != 1)
                throw new InvalidOperationException("Nightmare location culling expected one native keep range in "
                    + original.DeclaringType?.Name + "." + original.Name + ", found " + matches);
            return code;
        }

        private static float DistanceToParty(Transform creature, Transform local)
        {
            float closest = Core.trueDistance(creature, local);
            if (creature == null || closest < NativeKeepRange || PersonalPads.Contains(creature)
                || !NetGuard.ConnectedHost(out LanNetworkManager net))
                return closest;
            string pad = NightmareWorldPad.ScopeOf(creature);
            foreach (RemotePlayerProxy player in net.GetAllProxies())
            {
                if (player == null || !net.IsPeerReadyForGameplay(player.PlayerId)
                    || player.CachedCharBase?.alive != true || DeathStateTracker.IsRemoteNightDead(player.PlayerId))
                    continue;
                float distance = Core.trueDistance(creature, player.transform);
                if (distance >= closest)
                    continue;
                net.RemoteOutsideLocation.TryGetValue(player.PlayerId, out string remotePad);
                if (CoopWorldPresencePolicy.LocationNamesMatch(pad, remotePad)
                    || (string.IsNullOrEmpty(pad) && string.IsNullOrEmpty(remotePad)))
                    closest = distance;
            }
            return closest;
        }
    }

    internal static class NightmareWorldPad
    {
        internal static string ScopeOf(Transform body)
        {
            OutsideLocations outside = Singleton<OutsideLocations>.Instance;
            if (body == null || outside?.spawnedLocations == null)
                return "";
            foreach (var pair in outside.spawnedLocations)
            {
                Location loc = pair.Value;
                if (loc != null && (body.IsChildOf(loc.transform)
                    || Core.withinLocation(body.position, 0f, loc)))
                    return pair.Key;
            }
            return "";
        }
    }
}
