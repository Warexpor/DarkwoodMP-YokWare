using System;
using DWMPHorde;
using DWMPHorde.Logging;
using DWMPHorde.Patches;
using DWMPHorde.Sync;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>Container take/place deny + refund + state snapshot push.</summary>
    internal sealed partial class ContainerLootNetHandlers
    {
        internal void DenyContainerTake(int playerId, ContainerItemMessage msg, string reason)
        {
            SendContainerDenied(playerId, msg, reason, ContainerTakeDeniedMessage.ModeTakeRefund);
        }

        /// <summary>
        /// Host: place lost the race (type clash / bad amount / stack overflow).
        /// Refunds the optimistic place into the peer bag and snaps the container.
        /// </summary>
        internal void DenyContainerPlace(int playerId, ContainerItemMessage msg, string reason)
        {
            SendContainerDenied(playerId, msg, reason, ContainerTakeDeniedMessage.ModePlaceRefund);
        }

        internal void SendContainerDenied(int playerId, ContainerItemMessage msg, string reason, byte mode)
        {
            _net.SuppressRelay();
            string kind = mode == ContainerTakeDeniedMessage.ModePlaceRefund ? "place"
                : mode == ContainerTakeDeniedMessage.ModeTakeReturn ? "take (returned)" : "take";
            ModLog.Event(LogCat.Container,
                "[Container] H6 deny " + kind + " p" + playerId + " slot=" + msg.SlotIndex
                + " type=" + msg.ItemType + " amt=" + msg.Amount + " (" + reason + ")");

            _net.SendToPlayer(playerId, NetMessageType.ContainerTakeDenied, w =>
            {
                new ContainerTakeDeniedMessage
                {
                    PosX = msg.PosX,
                    PosY = msg.PosY,
                    PosZ = msg.PosZ,
                    SlotIndex = msg.SlotIndex,
                    ItemType = msg.ItemType ?? "",
                    Amount = msg.Amount > 0 ? msg.Amount : 1,
                    Mode = mode,
                    IsRecipe = msg.IsRecipe,
                    Durability = msg.Durability,
                    Ammo = msg.Ammo,
                    Upgrades = msg.Upgrades,
                    ShouldBeActive = msg.ShouldBeActive,
                    MountedLightCharge = msg.MountedLightCharge,
                    NightmareExtras = msg.NightmareExtras,
                    SaveId = msg.SaveId
                }.Serialize(w);
            }, LiteNetLib.DeliveryMethod.ReliableOrdered);

            // Push authoritative container snapshot so UI matches host.
            try
            {
                Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
                Inventory inv = WorldQueryHelper.FindInventory(pos, msg.SaveId);
                if (inv != null)
                    SendContainerStateSnapshotTo(playerId, inv, pos);
            }
            catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
        }

        internal void SendContainerStateSnapshotTo(int playerId, Inventory inv, Vector3 pos)
        {
            if (!ContainerStateFanout.TryCapture(inv, pos, out ContainerStateSyncMessage sync))
                return;
            _net.SendToPlayer(playerId, NetMessageType.ContainerStateSync,
                w => sync.Serialize(w), LiteNetLib.DeliveryMethod.ReliableOrdered);
        }

        internal void BroadcastContainerStateSnapshot(Inventory inv, Vector3 pos)
        {
            if (!ContainerStateFanout.TryCapture(inv, pos, out ContainerStateSyncMessage sync))
                return;
            _net.Broadcast(NetMessageType.ContainerStateSync,
                w => sync.Serialize(w), LiteNetLib.DeliveryMethod.ReliableOrdered);
        }

        internal void HandleContainerTakeDenied(ContainerTakeDeniedMessage msg)
        {
            if (_net.Role != NetworkRole.Client)
                return;

            if (msg.Mode == ContainerTakeDeniedMessage.ModePlaceRefund)
            {
                HandleContainerPlaceDenied(msg);
                return;
            }

            // Consume the pending pre-count (save-id key first for slid wrecks, then pos).
            Vector3 takePos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            bool haveTake = _pending.TryConsumePendingTake(takePos, msg.SlotIndex, msg.SaveId, out ContainerPendingNetHandlers.PendingTake take);

            ModLog.Event(LogCat.Container,
                "[Container] take denied by host — refunding " + msg.ItemType + " x" + msg.Amount
                + " (preTakeCount=" + take.PreCount + ")");

            // The host still owns this slot: the ContainerStateSync that follows the deny must
            // show it, so the optimistic local-remove mark for it must not hide it.
            Vector3 containerPos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            NightmareSharedToolPatch.NoteGrabDenied(containerPos, msg.SlotIndex, msg.ItemType);
            _pending.ClearPendingContainerRemove(containerPos, msg.SlotIndex, msg.SaveId);

            // A controller drop out of the chest: the item went to the ground, not the bag. Refused,
            // that ground copy had no source; refunding from the bag found nothing and it stayed
            // twice (chest and ground).
            if (Patches.ContainerDropItemPatch.TryRetractDrop(
                    Patches.ContainerDropItemPatch.SlotKey(containerPos, msg.SlotIndex)))
                return;

            // Not a take: a craft, repair or upgrade drew on pile materials that were already gone.
            // Undo that action; taking the ingredient back from the bag left a crafter without
            // it holding the product for free.
            if (!haveTake && Patches.WorkbenchUndo.TryUndo(containerPos))
                return;

            bool returnToContainer = msg.Mode == ContainerTakeDeniedMessage.ModeTakeReturn;

            try
            {
                Inventory pinv = Player.Instance != null ? Player.Instance.Inventory : null;
                if (pinv == null || pinv.slots == null || string.IsNullOrEmpty(msg.ItemType) || msg.Amount <= 0)
                    return;

                // The pending record knows what the optimistic take actually granted
                // (recipe flag, durability, ammo); the wire message only carries the type.
                bool isRecipe = haveTake ? take.IsRecipe : msg.IsRecipe;
                string wireType = haveTake && !string.IsNullOrEmpty(take.ItemType) ? take.ItemType : msg.ItemType;
                float durability = haveTake ? take.Durability : -1f;
                int ammo = haveTake ? take.Ammo : 0;

                // Vanilla grabItem parks the item on the cursor, not in a bag slot — a denied
                // drag-take is undone by dropping the cursor stack, not by a bag search.
                bool cursorCancelled = ContainerSyncHelpers.TryCancelCursorItem(
                    containerPos, msg.SlotIndex, wireType, isRecipe, msg.Amount);

                int totalNow = ContainerSyncHelpers.CountPlayerItem(wireType, isRecipe);

                int toRemove;
                if (take.PreCount >= 0)
                {
                    // Precise refund: only the surplus since the take, never more than the
                    // denied amount plus the loot-share extra that came with it (items of this
                    // type gained elsewhere meanwhile stay).
                    toRemove = Math.Min(msg.Amount + take.ShareExtra, Math.Max(0, totalNow - take.PreCount));
                }
                else if (cursorCancelled)
                {
                    // The cursor stack was the whole take; nothing reached the bag.
                    toRemove = 0;
                }
                else
                {
                    // No pre-count recorded, for example after a reconnect;
                    // fall back to the claimed amount.
                    toRemove = msg.Amount;
                }

                if (toRemove <= 0)
                {
                    if (!cursorCancelled)
                    {
                        ModLog.Warn(LogCat.Container,
                            "[Container] refund: nothing to remove (totalNow=" + totalNow
                            + " preTakeCount=" + take.PreCount + ")");
                    }
                    else if (returnToContainer)
                        ReturnToContainer(containerPos, msg, wireType, isRecipe, msg.Amount, durability, ammo);
                    return;
                }

                int removed = Math.Min(toRemove, totalNow);
                removed = ContainerSyncHelpers.RemoveGrantedFromPlayer(
                    wireType, isRecipe, removed, durability, ammo, msg.NightmareExtras, msg.Upgrades);
                if (returnToContainer)
                    ReturnToContainer(containerPos, msg, wireType, isRecipe,
                        Math.Min(removed, msg.Amount), durability, ammo);
            }
            catch (System.Exception ex)
            {
                ModLog.Warn(LogCat.Container, "refund failed: " + ex.Message);
            }

            try
            {
                if (Player.Instance != null)
                {
                    DWMPHorde.Patches.PersonalFlavorHud.BeginBypass();
                    try { Player.Instance.displayMessage(Loc.T("Already taken…")); }
                    finally { DWMPHorde.Patches.PersonalFlavorHud.EndBypass(); }
                }
            }
            catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
        }

        /// <summary>
        /// A refused place leaves this game's container slot holding the item that goes back to the
        /// bag. The host's snapshot normally corrects the slot, but a host without that container
        /// sends none, and the item then sat in both the bag and the chest.
        /// </summary>
        private static void TakeBackFromContainer(ContainerTakeDeniedMessage msg)
        {
            try
            {
                if (string.IsNullOrEmpty(msg.ItemType) || msg.Amount <= 0)
                    return;
                Inventory inv = WorldQueryHelper.FindInventory(
                    new Vector3(msg.PosX, msg.PosY, msg.PosZ), msg.SaveId);
                if (inv == null || inv.slots == null || msg.SlotIndex >= inv.slots.Count)
                    return;
                InvSlot slot = inv.slots[msg.SlotIndex];
                InvItemClass it = slot != null ? slot.invItem : null;
                if (InvItemClass.isNull(it))
                    return;
                string held = it.isRecipe ? it.recipeFor : it.type;
                if (held != msg.ItemType || it.isRecipe != msg.IsRecipe
                    || !InvItemTransferApply.IdentityMatches(it, msg.NightmareExtras, msg.Upgrades))
                    return;
                if (it.amount > msg.Amount)
                {
                    it.amount -= msg.Amount;
                    it.refresh();
                }
                else
                    slot.removeItem();
            }
            catch (System.Exception ex)
            {
                ModLog.Warn(LogCat.Container, "place refund: container slot not cleared: " + ex.Message);
            }
        }

        /// <summary>
        /// The host has no such container (ModeTakeReturn): the item taken back from the bag goes
        /// into this game's container slot again. Before, it was only taken out of the bag, and
        /// the container here had already lost it: it was gone from this game.
        /// </summary>
        private static void ReturnToContainer(Vector3 pos, ContainerTakeDeniedMessage msg,
            string itemType, bool isRecipe, int amount, float durability, int ammo)
        {
            if (amount <= 0 || string.IsNullOrEmpty(itemType))
                return;
            Inventory inv = WorldQueryHelper.FindInventory(pos, msg.SaveId);
            if (inv == null || inv.slots == null)
            {
                ModLog.Warn(LogCat.Container, "[Container] return: no container here at " + pos
                    + " for " + itemType + " x" + amount);
                return;
            }
            InvItemClass back = null;
            bool created = false;
            if (msg.SlotIndex < inv.slots.Count)
            {
                InvSlot slot = inv.slots[msg.SlotIndex];
                if (InvItemClass.isNull(slot.invItem))
                {
                    back = slot.createItem(itemType, amount, 1f, InvItem.ModifierQuality.none, isRecipe);
                    created = true;
                }
                else if (ContainerSyncHelpers.IsStackable(slot.invItem)
                    && ContainerSyncHelpers.ItemTypeMatchesWire(slot.invItem, itemType, isRecipe)
                    && InvItemTransferApply.IdentityMatches(slot.invItem, msg.NightmareExtras, msg.Upgrades))
                {
                    slot.invItem.amount += amount;
                    slot.invItem.refresh();
                    back = slot.invItem;
                    durability = -1f;
                }
            }
            if (InvItemClass.isNull(back))
            {
                InvSlot free = inv.getNextFreeSlot();
                if (free != null)
                {
                    back = free.createItem(itemType, amount, 1f, InvItem.ModifierQuality.none, isRecipe);
                    created = true;
                }
            }
            if (InvItemClass.isNull(back))
            {
                ModLog.Warn(LogCat.Container, "[Container] return: no room in " + inv.name + " for " + itemType);
                return;
            }
            if (created)
            {
                if (durability >= 0f)
                    InvItemTransferApply.ApplyMeta(back, durability, ammo, msg.ShouldBeActive);
                InvItemUpgradeWire.Apply(back, msg.Upgrades);
                InvItemTransferApply.ApplyExtras(back, msg.NightmareExtras);
                InvItemTransferApply.ApplyMountedLightCharge(back, msg.MountedLightCharge);
            }
            ModLog.Event(LogCat.Container, "[Container] returned " + itemType + " x" + amount + " to " + inv.name);
        }

        /// <summary>
        /// Host rejected an optimistic PlaceItem. ContainerStateSync (sent with the deny)
        /// clears the local container slot; restore the item into the player bag.
        /// </summary>
        private void HandleContainerPlaceDenied(ContainerTakeDeniedMessage msg)
        {
            ModLog.Event(LogCat.Container,
                "[Container] place denied by host — restoring " + msg.ItemType + " x" + msg.Amount
                + " to bag");

            Vector3 denyPos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            _pending.ClearPendingContainerPlace(denyPos, msg.SlotIndex, msg.SaveId);
            _pending.ClearPendingContainerRemove(denyPos, msg.SlotIndex, msg.SaveId);
            TakeBackFromContainer(msg);

            try
            {
                if (Player.Instance == null || Player.Instance.Inventory == null
                    || string.IsNullOrEmpty(msg.ItemType) || msg.Amount <= 0)
                    return;

                Inventory pinv = Player.Instance.Inventory;
                // createItem Durability arg is 0..1 multiplier — pass 1f then absolute meta.
                InvItemClass item = new InvItemClass(msg.ItemType, 1f, msg.Amount, InvItem.ModifierQuality.none, msg.IsRecipe);
                if (item.baseClass == null)
                {
                    pinv.addItemType(msg.ItemType, msg.Amount);
                }
                else
                {
                    Sync.InvItemTransferApply.ApplyMeta(
                        item, msg.Durability, msg.Ammo, msg.ShouldBeActive);
                    Sync.InvItemUpgradeWire.Apply(item, msg.Upgrades);
                    InvItemTransferApply.ApplyMountedLightCharge(item, msg.MountedLightCharge);
                    InvItemTransferApply.ApplyExtras(item, msg.NightmareExtras);
                    // addItem → free/new slot via createItem(source); preserves ammo/dur/active.
                    InvItemClass created = pinv.addItem(item, addSlotIfNoPlace: true);
                    if (InvItemClass.isNull(created))
                    {
                        ModLog.Warn(LogCat.Container,
                            "[Container] place refund: addItem failed for " + msg.ItemType);
                    }
                }
            }
            catch (System.Exception ex)
            {
                ModLog.Warn(LogCat.Container, "place refund failed: " + ex.Message);
            }

            try
            {
                if (Player.Instance != null)
                {
                    DWMPHorde.Patches.PersonalFlavorHud.BeginBypass();
                    try { Player.Instance.displayMessage(Loc.T("Could not place — returned to bag")); }
                    finally { DWMPHorde.Patches.PersonalFlavorHud.EndBypass(); }
                }
            }
            catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
        }
    }
}
