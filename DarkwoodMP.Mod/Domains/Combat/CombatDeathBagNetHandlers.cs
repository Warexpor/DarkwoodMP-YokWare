using System;
using System.Collections.Generic;
using DWMPHorde;
using DWMPHorde.Logging;
using DWMPHorde.Patches;
using DWMPHorde.Sync;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>
    /// Death-bag session maps + spawn/loot/late-join sync (host-authoritative).
    /// </summary>
    internal sealed class CombatDeathBagNetHandlers
    {
        private readonly LanNetworkManager _net;

        /// <summary>Maps BagId to the local and remote DeathDrop mirrors.</summary>
        private readonly Dictionary<string, DeathDrop> _spawnedDeathBags =
            new Dictionary<string, DeathDrop>(System.StringComparer.Ordinal);

        /// <summary>BagIds already fully looted; block late spawn retransmits and join races.</summary>
        private readonly HashSet<string> _lootedDeathBagIds =
            new HashSet<string>(System.StringComparer.Ordinal);

        /// <summary>
        /// Contents of bags destroyed on a looted notice, snapshot from the host's own
        /// copy at destroy time. A client's take can arrive after its own looted notice
        /// overtook it (both reliable-ordered but fanned through different paths); the
        /// take is then denied as "no inventory" and the client's refund finds no bag,
        /// eating the item. The snapshot lets the host grant that exact take instead.
        /// Capped and consumed on grant so a second claim for one item still denies.
        /// </summary>
        private readonly Dictionary<string, LootedBagSnapshot> _lootedBagSnapshots =
            new Dictionary<string, LootedBagSnapshot>(System.StringComparer.Ordinal);

        private readonly Queue<string> _lootedBagSnapshotOrder = new Queue<string>();

        private const int MaxLootedBagSnapshots = 32;

        /// <summary>Host-side contents of one destroyed bag, keyed by slot.</summary>
        private sealed class LootedBagSnapshot
        {
            internal string BagId;
            internal Vector3 Pos;
            internal int SaveId;
            internal readonly Dictionary<int, LootedSlot> Slots = new Dictionary<int, LootedSlot>();
        }

        private sealed class LootedSlot
        {
            internal string WireType;
            internal bool IsRecipe;
            internal int Amount;
        }

        internal CombatDeathBagNetHandlers(LanNetworkManager net)
        {
            _net = net ?? throw new ArgumentNullException(nameof(net));
        }

        /// <summary>Clear death-bag session maps on disconnect.</summary>
        internal void Reset()
        {
            _spawnedDeathBags.Clear();
            _lootedDeathBagIds.Clear();
            _lootedBagSnapshots.Clear();
            _lootedBagSnapshotOrder.Clear();
        }

        /// <summary>Register a bag under its stable BagId (local drop or remote spawn).</summary>
        internal void RegisterDeathBag(string bagId, DeathDrop drop)
        {
            if (string.IsNullOrEmpty(bagId) || drop == null) return;
            if (_lootedDeathBagIds.Contains(bagId)) return;
            _spawnedDeathBags[bagId] = drop;
        }

        internal void RegisterDeathBagLooted(string bagId)
        {
            if (!string.IsNullOrEmpty(bagId))
                _lootedDeathBagIds.Add(bagId);
        }

        internal bool IsDeathBagLooted(string bagId)
        {
            return !string.IsNullOrEmpty(bagId) && _lootedDeathBagIds.Contains(bagId);
        }

        /// <summary>
        /// Sends all existing DeathDrop bags to a newly connected player so they
        /// see bags that were dropped before they joined.
        /// </summary>
        internal void SyncExistingDeathBags(int targetPlayerId)
        {
            if (_net.Role != NetworkRole.Host) return;
            DeathDrop[] allBags = WorldQueryHelper.GetCachedSceneComponents<DeathDrop>();
            int sent = 0;
            foreach (DeathDrop bag in allBags)
            {
                if (bag == null) continue;
                Inventory inv = bag.GetComponent<Inventory>();
                if (inv == null) continue;

                Vector3 pos = bag.transform.position;
                var types = new List<string>();
                var amounts = new List<int>();
                var durabilities = new List<float>();
                var ammos = new List<int>();
                var recipes = new List<bool>();
                var upgrades = new List<string[]>();
                var actives = new List<bool>();
                var lightCharges = new List<float>();
                var nightmareExtras = new List<NightmareItemExtras>();

                if (inv.slots != null)
                {
                    foreach (InvSlot slot in inv.slots)
                    {
                        if (!InvItemClass.isNull(slot.invItem))
                        {
                            // recipes share type "recipe" — wire craftable + IsRecipe.
                            bool isRecipe = slot.invItem.isRecipe;
                            types.Add(isRecipe ? slot.invItem.recipeFor : slot.invItem.type);
                            amounts.Add(ContainerSyncHelpers.EffectiveItemAmount(slot.invItem));
                            durabilities.Add(slot.invItem.durability);
                            ammos.Add(slot.invItem.ammo);
                            recipes.Add(isRecipe);
                            upgrades.Add(Sync.InvItemUpgradeWire.CollectNames(slot.invItem));
                            actives.Add(slot.invItem.shouldBeActive);
                            lightCharges.Add(Sync.InvItemTransferApply.MountedLightCharge(slot.invItem));
                            nightmareExtras.Add(Sync.InvItemTransferApply.CaptureExtras(slot.invItem));
                        }
                    }
                }

                // Water prefab: component flag, else name heuristic (deathDrop_water).
                var netId = bag.GetComponent<Sync.DeathBagNetworkId>();
                bool inWater = netId != null && netId.InWater;
                if (!inWater)
                {
                    string n = bag.gameObject.name ?? "";
                    inWater = n.IndexOf("water", StringComparison.OrdinalIgnoreCase) >= 0;
                }

                string bagId = Sync.DeathBagNetworkId.GetOrAssignBagId(bag.gameObject, inWater);
                if (IsDeathBagLooted(bagId))
                    continue;
                // Skip empty bags (already looted, awaiting destroy)
                if (types.Count == 0)
                    continue;

                RegisterDeathBag(bagId, bag);

                var msg = new DeathBagSpawnMessage
                {
                    PosX = pos.x,
                    PosY = pos.y,
                    PosZ = pos.z,
                    InWater = inWater,
                    ExpAmount = bag.expAmount,
                    ItemCount = types.Count,
                    ItemTypes = types.ToArray(),
                    ItemAmounts = amounts.ToArray(),
                    ItemDurabilities = durabilities.ToArray(),
                    ItemAmmos = ammos.ToArray(),
                    BagId = bagId,
                    IsRecipe = recipes.ToArray(),
                    ItemUpgrades = upgrades.ToArray(),
                    ShouldBeActive = actives.ToArray(),
                    MountedLightCharges = lightCharges.ToArray(),
                    NightmareExtras = nightmareExtras.ToArray(),
                    HasMarker = bag.additionalMapMarker != null,
                    MarkerX = bag.additionalMapMarker != null ? bag.additionalMapMarker.transform.position.x : 0f,
                    MarkerY = bag.additionalMapMarker != null ? bag.additionalMapMarker.transform.position.y : 0f,
                    MarkerZ = bag.additionalMapMarker != null ? bag.additionalMapMarker.transform.position.z : 0f
                };

                _net.SendToPlayer(targetPlayerId, NetMessageType.DeathBagSpawn,
                    w => msg.Serialize(w), LiteNetLib.DeliveryMethod.ReliableOrdered);
                sent++;
            }

            if (sent > 0)
                ModRuntime.LegacyInfo($"[Death] Synced {sent} existing death bag(s) to player {targetPlayerId}");
            else
                ModRuntime.LegacyInfo($"[Death] No existing death bags to sync");
        }

        internal void UnregisterDeathBag(string bagId)
        {
            if (!string.IsNullOrEmpty(bagId))
                _spawnedDeathBags.Remove(bagId);
        }

        /// <summary>
        /// Host: bag emptied via ContainerItem take/remove — fan DeathBagLooted so peers
        /// destroy without waiting for opener Inventory.hide (disconnect mid-open left ghosts).
        /// Idempotent via _lootedDeathBagIds. Does not Destroy the local opener's GO (UI may
        /// still be open); vanilla removeWhenEmpty + hide cleans the opener copy. The host's
        /// own copy is destroyed here unless the host has that bag open.
        /// </summary>
        internal void TryHostFanDeathBagEmptied(Inventory inv, bool afterClientTake = false)
        {
            if (_net.Role != NetworkRole.Host || inv == null) return;
            if (inv.invType != Inventory.InvType.deathDrop) return;
            if (!inv.removeWhenEmpty && !InstalledGame.IsNightmare) return;
            if (inv.getAllItems() == null || inv.getAllItems().Count != 0) return;

            DeathDrop drop = inv.GetComponent<DeathDrop>();
            if (drop == null) return;

            string bagId = Sync.DeathBagNetworkId.GetBagId(inv.gameObject);
            if (string.IsNullOrEmpty(bagId))
                bagId = Sync.DeathBagNetworkId.GetOrAssignBagId(inv.gameObject);
            if (!string.IsNullOrEmpty(bagId) && _lootedDeathBagIds.Contains(bagId))
                return;

            if (!string.IsNullOrEmpty(bagId))
            {
                _lootedDeathBagIds.Add(bagId);
                _spawnedDeathBags.Remove(bagId);
            }

            Vector3 pos = inv.transform.position;
            var msg = new DeathBagLootedMessage { PosX = pos.x, PosY = pos.y, PosZ = pos.z, BagId = bagId };
            if (afterClientTake)
                _net.StartCoroutine(SendLootedAfterRelay(msg));
            else
                SendLooted(msg);
            ModRuntime.LegacyInfo(
                $"[Death] host fan DeathBagLooted (emptied via container take) id={(bagId ?? "?")} at {pos}");

            // The peers drop their copies on the fan; the host's own copy stayed, as an empty bag
            // only the host saw (and saved), when a client was the one who emptied it. Only the
            // host's own open bag waits for vanilla's removeWhenEmpty on close.
            Inventory openInv = Player.Instance != null ? Player.Instance.openedItemInventory : null;
            if (openInv == inv)
                return;
            using (new NetworkApplyGuard())
            {
                UnityEngine.Object.Destroy(inv.gameObject);
            }
            ModRuntime.LegacyInfo($"[Death] host dropped its copy of the emptied bag id={(bagId ?? "?")}");
        }

        private System.Collections.IEnumerator SendLootedAfterRelay(DeathBagLootedMessage msg)
        {
            // The dispatcher relays the client's final ContainerItem after this handler returns.
            // Observers must apply that take while the right bag still exists.
            yield return null;
            if (_net.Role == NetworkRole.Host && IsDeathBagLooted(msg.BagId))
                SendLooted(msg);
        }

        private void SendLooted(DeathBagLootedMessage msg)
            => _net.Broadcast(NetMessageType.DeathBagLooted, w => msg.Serialize(w), LiteNetLib.DeliveryMethod.ReliableOrdered);

        /// <summary>Lookup by BagId; purges destroyed entries.</summary>
        internal DeathDrop FindDeathBagById(string bagId)
        {
            if (string.IsNullOrEmpty(bagId)) return null;
            if (!_spawnedDeathBags.TryGetValue(bagId, out DeathDrop drop))
            {
                // Component scan (local bags registered late, or dict cleared mid-session).
                foreach (DeathDrop dd in WorldQueryHelper.GetCachedSceneComponents<DeathDrop>())
                {
                    if (dd == null) continue;
                    if (string.Equals(Sync.DeathBagNetworkId.GetBagId(dd.gameObject), bagId, System.StringComparison.Ordinal))
                    {
                        _spawnedDeathBags[bagId] = dd;
                        return dd;
                    }
                }
                return null;
            }
            if (drop == null)
            {
                _spawnedDeathBags.Remove(bagId);
                return null;
            }
            return drop;
        }

        private static DeathDrop FindDeathBagNear(Vector3 pos, float maxDist, bool untaggedOnly = false)
        {
            Vector2 posXZ = new Vector2(pos.x, pos.z);
            float bestDist = maxDist;
            DeathDrop best = null;
            foreach (DeathDrop dd in Players.DeathBagRegistry.Live)
            {
                if (dd == null)
                    continue;
                if (untaggedOnly && !string.IsNullOrEmpty(Sync.DeathBagNetworkId.GetBagId(dd.gameObject)))
                    continue;
                Vector2 ddXZ = new Vector2(dd.transform.position.x, dd.transform.position.z);
                float d = Vector2.Distance(ddXZ, posXZ);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = dd;
                }
            }
            return best;
        }

        internal void HandleDeathBagSpawn(DeathBagSpawnMessage msg)
        {
            Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            string bagId = msg.BagId;

            // Dedup: already have this bag (retransmit / late-join race).
            if (!string.IsNullOrEmpty(bagId))
            {
                if (_lootedDeathBagIds.Contains(bagId))
                {
                    ModRuntime.LegacyInfo($"[Death] Skip spawn — bag id={bagId} already looted");
                    return;
                }
                DeathDrop existing = FindDeathBagById(bagId);
                if (existing != null)
                {
                    ModRuntime.LegacyInfo($"[Death] Skip spawn — bag id={bagId} already present");
                    return;
                }
            }
            else
            {
                bagId = "bag_" + Mathf.RoundToInt(pos.x * 2f) + "_" + Mathf.RoundToInt(pos.z * 2f);
            }

            // Dedup by position too: after save/reload or host migration a bag already loaded from
            // disk can carry a different id; re-bind its id instead of spawning a duplicate.
            DeathDrop nearby = FindDeathBagNear(pos, 15f);
            if (nearby != null)
            {
                Sync.DeathBagNetworkId.Ensure(nearby.gameObject, bagId, msg.InWater);
                RegisterDeathBag(bagId, nearby);
                ModRuntime.LegacyInfo($"[Death] Re-bound existing death bag near {pos} to id={bagId}");
                return;
            }

            ModRuntime.LegacyInfo($"[Death] Spawning death bag id={bagId} at {pos} water={msg.InWater}");

            string bagPrefab = msg.InWater ? "Objects/_Unique/deathDrop_water" : "Objects/_Unique/deathDrop";
            GameObject bagGO = Core.AddPrefab(bagPrefab,
                Core.getYPos(pos, PosType.items2),
                Quaternion.Euler(90f, 0f, 0f),
                Core.ItemContainer);
            if (bagGO == null)
            {
                ModRuntime.Log?.LogWarning("[Death] Failed to spawn death bag prefab");
                return;
            }

            DeathDrop deathDrop = bagGO.GetComponent<DeathDrop>();
            // A night body's bag is hidden under the body before its first frame is drawn.
            Players.PlayerCorpses.ClaimNewBag(deathDrop);
            if (deathDrop != null)
            {
                deathDrop.expAmount = msg.ExpAmount;
                // Vanilla dropBody inside a location marks its entrance on the map; the bag
                // removes the marker when it goes (DeathDrop.OnDestroy).
                if (msg.HasMarker && deathDrop.additionalMapMarker == null)
                    deathDrop.additionalMapMarker = Core.AddPrefab("Objects/_Unique/deathDrop_marker",
                        new Vector3(msg.MarkerX, msg.MarkerY, msg.MarkerZ), Quaternion.Euler(90f, 0f, 0f), null);
            }

            Sync.DeathBagNetworkId.Ensure(bagGO, bagId, msg.InWater);
            if (deathDrop != null)
                RegisterDeathBag(bagId, deathDrop);

            Inventory bagInv = bagGO.GetComponent<Inventory>();
            if (bagInv != null)
            {
                bagInv.removeWhenEmpty = true;

                if (msg.ItemCount > 0 && msg.ItemTypes != null)
                {
                    bagInv.initSlots();
                    for (int i = 0; i < msg.ItemCount && i < msg.ItemTypes.Length; i++)
                    {
                        if (!string.IsNullOrEmpty(msg.ItemTypes[i]))
                        {
                            bagInv.addSlot();
                            InvSlot slot = bagInv.getNextFreeSlot();
                            if (slot != null)
                            {
                                int amount = msg.ItemAmounts != null && i < msg.ItemAmounts.Length ? msg.ItemAmounts[i] : 1;
                                bool isRecipe = msg.IsRecipe != null && i < msg.IsRecipe.Length && msg.IsRecipe[i];
                                InvItemClass item = slot.createItem(msg.ItemTypes[i], amount, 1f,
                                    InvItem.ModifierQuality.none, isRecipe);
                                if (item != null)
                                {
                                    float dur = msg.ItemDurabilities != null && i < msg.ItemDurabilities.Length
                                        ? msg.ItemDurabilities[i] : item.durability;
                                    int ammo = msg.ItemAmmos != null && i < msg.ItemAmmos.Length
                                        ? msg.ItemAmmos[i] : 0;
                                    bool active = msg.ShouldBeActive != null && i < msg.ShouldBeActive.Length
                                        && msg.ShouldBeActive[i];
                                    Sync.InvItemTransferApply.ApplyMeta(item, dur, ammo, active);
                                    string[] ups = msg.ItemUpgrades != null && i < msg.ItemUpgrades.Length
                                        ? msg.ItemUpgrades[i] : null;
                                    Sync.InvItemUpgradeWire.Apply(item, ups);
                                    if (msg.NightmareExtras != null && i < msg.NightmareExtras.Length)
                                        Sync.InvItemTransferApply.ApplyExtras(item, msg.NightmareExtras[i]);
                                    if (msg.MountedLightCharges != null && i < msg.MountedLightCharges.Length)
                                        Sync.InvItemTransferApply.ApplyMountedLightCharge(item, msg.MountedLightCharges[i]);
                                }
                            }
                        }
                    }
                    bagInv.checkForActiveSwitches(force: true);
                }
            }

            if (_net.Role == NetworkRole.Host && _net.CurrentReceivePlayerId > 0)
                DeathStateTracker.OnRemoteDeathBagArrived(_net.CurrentReceivePlayerId);
        }

        internal void HandleDeathBagLooted(DeathBagLootedMessage msg)
        {
            Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            DeathDrop found = null;

            // Primary: stable BagId; fallback: nearest live bag at the same spot (handles stale ids across reload/migration).
            if (!string.IsNullOrEmpty(msg.BagId))
            {
                if (!_lootedDeathBagIds.Add(msg.BagId))
                    return;
                found = FindDeathBagById(msg.BagId);
                if (found == null)
                    found = FindDeathBagNear(pos, 15f);
            }
            else
            {
                found = FindDeathBagNear(pos, 15f, untaggedOnly: true);
            }

            if (found != null)
            {
                string id = Sync.DeathBagNetworkId.GetBagId(found.gameObject);
                if (!string.IsNullOrEmpty(id))
                {
                    _lootedDeathBagIds.Add(id);
                    _spawnedDeathBags.Remove(id);
                }

                // Do not Destroy under an open local inventory UI (host fan on empty take
                // can arrive while the opener still has the bag open). Vanilla
                // removeWhenEmpty + hide will drop the GO when they close.
                Inventory openInv = Player.Instance != null
                    ? Player.Instance.openedItemInventory
                    : null;
                Inventory bagInv = found.GetComponent<Inventory>();
                if (openInv != null && bagInv != null && openInv == bagInv)
                {
                    ModRuntime.LegacyInfo(
                        $"[Death] DeathBagLooted id={id ?? "?"} — local UI open, defer Destroy");
                    return;
                }

                // Snapshot what the host's own copy still holds before destroying it: a
                // client's take for exactly these items can arrive after its looted
                // notice overtook it, and must be granted rather than denied.
                if (_net.Role == NetworkRole.Host && bagInv != null && bagInv.slots != null
                    && !string.IsNullOrEmpty(id))
                    RememberLootedBagContents(id, found.transform.position, bagInv);

                // Destroy under apply guard so Inventory.hide loot patch does not echo.
                using (new NetworkApplyGuard())
                {
                    UnityEngine.Object.Destroy(found.gameObject);
                }
                ModRuntime.LegacyInfo($"[Death] Destroyed death bag id={id ?? "?"} at {found.transform.position}");
            }
        }
        /// <summary>
        /// Host: a take for a bag that no longer resolves. When the bag was destroyed on
        /// a looted notice while the host's copy still held the claimed item, the take is
        /// the event that emptied it: grant it (consume the snapshot so one item grants
        /// once) instead of denying. Anything else still denies.
        /// </summary>
        internal bool TryConsumeLootedDeathBagTake(
            Vector3 pos, int saveId, int slotIndex, string itemType, bool isRecipe, int amount)
        {
            if (_net.Role != NetworkRole.Host)
                return false;
            if (string.IsNullOrEmpty(itemType) || amount <= 0)
                return false;
            foreach (var kv in _lootedBagSnapshots)
            {
                LootedBagSnapshot snap = kv.Value;
                if (snap == null)
                    continue;
                Vector2 a = new Vector2(snap.Pos.x, snap.Pos.z);
                Vector2 b = new Vector2(pos.x, pos.z);
                if (Vector2.Distance(a, b) > 2.5f)
                    continue;
                if (snap.SaveId != saveId && snap.SaveId > 0 && saveId > 0)
                    continue;
                LootedSlot slot;
                if (!snap.Slots.TryGetValue(slotIndex, out slot) || slot == null)
                    continue;
                if (slot.IsRecipe != isRecipe
                    || !string.Equals(slot.WireType, itemType, StringComparison.Ordinal))
                    continue;
                if (slot.Amount < amount)
                    continue;
                slot.Amount -= amount;
                if (slot.Amount <= 0)
                    snap.Slots.Remove(slotIndex);
                if (snap.Slots.Count == 0)
                    _lootedBagSnapshots.Remove(kv.Key);
                ModLog.Event(LogCat.Container,
                    "[Death] granted take behind looted notice id=" + snap.BagId
                    + " slot=" + slotIndex + " type=" + itemType + " x" + amount);
                return true;
            }
            return false;
        }

        private void RememberLootedBagContents(string bagId, Vector3 pos, Inventory bagInv)
        {
            var snap = new LootedBagSnapshot { BagId = bagId, Pos = pos };
            try
            {
                snap.SaveId = WorldQueryHelper.ContainerSaveId(bagInv);
            }
            catch (Exception ex) { ModLog.Swallowed(ex); snap.SaveId = 0; }
            if (bagInv.slots != null)
            {
                for (int i = 0; i < bagInv.slots.Count; i++)
                {
                    InvSlot slot = bagInv.slots[i];
                    if (slot == null || InvItemClass.isNull(slot.invItem))
                        continue;
                    bool isRecipe = slot.invItem.isRecipe;
                    snap.Slots[i] = new LootedSlot
                    {
                        WireType = isRecipe ? slot.invItem.recipeFor : slot.invItem.type,
                        IsRecipe = isRecipe,
                        Amount = ContainerSyncHelpers.EffectiveItemAmount(slot.invItem)
                    };
                }
            }
            if (snap.Slots.Count == 0)
                return;
            _lootedBagSnapshots[bagId] = snap;
            _lootedBagSnapshotOrder.Enqueue(bagId);
            while (_lootedBagSnapshotOrder.Count > MaxLootedBagSnapshots)
            {
                string oldest = _lootedBagSnapshotOrder.Dequeue();
                if (oldest != null && !string.Equals(oldest, bagId, StringComparison.Ordinal))
                    _lootedBagSnapshots.Remove(oldest);
            }
        }
    }
}
