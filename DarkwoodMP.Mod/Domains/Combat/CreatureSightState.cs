using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Sync
{
    /// <summary>
    /// A creature's InSightOfPlayer state (a human spider freezes and goes quiet while watched,
    /// and its out-of-sight loop starts when nobody looks). The host decides it for the whole
    /// party (any player's view, HostInSightOfPlayerCheckSightPatch) and sends it in the entity
    /// snapshot; a client's copy, whose own sight check is off, runs the same in-sight /
    /// out-of-sight step when it changes, so its emission and loop match the host's.
    /// </summary>
    internal static class CreatureSightState
    {
        private sealed class Holder { public InSightOfPlayer Value; }

        private static readonly ConditionalWeakTable<Character, Holder> _cache = new ConditionalWeakTable<Character, Holder>(); // process-scoped: per-body component lookup

        // Also the host's InSightOfPlayer.checkSight replacement (HostInSightOfPlayerCheckSightPatch).
        internal static readonly AccessTools.FieldRef<InSightOfPlayer, float> TimeIn =
            AccessTools.FieldRefAccess<InSightOfPlayer, float>("timeInSightOfPlayer");
        internal static readonly AccessTools.FieldRef<InSightOfPlayer, float> TimeOut =
            AccessTools.FieldRefAccess<InSightOfPlayer, float>("timeOutOfSightOfPlayer");
        internal static readonly Action<InSightOfPlayer> DoInSight =
            AccessTools.MethodDelegate<Action<InSightOfPlayer>>(AccessTools.Method(typeof(InSightOfPlayer), "doInSight"));
        internal static readonly Action<InSightOfPlayer> DoOutOfSight =
            AccessTools.MethodDelegate<Action<InSightOfPlayer>>(AccessTools.Method(typeof(InSightOfPlayer), "doOutOfSight"));

        internal static InSightOfPlayer Of(Character c)
        {
            if (c == null)
                return null;
            if (!_cache.TryGetValue(c, out Holder h))
            {
                h = new Holder { Value = c.GetComponent<InSightOfPlayer>() };
                _cache.Add(c, h);
            }
            return h.Value;
        }

        /// <summary>Host: the in-sight step has run (and not its out-of-sight one since).</summary>
        internal static bool HostSeen(Character c)
        {
            InSightOfPlayer isp = Of(c);
            return isp != null && isp.firedInSight;
        }

        /// <summary>Client: run the copy's step the host's body just ran.</summary>
        internal static void Apply(Character c, bool seen)
        {
            InSightOfPlayer isp = Of(c);
            if (isp == null || isp.firedInSight == seen)
                return;
            // The host already waited out the step's duration; the copy runs it now.
            float past = Time.time - 1000f;
            isp.inSightOfPlayer = seen;
            if (seen)
            {
                TimeIn(isp) = past;
                DoInSight(isp);
            }
            else
            {
                TimeOut(isp) = past;
                DoOutOfSight(isp);
            }
        }
    }

    [HarmonyPatch(typeof(Character), "die2")]
    internal static class NightmareCreatureSightDeathPatch
    {
        private static bool Prepare() => InstalledGame.IsNightmare;

        private static void RetireSight(InSightOfPlayer sight)
        {
            if (sight == null)
                return;
            if (sight.TryGetComponent(out FOVMobility mobility))
            {
                sight.enabled = false;
                mobility.enabled = false;
                UnityEngine.Object.Destroy(mobility);
                // Unity removes the dependent component at the end of the current frame.
                var controller = Singleton<Controller>.Instance;
                if (controller != null)
                    controller.waitFramesAndRun(() => UnityEngine.Object.Destroy(sight), 1);
                return;
            }
            UnityEngine.Object.Destroy(sight);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var field = AccessTools.Field(typeof(Character), "inSightOfPlayer");
            var destroy = AccessTools.Method(typeof(UnityEngine.Object), nameof(UnityEngine.Object.Destroy),
                new[] { typeof(UnityEngine.Object) });
            var retire = AccessTools.Method(typeof(NightmareCreatureSightDeathPatch), nameof(RetireSight));
            CodeInstruction previous = null;
            foreach (CodeInstruction instruction in instructions)
            {
                if (previous != null && previous.LoadsField(field) && instruction.Calls(destroy))
                    instruction.operand = retire;
                previous = instruction;
                yield return instruction;
            }
        }
    }
}
