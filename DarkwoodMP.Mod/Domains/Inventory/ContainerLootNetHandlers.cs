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
    /// Container loot take/put/place + deny/refund + hideout/reputation.
    /// </summary>
    internal sealed partial class ContainerLootNetHandlers
    {
        private readonly LanNetworkManager _net;
        private readonly ContainerPendingNetHandlers _pending;

        private const int MaxContainerPlaceAmount = 999;
        private const float HideoutUpgradeFindRadius = 1.5f;
        private const int MaxPendingHideoutUpgrades = 32;
        private readonly System.Collections.Generic.List<HideoutUpgradeMessage> _pendingHideoutUpgrades =
            new System.Collections.Generic.List<HideoutUpgradeMessage>(8);

        internal ContainerLootNetHandlers(LanNetworkManager net, ContainerPendingNetHandlers pending)
        {
            _net = net ?? throw new System.ArgumentNullException(nameof(net));
            _pending = pending ?? throw new System.ArgumentNullException(nameof(pending));
        }

        internal void HandleHideoutUpgrade(HideoutUpgradeMessage msg)
        {
            ApplyHideoutUpgrade(msg, queueIfMissing: true);
        }

        internal void ApplyHideoutUpgrade(HideoutUpgradeMessage msg, bool queueIfMissing)
        {
            Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            // Newer than the join snapshot's word on this oven.
            if (queueIfMissing)
                _net.BulkSyncHandlers?.ForgetPendingHideoutOven(pos);
            // 0.5f was too tight vs HideoutStateSync (1f) / oven key rounding — late/live miss.
            ExperienceMachine best = WorldQueryHelper.FindNearest<ExperienceMachine>(pos, HideoutUpgradeFindRadius);
            if (best == null)
            {
                if (queueIfMissing)
                {
                    for (int i = _pendingHideoutUpgrades.Count - 1; i >= 0; i--)
                    {
                        var p = _pendingHideoutUpgrades[i];
                        if (Mathf.Abs(p.PosX - msg.PosX) < 0.05f
                            && Mathf.Abs(p.PosY - msg.PosY) < 0.05f
                            && Mathf.Abs(p.PosZ - msg.PosZ) < 0.05f)
                            _pendingHideoutUpgrades.RemoveAt(i);
                    }
                    if (_pendingHideoutUpgrades.Count >= MaxPendingHideoutUpgrades)
                        _pendingHideoutUpgrades.RemoveAt(0);
                    _pendingHideoutUpgrades.Add(msg);
                    ModRuntime.LegacyInfo($"[HideoutUpgrade] queued — no ExperienceMachine near {pos}");
                }
                else
                    ModRuntime.Log?.LogWarning("[HideoutUpgrade] no ExperienceMachine found near " + pos);
                return;
            }

            if (msg.IsOn && !best.isOn)
            {
                // Vanilla enable() also makes it the local player's home (and respawn point);
                // a peer lighting its oven must not move this player's home.
                Player local = Player.Instance;
                ExperienceMachine ownHome = local != null ? local.experienceMachine : null;
                best.enable();
                if (local != null)
                    local.experienceMachine = ownHome;
            }
            else if (!msg.IsOn && best.isOn)
            {
                // Another player moved out; the oven stays lit while it is still someone's home.
                // The mover is named in the message: relayed to a third player it arrives on the
                // host's connection, and the mover's own stale home kept the old oven lit there.
                Player local = Player.Instance;
                int mover = msg.PlayerId > 0 ? msg.PlayerId : _net.CurrentReceivePlayerId;
                bool stillHome = (local != null && local.experienceMachine == best)
                    || Patches.OvenHomes.IsOtherPlayersHome(best, mover);
                if (!stillHome)
                    best.disable();
            }
        }

        /// <summary>Session reset: a queued upgrade must not apply to a later session's hideout.</summary>
        internal void ClearPendingHideoutUpgrades() => _pendingHideoutUpgrades.Clear();

        internal void TryFlushPendingHideoutUpgrades()
        {
            if (_pendingHideoutUpgrades.Count == 0) return;
            for (int i = _pendingHideoutUpgrades.Count - 1; i >= 0; i--)
            {
                var msg = _pendingHideoutUpgrades[i];
                Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
                if (WorldQueryHelper.FindNearest<ExperienceMachine>(pos, HideoutUpgradeFindRadius) == null)
                    continue;
                _pendingHideoutUpgrades.RemoveAt(i);
                ApplyHideoutUpgrade(msg, queueIfMissing: false);
            }
        }

        /// <summary>The shop of the trader standing at <paramref name="pos"/> (its own spot), or null.</summary>
        private static Inventory FindTraderShop(Vector3 pos)
        {
            NPC[] all = WorldQueryHelper.GetCachedSceneComponents<NPC>();
            Inventory best = null;
            float bestXzSq = float.MaxValue;
            float bestAbsDy = float.MaxValue;
            for (int i = 0; i < all.Length; i++)
            {
                NPC npc = all[i];
                if (npc == null || !npc.trader || npc.inventory == null)
                    continue;
                Vector3 ip = npc.inventory.transform.position;
                if (ContainerItemAmountPolicy.IsBetterHorizontalCandidate(
                    ip.x - pos.x, ip.z - pos.z, ip.y - pos.y, 2.5f,
                    ref bestXzSq, ref bestAbsDy))
                {
                    best = npc.inventory;
                }
            }
            return best;
        }

        internal void HandleContainerItem(ContainerItemMessage msg)
        {
            if (msg.Action == ContainerAction.SharedToolReceipt)
            {
                if (_net.Role == NetworkRole.Client)
                    NightmareSharedToolPatch.Finish(msg);
                else
                    _net.SuppressRelay();
                return;
            }
            Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            // A closed trade window closes the trader's shop, which the container lookup (chests,
            // bodies, bags) never finds: its story trigger was dropped with a warning.
            Inventory inv = msg.Action == ContainerAction.CloseContainer ? FindTraderShop(pos) : null;
            if (inv == null)
                inv = WorldQueryHelper.FindInventory(pos, msg.SaveId);
            if (msg.Action == ContainerAction.UseSharedTool)
            {
                if (_net.Role == NetworkRole.Host)
                {
                    _net.SuppressRelay();
                    NightmareSharedToolPatch.Commit(_net, inv, msg);
                }
                return;
            }
            if (msg.Action == ContainerAction.DismantleItem)
            {
                if (_net.Role == NetworkRole.Host)
                {
                    _net.SuppressRelay();
                    NightmareSharedDismantlePatch.Commit(_net, inv, msg);
                }
                return;
            }
            if (inv == null)
            {
                // Client: the container has not spawned here yet (chunk still loading while
                // live edits arrive). Hold the edit instead of dropping it ("no inventory"
                // lost workbench edits and essence removes until the next open).
                if (_net.Role == NetworkRole.Client
                    && (msg.Action == ContainerAction.TakeItem || msg.Action == ContainerAction.RemoveItem || msg.Action == ContainerAction.PlaceItem))
                {
                    _pending.QueueMissingContainerAction(msg);
                    return;
                }
                ModRuntime.Log?.LogWarning($"[Container] HandleContainerItem: no inventory at {pos} for {msg.Action} slot={msg.SlotIndex} type={msg.ItemType}");
                        // Host: peer took from a missing inventory; refund the optimistic loot.
                if (_net.Role == NetworkRole.Host
                    && msg.Action != ContainerAction.CloseContainer
                    && (msg.Action == ContainerAction.TakeItem || msg.Action == ContainerAction.RemoveItem)
                    && _net.CurrentReceivePlayerId > 0)
                {
                    // The bag may have been destroyed on this peer's own looted notice
                    // while the take was still in flight (both reliable-ordered, fanned
                    // through different paths). The snapshot holds what the host's copy
                    // contained at destroy time: grant that exact take instead of
                    // denying it into a refund against a gone bag.
                    if (_net.TryConsumeLootedDeathBagTake(
                        pos, msg.SaveId, msg.SlotIndex, msg.ItemType ?? "",
                        msg.IsRecipe, msg.Amount))
                    {
                        _net.SuppressRelay();
                        return;
                    }
                    SendContainerDenied(_net.CurrentReceivePlayerId, msg, "no inventory",
                        ContainerTakeDeniedMessage.ModeTakeReturn);
                }
                // Host: peer put an item into a missing inventory; the item already left its bag,
                // so hand it back (the next container sync would otherwise erase it).
                else if (_net.Role == NetworkRole.Host
                    && msg.Action == ContainerAction.PlaceItem
                    && _net.CurrentReceivePlayerId > 0)
                {
                    DenyContainerPlace(_net.CurrentReceivePlayerId, msg, "no inventory");
                }
                if ((msg.Action == ContainerAction.CloseContainer || msg.Action == ContainerAction.RechargeMountedLight)
                    && _net.Role == NetworkRole.Host)
                    _net.SuppressRelay();
                return;
            }

            if (msg.Action == ContainerAction.CloseContainer)
            {
                if (_net.Role == NetworkRole.Host)
                    _net.SuppressRelay();
                FireRemoteContainerStoryTrigger(inv, EventTrigger.Type.onCloseContainer, msg);
                return;
            }

            // Only inbound dispatch reaches here: on the host a positive receive id is a client
            // message (IsApplyingRemoteState is true for every inbound message, so it cannot
            // tell host-origin from client-origin).
            bool fromClient = _net.Role == NetworkRole.Host && _net.CurrentReceivePlayerId > 0;

            ModRuntime.LegacyInfo($"[Container] HandleContainerItem: {msg.Action} inv={inv.name} type={inv.invType} pos={pos} slot={msg.SlotIndex} type={msg.ItemType} amt={msg.Amount}");

            if (msg.Action == ContainerAction.RechargeMountedLight)
            {
                InvSlot lightSlot = msg.SlotIndex >= 0 && msg.SlotIndex < inv.slots.Count ? inv.slots[msg.SlotIndex] : null;
                InvItemClass item = lightSlot != null ? lightSlot.invItem : null;
                int lightAmt = Patches.ContainerSyncHelpers.EffectiveItemAmount(item);
                int msgLightAmt = ContainerItemAmountPolicy.NormalizeAmount(msg.Amount, Patches.ContainerSyncHelpers.IsStackable(item));
                if (!InvItemTransferApply.HasMountedFlashlight(item) || item.type != msg.ItemType || lightAmt != msgLightAmt)
                {
                    if (fromClient)
                        _net.SuppressRelay();
                    return;
                }
                InvItemTransferApply.ApplyMountedLightCharge(item, 100f);
                item.refresh();
            }
            else if (msg.Action == ContainerAction.TakeItem || msg.Action == ContainerAction.RemoveItem)
            {
                // Apply the removal only if the slot still contains the matching item.
                // Simultaneous dual-loot: second peer loses the race → deny + refund (no relay).
                if (fromClient && !TryHostValidateContainerTake(inv, msg, out string denyReason))
                {
                    DenyContainerTake(_net.CurrentReceivePlayerId, msg, denyReason);
                    return;
                }
                // A party dream's loot: one copy per dreamer, and this one already has theirs.
                if (fromClient && DreamLootParty.IsRepeatTake(inv, msg.SlotIndex, msg.ItemType, _net.CurrentReceivePlayerId))
                {
                    DenyContainerTake(_net.CurrentReceivePlayerId, msg, "dream loot: already took theirs");
                    return;
                }
                if (fromClient && msg.Action == ContainerAction.RemoveItem && msg.ToolGrabId > 0)
                    NightmareSharedToolPatch.RecordHostGrab(_net.CurrentReceivePlayerId, msg);

                if (msg.SlotIndex >= 0 && msg.SlotIndex < inv.slots.Count)
                {
                    InvSlot slot = inv.slots[msg.SlotIndex];
                    if (slot != null && !InvItemClass.isNull(slot.invItem))
                    {
                        // Soft type check on clients (host already validated).
                        if (!string.IsNullOrEmpty(msg.ItemType)
                            && !Patches.ContainerSyncHelpers.ItemTypeMatchesWire(
                                slot.invItem, msg.ItemType, msg.IsRecipe))
                        {
                            ModRuntime.Log?.LogWarning(
                                $"[Container] HandleContainerItem: type mismatch slot {msg.SlotIndex} "
                                + $"have={slot.invItem.type} msg={msg.ItemType} recipe={msg.IsRecipe}");
                            return;
                        }

                        bool stackable = Patches.ContainerSyncHelpers.IsStackable(slot.invItem);
                        int slotAmount = Patches.ContainerSyncHelpers.EffectiveItemAmount(slot.invItem);
                        int taken = Math.Min(Math.Max(msg.Amount, stackable ? 0 : 1), slotAmount);
                        if (ContainerItemAmountPolicy.ShouldClearWholeSlot(msg.Amount, slot.invItem.amount, stackable))
                        {
                            ModRuntime.LegacyInfo($"[Container] HandleContainerItem: removing {slot.invItem.type} x{slotAmount} from slot {msg.SlotIndex}");
                            slot.removeItem();
                        }
                        else
                        {
                            ModRuntime.LegacyInfo($"[Container] HandleContainerItem: removing {msg.Amount} from {slot.invItem.type} (had {slotAmount})");
                            slot.invItem.removeAmount(msg.Amount);
                        }
                        FireRemoteContainerStoryTrigger(inv, EventTrigger.Type.onTakeInvItem, msg);
                        if (fromClient)
                        {
                            DreamLootParty.HostAfterTake(inv, msg.SlotIndex, msg.ItemType, taken, msg.Durability, msg.Ammo,
                                msg.IsRecipe, msg.Upgrades, msg.ShouldBeActive, _net.CurrentReceivePlayerId);
                            OxygenTankParty.HostContainerTake(_net, inv, msg.ItemType, _net.CurrentReceivePlayerId);
                        }

                        // World dropped-item pickups (shiny stone): empty inventory still leaves the GO.
                        // DestroyEmptyItemInvAt only destroys Item.isDroppedItem, not wardrobes or chests.
                        if (inv.invType == Inventory.InvType.itemInv)
                        {
                            try { Sync.WorldPhysicsSyncService.DestroyEmptyItemInvAt(inv.transform.position); }
                            catch (System.Exception ex)
                            {
                                if (ModRuntime.VerboseLogging)
                                    ModRuntime.Log?.LogWarning("[Container] empty itemInv destroy: " + ex.Message);
                            }
                        }
                    }
                    else
                    {
                        ModRuntime.Log?.LogWarning($"[Container] HandleContainerItem: slot {msg.SlotIndex} already empty (type={msg.ItemType})");
                        // Already empty itemInv; still try to clear the ghost mesh.
                        if (inv.invType == Inventory.InvType.itemInv)
                        {
                            try { Sync.WorldPhysicsSyncService.DestroyEmptyItemInvAt(inv.transform.position); }
                            catch (Exception ex) { ModLog.Swallowed(ex); /* non-fatal */ }
                        }
                    }
                    if (fromClient && inv.invType == Inventory.InvType.deathDrop)
                        _net.CombatDeathBagHandlers?.TryHostFanDeathBagEmptied(inv, afterClientTake: true);
                    WorkbenchUiRefresh.RefreshIfWorkbenchOpen(inv);
                }
                else
                {
                    ModRuntime.Log?.LogWarning($"[Container] HandleContainerItem: slot index {msg.SlotIndex} >= slots count {inv.slots.Count}");
                }
            }
            else if (msg.Action == ContainerAction.PlaceItem)
            {
                // Host trust: reject out-of-bounds place amounts (no silent mint / vanish).
                if (fromClient && (msg.Amount <= 0 || msg.Amount > MaxContainerPlaceAmount))
                {
                    DenyContainerPlace(_net.CurrentReceivePlayerId, msg, "amount out of bounds");
                    return;
                }

                if (msg.SlotIndex >= 0 && msg.SlotIndex < inv.slots.Count && inv.slots[msg.SlotIndex] != null)
                {
                    InvSlot slot = inv.slots[msg.SlotIndex];
                    bool empty = InvItemClass.isNull(slot.invItem);
                    bool canMerge = !empty && ContainerSyncHelpers.IsStackable(slot.invItem)
                        && ContainerSyncHelpers.ItemTypeMatchesWire(slot.invItem, msg.ItemType, msg.IsRecipe)
                        && InvItemTransferApply.TagsMatch(slot.invItem, msg.NightmareExtras);
                    if (fromClient && !empty && !canMerge)
                    {
                        // Place race: the slot contains a different type; do not overwrite.
                        // Check this before the capacity gate so a full slot of another type
                        // reports occupied, not a misleading stack-capacity deny.
                        // Land the item in a free slot of the same container instead of
                        // bouncing it back to the bag (concurrent workbench editing puts
                        // two players on the same slot); deny only a full container.
                        int freeSlot = FindFreeSlotIndex(inv, msg.SlotIndex);
                        if (freeSlot < 0)
                        {
                            DenyContainerPlace(_net.CurrentReceivePlayerId, msg,
                                "slot occupied by " + slot.invItem.type);
                            return;
                        }
                        if (InstalledGame.IsNightmare && PlaceExceedsCapacity(msg))
                        {
                            DenyContainerPlace(_net.CurrentReceivePlayerId, msg, "Nightmare stack capacity");
                            return;
                        }
                        ApplyPlaceIntoSlot(inv, freeSlot, msg);
                        FireRemoteContainerStoryTrigger(inv, EventTrigger.Type.onPlaceItem, msg);
                        // Only arm after a successful place (deny must not mark).
                        if (msg.IsPlayerPlaced)
                            Patches.ItemDoublePickupPatch.MarkContainerSlotPlayerPlaced(inv, freeSlot);
                        // Clear the optimistic item at the originally targeted slot; the
                        // snapshot below carries the host truth (item at the free slot).
                        TakeBackFromContainer(new ContainerTakeDeniedMessage
                        {
                            PosX = msg.PosX,
                            PosY = msg.PosY,
                            PosZ = msg.PosZ,
                            SlotIndex = msg.SlotIndex,
                            ItemType = msg.ItemType,
                            Amount = msg.Amount,
                            IsRecipe = msg.IsRecipe,
                            NightmareExtras = msg.NightmareExtras,
                            Upgrades = msg.Upgrades,
                            SaveId = msg.SaveId
                        });
                        Vector3 denyPos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
                        _pending.ClearPendingContainerPlace(denyPos, msg.SlotIndex, msg.SaveId);
                        _net.SuppressRelay();
                        BroadcastContainerStateSnapshot(inv, denyPos);
                        WorkbenchUiRefresh.RefreshIfWorkbenchOpen(inv);
                        return;
                    }
                    if (fromClient && InstalledGame.IsNightmare)
                    {
                        InvItem def;
                        if (empty)
                            def = Singleton<ItemsDatabase>.Instance?.getItem(msg.IsRecipe ? "recipe" : msg.ItemType, instantiate: false);
                        else
                            def = slot.invItem?.baseClass;
                        int existing = empty ? 0 : ContainerSyncHelpers.EffectiveItemAmount(slot.invItem);
                        int cap = NightmareStrongStackPatch.EffectiveMaxAmount(def,
                            NightmareStrongStackPatch.ActorIsStrong(_net, _net.CurrentReceivePlayerId));
                        if (def == null || (long)existing + msg.Amount > cap)
                        {
                            DenyContainerPlace(_net.CurrentReceivePlayerId, msg, "Nightmare stack capacity");
                            return;
                        }
                    }
                    if (InvItemClass.isNull(slot.invItem))
                    {
                        ApplyPlaceIntoSlot(inv, msg.SlotIndex, msg);
                        FireRemoteContainerStoryTrigger(inv, EventTrigger.Type.onPlaceItem, msg);
                        // Only arm after a successful place (deny must not mark).
                        if (msg.IsPlayerPlaced)
                            Patches.ItemDoublePickupPatch.MarkContainerSlotPlayerPlaced(inv, msg.SlotIndex);
                    }
                    else if (canMerge)
                    {
                        // Stack merge race: reject if combined stack would exceed the place cap
                        // (otherwise the placer loses the overflow silently).
                        long merged = (long)slot.invItem.amount + msg.Amount;
                        if (fromClient && merged > MaxContainerPlaceAmount)
                        {
                            DenyContainerPlace(_net.CurrentReceivePlayerId, msg, "stack overflow");
                            return;
                        }
                        if (InstalledGame.IsNightmare)
                        {
                            var source = new InvItemClass(slot.invItem) { amount = msg.Amount, durability = msg.Durability };
                            slot.invItem.durability = InvItemClass.getStackedDurability(slot.invItem, source, msg.Amount);
                        }
                        slot.invItem.amount += msg.Amount;
                        slot.invItem.refresh();
                        FireRemoteContainerStoryTrigger(inv, EventTrigger.Type.onPlaceItem, msg);
                        if (msg.IsPlayerPlaced)
                            Patches.ItemDoublePickupPatch.MarkContainerSlotPlayerPlaced(inv, msg.SlotIndex);
                    }
                    else if (fromClient)
                    {
                        // Place race: the slot contains a different type; do not overwrite.
                        // Without a refund the placer already removed the item from their bag
                        // and kept it only in the local container — item vanish on deny.
                        DenyContainerPlace(_net.CurrentReceivePlayerId, msg,
                            "slot occupied by " + slot.invItem.type);
                    }
                }
                else if (fromClient)
                {
                    DenyContainerPlace(_net.CurrentReceivePlayerId, msg, "bad slot index");
                }
                WorkbenchUiRefresh.RefreshIfWorkbenchOpen(inv);
            }
            else if (msg.Action == ContainerAction.Searched)
            {
                Item item = inv.GetComponent<Item>();
                if (item != null)
                {
                    if (Patches.ContainerSyncHelpers.IsWorkbenchInventory(inv))
                    {
                        item.searched = false;
                    }
                    else
                    {
                        item.searched = true;
                        Character c = inv.GetComponent<Character>();
                        if (c != null)
                            c.searched = true;
                    }
                }
            }
        }

        /// <summary>
        /// Host: first empty slot other than <paramref name="skipSlot"/> (-1 when none).
        /// Place-race redirect lands here so two players putting into the same slot do
        /// not bounce each other back to the bag.
        /// </summary>
        private static int FindFreeSlotIndex(Inventory inv, int skipSlot)
        {
            if (inv == null || inv.slots == null)
                return -1;
            for (int i = 0; i < inv.slots.Count; i++)
            {
                if (i == skipSlot)
                    continue;
                InvSlot s = inv.slots[i];
                if (s != null && InvItemClass.isNull(s.invItem))
                    return i;
            }
            return -1;
        }

        /// <summary>Host: the place amount overfills an empty slot under Nightmare caps.</summary>
        private bool PlaceExceedsCapacity(ContainerItemMessage msg)
        {
            InvItem def = Singleton<ItemsDatabase>.Instance?.getItem(msg.IsRecipe ? "recipe" : msg.ItemType, instantiate: false);
            if (def == null)
                return true;
            int cap = NightmareStrongStackPatch.EffectiveMaxAmount(def,
                NightmareStrongStackPatch.ActorIsStrong(_net, _net.CurrentReceivePlayerId));
            return (long)msg.Amount > cap;
        }

        /// <summary>Host: create the placed stack in an empty slot with full wire meta.</summary>
        private static void ApplyPlaceIntoSlot(Inventory inv, int slotIdx, ContainerItemMessage msg)
        {
            InvSlot target = inv.slots[slotIdx];
            InvItemClass created = target.createItem(msg.ItemType, msg.Amount, 1f,
                InvItem.ModifierQuality.none, msg.IsRecipe);
            if (InvItemClass.isNull(created))
                return;
            Sync.InvItemTransferApply.ApplyMeta(
                created, msg.Durability, msg.Ammo, msg.ShouldBeActive);
            Sync.InvItemUpgradeWire.Apply(created, msg.Upgrades);
            InvItemTransferApply.ApplyMountedLightCharge(created, msg.MountedLightCharge);
            InvItemTransferApply.ApplyExtras(created, msg.NightmareExtras);
        }

        /// <summary>Host: slot still holds the claimed type/amount for a take/remove.</summary>
        internal static bool TryHostValidateContainerTake(Inventory inv, ContainerItemMessage msg, out string reason)
        {
            reason = null;
            if (inv == null || inv.slots == null)
            {
                reason = "no inv";
                return false;
            }
            if (msg.SlotIndex < 0 || msg.SlotIndex >= inv.slots.Count || inv.slots[msg.SlotIndex] == null)
            {
                reason = "bad slot";
                return false;
            }
            InvSlot slot = inv.slots[msg.SlotIndex];
            if (InvItemClass.isNull(slot.invItem))
            {
                reason = "slot empty";
                return false;
            }
            if (!string.IsNullOrEmpty(msg.ItemType)
                && !Patches.ContainerSyncHelpers.ItemTypeMatchesWire(
                    slot.invItem, msg.ItemType, msg.IsRecipe))
            {
                reason = "type mismatch have=" + slot.invItem.type
                    + (slot.invItem.isRecipe ? ("/" + slot.invItem.recipeFor) : "");
                return false;
            }
            bool stackable = Patches.ContainerSyncHelpers.IsStackable(slot.invItem);
            if (!ContainerItemAmountPolicy.IsTakeAmountValid(msg.Amount, slot.invItem.amount, stackable, out reason))
                return false;
            if (!InvItemTransferApply.IdentityMatches(slot.invItem, msg.NightmareExtras, msg.Upgrades))
            {
                reason = "item tag mismatch";
                return false;
            }
            return true;
        }

        /// <summary>
        /// Apply shared NPC reputation (and optional attackedID / dead trailers). Host and
        /// clients both apply; night-trader reputation is ignored (per-player) but
        /// attackedID / dead / deadID still apply — world story state. Writes Flags.npcStates
        /// directly so it works if the NPC GameObject is not loaded yet.
        /// </summary>
        internal void HandleReputationSync(ReputationSyncMessage msg)
        {
            if (string.IsNullOrEmpty(msg.NpcName)) return;

            bool perPlayerRep = Patches.ReputationSyncUtil.IsPerPlayerReputationNpcName(msg.NpcName);
            if (perPlayerRep && !msg.HasAttackedId && !msg.HasDead
                && !msg.HasPortrait && !msg.HasAnimLibrary)
                return;

            // Portrait / anim-library trailers can arrive without needing Flags; apply first.
            if (msg.HasPortrait)
                Patches.NpcAttackedIdSync.ApplyPortrait(msg);
            if (msg.HasAnimLibrary)
                Patches.NpcAttackedIdSync.ApplyAnimLibrary(msg);

            // Night-trader visual fan: do not create/overwrite Flags standing.
            if (perPlayerRep && !msg.HasAttackedId && !msg.HasDead)
                return;

            var flags = Singleton<Flags>.Instance;
            if (flags == null) return;

            var state = flags.getNPCState(msg.NpcName);
            if (state == null)
            {
                state = new Flags.NPCState
                {
                    name = msg.NpcName,
                    // Never seed night-trader standing from a host attackedID/dead fan-out.
                    reputation = perPlayerRep ? 0 : msg.Reputation,
                    wantsToTalk = true
                };
                flags.npcStates.Add(state);
            }
            else if (!perPlayerRep)
            {
                state.reputation = msg.Reputation;
            }
            if (!perPlayerRep)
            {
                Patches.ReputationSyncUtil.MirrorSharedTraderReputation(msg.NpcName, msg.Reputation);
                Patches.ReputationSyncUtil.RefreshOpenTrade(msg.NpcName);
            }

            if (msg.HasAttackedId)
                Patches.NpcAttackedIdSync.ApplyAttackedId(state, msg.NpcName, msg.AttackedId);
            if (msg.HasDead)
                Patches.NpcAttackedIdSync.ApplyDead(state, msg.NpcName, msg.Dead, msg.DeadId);

            if (!perPlayerRep)
                ModRuntime.LegacyInfo($"[RepSync] applied shared rep '{msg.NpcName}': {msg.Reputation}");
            else if (msg.HasAttackedId || msg.HasDead)
                ModRuntime.LegacyInfo(
                    $"[RepSync] applied story marks '{msg.NpcName}' attackedID={state.attackedID} dead={state.dead} (rep left per-player)");
        }

        private void FireRemoteContainerStoryTrigger(Inventory inv, EventTrigger.Type triggerType, ContainerItemMessage msg)
        {
            FireRemoteContainerStoryTrigger(_net, inv, triggerType, msg.ItemType, msg.IsRecipe);
        }

        /// <summary>
        /// Client container open/take/place runs <c>sendTriggerInfo</c> only on that
        /// machine, and client one-shots are blocked. Replay on the host so the
        /// GameEvent fans out. Host's own open/take already fired locally.
        /// </summary>
        internal static void FireRemoteContainerStoryTrigger(
            LanNetworkManager net, Inventory inv, EventTrigger.Type triggerType, string itemType, bool isRecipe)
        {
            if (net == null || net.Role != NetworkRole.Host || net.CurrentReceivePlayerId <= 0)
                return;
            if (inv == null) return;

            string value = "";
            if (triggerType != EventTrigger.Type.onOpenContainer
                && triggerType != EventTrigger.Type.onCloseContainer)
                value = isRecipe ? "recipe" : (itemType ?? "");

            DialogHostApplyGuard.BeginWorldOnly();
            try
            {
            if (triggerType == EventTrigger.Type.onOpenContainer
                || triggerType == EventTrigger.Type.onCloseContainer)
                Core.sendTriggerInfo(inv.gameObject, triggerType);
                else
                    Core.sendTriggerInfo(inv.gameObject, triggerType, value);
                ModRuntime.LegacyInfo(
                    "[Container] host story trigger " + triggerType + " on " + inv.name
                    + (string.IsNullOrEmpty(value) ? "" : " value=" + value));
            }
            catch (Exception ex)
            {
                ModRuntime.Log?.LogWarning("[Container] story trigger: " + ex.Message);
            }
            finally
            {
                DialogHostApplyGuard.EndWorldOnly();
            }
        }
    }
}
