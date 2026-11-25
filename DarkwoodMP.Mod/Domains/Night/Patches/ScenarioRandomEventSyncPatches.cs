using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Client: night events start only from the host's <c>ScenarioEventFired</c>. Vanilla
    /// <c>checkFrequencies</c> starts one (a fixed-time one, or a frequency roll with its own random
    /// chance) only while no event runs; the client lets it run then just to end its current event on
    /// the shared clock. The old way (a pending index that made the next local <c>frequencyMet</c>
    /// true) stayed stuck while the client stood outside a location or its own event had not ended,
    /// and still passed the event through the client's own random chance roll, so the event could
    /// start late, at a wrong time, or not at all.
    /// </summary>
    [HarmonyPatch(typeof(NightScenario), "checkFrequencies")]
    public static class ClientNightEventStartBlockPatch
    {
        private static bool Prefix(NightScenario __instance)
        {
            var net = ModRuntime.Network;
            if (net == null || !net.IsConnected || net.Role != NetworkRole.Client)
                return true;

            if (InstalledGame.IsNightmare)
            {
                // The overhaul can roll encounters before it checks whether an event is running.
                // Clients only update the end of the event the host already started.
                if (__instance != null && __instance.currentEvent != null
                    && Player.Instance?.whereAmI?.location != null && !Core.isDay()
                    && __instance.currentEvent.shouldEnd())
                {
                    __instance.currentEvent = null;
                    __instance.setLastTimeCheckedForEvents();
                }
                return false;
            }
            return __instance != null && __instance.currentEvent != null;
        }
    }

    /// <summary>Dark Day's lighting still runs locally. The host alone rolls its encounters.</summary>
    [HarmonyPatch(typeof(Controller), nameof(Controller.updateAmbientLight))]
    internal static class NightmareDarkDayAuthorityPatch
    {
        private static bool Prepare() => InstalledGame.IsNightmare;

        private static bool IsSharedClient()
        {
            var net = ModRuntime.Network;
            return net != null && net.IsConnected && net.Role == NetworkRole.Client;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var random = AccessTools.Method(typeof(UnityEngine.Random), nameof(UnityEngine.Random.Range),
                new[] { typeof(float), typeof(float) });
            var shaderColor = AccessTools.Method(typeof(Shader), nameof(Shader.SetGlobalColor),
                new[] { typeof(string), typeof(Color) });
            int roll = code.FindIndex(op => op.Calls(random));
            if (roll < 3 || !code[roll - 3].Calls(shaderColor)
                || !code[roll + 1].LoadsConstant(0.007f)
                || !(code[roll + 2].operand is Label done)
                || !code.Exists(op => op.opcode == OpCodes.Ret && op.labels.Contains(done)))
            {
                throw new InvalidOperationException("Reoccurring Nightmare Dark Day encounter hook did not match v1.1g.");
            }

            code.Insert(roll - 2, new CodeInstruction(OpCodes.Call,
                AccessTools.Method(typeof(NightmareDarkDayAuthorityPatch), nameof(IsSharedClient))));
            code.Insert(roll - 1, new CodeInstruction(OpCodes.Brtrue, done));
            return code;
        }
    }

    [HarmonyPatch(typeof(NightScenario), "checkFrequencies")]
    public static class HostCheckFrequenciesPostfix
    {
        // Host was re-broadcasting the same event index every tick while currentEvent
        // stayed set → client ScenarioEventFired spam + GameEvents queue thrash (fps~3).
        private static NightScenario _lastSentScenario;
        private static int _lastSentEventIndex = int.MinValue;

        /// <summary>Session boundary: a new world's first event must not match the old world's last one.</summary>
        public static void Reset()
        {
            _lastSentScenario = null;
            _lastSentEventIndex = int.MinValue;
        }

        private static void Postfix(NightScenario __instance) => SendCurrent(__instance);

        /// <summary>Host: send the scenario's current event once (also right after a forced start).</summary>
        internal static void SendCurrent(NightScenario __instance)
        {
            var net = ModRuntime.Network;
            if (net == null || net.Role != NetworkRole.Host || !net.IsConnected)
                return;

            if (__instance.currentEvent == null)
            {
                // The event ended: a later repeat of the same (night, event) is a new firing.
                Reset();
                return;
            }

            for (int i = 0; i < __instance.customEventAndInts.Count; i++)
            {
                var cei = __instance.customEventAndInts[i];
                if (cei.customEvent == __instance.currentEvent)
                {
                    // By scenario, not nightId: two nights share an id.
                    if (__instance == _lastSentScenario && i == _lastSentEventIndex)
                        return;
                    _lastSentScenario = __instance;
                    _lastSentEventIndex = i;
                    string actors = NightEventAnchor.TakeFiredActors();
                    net.SendScenarioEventFired(__instance.name, __instance.nightId, i, NightEventAnchor.TakeFiredAnchors(), actors);
                    return;
                }
            }
        }
    }
}
