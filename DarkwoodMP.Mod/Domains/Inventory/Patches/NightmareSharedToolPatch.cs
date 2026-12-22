using System.Collections.Generic;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    [HarmonyPatch(typeof(InventoryController), "stackOrSwampItems")]
    internal static class NightmareSharedToolPatch
    {
        private sealed class PendingTool
        {
            internal int Id;
            internal InvItemClass Reserved;
            internal Vector3 Origin;
            internal int OriginSlot;
            internal int GrabId;
            internal bool GrabDenied;
            internal string Type;
        }

        private static readonly Dictionary<int, ContainerItemMessage> HostGrabs = new Dictionary<int, ContainerItemMessage>();
        private static readonly Dictionary<int, ContainerItemMessage> HostReceipts = new Dictionary<int, ContainerItemMessage>();
        private static InvItemClass _lastGrab; // reset-in: Reset
        private static int _grabId; // reset-in: Reset
        private static int _requestId; // reset-in: Reset
        private static PendingTool _pending; // reset-in: Reset

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        internal static void Reset()
        {
            HostGrabs.Clear();
            HostReceipts.Clear();
            _lastGrab = null;
            _grabId = 0;
            _requestId = 0;
            _pending = null;
        }

        internal static void ClearPeer(int id)
        {
            HostGrabs.Remove(id);
            HostReceipts.Remove(id);
        }

        private static bool IsTool(string type) => type == "acid" || type == "toolbox" || type == "battery9v";

        internal static int RecordLocalGrab(InvItemClass item)
        {
            if (!InstalledGame.IsNightmare || !ClientWorldHelper.IsClient || !IsTool(item?.type))
                return 0;
            _lastGrab = item;
            return ++_grabId;
        }

        internal static void RecordHostGrab(int playerId, ContainerItemMessage take)
        {
            if (InstalledGame.IsNightmare && IsTool(take.ItemType)
                && (!HostGrabs.TryGetValue(playerId, out var previous) || take.ToolGrabId > previous.ToolGrabId))
                HostGrabs[playerId] = take;
        }

        private static bool IsShared(Inventory inv)
            => ContainerSyncHelpers.IsContainer(inv) && !PersonalPads.Contains(inv.transform);

        internal static bool WithinReach(RemotePlayerProxy actor, Inventory inv)
        {
            if (actor?.CachedCharBase?.alive != true || Player.Instance == null || !IsShared(inv)
                || NightmareWorldPad.ScopeOf(actor.transform) != NightmareWorldPad.ScopeOf(inv.transform)
                || NightmareContainerOpenPatch.IsTankChasingActor(actor))
                return false;
            return NightmareContainerOpenPatch.IsWithinInteractReach(
                actor.transform, inv, Player.Instance, NightmareContainerOpenPatch.RemoteProxyReachLagMargin);
        }

        private static NightmareCampaignPolicy.ToolMutation Mutation(InvItemClass item, string tool)
        {
            InvItem def = item?.baseClass;
            if (def == null)
                return default;
            return NightmareCampaignPolicy.ResolveToolMutation(tool, def.type,
                def.isMelee || def.isArmor, def.isFirearm, def.isFlashlight, InvItemTransferApply.HasMountedFlashlight(item),
                item.durability, def.maxDurability, item.timeDeactivated, item.recipeFor);
        }

        private static void Apply(InvItemClass target, NightmareCampaignPolicy.ToolMutation mutation)
        {
            if (mutation.RecipeTag != null)
                target.recipeFor = mutation.RecipeTag;
            if (mutation.Charge.HasValue)
                target.timeDeactivated = mutation.Charge.Value;
            if (mutation.Durability.HasValue)
                target.durability = mutation.Durability.Value;
            target.refresh();
        }

        [HarmonyPriority(Priority.First)]
        private static bool Prefix(InvItemClass destItem, InvItemClass sourceItem)
        {
            Inventory dest = destItem?.slot?.inventory;
            if (!IsShared(dest) || !IsTool(sourceItem?.type) || !NetGuard.Connected(out var net)
                || LanNetworkManager.IsApplyingRemoteState)
                return true;
            if (InvItemClass.isNull(destItem) || InvItemClass.isNull(sourceItem) || sourceItem.slot == null)
                return true;

            InvSlot origin = sourceItem.slot;
            Inventory source = origin.inventory;
            bool sharedSource = IsShared(source);
            // A gamepad grab copies the item to the cursor while leaving it in the slot.
            bool stillInSlot = !ReferenceEquals(sourceItem, _lastGrab) && !InvItemClass.isNull(origin.invItem);
            string tool = sourceItem.type;
            var mutation = Mutation(destItem, tool);
            if (!mutation.IsApplicable)
                return true;
            if (!mutation.ChangesItem || _pending != null || (stillInSlot && origin.invItem.type != tool))
                return false;
            if (net.Role == NetworkRole.Host)
            {
                ConsumeLocal(sourceItem, stillInSlot);
                Apply(destItem, mutation);
                if (sharedSource && source != dest)
                    ContainerStateFanout.Broadcast(net, source, evenIfEmpty: true);
                ContainerStateFanout.Broadcast(net, dest, evenIfEmpty: true);
                PlayToolSound(tool);
                return false;
            }

            int destIndex = dest.slots.IndexOf(destItem.slot);
            int originIndex = source?.slots?.IndexOf(origin) ?? -1;
            if (destIndex < 0 || destIndex >= ContainerStateSyncMessage.MaxCapacity
                || (sharedSource && (originIndex < 0 || originIndex >= ContainerStateSyncMessage.MaxCapacity)))
                return false;
            int grabId = ReferenceEquals(sourceItem, _lastGrab) ? _grabId : 0;
            if (sharedSource && !stillInSlot && grabId == 0)
                return false;
            if (!sharedSource)
                PeerItemPresence.SendLocalChange(tool, 0, held: stillInSlot ? 0 : sourceItem.amount);

            Vector3 at = dest.transform.position;
            Vector3 sourceAt = source != null ? source.transform.position : Vector3.zero;
            var message = new ContainerItemMessage
            {
                Action = ContainerAction.UseSharedTool, PosX = at.x, PosY = at.y, PosZ = at.z,
                SaveId = WorldQueryHelper.ContainerSaveId(dest), SlotIndex = (byte)destIndex,
                ItemType = destItem.type, Amount = ContainerSyncHelpers.EffectiveItemAmount(destItem), Durability = destItem.durability, Ammo = destItem.ammo,
                NightmareExtras = InvItemTransferApply.CaptureExtras(destItem), Upgrades = InvItemUpgradeWire.CollectNames(destItem),
                ToolType = tool, ToolRequestId = ++_requestId, ToolGrabId = grabId,
                ToolInSharedSlot = sharedSource && stillInSlot, ToolSourceSlot = (byte)Mathf.Max(0, originIndex),
                ToolSourceSaveId = sharedSource ? WorldQueryHelper.ContainerSaveId(source) : 0,
                ToolSourceX = sourceAt.x, ToolSourceY = sourceAt.y, ToolSourceZ = sourceAt.z
            };
            _pending = new PendingTool { Id = message.ToolRequestId, Origin = sourceAt, OriginSlot = originIndex, GrabId = grabId, Type = tool };
            if (message.ToolInSharedSlot)
                ClearCursor(sourceItem, despawn: false);
            else
            {
                _pending.Reserved = new InvItemClass(sourceItem) { amount = 1, UIInvItem = null };
                using (new NetworkApplyGuard())
                    ConsumeLocal(sourceItem, stillInSlot);
            }
            net.Send(NetMessageType.ContainerItem, w => message.Serialize(w), DeliveryMethod.ReliableOrdered);
            return false;
        }

        private static void ConsumeLocal(InvItemClass tool, bool stillInSlot)
        {
            if (stillInSlot && !ReferenceEquals(tool, tool.slot.invItem))
            {
                // The cursor and its original slot share a UI object.
                ClearCursor(tool, despawn: false);
                tool.slot.invItem.removeAmount(1);
                return;
            }
            if (tool.amount == 1)
                ClearCursor(tool);
            tool.removeAmount(1);
        }

        private static void ClearCursor(InvItemClass item, bool despawn = true)
        {
            Controller controller = Singleton<Controller>.Instance;
            if (controller == null || !ReferenceEquals(controller.pickedUpItem, item))
                return;
            controller.pickedUpItem = null;
            item.slot?.UIInvSlot?.controllerPickUp?.gameObject.SetActive(false);
            if (despawn && item.UIInvItem != null)
            {
                item.UIInvItem.despawn();
                item.UIInvItem = null;
            }
        }

        internal static void Commit(LanNetworkManager net, Inventory targetInv, ContainerItemMessage msg)
        {
            int actorId = net.CurrentReceivePlayerId;
            if (!InstalledGame.IsNightmare || !net.IsPeerReadyForGameplay(actorId) || msg.ToolRequestId <= 0)
                return;
            if (HostReceipts.TryGetValue(actorId, out var previous) && msg.ToolRequestId <= previous.ToolRequestId)
            {
                if (msg.ToolRequestId == previous.ToolRequestId)
                    SendReceipt(net, actorId, previous);
                return;
            }
            var receipt = new ContainerItemMessage { Action = ContainerAction.SharedToolReceipt, ToolRequestId = msg.ToolRequestId };
            var actor = net.GetProxy(actorId);
            InvItemClass target = GetSlotItem(targetInv, msg.SlotIndex);
            var mutation = Mutation(target, msg.ToolType);
            if (mutation.ChangesItem && WithinReach(actor, targetInv) && msg.NightmareExtras.Present
                && target.type == msg.ItemType
                && ContainerSyncHelpers.EffectiveItemAmount(target) == ContainerItemAmountPolicy.NormalizeAmount(msg.Amount, ContainerSyncHelpers.IsStackable(target))
                && target.durability == msg.Durability
                && target.ammo == msg.Ammo && InvItemTransferApply.IdentityMatches(target, msg.NightmareExtras, msg.Upgrades)
                && TryConsumeRemote(net, actor, msg))
            {
                Apply(target, mutation);
                receipt.ToolAccepted = true;
                ContainerStateFanout.Broadcast(net, targetInv, evenIfEmpty: true);
            }
            HostReceipts[actorId] = receipt;
            SendReceipt(net, actorId, receipt);
        }

        private static void SendReceipt(LanNetworkManager net, int playerId, ContainerItemMessage receipt)
            => net.SendToPlayer(playerId, NetMessageType.ContainerItem, w => receipt.Serialize(w), DeliveryMethod.ReliableOrdered);

        private static InvItemClass GetSlotItem(Inventory inv, int slot)
            => inv?.slots != null && slot < inv.slots.Count ? inv.slots[slot]?.invItem : null;

        private static bool TryConsumeRemote(LanNetworkManager net, RemotePlayerProxy actor, ContainerItemMessage msg)
        {
            if (msg.ToolInSharedSlot)
            {
                var pos = new Vector3(msg.ToolSourceX, msg.ToolSourceY, msg.ToolSourceZ);
                Inventory inv = WorldQueryHelper.FindInventory(pos, msg.ToolSourceSaveId);
                InvItemClass tool = GetSlotItem(inv, msg.ToolSourceSlot);
                if (!WithinReach(actor, inv) || InvItemClass.isNull(tool) || tool.type != msg.ToolType)
                    return false;
                tool.removeAmount(1);
                ContainerStateFanout.Broadcast(net, inv, evenIfEmpty: true);
                return true;
            }
            if (msg.ToolGrabId > 0)
            {
                if (!HostGrabs.TryGetValue(actor.PlayerId, out var grab) || grab.ToolGrabId != msg.ToolGrabId
                    || grab.ItemType != msg.ToolType || grab.Amount <= 0)
                    return false;
                grab.Amount--;
                HostGrabs[actor.PlayerId] = grab;
                return true;
            }
            if (!PeerItemPresence.TryDebit(actor.PlayerId, msg.ToolType))
                return false;
            return true;
        }

        internal static void NoteGrabDenied(Vector3 position, int slot, string type)
        {
            if (_pending?.Reserved != null && _pending.GrabId > 0 && _pending.OriginSlot == slot
                && _pending.Origin == position && _pending.Reserved.type == type)
            {
                _pending.GrabDenied = true;
                if (_lastGrab != null)
                    ClearCursor(_lastGrab);
            }
        }

        internal static bool WaitingForReceipt => _pending != null;

        internal static void Finish(ContainerItemMessage receipt)
        {
            if (_pending == null || _pending.Id != receipt.ToolRequestId)
                return;
            PendingTool pending = _pending;
            _pending = null;
            if (receipt.ToolAccepted)
                PlayToolSound(pending.Type);
            else if (!pending.GrabDenied && pending.Reserved != null && Player.Instance?.Inventory != null)
            {
                InvItemClass item = pending.Reserved;
                InvSlot slot = item.slot;
                if (slot?.inventory != null && !IsShared(slot.inventory) && InvItemClass.isNull(slot.invItem))
                    slot.createItem(item, 1);
                else
                    Player.Instance.Inventory.addItemTypeToPlayer(item.type, 1, dropIfNoRoom: true);
            }
        }

        private static void PlayToolSound(string tool)
        {
            if (Player.Instance != null)
                AudioController.Play(tool == "toolbox" ? "compressor_repair" : "gun_add_open_02", Player.Instance._transform);
        }
    }

    [HarmonyPatch]
    internal static class NightmareToolInputPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(InventoryController), "onShortClick");
            yield return AccessTools.Method(typeof(InventoryController), "onLongClick");
        }

        private static bool Prefix() => !NightmareSharedToolPatch.WaitingForReceipt && !NightmareWorkbenchCraftPatch.WaitingForReceipt;
    }
}
