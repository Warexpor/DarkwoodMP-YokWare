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
    /// <summary>
    /// Host-authoritative Sow kill villager ambush in Flags.setFlag("mutatedPig_killed", true).
    /// Suppresses duplicate spawns on client flag replay and anchors host spawns on whichever
    /// player is actually inside big_pigsheds_01_done.
    /// </summary>
    [HarmonyPatch(typeof(Flags), nameof(Flags.setFlag), typeof(string), typeof(bool))]
    internal static class NightmareSowKillPatch
    {
        private const string PigSheds = "big_pigsheds_01_done";
        private static Transform _resolvedActor; // process-scoped: cleared in Finalizer
        private static bool _alreadyKilled; // process-scoped: cleared in Finalizer

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(Flags __instance, string __0, bool __1)
        {
            _resolvedActor = null;
            _alreadyKilled = false;
            if (__0 != "mutatedPig_killed" || !__1 || __instance == null)
                return;
            _alreadyKilled = __instance.isFlagTrue("mutatedPig_killed");
            if (_alreadyKilled || ClientWorldHelper.IsClient || LanNetworkManager.IsApplyingRemoteState)
                return;
            _resolvedActor = ResolvePigShedsActor();
        }

        private static Exception Finalizer(Exception __exception)
        {
            _resolvedActor = null;
            _alreadyKilled = false;
            return __exception;
        }

        private static Transform ResolvePigShedsActor()
        {
            Transform ctx = GeFireActorContext.ActorBody();
            if (ctx != null && Location.getAtPos(ctx.position)?.name == PigSheds)
                return ctx;
            Player local = Player.Instance;
            if (local != null && local.whereAmI?.location?.name == PigSheds)
                return local.transform;
            if (NetGuard.ConnectedHost(out LanNetworkManager net))
            {
                foreach (RemotePlayerProxy proxy in net.GetAllProxies())
                {
                    if (proxy != null && net.IsPeerReadyForGameplay(proxy.PlayerId)
                        && proxy.CachedCharBase?.alive == true
                        && Location.getAtPos(proxy.transform.position)?.name == PigSheds)
                        return proxy.transform;
                }
            }
            return null;
        }

        private static Location ActorLocation(WhereAmI local)
        {
            if (ClientWorldHelper.IsClient || LanNetworkManager.IsApplyingRemoteState || _alreadyKilled)
                return null;
            if (_resolvedActor != null)
                return Location.getAtPos(_resolvedActor.position);
            return local != null ? local.location : null;
        }

        private static Character SpawnSowVillager(CharacterSpawner spawner, GameObject destGO, Vector3 offset,
            float distance, string type, bool nocturnal, bool attackPlayer, bool relentlessPursuit, bool canSpawnInside)
        {
            if (ClientWorldHelper.IsClient || LanNetworkManager.IsApplyingRemoteState || _alreadyKilled)
                return null;
            GameObject target = _resolvedActor != null ? _resolvedActor.gameObject : destGO;
            bool remote = target != null && target.TryGetComponent(out RemotePlayerProxy _);
            Character spawned = spawner.spawnCharacterAround(target, offset, distance, type, nocturnal,
                attackPlayer && !remote, relentlessPursuit, canSpawnInside);
            if (spawned != null && remote && attackPlayer)
                PlayerTargetArbiter.Commit(spawned, target.transform, "Nightmare Sow kill villager");
            return spawned;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            FieldInfo locField = AccessTools.Field(typeof(WhereAmI), nameof(WhereAmI.location));
            MethodInfo spawnMethod = AccessTools.Method(typeof(CharacterSpawner), nameof(CharacterSpawner.spawnCharacterAround));
            MethodInfo locHook = AccessTools.Method(typeof(NightmareSowKillPatch), nameof(ActorLocation));
            MethodInfo spawnHook = AccessTools.Method(typeof(NightmareSowKillPatch), nameof(SpawnSowVillager));
            int locMatches = 0, spawnMatches = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].LoadsField(locField))
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = locHook;
                    locMatches++;
                }
                else if (code[i].Calls(spawnMethod))
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = spawnHook;
                    spawnMatches++;
                }
            }
            if (locMatches != 1 || spawnMatches != 2)
                throw new InvalidOperationException($"Nightmare Flags.setFlag hooks changed ({locMatches} loc, {spawnMatches} spawns)");
            return code;
        }
    }
}
