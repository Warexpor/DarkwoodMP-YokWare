using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Host-authoritative WormsSpawner.spawn() for Reoccurring Nightmare.
    /// Suppresses client-side night mushroom and gas spawns, and resolves the hideout,
    /// nearest living player, and owning WorldChunk from the spawner's own location on the host.
    /// </summary>
    [HarmonyPatch(typeof(WormsSpawner), nameof(WormsSpawner.spawn))]
    internal static class NightmareWormsSpawnerPatch
    {
        private static WormsSpawner _current; // process-scoped: cleared in Finalizer

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(WormsSpawner __instance)
        {
            if (ClientWorldHelper.IsClient)
                return false;
            _current = __instance;
            return true;
        }

        private static Exception Finalizer(Exception __exception)
        {
            _current = null;
            return __exception;
        }

        private static Location SpawnerBigLocation(WhereAmI local)
        {
            if (_current != null)
            {
                Location loc = Location.getAtPos(_current.transform.position);
                if (loc != null)
                    return loc.bigLocation ?? loc;
            }
            return local != null ? local.bigLocation : null;
        }

        private static Transform NearestPlayerTransform(Player local)
        {
            Transform best = local != null ? local.transform : null;
            if (_current == null || !NetGuard.ConnectedHost(out LanNetworkManager net))
                return best;
            Vector3 at = _current.transform.position;
            float bestDist = best != null ? Core.trueDistance(at, best.position) : float.MaxValue;
            foreach (RemotePlayerProxy proxy in net.GetAllProxies())
            {
                if (proxy == null || !net.IsPeerReadyForGameplay(proxy.PlayerId)
                    || proxy.CachedCharBase?.alive != true || DeathStateTracker.IsRemoteNightDead(proxy.PlayerId))
                    continue;
                float d = Core.trueDistance(at, proxy.transform.position);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = proxy.transform;
                }
            }
            return best;
        }

        private static Transform SpawnerChunkAnchor(Player local)
            => _current != null ? _current.transform : local._transform;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo bigLoc = AccessTools.PropertyGetter(typeof(WhereAmI), nameof(WhereAmI.bigLocation));
            MethodInfo playerInst = AccessTools.PropertyGetter(typeof(Player), nameof(Player.Instance));
            MethodInfo compTransform = AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform));
            FieldInfo cachedTransform = AccessTools.Field(typeof(Player), nameof(Player._transform));
            MethodInfo locHook = AccessTools.Method(typeof(NightmareWormsSpawnerPatch), nameof(SpawnerBigLocation));
            MethodInfo nearestHook = AccessTools.Method(typeof(NightmareWormsSpawnerPatch), nameof(NearestPlayerTransform));
            MethodInfo anchorHook = AccessTools.Method(typeof(NightmareWormsSpawnerPatch), nameof(SpawnerChunkAnchor));
            int locs = 0, transforms = 0, anchors = 0;
            for (int i = 1; i < code.Count; i++)
            {
                if (code[i].Calls(bigLoc))
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = locHook;
                    locs++;
                }
                else if (code[i].Calls(compTransform) && code[i - 1].Calls(playerInst))
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = nearestHook;
                    transforms++;
                }
                else if (code[i].LoadsField(cachedTransform) && code[i - 1].Calls(playerInst))
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = anchorHook;
                    anchors++;
                }
            }
            if (locs != 5 || transforms != 1 || anchors != 1)
                throw new InvalidOperationException($"Nightmare WormsSpawner.spawn hooks changed ({locs},{transforms},{anchors})");
            return code;
        }
    }
}
