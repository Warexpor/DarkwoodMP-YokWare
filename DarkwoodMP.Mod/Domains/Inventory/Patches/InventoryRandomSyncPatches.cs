using System.Collections.Generic;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Host-authoritative InventoryRandom (chest / corpse / trader RNG loot).
    /// Vanilla: Awake queues or defers <c>init</c> → <c>randomize</c> (preset
    /// pick + createItem) → <c>spawnItems</c> (chance rolls). Location difficulty
    /// path fills <c>permittedItems</c> then calls <c>spawnItems</c> directly.
    /// NPC traders call <c>randomize(force)</c> on new day after <c>clear</c>.
    /// Independent client rolls diverge container contents (same family as
    /// UniqueItemSpawner / RandomObjectSpawner).
    /// Clients Prefix-skip <c>randomize</c> and <c>spawnItems</c> (set
    /// <c>spawnedItems</c> so init/Location treat them as done). Offline + Host
    /// keep vanilla. No new message id.
    /// Observation:
    /// - Peers already connected after host spawnItems: Broadcast
    ///   <c>ContainerStateSync</c> (76) full snapshot (multi-slot + trader refresh).
    /// - Late open / join-after-roll: client <c>ContainerStateRequest</c> on
    ///   open (<c>ContainerSearchedPatch</c>) → host <c>ContainerStateSync</c>
    ///   (same path as UniqueItemSpawner when spawn was pre-handshake).
    /// Reverse-check: host rolled → client open must match; client must never
    /// roll (skip); late joiner open still requests host snapshot.
    /// </summary>
    [HarmonyPatch(typeof(InventoryRandom), "randomize")]
    public static class InventoryRandomRandomizePatch
    {
        private static bool Prefix(InventoryRandom __instance)
        {
            var net = ModRuntime.Network;
            // A personal pad's container (a solo dream's cupboard) fills itself, as in single player.
            if (net != null && net.Role == NetworkRole.Client && !PersonalPads.Contains(__instance.transform))
            {
                __instance.spawnedItems = true;
                if (ModRuntime.VerboseLogging)
                    ModLog.Event(LogCat.Container,
                        "[InventoryRandom] client skipped randomize (host-authoritative)");
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(InventoryRandom), "spawnItems")]
    public static class InventoryRandomSpawnItemsPatch
    {
        private static bool Prefix(InventoryRandom __instance)
        {
            var net = ModRuntime.Network;
            // A personal pad's container (a solo dream's cupboard) fills itself, as in single player.
            if (net != null && net.Role == NetworkRole.Client && !PersonalPads.Contains(__instance.transform))
            {
                __instance.spawnedItems = true;
                if (ModRuntime.VerboseLogging)
                    ModLog.Event(LogCat.Container,
                        "[InventoryRandom] client skipped spawnItems (host-authoritative)");
                return false;
            }
            return true;
        }

        private static void Postfix(InventoryRandom __instance)
        {
            var net = ModRuntime.Network;
            if (net == null || net.Role != NetworkRole.Host || !net.IsConnected)
                return;
            if (LanNetworkManager.IsApplyingRemoteState)
                return;
            // World generation rolls every container in the world; the world package shared after
            // it carries them. Fanned out, they reached peers with no world yet (hundreds of misses).
            if (!Core.worldGenFinished())
                return;

            Inventory inv = __instance != null
                ? __instance.GetComponent<Inventory>()
                : null;
            // A trader's roll is its stock: TradeRestockHostPatch sends it as TradeInventorySync,
            // which finds the trader by name and spot. Sent here too it went by position alone, and
            // a client missing that trader filled the closest container instead (Piotrek's death
            // bag got his shop's 22 items).
            NPC npc = __instance != null ? __instance.GetComponent<NPC>() : null;
            if (npc != null && npc.trader)
                return;
            // Empty world chests: open-state request is enough. A non-trader NPC's clear+reroll
            // must push even when the roll yields nothing so peers that cleared locally stay
            // aligned (and any stale fill is wiped).
            ContainerStateFanout.Broadcast(net, inv, evenIfEmpty: npc != null);
        }
    }

    /// <summary>Host: push one container's whole contents to every peer (ContainerStateSync).</summary>
    internal static class ContainerStateFanout
    {
        internal static bool TryCapture(Inventory inv, Vector3 pos, out ContainerStateSyncMessage message)
        {
            message = default;
            if (inv == null || inv.slots == null)
                return false;
            int capacity = inv.slots.Count;
            if (capacity > ContainerStateSyncMessage.MaxCapacity)
            {
                ModLog.Warn(LogCat.Container, "Container capacity exceeds the supported slot range: " + inv.name);
                return false;
            }
            var entries = new List<SlotStateEntry>();
            for (int i = 0; i < capacity; i++)
            {
                InvItemClass item = inv.slots[i]?.invItem;
                if (InvItemClass.isNull(item))
                    continue;
                entries.Add(new SlotStateEntry
                {
                    SlotIndex = (byte)i,
                    ItemType = item.isRecipe ? item.recipeFor : item.type,
                    Amount = ContainerSyncHelpers.EffectiveItemAmount(item),
                    Durability = item.durability,
                    Ammo = item.ammo,
                    IsRecipe = item.isRecipe,
                    Upgrades = InvItemUpgradeWire.CollectNames(item),
                    ShouldBeActive = item.shouldBeActive,
                    MountedLightCharge = InvItemTransferApply.MountedLightCharge(item),
                    NightmareExtras = InvItemTransferApply.CaptureExtras(item)
                });
            }
            Character owner = inv.GetComponent<Character>();
            message = new ContainerStateSyncMessage
            {
                PosX = pos.x, PosY = pos.y, PosZ = pos.z,
                EntityHash = owner != null ? CharacterTracker.GetStableId(owner) : 0,
                SlotCount = entries.Count,
                Slots = entries.ToArray(),
                HasCapacity = true,
                Capacity = capacity,
                Searched = !ContainerSyncHelpers.IsWorkbenchInventory(inv)
                    && inv.GetComponent<Item>()?.searched == true,
                SaveId = WorldQueryHelper.ContainerSaveId(inv)
            };
            return true;
        }

        internal static void Broadcast(LanNetworkManager net, Inventory inv, bool evenIfEmpty)
        {
            if (net == null || inv == null || inv.slots == null)
                return;
            // Containers on a personal pad (the host's prologue, a solo dream) are not the world's.
            if (PersonalPads.Contains(inv.transform))
                return;
            Vector3 pos = inv.transform.position;
            if (!TryCapture(inv, pos, out ContainerStateSyncMessage sync) || (sync.SlotCount == 0 && !evenIfEmpty))
                return;

            if (ModRuntime.VerboseLogging)
                ModLog.Event(LogCat.Container,
                    "[ContainerFanout] host ContainerStateSync slots=" + sync.SlotCount + " at " + pos);
            // Only to peers playing in the world. A peer on the title waiting for the host's world
            // got every fill of the host's world generation and first location activations (hundreds,
            // none with a container to land in); the world package carries the contents, and
            // opening a container asks the host for its state anyway.
            net.SendToPeersInWorld(NetMessageType.ContainerStateSync,
                w => sync.Serialize(w), DeliveryMethod.ReliableOrdered);
        }
    }
}
