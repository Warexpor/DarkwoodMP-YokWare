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
    /// PLAYER-07: Suppresses client-side Swamper1 ambush spawns inside Feeder.onClick and runs
    /// the authoritative 1% ambush roll on the host when a remote peer activates the feeder.
    /// </summary>
    [HarmonyPatch(typeof(Feeder), nameof(Feeder.onClick))]
    internal static class NightmareFeederClickPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static GameObject SpawnFeederAmbush(string path, Vector3 position, Quaternion rotation,
            GameObject parent, bool worldSpace)
            => ClientWorldHelper.IsClient ? null : Core.AddPrefab(path, position, rotation, parent, worldSpace);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo addPrefab = AccessTools.Method(typeof(Core), nameof(Core.AddPrefab),
                new[] { typeof(string), typeof(Vector3), typeof(Quaternion), typeof(GameObject), typeof(bool) });
            MethodInfo replacement = AccessTools.Method(typeof(NightmareFeederClickPatch), nameof(SpawnFeederAmbush));
            int matches = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(addPrefab))
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = replacement;
                matches++;
            }
            if (matches != 1)
                throw new InvalidOperationException("Nightmare Feeder.onClick expected 1 Core.AddPrefab, found " + matches);
            return code;
        }

        internal static void TryHostAmbush(LanNetworkManager net, int actorId, Feeder feeder)
        {
            GameProfile profile = Core.currentProfile;
            if (feeder == null || profile == null || actorId <= 0 || !net.IsPeerReadyForGameplay(actorId))
                return;
            if (!(profile.bool1 || profile.bool2 || profile.bool3 || profile.int3 == 1))
                return;
            if (UnityEngine.Random.Range(0f, 1f) >= 0.01f)
                return;
            RemotePlayerProxy proxy = net.GetProxy(actorId);
            if (proxy == null || proxy.CachedCharBase?.alive != true)
                return;

            Vector3 position = feeder.transform.position + Vector3.up * 2f;
            GameObject go = Core.AddPrefab("Characters/Swamper1", position, Quaternion.Euler(90f, 0f, 0f), null);
            Character swamper = go != null ? go.GetComponent<Character>() : null;
            if (swamper == null)
                return;
            swamper.transform.localScale *= 0.8f;
            swamper.jumping = true;
            swamper.speedModifier = 1.1f;
            swamper.canAttackDoor = true;
            swamper.canOpenDoor = true;
            swamper.wantToJumpThroughWindow = true;
            swamper.isActive = true;
            PlayerTargetArbiter.Commit(swamper, proxy.transform, "Nightmare feeder ambush");
            Singleton<Controller>.Instance?.waitFramesAndRun(delegate
            {
                if (swamper != null && swamper.gameObject != null && swamper.inventory != null)
                    swamper.inventory.addItemType("humanFinger_01", 1);
            }, 2);
        }
    }

    /// <summary>
    /// COMBAT-01 / COMBAT-15: Prevents client Rabbit replicas from running RN's local
    /// inventory.clear() / meat loot roll in Rabbit.Start; host owns corpse inventories.
    /// </summary>
    [HarmonyPatch(typeof(Rabbit), nameof(Rabbit.Start))]
    internal static class NightmareRabbitLootPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static float RollForLoot(float min, float max)
            => ClientWorldHelper.IsClient ? 1f : UnityEngine.Random.Range(min, max);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo range = AccessTools.Method(typeof(UnityEngine.Random), nameof(UnityEngine.Random.Range),
                new[] { typeof(float), typeof(float) });
            MethodInfo replacement = AccessTools.Method(typeof(NightmareRabbitLootPatch), nameof(RollForLoot));
            int matches = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(range))
                    continue;
                code[i].opcode = OpCodes.Call;
                code[i].operand = replacement;
                matches++;
                break;
            }
            if (matches != 1)
                throw new InvalidOperationException("Nightmare Rabbit.Start expected Random.Range gate");
            return code;
        }
    }

    /// <summary>
    /// COMBAT-15: Suppresses client-side Supernature rabbit contact bites; the host
    /// resolves contact bites against remote proxies in HostOnCollideWithProxyPatch.
    /// </summary>
    [HarmonyPatch(typeof(Character), "onCollideWith", new[] { typeof(Collider) })]
    internal static class NightmareClientRabbitBiteSuppressPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(Character __instance)
            => !(ClientWorldHelper.IsClient && __instance is Rabbit);
    }
}
