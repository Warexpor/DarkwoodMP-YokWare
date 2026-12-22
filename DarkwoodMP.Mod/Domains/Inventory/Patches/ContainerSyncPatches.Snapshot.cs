using System.Collections.Generic;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>Slot state snapshot for change detection.</summary>
    internal struct SlotSnapshot
    {
        public int Index;
        public string Type;
        public int Amount;
        public float Durability;
        public int Ammo;
        public bool IsRecipe;
        public string[] Upgrades;
        public bool ShouldBeActive;
        public float MountedLightCharge;
        public NightmareItemExtras NightmareExtras;
    }

    /// <summary>
    /// Shared helper for taking inventory snapshots and sending diffs.
    /// </summary>
    internal static class ContainerSnapshotHelper
    {
        internal static Dictionary<int, SlotSnapshot> TakeSnapshot(Inventory inv)
        {
            var dict = new Dictionary<int, SlotSnapshot>(inv.slots.Count);
            for (int i = 0; i < inv.slots.Count; i++)
            {
                var slot = inv.slots[i];
                if (!InvItemClass.isNull(slot.invItem))
                {
                    bool isRecipe = slot.invItem.isRecipe;
                    dict[i] = new SlotSnapshot
                    {
                        Index = i,
                        Type = isRecipe ? slot.invItem.recipeFor : slot.invItem.type,
                        Amount = ContainerSyncHelpers.EffectiveItemAmount(slot.invItem),
                        Durability = slot.invItem.durability,
                        Ammo = slot.invItem.ammo,
                        IsRecipe = isRecipe,
                        Upgrades = Sync.InvItemUpgradeWire.CollectNames(slot.invItem),
                        ShouldBeActive = slot.invItem.shouldBeActive,
                        MountedLightCharge = InvItemTransferApply.MountedLightCharge(slot.invItem),
                        NightmareExtras = InvItemTransferApply.CaptureExtras(slot.invItem),
                    };
                }
            }
            return dict;
        }

        internal static void SendDiff(Inventory inv, Dictionary<int, SlotSnapshot> before)
        {
            if (before == null || inv == null) return;
            SendDiff(inv, before, TakeSnapshot(inv));
        }

        /// <summary><see cref="SendDiff(Inventory, Dictionary{int, SlotSnapshot})"/> against an after-snapshot already taken.</summary>
        private static void SendDiff(Inventory inv, Dictionary<int, SlotSnapshot> before, Dictionary<int, SlotSnapshot> after)
        {
            Vector3 pos = inv.transform.position;

            foreach (var kv in after)
            {
                if (before.TryGetValue(kv.Key, out var prev))
                {
                    if (kv.Value.Type == prev.Type && kv.Value.Amount > prev.Amount)
                    {
                        int added = kv.Value.Amount - prev.Amount;
                        // The wire merge blends the ADDED stack's durability over the host
                        // slot (vanilla weighted average). kv.Value.Durability is the
                        // post-merge whole-stack value: sending it as the added stack's
                        // own durability double-blends on the host and the value drifts
                        // on every merge. Invert the blend to recover the added stack.
                        float addedDurability = Sync.StackDurability.AddedStackDurability(
                            prev.Amount, prev.Durability, kv.Value.Amount, kv.Value.Durability);
                        ContainerSyncHelpers.SendContainerAction(ContainerAction.PlaceItem, pos, kv.Key, kv.Value.Type, added, addedDurability, kv.Value.Ammo, isPlayerPlaced: true, isRecipe: kv.Value.IsRecipe, upgrades: kv.Value.Upgrades, shouldBeActive: kv.Value.ShouldBeActive,
                            mountedLightCharge: kv.Value.MountedLightCharge, nightmareExtras: kv.Value.NightmareExtras);
                    }
                }
                else
                {
                    ContainerSyncHelpers.SendContainerAction(ContainerAction.PlaceItem, pos, kv.Key, kv.Value.Type, kv.Value.Amount, kv.Value.Durability, kv.Value.Ammo, isPlayerPlaced: true, isRecipe: kv.Value.IsRecipe, upgrades: kv.Value.Upgrades, shouldBeActive: kv.Value.ShouldBeActive,
                        mountedLightCharge: kv.Value.MountedLightCharge, nightmareExtras: kv.Value.NightmareExtras);
                }
            }
        }

        /// <summary>
        /// Full before/after sync for craft (and similar) mutations that both
        /// remove ingredients from and optionally stack products into a shared
        /// pile. Place-only <see cref="SendDiff"/> misses ingredient consume.
        /// </summary>
        internal static void SendFullDiff(Inventory inv, Dictionary<int, SlotSnapshot> before)
        {
            if (before == null || inv == null) return;
            var after = TakeSnapshot(inv);
            Vector3 pos = inv.transform.position;

            foreach (var kv in before)
            {
                if (!after.TryGetValue(kv.Key, out var now))
                {
                    ContainerSyncHelpers.SendContainerAction(
                        ContainerAction.RemoveItem, pos, kv.Key, kv.Value.Type, kv.Value.Amount,
                        kv.Value.Durability, kv.Value.Ammo, isRecipe: kv.Value.IsRecipe,
                        upgrades: kv.Value.Upgrades, shouldBeActive: kv.Value.ShouldBeActive,
                        mountedLightCharge: kv.Value.MountedLightCharge, nightmareExtras: kv.Value.NightmareExtras);
                    continue;
                }

                if (kv.Value.Type != now.Type || kv.Value.IsRecipe != now.IsRecipe)
                {
                    ContainerSyncHelpers.SendContainerAction(
                        ContainerAction.RemoveItem, pos, kv.Key, kv.Value.Type, kv.Value.Amount,
                        kv.Value.Durability, kv.Value.Ammo, isRecipe: kv.Value.IsRecipe,
                        upgrades: kv.Value.Upgrades, shouldBeActive: kv.Value.ShouldBeActive,
                        mountedLightCharge: kv.Value.MountedLightCharge, nightmareExtras: kv.Value.NightmareExtras);
                    ContainerSyncHelpers.SendContainerAction(
                        ContainerAction.PlaceItem, pos, kv.Key, now.Type, now.Amount,
                        now.Durability, now.Ammo, isPlayerPlaced: true, isRecipe: now.IsRecipe,
                        upgrades: now.Upgrades, shouldBeActive: now.ShouldBeActive,
                        mountedLightCharge: now.MountedLightCharge, nightmareExtras: now.NightmareExtras);
                    continue;
                }

                if (now.Amount < kv.Value.Amount)
                {
                    ContainerSyncHelpers.SendContainerAction(
                        ContainerAction.RemoveItem, pos, kv.Key, kv.Value.Type,
                        kv.Value.Amount - now.Amount, kv.Value.Durability, kv.Value.Ammo,
                        isRecipe: kv.Value.IsRecipe, upgrades: kv.Value.Upgrades,
                        shouldBeActive: kv.Value.ShouldBeActive,
                        mountedLightCharge: kv.Value.MountedLightCharge, nightmareExtras: kv.Value.NightmareExtras);
                }
                else if (now.Amount == kv.Value.Amount
                    && now.MountedLightCharge == 100f && kv.Value.MountedLightCharge >= 0f
                    && kv.Value.MountedLightCharge < now.MountedLightCharge)
                {
                    ContainerSyncHelpers.SendContainerAction(ContainerAction.RechargeMountedLight,
                        pos, kv.Key, now.Type, now.Amount, now.Durability, now.Ammo);
                }
                else if (now.Amount == kv.Value.Amount
                    && (System.Math.Abs(now.Durability - kv.Value.Durability) > 0.001f
                        || (InstalledGame.IsNightmare && (now.Ammo != kv.Value.Ammo
                            || now.ShouldBeActive != kv.Value.ShouldBeActive
                            || !string.Equals(now.NightmareExtras.RecipeTag ?? "", kv.Value.NightmareExtras.RecipeTag ?? "", System.StringComparison.Ordinal)))))
                {
                    // Recipes drain durability and the overhaul can recharge a shared item in place.
                    ContainerSyncHelpers.SendContainerAction(
                        ContainerAction.RemoveItem, pos, kv.Key, kv.Value.Type, kv.Value.Amount,
                        kv.Value.Durability, kv.Value.Ammo, isRecipe: kv.Value.IsRecipe,
                        upgrades: kv.Value.Upgrades, shouldBeActive: kv.Value.ShouldBeActive,
                        mountedLightCharge: kv.Value.MountedLightCharge, nightmareExtras: kv.Value.NightmareExtras);
                    ContainerSyncHelpers.SendContainerAction(
                        ContainerAction.PlaceItem, pos, kv.Key, now.Type, now.Amount,
                        now.Durability, now.Ammo, isPlayerPlaced: true, isRecipe: now.IsRecipe,
                        upgrades: now.Upgrades, shouldBeActive: now.ShouldBeActive,
                        mountedLightCharge: now.MountedLightCharge, nightmareExtras: now.NightmareExtras);
                }
            }

            // The same after: the sends above change no slot here (the host's take hooks put a
            // dream copy back a frame later), so a second snapshot would read the same slots.
            SendDiff(inv, before, after);
        }
    }

    /// <summary>Per-invocation snapshot state for transfer-to-opened-inventory patches.</summary>
    internal struct ContainerSnapshotState
    {
        public bool Active;
        public Dictionary<int, SlotSnapshot> Snapshot;
    }
}
