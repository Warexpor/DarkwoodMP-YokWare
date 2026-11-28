using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    [HarmonyPatch(typeof(Character), "noWaypointsGetRandomPositionAroundMe")]
    internal static class NightmareWaypointSearchPatch
    {
        private static bool Prepare() => InstalledGame.IsNightmare;

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions, ILGenerator generator, MethodBase original)
        {
            var code = new List<CodeInstruction>(instructions);
            var randomPosition = AccessTools.Method(typeof(Core), nameof(Core.randomPosAround));
            int sample = code.FindIndex(op => op.Calls(randomPosition));
            int retry = code.FindLastIndex(op => op.Calls((MethodInfo)original)) - 4;
            if (sample < 0 || retry <= sample + 1 || code[sample + 1].opcode != OpCodes.Stloc_0
                || code[retry].opcode != OpCodes.Ldarg_0 || code[retry + 1].opcode != OpCodes.Ldarg_1
                || code[retry + 2].opcode != OpCodes.Ldc_I4_1 || code[retry + 3].opcode != OpCodes.Add)
                throw new InvalidOperationException("Reoccurring Nightmare waypoint sampling did not match v1.1g.");

            // Use the game's existing bounded waypoint retries when a roof blocks the sample.
            // The generic position helper recursively shrinks the search toward the same roof.
            Label retryWaypoint = generator.DefineLabel();
            code[retry].labels.Add(retryWaypoint);
            code[sample].opcode = OpCodes.Ldloca_S;
            code[sample].operand = (byte)0;
            code[sample + 1].opcode = OpCodes.Call;
            code[sample + 1].operand = AccessTools.Method(typeof(NightmareWaypointSearchPatch), nameof(TrySamplePosition));
            code.Insert(sample + 2, new CodeInstruction(OpCodes.Brfalse, retryWaypoint));
            return code;
        }

        private static bool TrySamplePosition(Vector3 origin, float minRadius, float maxRadius,
            bool canBeInside, bool mustBeInsideGraph, out Vector3 position)
        {
            position = Core.randomPosAround(origin, minRadius, maxRadius, canBeInside: true, mustBeInsideGraph: false);
            if (!canBeInside && Physics.Raycast(position, Vector3.down, 200f, 2))
                return false;

            var graph = AstarPath.active;
            var controller = Singleton<Controller>.Instance;
            if (mustBeInsideGraph && graph != null && controller != null)
            {
                var node = graph.GetNearest(position, controller.pathNoneConstraint).node;
                if (node != null)
                    position = (Vector3)node.position;
            }
            return true;
        }
    }
}
