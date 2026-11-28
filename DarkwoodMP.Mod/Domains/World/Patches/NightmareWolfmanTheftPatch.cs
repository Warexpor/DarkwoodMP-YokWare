using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DWMPHorde.Patches
{
    [HarmonyPatch(typeof(Location), nameof(Location.wolfmanStealEvent))]
    internal static class NightmareWolfmanTheftPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix() => !ClientWorldHelper.IsClient;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var destroy = AccessTools.Method(typeof(Object), nameof(Object.Destroy), new[] { typeof(Object) });
            var replacement = AccessTools.Method(typeof(NightmareWolfmanTheftPatch), nameof(RemoveStolenDrop));
            int matches = 0;
            foreach (var instruction in code)
            {
                if (!instruction.Calls(destroy))
                    continue;
                instruction.opcode = OpCodes.Call;
                instruction.operand = replacement;
                matches++;
            }
            if (matches != 1)
                throw new InvalidOperationException("Nightmare Wolfman theft expected one drop removal, found " + matches);
            return code;
        }

        private static void RemoveStolenDrop(Object drop)
        {
            if (drop is GameObject go && !PersonalPads.Contains(go.transform)
                && NetGuard.ConnectedHost(out LanNetworkManager net))
            {
                var identifier = go.GetComponent<DroppedItemIdentifier>();
                if (!string.IsNullOrEmpty(identifier?.Id))
                {
                    if (WorldObjectSendNetHandlers.TryConsumeDropGuid(identifier.Id))
                    {
                        net.SendDroppedItemPickup(new DroppedItemPickupMessage
                        {
                            Guid = identifier.Id,
                            Mode = DroppedItemPickupMessage.ModeRemove
                        });
                    }
                }
                else
                {
                    Vector3 pos = WorldPos.Key(go.transform.position);
                    WorldPhysicsSyncService.TryConsumeWorldPickup(pos.x, pos.y, pos.z, go.name);
                    net.SendWorldObjectRemoved(new WorldObjectRemovedMessage
                    {
                        PosX = pos.x, PosY = pos.y, PosZ = pos.z,
                        ObjectName = go.name,
                        Mode = WorldObjectRemovedMessage.ModeRemove
                    });
                }
            }
            Object.Destroy(drop);
        }
    }
}
