using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using DWMPHorde;
using DWMPHorde.Audio;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Patches;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using Steamworks;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>
    /// Container open / corpse death-drop state request (host snapshot to requester).
    /// </summary>
    internal sealed class ContainerDeathDropNetHandlers
    {
        private readonly LanNetworkManager _net;

        internal ContainerDeathDropNetHandlers(LanNetworkManager net)
        {
            _net = net ?? throw new System.ArgumentNullException(nameof(net));
        }

        /// <summary>
        /// Client->Host: client requests the current state of a container inventory.
        /// Host captures all non-empty slots and sends ContainerStateSync.
        /// </summary>
        internal void HandleContainerStateRequest(ContainerStateRequestMessage msg)
        {
            if (_net.Role != NetworkRole.Host) return;
            int requester = _net.CurrentReceivePlayerId;
            if (msg.FirstOpenId < 0 || (msg.FirstOpenId > 0 && requester <= 0))
                return;

            ModRuntime.LegacyInfo($"[Container] HandleContainerStateRequest: hash={msg.TargetEntityHash} pos=({msg.PosX:F1},{msg.PosY:F1},{msg.PosZ:F1})");

            // Try exact entity hash lookup first
            Inventory inv = null;
            if (msg.TargetEntityHash > 0)
            {
                Character c = CharacterTracker.FindByStableId((short)msg.TargetEntityHash);
                if (c != null)
                {
                    InvItemClass held = HarmonyLib.Traverse.Create(c).Field("currentItem").GetValue<InvItemClass>();
                    inv = c.GetComponent<Inventory>();
                    if (inv == null)
                        ModRuntime.LegacyInfo($"[Container] entity hash lookup found '{c.name}' but no Inventory component");
                    else
                        ModRuntime.LegacyInfo($"[Container] entity hash lookup OK: '{c.name}' invType={inv.invType} slots={inv.slots.Count}");
                }
                else
                {
                    ModRuntime.LegacyInfo($"[Container] entity hash {msg.TargetEntityHash} not found, falling back to position");
                }
            }

            if (inv == null)
            {
                Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
                inv = WorldQueryHelper.FindInventory(pos, msg.SaveId);
                if (inv == null)
                {
                    // Final fallback: scan dead Characters near the position. A dead
                    // body may have a disabled collider or the stable ID may not match.
                    Character[] allChars = WorldQueryHelper.GetCachedSceneComponents<Character>();
                    Character closestDead = null;
                    float closestDeadXzSq = float.MaxValue;
                    float closestDeadAbsDy = float.MaxValue;
                    foreach (Character c in allChars)
                    {
                        if (c == null || c.alive) continue;
                        if (c.GetComponent<Inventory>() == null) continue;
                        Vector3 cp = c.transform.position;
                        if (ContainerItemAmountPolicy.IsBetterHorizontalCandidate(
                            cp.x - pos.x, cp.z - pos.z, cp.y - pos.y, 10f,
                            ref closestDeadXzSq, ref closestDeadAbsDy))
                        {
                            closestDead = c;
                        }
                    }
                    if (closestDead != null)
                    {
                        inv = closestDead.GetComponent<Inventory>();
                        ModRuntime.LegacyInfo($"[Container] HandleContainerStateRequest: found dead '{closestDead.name}' at xz={Mathf.Sqrt(closestDeadXzSq):F1}m from request pos");
                    }
                    else
                    {
                        ModRuntime.Log?.LogWarning($"[Container] HandleContainerStateRequest: no inventory at ({msg.PosX:F1},{msg.PosY:F1},{msg.PosZ:F1}) hash={msg.TargetEntityHash}");
                        DenyFirstOpen(requester, msg.FirstOpenId);
                        return;
                    }
                }
                else
                {
                    ModRuntime.LegacyInfo($"[Container] HandleContainerStateRequest: found by pos: '{inv.name}' invType={inv.invType} slots={inv.slots.Count}");
                }
            }

            Item openItem = inv.GetComponent<Item>();
            bool wasSearched = openItem != null && openItem.searched;
            if (msg.FirstOpenId > 0 && !NightmareContainerOpenPatch.Commit(_net, requester, inv))
            {
                DenyFirstOpen(requester, msg.FirstOpenId);
                return;
            }
            // Run one-time RN workbench seeding/capacity expansion when the requester is in reach,
            // but never drop the read-only ContainerStateSync snapshot if the proxy lagged a step
            // behind on sprint-and-open (dropping it left newly added items missing until re-entry).
            if (msg.WorkbenchStorage)
                NightmareWorkbenchSyncPatch.PrepareRemoteStorage(_net, requester, inv);
            if (inv.invType == Inventory.InvType.itemInv || inv.invType == Inventory.InvType.deathDrop)
                ContainerLootNetHandlers.FireRemoteContainerStoryTrigger(
                    _net, inv, EventTrigger.Type.onOpenContainer, "", false);

            if (!ContainerStateFanout.TryCapture(inv, new Vector3(msg.PosX, msg.PosY, msg.PosZ), out ContainerStateSyncMessage sync))
            {
                DenyFirstOpen(requester, msg.FirstOpenId);
                return;
            }
            sync.FirstOpenId = msg.FirstOpenId;
            sync.FirstOpenAllowed = msg.FirstOpenId > 0;
            ModRuntime.LegacyInfo($"[Container] HandleContainerStateRequest: responding with {sync.SlotCount} items in {sync.Capacity} slots");
            // Full snapshot only to the requester. Broadcast would wipe other
            // clients' mid-loot views (3+ and dual-open races).
            if (requester > 0)
            {
                _net.SendToPlayer(requester, NetMessageType.ContainerStateSync,
                    w => sync.Serialize(w), DeliveryMethod.ReliableOrdered);
            }
            else
            {
                _net.Broadcast(NetMessageType.ContainerStateSync, w => sync.Serialize(w),
                    DeliveryMethod.ReliableOrdered);
            }

            // Shared world: mark container searched for everyone (hover text).
            // Check wasSearched captured before Commit, since Commit marks openItem.searched while
            // IsApplyingRemoteState suppresses ContainerSearchedPatch's broadcast.
            // Workbenches never show "(Searched)" in vanilla/RN: leave searched false and self-heal.
            bool isWorkbench = msg.WorkbenchStorage || Patches.ContainerSyncHelpers.IsWorkbenchInventory(inv);
            if (isWorkbench)
            {
                if (openItem != null && openItem.searched)
                    openItem.searched = false;
            }
            else if (openItem != null && !wasSearched)
            {
                openItem.searched = true;
                Character oc = inv.GetComponent<Character>();
                if (oc != null) oc.searched = true;
                _net.Broadcast(NetMessageType.ContainerItem, w => new ContainerItemMessage
                {
                    PosX = msg.PosX,
                    PosY = msg.PosY,
                    PosZ = msg.PosZ,
                    Action = ContainerAction.Searched,
                    SlotIndex = 0,
                    ItemType = "",
                    Amount = 0,
                    Durability = 0,
                    Ammo = 0,
                    SaveId = WorldQueryHelper.ContainerSaveId(inv)
                }.Serialize(w), DeliveryMethod.ReliableOrdered);
            }
        }

        private void DenyFirstOpen(int requester, int id)
        {
            if (requester <= 0 || id <= 0)
                return;
            var denial = new ContainerStateSyncMessage { FirstOpenId = id };
            _net.SendToPlayer(requester, NetMessageType.ContainerStateSync,
                w => denial.Serialize(w), DeliveryMethod.ReliableOrdered);
        }
    }
}
