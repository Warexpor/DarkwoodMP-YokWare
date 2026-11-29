using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;

namespace DWMPHorde.Patches
{
    [HarmonyPatch(typeof(InventoryRandom), nameof(InventoryRandom.spawnItems))]
    internal static class NightmareTraderRollPatch
    {
        internal static byte? OpeningVitalUpgrades; // process-scoped: restored in HandleOpenRequest
        private static readonly InvItemClass OwnedItem = new InvItemClass();

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static RemotePlayerProxy RemoteActor(out LanNetworkManager net)
        {
            int actorId = GeFireActorContext.PeekOr(0);
            return NetGuard.ConnectedHost(out net) && actorId > 0 && actorId != net.LocalPlayerId
                ? net.GetProxy(actorId) : null;
        }

        private static Location RollLocation(Player player)
        {
            RemotePlayerProxy actor = RemoteActor(out _);
            if (actor == null)
                return player?.whereAmI?.location;
            var at = actor.transform.position;
            return Location.getSubAtPos(at) ?? Location.getAtPos(at);
        }

        private static int HealthUpgrades(Player player) => VitalUpgradeCount(player.healthUpgrades,
            PlayerStateMessage.NightmareFlagHealthUpgrade);

        private static int StaminaUpgrades(Player player) => VitalUpgradeCount(player.staminaUpgrades,
            PlayerStateMessage.NightmareFlagStaminaUpgrade);

        private static int VitalUpgradeCount(int localValue, byte mask)
        {
            RemotePlayerProxy actor = RemoteActor(out var net);
            if (actor == null)
                return localValue;
            byte flags = OpeningVitalUpgrades ?? net.GetOrCreateState(actor.PlayerId).NightmareFlags;
            return (flags & mask) != 0 ? 1 : 0;
        }

        // The roll only compares the result against null. The peer presence table holds counts.
        private static InvItemClass FindOwnedItem(Inventory inventory, string type, float minDurability,
            bool includeAdditionalInventory)
        {
            RemotePlayerProxy actor = RemoteActor(out _);
            return actor == null ? inventory.getItemInPlayer(type, minDurability, includeAdditionalInventory)
                : PeerItemPresence.PlayerHasItem(actor.PlayerId, type) ? OwnedItem : null;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var where = AccessTools.Field(typeof(Player), nameof(Player.whereAmI));
            var location = AccessTools.Field(typeof(WhereAmI), nameof(WhereAmI.location));
            var health = AccessTools.Field(typeof(Player), nameof(Player.healthUpgrades));
            var stamina = AccessTools.Field(typeof(Player), nameof(Player.staminaUpgrades));
            var find = AccessTools.Method(typeof(Inventory), nameof(Inventory.getItemInPlayer),
                new[] { typeof(string), typeof(float), typeof(bool) });
            int locationReads = 0, healthReads = 0, staminaReads = 0, itemReads = 0;
            for (int i = 0; i < code.Count; i++)
            {
                CodeInstruction op = code[i];
                string replacement = null;
                if (op.LoadsField(where) && i + 1 < code.Count && code[i + 1].LoadsField(location))
                {
                    replacement = nameof(RollLocation);
                    code[i + 1].opcode = OpCodes.Nop;
                    code[i + 1].operand = null;
                    locationReads++;
                }
                else if (op.LoadsField(health))
                {
                    replacement = nameof(HealthUpgrades);
                    healthReads++;
                }
                else if (op.LoadsField(stamina))
                {
                    replacement = nameof(StaminaUpgrades);
                    staminaReads++;
                }
                else if (op.Calls(find))
                {
                    replacement = nameof(FindOwnedItem);
                    itemReads++;
                }
                if (replacement != null)
                {
                    op.opcode = OpCodes.Call;
                    op.operand = AccessTools.Method(typeof(NightmareTraderRollPatch), replacement);
                }
            }
            if (locationReads != 1 || healthReads != 2 || staminaReads != 1 || itemReads != 6)
                throw new InvalidOperationException($"Nightmare stock inputs changed ({locationReads}/{healthReads}/{staminaReads}/{itemReads}).");
            return code;
        }
    }
}
