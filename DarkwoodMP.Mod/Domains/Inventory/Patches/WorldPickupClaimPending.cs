using System;
using System.Collections.Generic;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Client-side optimistic pickup claim (non-GUID world + GUID drops). Records
    /// pre-count so a host ClaimDeny / lost Remove can refund only the surplus
    /// granted by the race. A recipe's live item type is always "recipe", so the
    /// recipe it teaches (<c>recipeFor</c>) rides along and is what the count and the
    /// removal match on.
    /// </summary>
    internal static class WorldPickupClaimPending
    {
        private struct Entry
        {
            public string ItemType;
            public string RecipeFor;
            public int Amount;
            public int PreCount;
            /// <summary>The taken copy (vanilla items of one type differ in wear and ammo).</summary>
            public float Durability;
            public int Ammo;
            public NightmareItemExtras Extras;
            public string[] Upgrades;
        }

        private static readonly Dictionary<Sync.WorldPhysicsSyncService.PosNameKey, Entry> _pending =
            new Dictionary<Sync.WorldPhysicsSyncService.PosNameKey, Entry>(8);
        private static readonly Dictionary<string, Entry> _pendingGuid = new Dictionary<string, Entry>(8);

        private static Sync.WorldPhysicsSyncService.PosNameKey Key(float x, float y, float z, string objectName)
        {
            return Sync.WorldPhysicsSyncService.MakePosNameKey(x, y, z, objectName);
        }

        internal static void Record(float x, float y, float z, string objectName,
            string itemType, int amount, int preCount, string recipeFor = null, float durability = -1f, int ammo = 0,
            NightmareItemExtras extras = default, string[] upgrades = null)
        {
            if (string.IsNullOrEmpty(objectName) || string.IsNullOrEmpty(itemType) || amount <= 0)
                return;
            _pending[Key(x, y, z, objectName)] = new Entry
            {
                ItemType = itemType,
                RecipeFor = recipeFor,
                Amount = amount,
                PreCount = preCount,
                Durability = durability,
                Ammo = ammo,
                Extras = extras,
                Upgrades = upgrades
            };
        }

        internal static void Clear(float x, float y, float z, string objectName)
        {
            _pending.Remove(Key(x, y, z, objectName));
        }

        internal static void Reset()
        {
            _pending.Clear();
            _pendingGuid.Clear();
        }

        // --- GUID drop claim pending (DroppedItemPickup host-auth) ---

        internal static void RecordGuid(string guid, string itemType, int amount, int preCount,
            string recipeFor = null, float durability = -1f, int ammo = 0,
            NightmareItemExtras extras = default, string[] upgrades = null)
        {
            if (string.IsNullOrEmpty(guid) || string.IsNullOrEmpty(itemType) || amount <= 0)
                return;
            _pendingGuid[guid] = new Entry
            {
                ItemType = itemType,
                RecipeFor = recipeFor,
                Amount = amount,
                PreCount = preCount,
                Durability = durability,
                Ammo = ammo,
                Extras = extras,
                Upgrades = upgrades
            };
        }

        internal static void ClearGuid(string guid)
        {
            if (string.IsNullOrEmpty(guid)) return;
            _pendingGuid.Remove(guid);
        }

        internal static bool TryRefundIfPendingGuid(string guid, string reason)
        {
            if (!string.IsNullOrEmpty(guid) && _pendingGuid.TryGetValue(guid, out Entry e))
            {
                _pendingGuid.Remove(guid);
                Refund(e.ItemType, e.Amount, e.PreCount, reason, e.RecipeFor, e.Durability, e.Ammo, e.Extras, e.Upgrades);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Remove surplus of itemType from the local player bag (container deny parity).
        /// <paramref name="recipeFor"/> non-empty: the item is that recipe (live type "recipe").
        /// </summary>
        internal static void Refund(string itemType, int amount, int preCount, string reason,
            string recipeFor = null, float durability = -1f, int ammo = 0,
            NightmareItemExtras extras = default, string[] upgrades = null)
        {
            if (string.IsNullOrEmpty(itemType) || amount <= 0)
                return;
            try
            {
                Inventory pinv = Player.Instance != null ? Player.Instance.Inventory : null;
                if (pinv == null || pinv.slots == null)
                    return;

                bool isRecipe = !string.IsNullOrEmpty(recipeFor);
                string wireType = isRecipe ? recipeFor : itemType;
                int totalNow = ContainerSyncHelpers.CountPlayerItem(wireType, isRecipe);
                int toRemove = preCount >= 0
                    ? Math.Min(amount, Math.Max(0, totalNow - preCount))
                    : amount;
                if (toRemove <= 0)
                {
                    ModLog.Warn(LogCat.World,
                        "[WorldPickup] refund skip (" + reason + "): nothing to remove type="
                        + wireType + " totalNow=" + totalNow + " pre=" + preCount);
                    return;
                }

                int removed = ContainerSyncHelpers.RemoveGrantedFromPlayer(
                    wireType, isRecipe, Math.Min(toRemove, totalNow), durability, ammo, extras, upgrades);

                ModLog.Event(LogCat.World,
                    "[WorldPickup] refunded " + (isRecipe ? "recipe:" : "") + wireType + " x" + removed
                    + " (" + reason + ")");

                if (Player.Instance != null)
                {
                    PersonalFlavorHud.BeginBypass();
                    try { Player.Instance.displayMessage(Loc.T("Already taken…")); }
                    finally { PersonalFlavorHud.EndBypass(); }
                }
            }
            catch (Exception ex)
            {
                ModLog.Warn(LogCat.World, "[WorldPickup] refund failed: " + ex.Message);
            }
        }

        /// <summary>Lost race: consume pending + refund once.</summary>
        internal static bool TryRefundIfPending(float x, float y, float z, string objectName, string reason)
        {
            var key = Key(x, y, z, objectName);
            if (!_pending.TryGetValue(key, out Entry e))
                return false;
            _pending.Remove(key);
            Refund(e.ItemType, e.Amount, e.PreCount, reason, e.RecipeFor, e.Durability, e.Ammo, e.Extras, e.Upgrades);
            return true;
        }
    }
}
