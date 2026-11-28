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
    internal static class NightmareWorldHitActorPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Door), nameof(Door.getHit),
                new[] { typeof(int), typeof(Transform), typeof(bool), typeof(bool) });
            yield return AccessTools.Method(typeof(Window), nameof(Window.getHit),
                new[] { typeof(int), typeof(Transform), typeof(bool) });
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = new List<CodeInstruction>(instructions);
            var localPlayerComponent = AccessTools.Method(typeof(Component), nameof(Component.GetComponent), Type.EmptyTypes,
                new[] { typeof(Player) });
            var check = AccessTools.Method(typeof(NightmareWorldHitActorPatch), nameof(PlayerOrProxy));
            int matches = 0;
            foreach (var instruction in code)
            {
                if (!instruction.Calls(localPlayerComponent))
                    continue;
                instruction.opcode = OpCodes.Call;
                instruction.operand = check;
                matches++;
            }
            if (matches != 1)
                throw new InvalidOperationException($"Nightmare {original.DeclaringType?.Name} hit expected one player check, found {matches}");
            return code;
        }

        private static Component PlayerOrProxy(Transform attacker)
        {
            Player local = attacker.GetComponent<Player>();
            if (local != null || PlayerWorldHitScope.Depth == 0 || !NetGuard.ConnectedHost(out _))
                return local;
            RemotePlayerProxy remote = attacker.GetComponent<RemotePlayerProxy>();
            return remote != null && remote.PlayerId == GeFireActorContext.PeekOr(0) ? remote : null;
        }
    }
}
