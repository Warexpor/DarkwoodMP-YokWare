using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using HarmonyLib;

namespace DWMPHorde.Patches
{
    [HarmonyPatch]
    internal static class NightmareReturnClockPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(OutsideLocations), nameof(OutsideLocations.returningOnTeleportedPlayer));
            yield return AccessTools.Method(typeof(Location), nameof(Location.leave));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = new List<CodeInstruction>(instructions);
            var setter = AccessTools.PropertySetter(typeof(Controller), nameof(Controller.CurrentTime));
            var replacement = AccessTools.Method(typeof(NightmareReturnClockPatch), nameof(SetLocalReturnTime));
            int count = 0;
            foreach (var instruction in code)
            {
                if (!instruction.Calls(setter))
                    continue;
                instruction.opcode = OpCodes.Call;
                instruction.operand = replacement;
                count++;
            }
            int expected = original.DeclaringType == typeof(Location) ? 2 : 1;
            if (count != expected)
                throw new InvalidOperationException($"Nightmare {original.Name} expected {expected} clock writes, found {count}");
            return code;
        }

        private static void SetLocalReturnTime(Controller controller, int time)
        {
            if (!ClientWorldHelper.IsClient && !LanNetworkManager.IsApplyingRemoteState)
                controller.CurrentTime = time;
        }

        internal static void CommitRemoteReturn(LanNetworkManager net, int actorId, string departedPad)
        {
            if (!InstalledGame.IsNightmare || Core.loadingGame || Core.currentProfile == null
                || string.IsNullOrEmpty(departedPad) || !net.IsPeerReadyForGameplay(actorId))
                return;
            OutsideLocations outside = Singleton<OutsideLocations>.Instance;
            Controller clock = Singleton<Controller>.Instance;
            var actor = net.GetProxy(actorId);
            if (outside?.spawnedLocations == null || clock == null || actor == null || actor.RemoteInEpilogue
                || !outside.spawnedLocations.TryGetValue(departedPad, out Location pad)
                || pad == null || pad.isPrologueLocation || DWMPHorde.Sync.DreamSyncManager.IsDreamPadName(departedPad))
                return;
            if (pad.name == "outside_doctor_house_01_done")
                clock.CurrentTime = Core.currentProfile.difficulty == GameProfile.Difficulty.normal ? 800 : 880;
            if (Core.currentProfile.difficulty == GameProfile.Difficulty.nightmare)
                clock.CurrentTime += 51;
            net.WorldWeatherTimeHandlers.SendTimeSyncTo(0);
        }
    }
}
