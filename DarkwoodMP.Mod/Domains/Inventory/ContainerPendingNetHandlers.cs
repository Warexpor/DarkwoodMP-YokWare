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
    /// Pending remove/take tracking + client container state-sync apply (dupe prevention).
    /// </summary>
    internal sealed class ContainerPendingNetHandlers
    {
        private readonly LanNetworkManager _net;

        private readonly Dictionary<string, HashSet<int>> _pendingContainerRemoves =
            new Dictionary<string, HashSet<int>>();
        /// <summary>What an optimistic client take granted, for a precise deny refund.</summary>
        internal struct PendingTake
        {
            public int PreCount;
            public bool IsRecipe;
            public string ItemType;
            /// <summary>&lt; 0 when unknown.</summary>
            public float Durability;
            public int Ammo;
            /// <summary>Loot-share extra the take put in the bag on top of the stack (refunded with it).</summary>
            public int ShareExtra;
            /// <summary>Time.realtimeSinceStartup when the take was sent.</summary>
            public float RecordedAt;
        }

        private readonly Dictionary<string, PendingTake> _pendingTakePreCounts =
            new Dictionary<string, PendingTake>();
        private readonly List<string> _preCountScratch = new List<string>();

        /// <summary>A take whose deny could still be in flight keeps its record through a state sync.</summary>
        private const float PendingTakeInFlightSeconds = 5f;
        /// <summary>Unanswered take records are dropped after this long.</summary>
        private const float PendingTakeMaxAgeSeconds = 60f;

        internal ContainerPendingNetHandlers(LanNetworkManager net)
        {
            _net = net ?? throw new System.ArgumentNullException(nameof(net));
        }

        internal void ClearPendingContainerState()
        {
            _pendingContainerRemoves.Clear();
            _pendingContainerPlaces.Clear();
            _pendingTakePreCounts.Clear();
            _pendingEntityStates.Clear();
            _pendingPadStates.Clear();
            _pendingMissingActions.Clear();
        }

        /// <summary>
        /// A dream pad's container contents sent while this client's copy of the pad was still
        /// spawning (the host fans them out as its own pad settles, which beats a peer's load).
        /// They were dropped ("no inventory"), and the client kept the empty containers its own
        /// skipped roll left until the player opened one. Applied once the pad has loaded.
        /// </summary>
        private readonly List<KeyValuePair<float, ContainerStateSyncMessage>> _pendingPadStates =
            new List<KeyValuePair<float, ContainerStateSyncMessage>>();

        private void QueuePadState(ContainerStateSyncMessage msg)
        {
            for (int i = _pendingPadStates.Count - 1; i >= 0; i--)
            {
                ContainerStateSyncMessage p = _pendingPadStates[i].Value;
                if (Mathf.Abs(p.PosX - msg.PosX) < 0.2f && Mathf.Abs(p.PosY - msg.PosY) < 0.2f
                    && Mathf.Abs(p.PosZ - msg.PosZ) < 0.2f && p.SaveId == msg.SaveId)
                    _pendingPadStates.RemoveAt(i);
            }
            _pendingPadStates.Add(new KeyValuePair<float, ContainerStateSyncMessage>(Time.unscaledTime, msg));
            ModRuntime.LegacyInfo($"[Container] state for ({msg.PosX:F1},{msg.PosZ:F1}) held until the dream pad has loaded");
        }

        /// <summary>The dream pad finished loading here: fill the containers whose state came early.</summary>
        internal void FlushPendingPadStates()
        {
            if (_pendingPadStates.Count == 0 || _net.Role != NetworkRole.Client)
                return;
            var batch = new List<KeyValuePair<float, ContainerStateSyncMessage>>(_pendingPadStates);
            _pendingPadStates.Clear();
            for (int i = 0; i < batch.Count; i++)
            {
                ContainerStateSyncMessage msg = batch[i].Value;
                if (WorldQueryHelper.FindInventory(new Vector3(msg.PosX, msg.PosY, msg.PosZ), msg.SaveId) != null)
                    HandleContainerStateSync(msg);
                else
                    ModRuntime.LegacyInfo($"[Container] held pad state at ({msg.PosX:F1},{msg.PosZ:F1}): no container after the load; dropped");
            }
        }

        /// <summary>A pad that never finished loading (a cancelled entry) leaves nothing to fill.</summary>
        private void ExpirePendingPadStates(float now)
        {
            for (int i = _pendingPadStates.Count - 1; i >= 0; i--)
            {
                if (now - _pendingPadStates[i].Key > PendingEntityStateMaxAge)
                    _pendingPadStates.RemoveAt(i);
            }
        }

        private const float PendingEntityStateMaxAge = 30f;

        /// <summary>
        /// A creature's inventory sent before the creature reached this client (the host rolls a
        /// night spawn's loot as it spawns; the entity follows on the next snapshot), by host id.
        /// </summary>
        private readonly Dictionary<int, KeyValuePair<float, ContainerStateSyncMessage>> _pendingEntityStates =
            new Dictionary<int, KeyValuePair<float, ContainerStateSyncMessage>>();

        private readonly List<int> _entityStateScratch = new List<int>();

        /// <summary>Client tick: fill a waiting creature's inventory once the creature is here.</summary>
        internal void TryFlushPendingEntityStates()
        {
            if (_net.Role != NetworkRole.Client)
                return;
            float now = Time.unscaledTime;
            if (_pendingPadStates.Count > 0)
                ExpirePendingPadStates(now);
            if (_pendingEntityStates.Count == 0)
                return;
            _entityStateScratch.Clear();
            _entityStateScratch.AddRange(_pendingEntityStates.Keys);
            foreach (int hash in _entityStateScratch)
            {
                var entry = _pendingEntityStates[hash];
                if (CharacterTracker.FindByStableId((short)hash) != null)
                {
                    _pendingEntityStates.Remove(hash);
                    HandleContainerStateSync(entry.Value);
                }
                else if (now - entry.Key > PendingEntityStateMaxAge)
                {
                    _pendingEntityStates.Remove(hash);
                    // A character this client never maps to the host's id (a story NPC standing at
                    // its own spot) is still found where it stands; a container is not one.
                    ContainerStateSyncMessage msg = entry.Value;
                    Inventory at = WorldQueryHelper.FindInventory(new Vector3(msg.PosX, msg.PosY, msg.PosZ), msg.SaveId);
                    if (at != null && at.GetComponent<Character>() != null)
                    {
                        msg.EntityHash = 0;
                        HandleContainerStateSync(msg);
                    }
                    else
                        ModRuntime.LegacyInfo($"[Container] entity {hash} never arrived; its inventory state dropped");
                }
            }
        }

        internal static string ContainerKey(Vector3 pos, int saveId)
            => saveId > 0 ? "save:" + saveId : $"{pos.x:F2}_{pos.y:F2}_{pos.z:F2}";

        internal static string TakeKey(Vector3 pos, int slotIdx, int saveId)
            => saveId > 0 ? "save:" + saveId + "_" + slotIdx : $"{pos.x:F2}_{pos.y:F2}_{pos.z:F2}_{slotIdx}";

        /// <summary>
        /// A take/place/remove for a container this client has not spawned yet (chunk still
        /// loading while the host's live edits arrive). Dropped before ("no inventory"), the
        /// edit was lost until the next open: stale workbench views, denies, essence drift.
        /// Queued instead and applied oldest-first once the container resolves; a snapshot
        /// that applies first supersedes them.
        /// </summary>
        private readonly List<PendingActionQueue.Entry> _pendingMissingActions = new List<PendingActionQueue.Entry>();
        private const float PendingMissingActionMaxAge = 30f;
        private const int PendingMissingActionCap = 128;

        internal void QueueMissingContainerAction(ContainerItemMessage msg)
        {
            PendingActionQueue.Enqueue(_pendingMissingActions, msg, Time.unscaledTime, PendingMissingActionCap);
            ModRuntime.LegacyInfo($"[Container] {msg.Action} for missing container at ({msg.PosX:F1},{msg.PosZ:F1}) held ({_pendingMissingActions.Count} queued)");
        }

        /// <summary>Client tick: apply held edits whose container has spawned; drop the expired.</summary>
        internal void TryFlushPendingMissingActions()
        {
            if (_net.Role != NetworkRole.Client || _pendingMissingActions.Count == 0)
                return;
            float now = Time.unscaledTime;
            for (int i = 0; i < _pendingMissingActions.Count;)
            {
                PendingActionQueue.Entry e = _pendingMissingActions[i];
                Inventory inv = WorldQueryHelper.FindInventory(
                    new Vector3(e.Msg.PosX, e.Msg.PosY, e.Msg.PosZ), e.Msg.SaveId);
                if (inv != null)
                {
                    _pendingMissingActions.RemoveAt(i);
                    try
                    {
                        using (new NetworkApplyGuard())
                            _net.ContainerLootHandlers.HandleContainerItem(e.Msg);
                    }
                    catch (Exception ex) { ModLog.Swallowed(ex); /* non-fatal */ }
                }
                else if (PendingActionQueue.IsExpired(e, now, PendingMissingActionMaxAge))
                {
                    _pendingMissingActions.RemoveAt(i);
                    ModRuntime.LegacyInfo($"[Container] held {e.Msg.Action} at ({e.Msg.PosX:F1},{e.Msg.PosZ:F1}) expired; next open re-syncs");
                }
                else
                {
                    i++;
                }
            }
        }

        /// <summary>An applied snapshot is newer host truth: held edits for it are superseded.</summary>
        private void DropMissingActionsFor(ContainerStateSyncMessage msg)
        {
            PendingActionQueue.DropForContainer(_pendingMissingActions, msg.SaveId, msg.PosX, msg.PosY, msg.PosZ);
        }

        /// <summary>
        /// Records a pending RemoveItem/TakeItem so HandleContainerStateSync
        /// won't re-add the item to this slot (infinite loot dupe prevention).
        /// </summary>
        internal void RecordPendingContainerRemove(Vector3 pos, int slotIdx, int saveId = 0)
        {
            string key = ContainerKey(pos, saveId);
            if (!_pendingContainerRemoves.TryGetValue(key, out var set))
            {
                set = new HashSet<int>();
                _pendingContainerRemoves[key] = set;
            }
            set.Add(slotIdx);
        }

        /// <summary>
        /// Drops the pending local-remove mark for one slot. A host deny means the host still
        /// holds (or never lost) that slot, so the snapshot that follows must show it.
        /// </summary>
        internal void ClearPendingContainerRemove(Vector3 pos, int slotIdx, int saveId = 0)
        {
            string key = ContainerKey(pos, saveId);
            if (!_pendingContainerRemoves.TryGetValue(key, out var set))
            {
                // Slid wreck: the record may sit under the other key form. Drop both to
                // avoid shielding a ghost forever.
                string alt = saveId > 0 ? $"{pos.x:F2}_{pos.y:F2}_{pos.z:F2}" : null;
                if (alt != null && _pendingContainerRemoves.TryGetValue(alt, out var altSet))
                {
                    altSet.Remove(slotIdx);
                    if (altSet.Count == 0)
                        _pendingContainerRemoves.Remove(alt);
                }
                return;
            }
            set.Remove(slotIdx);
            if (set.Count == 0)
                _pendingContainerRemoves.Remove(key);
        }

        private readonly Dictionary<string, HashSet<int>> _pendingContainerPlaces =
            new Dictionary<string, HashSet<int>>();

        /// <summary>
        /// Records an optimistic PlaceItem so an older host snapshot arriving before the
        /// host processes the place does not wipe the just-placed stack (container
        /// swap/bounce flicker). Cleared on deny and after the snapshot that follows it.
        /// </summary>
        internal void RecordPendingContainerPlace(Vector3 pos, int slotIdx, int saveId = 0)
        {
            string key = ContainerKey(pos, saveId);
            if (!_pendingContainerPlaces.TryGetValue(key, out var set))
            {
                set = new HashSet<int>();
                _pendingContainerPlaces[key] = set;
            }
            set.Add(slotIdx);
        }

        internal void ClearPendingContainerPlace(Vector3 pos, int slotIdx, int saveId = 0)
        {
            string key = ContainerKey(pos, saveId);
            if (!_pendingContainerPlaces.TryGetValue(key, out var set))
            {
                string alt = saveId > 0 ? $"{pos.x:F2}_{pos.y:F2}_{pos.z:F2}" : null;
                if (alt != null && _pendingContainerPlaces.TryGetValue(alt, out var altSet))
                {
                    altSet.Remove(slotIdx);
                    if (altSet.Count == 0)
                        _pendingContainerPlaces.Remove(alt);
                }
                return;
            }
            set.Remove(slotIdx);
            if (set.Count == 0)
                _pendingContainerPlaces.Remove(key);
        }

        /// <summary>
        /// Records the player inventory count of an item type before a container take
        /// was sent. Used by HandleContainerTakeDenied for a precise refund.
        /// </summary>
        internal void RecordPendingTakePreCount(Vector3 pos, int slotIdx, int preCount,
            bool isRecipe = false, string itemType = null, float durability = -1f, int ammo = 0, int saveId = 0)
        {
            string key = TakeKey(pos, slotIdx, saveId);
            float now = Time.realtimeSinceStartup;
            PrunePendingTakes(null, now, PendingTakeMaxAgeSeconds);
            _pendingTakePreCounts[key] = new PendingTake
            {
                PreCount = preCount,
                IsRecipe = isRecipe,
                ItemType = itemType,
                Durability = durability,
                Ammo = ammo,
                RecordedAt = now
            };
        }

        /// <summary>The loot share added <paramref name="extra"/> on top of this take (ItemDoublePickupPatch).</summary>
        internal void AddPendingTakeShareExtra(Vector3 pos, int slotIdx, int extra)
        {
            if (extra <= 0)
                return;
            // The take may be keyed by save id (slid wreck); try that form first, then pos.
            int saveId = 0;
            try { saveId = Sync.WorldQueryHelper.ContainerSaveIdAt(pos); } catch (System.Exception ex) { ModLog.Swallowed(ex); saveId = 0; }
            if (saveId > 0 && _pendingTakePreCounts.TryGetValue(TakeKey(pos, slotIdx, saveId), out PendingTake saveTake))
            {
                saveTake.ShareExtra += extra;
                _pendingTakePreCounts[TakeKey(pos, slotIdx, saveId)] = saveTake;
                return;
            }
            string key = $"{pos.x:F2}_{pos.y:F2}_{pos.z:F2}_{slotIdx}";
            if (!_pendingTakePreCounts.TryGetValue(key, out PendingTake take))
                return;
            take.ShareExtra += extra;
            _pendingTakePreCounts[key] = take;
        }

        /// <summary>
        /// Drops take records at least <paramref name="minAge"/> old; with a container key prefix
        /// only that container's slots are considered.
        /// </summary>
        private void PrunePendingTakes(string containerPrefix, float now, float minAge)
        {
            if (_pendingTakePreCounts.Count == 0) return;
            _preCountScratch.Clear();
            foreach (var kv in _pendingTakePreCounts)
            {
                if (containerPrefix != null && !kv.Key.StartsWith(containerPrefix, StringComparison.Ordinal))
                    continue;
                if (now - kv.Value.RecordedAt >= minAge)
                    _preCountScratch.Add(kv.Key);
            }
            for (int i = 0; i < _preCountScratch.Count; i++)
                _pendingTakePreCounts.Remove(_preCountScratch[i]);
            _preCountScratch.Clear();
        }

        /// <summary>Removes a pending take pre-count entry after it's consumed or stale.</summary>
        internal void ClearPendingTakePreCount(Vector3 pos, int slotIdx, int saveId = 0)
        {
            _pendingTakePreCounts.Remove(TakeKey(pos, slotIdx, saveId));
            if (saveId > 0)
                _pendingTakePreCounts.Remove($"{pos.x:F2}_{pos.y:F2}_{pos.z:F2}_{slotIdx}");
        }


        /// <summary>Consume the pending take for a denied claim; false when none was recorded.</summary>
        internal bool ConsumePendingTake(string preKey, out PendingTake take)
        {
            bool found = _pendingTakePreCounts.TryGetValue(preKey, out take);
            _pendingTakePreCounts.Remove(preKey);
            if (!found)
                take = new PendingTake { PreCount = -1, Durability = -1f };
            return found;
        }

        internal bool TryConsumePendingTake(Vector3 pos, int slotIdx, int saveId, out PendingTake take)
        {
            if (saveId > 0 && _pendingTakePreCounts.TryGetValue(TakeKey(pos, slotIdx, saveId), out take))
            {
                _pendingTakePreCounts.Remove(TakeKey(pos, slotIdx, saveId));
                return true;
            }
            return ConsumePendingTake($"{pos.x:F2}_{pos.y:F2}_{pos.z:F2}_{slotIdx}", out take);
        }

        /// <summary>
        /// Host->Client: full container state snapshot.
        /// Clears all slots on the client container and recreates them from
        /// the host's authoritative slot data.
        /// </summary>
        internal void HandleContainerStateSync(ContainerStateSyncMessage msg)
        {
            if (_net.Role != NetworkRole.Client) return;
            if (msg.FirstOpenId > 0 && !msg.FirstOpenAllowed)
            {
                NightmareContainerOpenPatch.FinishClientOpen(msg.FirstOpenId, null, allowed: false);
                return;
            }
            // On the title or mid-load there is no container to fill: the world package carries the
            // contents, and opening one asks the host again.
            if (!LanNetworkManager.ClientCanApplyWorldBulk()) return;

            ModRuntime.LegacyInfo($"[Container] HandleContainerStateSync: hash={msg.EntityHash} pos=({msg.PosX:F1},{msg.PosY:F1},{msg.PosZ:F1}) slotCount={msg.SlotCount}");

            // Try exact entity hash lookup first
            Inventory inv = null;
            if (msg.EntityHash > 0)
            {
                Character c = CharacterTracker.FindByStableId((short)msg.EntityHash);
                if (c != null)
                {
                    inv = c.GetComponent<Inventory>();
                    if (inv == null)
                    {
                        ModRuntime.LegacyInfo($"[Container] HandleContainerStateSync: entity hash {msg.EntityHash} found '{c.name}' but no Inventory");
                        return;
                    }
                    ModRuntime.LegacyInfo($"[Container] HandleContainerStateSync: entity hash OK: '{c.name}' invType={inv.invType}");
                }
                else
                {
                    // Not here yet: wait for it. Its inventory is its own, and the position fallback
                    // filled whatever container it stood beside (a wardrobe, a death bag).
                    _pendingEntityStates[msg.EntityHash] = new KeyValuePair<float, ContainerStateSyncMessage>(Time.unscaledTime, msg);
                    ModRuntime.LegacyInfo($"[Container] HandleContainerStateSync: entity {msg.EntityHash} not here yet — waiting for it");
                    return;
                }
            }

            Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            // Hot path: client is waiting on a Nightmare first-open reply for this exact container.
            if (inv == null && msg.FirstOpenId > 0
                && NightmareContainerOpenPatch.TryGetPending(msg.FirstOpenId, out Inventory pendingOpen))
            {
                if (msg.SaveId > 0 && WorldQueryHelper.ContainerSaveId(pendingOpen) == msg.SaveId)
                    inv = pendingOpen;
                else
                {
                    float pdx = pendingOpen.transform.position.x - pos.x;
                    float pdz = pendingOpen.transform.position.z - pos.z;
                    if (pdx * pdx + pdz * pdz < 2.5f * 2.5f)
                        inv = pendingOpen;
                }
            }
            // Hot path: client just opened this container — avoid FindInventoryByPos scan.
            // Never match the workbench crafting-recipe inventory (it shares world pos with normalInventory).
            if (inv == null && Player.Instance != null)
            {
                Inventory opened = Player.Instance.openedItemInventory2 ?? Player.Instance.openedItemInventory;
                if (opened != null && opened.isWorkbench)
                    opened = null;
                if (opened != null && msg.SaveId > 0 && WorldQueryHelper.ContainerSaveId(opened) == msg.SaveId)
                    inv = opened;
                else if (opened != null)
                {
                    float odx = opened.transform.position.x - pos.x;
                    float odz = opened.transform.position.z - pos.z;
                    if (odx * odx + odz * odz < 2.5f * 2.5f)
                        inv = opened;
                }
            }
            if (inv == null)
            {
                inv = WorldQueryHelper.FindInventory(pos, msg.SaveId);
                if (inv == null && DreamSyncManager.IsDreamPadLoadingFor(pos))
                {
                    QueuePadState(msg);
                    return;
                }
                if (inv == null)
                {
                    ModRuntime.Log?.LogWarning($"[Container] HandleContainerStateSync: no inventory at ({msg.PosX:F1},{msg.PosY:F1},{msg.PosZ:F1}) hash={msg.EntityHash}");
                    return;
                }
                ModRuntime.LegacyInfo($"[Container] HandleContainerStateSync: found by pos: '{inv.name}' invType={inv.invType}");
            }

            // Log current client state before overwriting
            int beforeCount = 0;
            for (int i = 0; i < inv.slots.Count; i++)
                if (!InvItemClass.isNull(inv.slots[i].invItem)) beforeCount++;
            ModRuntime.LegacyInfo($"[Container] HandleContainerStateSync: client had {beforeCount} items, host says {msg.SlotCount} items — overwriting");

            // Check for pending local removes (dupe prevention): if the player
            // already took items from this container before the sync arrived,
            // don't re-add them.
            // Keyed by this game's own spot for it (where its takes were recorded): the host's
            // spot for a slid wreck is not this one.
            Vector3 localPos = inv.transform.position;
            string containerKey = $"{localPos.x:F2}_{localPos.y:F2}_{localPos.z:F2}";
            Vector3 msgPos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            string msgPosKey = $"{msg.PosX:F2}_{msg.PosY:F2}_{msg.PosZ:F2}";
            int localSaveId = 0;
            try { localSaveId = WorldQueryHelper.ContainerSaveId(inv); } catch (System.Exception ex) { ModLog.Swallowed(ex); localSaveId = 0; }
            var pendingKeys = new System.Collections.Generic.List<string>(4);
            pendingKeys.Add(containerKey);
            if (msgPosKey != containerKey)
                pendingKeys.Add(msgPosKey);
            if (msg.SaveId > 0)
            {
                string k = ContainerKey(msgPos, msg.SaveId);
                if (!pendingKeys.Contains(k))
                    pendingKeys.Add(k);
            }
            if (localSaveId > 0)
            {
                string k = ContainerKey(localPos, localSaveId);
                if (!pendingKeys.Contains(k))
                    pendingKeys.Add(k);
            }
            HashSet<int> pendingSlots = null;
            HashSet<int> pendingPlaceSlots = null;
            foreach (string k in pendingKeys)
            {
                if (_pendingContainerRemoves.TryGetValue(k, out var rs) && rs != null)
                {
                    if (pendingSlots == null)
                        pendingSlots = new HashSet<int>(rs);
                    else
                        pendingSlots.UnionWith(rs);
                }
                if (_pendingContainerPlaces.TryGetValue(k, out var ps) && ps != null)
                {
                    if (pendingPlaceSlots == null)
                        pendingPlaceSlots = new HashSet<int>(ps);
                    else
                        pendingPlaceSlots.UnionWith(ps);
                }
            }

            bool capacityChanged = false;
            if (msg.HasCapacity)
            {
                int targetCap = msg.Capacity < 0 ? 0 : (msg.Capacity > 128 ? 128 : msg.Capacity);
                if (inv.slots.Count < targetCap)
                {
                    capacityChanged = true;
                    while (inv.slots.Count < targetCap)
                        inv.addSlot();
                }
                else if (inv.slots.Count > targetCap && !inv.open)
                {
                    // Never shrink an already-open container/corpse: vanilla Inventory.show() pads
                    // deathDrop/itemInv slots up to labelName.Length/4 (e.g. Red Chomper 2 -> 4),
                    // and shrinking while open needlessly tears down and rebuilds the live UI.
                    while (inv.slots.Count > targetCap)
                        inv.removeSlot();
                }
                if (InstalledGame.IsNightmare && inv.TryGetComponent(out Item inspected))
                {
                    bool searched = !Patches.ContainerSyncHelpers.IsWorkbenchInventory(inv) && msg.Searched;
                    inspected.searched = searched;
                    if (inspected.TryGetComponent(out Character inspectedChar))
                        inspectedChar.searched = searched;
                }
            }

            // Host entries by slot for the pending-place and diff checks below.
            var hostBySlot = new Dictionary<int, SlotStateEntry>();
            int slotCount = msg.Slots != null ? System.Math.Min(msg.SlotCount, msg.Slots.Length) : 0;
            if (msg.Slots != null)
            {
                for (int h = 0; h < slotCount; h++)
                {
                    var he = msg.Slots[h];
                    if (he.SlotIndex >= 0 && he.SlotIndex < inv.slots.Count && !string.IsNullOrEmpty(he.ItemType))
                        hostBySlot[he.SlotIndex] = he;
                }
            }

            // Clear slots that differ from host state, keeping optimistic places the host has
            // not seen yet and leaving identical slots untouched so opening a workbench/container
            // does not tear down and rebuild live UI icons unnecessarily.
            for (int idx = 0; idx < inv.slots.Count; idx++)
            {
                var slot = inv.slots[idx];
                if (InvItemClass.isNull(slot.invItem))
                    continue;
                if (pendingPlaceSlots != null && pendingPlaceSlots.Contains(idx) && !hostBySlot.ContainsKey(idx))
                    continue;
                if (hostBySlot.TryGetValue(idx, out SlotStateEntry desired)
                    && (pendingSlots == null || !pendingSlots.Contains(idx))
                    && SlotMatchesEntry(slot.invItem, desired))
                    continue;
                slot.removeItem();
            }

            // Recreate missing or changed slots from host data, skipping slots with pending removes
            for (int i = 0; i < slotCount; i++)
            {
                var entry = msg.Slots[i];
                if (entry.SlotIndex < 0 || entry.SlotIndex >= inv.slots.Count || string.IsNullOrEmpty(entry.ItemType))
                    continue;

                // Skip slots that the player has pending local removal for
                if (pendingSlots != null && pendingSlots.Contains(entry.SlotIndex))
                {
                    if (ModRuntime.VerboseLogging)
                        ModRuntime.LegacyInfo($"[Container] HandleContainerStateSync: skipping slot {entry.SlotIndex} ({entry.ItemType}) — pending local removal");
                    continue;
                }

                // Already identical and untouched above: keep the live slot and UI icon intact.
                if (SlotMatchesEntry(inv.slots[entry.SlotIndex].invItem, entry))
                    continue;

                // Durability on the wire is absolute (vanilla InvItemClass.durability).
                // createItem's float arg is a 0..1 multiplier — always pass 1f then assign.
                InvItemClass created = inv.slots[entry.SlotIndex].createItem(
                    entry.ItemType, entry.Amount, 1f,
                    InvItem.ModifierQuality.none, entry.IsRecipe);
                if (!InvItemClass.isNull(created))
                {
                    Sync.InvItemTransferApply.ApplyMeta(
                        created, entry.Durability, entry.Ammo, entry.ShouldBeActive);
                    Sync.InvItemUpgradeWire.Apply(created, entry.Upgrades);
                    InvItemTransferApply.ApplyMountedLightCharge(created, entry.MountedLightCharge);
                    InvItemTransferApply.ApplyExtras(created, entry.NightmareExtras);
                    created.refresh();
                }
            }

            // If capacity grew while the container UI is already open, newly added slots have no
            // UIInvSlot until the UI rebuilds. Vanilla Inventory.hide() clears Player.openedItemInventory
            // (and destroys removeWhenEmpty bags if empty), so restore those references around the rebuild
            // or the panel will stay orphaned in the middle of the screen.
            if (capacityChanged && inv.open)
            {
                Player localPlayer = Player.Instance;
                bool wasOpen1 = localPlayer != null && localPlayer.openedItemInventory == inv;
                bool wasOpen2 = localPlayer != null && localPlayer.openedItemInventory2 == inv;
                string label = wasOpen2 ? "Storage" : "";
                bool emptyRemovable = inv.removeWhenEmpty && inv.getAllItems().Count == 0;
                if (!emptyRemovable)
                {
                    bool prevRemoveWhenEmpty = inv.removeWhenEmpty;
                    inv.removeWhenEmpty = false;
                    try
                    {
                        inv.hide();
                        inv.show(label);
                    }
                    finally
                    {
                        inv.removeWhenEmpty = prevRemoveWhenEmpty;
                    }
                    if (localPlayer != null)
                    {
                        if (wasOpen1) localPlayer.openedItemInventory = inv;
                        if (wasOpen2) localPlayer.openedItemInventory2 = inv;
                    }
                    var ic = Singleton<InventoryController>.Instance;
                    if (ic != null)
                    {
                        if (inv.isWorkbench) ic.inWorkbench = true;
                        if (inv.GetComponent<Saw>() != null) ic.inSaw = true;
                    }
                }
            }

            // Clean up pending tracking for this container. The items we skipped
            // are already in the player's inventory; the RemoveItem is in transit
            // and the host will process it shortly. On the next open (next sync),
            // the host's state will correctly reflect the removed items.
            // Drop every key form (pos and save) so a slid wreck leaves no stale mark.
            foreach (string k in pendingKeys)
                _pendingContainerRemoves.Remove(k);

            // Pending places the host now includes caught up: drop those marks so a
            // later snapshot applies the host truth. Slots the host still leaves empty
            // keep their optimistic stack until the host processes the place or denies it.
            if (pendingPlaceSlots != null)
            {
                if (hostBySlot.Count == 0)
                {
                    // Host empty overall: keep all optimistic places for now.
                }
                else
                {
                    var keep = new HashSet<int>();
                    foreach (int idx in pendingPlaceSlots)
                    {
                        if (!hostBySlot.ContainsKey(idx))
                            keep.Add(idx);
                    }
                    foreach (string k in pendingKeys)
                    {
                        if (!_pendingContainerPlaces.ContainsKey(k))
                            continue;
                        if (keep.Count > 0)
                            _pendingContainerPlaces[k] = new HashSet<int>(keep);
                        else
                            _pendingContainerPlaces.Remove(k);
                    }
                }
            }

            // Drop this container's settled take records only. Other containers' takes, and a
            // take here whose deny may still be in flight, keep theirs so the refund stays exact.
            // Cover pos and save-id key forms so slid wrecks do not leak take records.
            PrunePendingTakes(containerKey + "_", Time.realtimeSinceStartup, PendingTakeInFlightSeconds);
            foreach (string k in pendingKeys)
            {
                if (k != containerKey && k.EndsWith(containerKey) == false)
                    PrunePendingTakes(k + (k.StartsWith("save:") ? "_" : "_"), Time.realtimeSinceStartup, PendingTakeInFlightSeconds);
            }
            Sync.DesyncCheck.NoteContainerSynced(inv);
            DropMissingActionsFor(msg);
            WorkbenchUiRefresh.RefreshIfWorkbenchOpen(inv);
            if (msg.FirstOpenId > 0)
                NightmareContainerOpenPatch.FinishClientOpen(msg.FirstOpenId, inv, msg.FirstOpenAllowed);

            // Do not play open_drawer here. Local Item.openInventory already
            // played it, and state sync is silent.
        }

        private static bool SlotMatchesEntry(InvItemClass item, SlotStateEntry entry)
        {
            if (InvItemClass.isNull(item))
                return false;
            if (!Patches.ContainerSyncHelpers.ItemTypeMatchesWire(item, entry.ItemType, entry.IsRecipe))
                return false;
            int itemAmt = Patches.ContainerSyncHelpers.EffectiveItemAmount(item);
            int entryAmt = ContainerItemAmountPolicy.NormalizeAmount(entry.Amount, Patches.ContainerSyncHelpers.IsStackable(item));
            if (itemAmt != entryAmt || item.ammo != entry.Ammo || item.shouldBeActive != entry.ShouldBeActive)
                return false;
            if (Mathf.Abs(item.durability - entry.Durability) > 0.01f)
                return false;
            if (!InvItemTransferApply.IdentityMatches(item, entry.NightmareExtras, entry.Upgrades))
                return false;
            if (entry.MountedLightCharge >= 0f
                && Mathf.Abs(InvItemTransferApply.MountedLightCharge(item) - entry.MountedLightCharge) > 0.01f)
                return false;
            return true;
        }
    }
}
