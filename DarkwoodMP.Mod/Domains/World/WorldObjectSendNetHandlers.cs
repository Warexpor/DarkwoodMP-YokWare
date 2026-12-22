using System;
using System.Collections.Generic;
using DWMPHorde;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Patches;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>Entity / item / trap / door outbound sends (incl. despawns) composed for 0.8.</summary>
    internal sealed class WorldObjectSendNetHandlers
    {
        private readonly LanNetworkManager _net;

        internal WorldObjectSendNetHandlers(LanNetworkManager net)
        {
            _net = net ?? throw new System.ArgumentNullException(nameof(net));
        }

        internal void HandleTrapBulk(TrapBulkMessage msg)
        {
            if (msg.Entries == null || msg.Entries.Length == 0) return;
            int applied = 0, pending = 0;
            bool prevNet = TraverseHack.GetExplicitFlag();
            try
            {
                TraverseHack.SetExplicitFlag(true);
                for (int i = 0; i < msg.Entries.Length; i++)
                {
                    var e = msg.Entries[i];
                    Vector3 pos = new Vector3(e.PosX, e.PosY, e.PosZ);
                    GameObject go = e.TrapNetId > 0
                        ? Sync.TrapNetworkId.FindById(e.TrapNetId)
                        : null;
                    if (go == null)
                        go = WorldPhysicsSyncService.FindTrapByPos(pos);
                    // A bulk is how the traps stand now, not something happening: a trap sprung
                    // or quietly disarmed earlier takes its sprung look with no snap, blast or
                    // sound. The loud form replayed every one of them at a join.
                    if (go == null)
                    {
                        Sync.TrapNetworkId.QueuePending(e.TrapNetId, pos, e.Triggered, silentDisarm: e.Triggered);
                        pending++;
                        continue;
                    }
                    if (e.TrapNetId > 0)
                        Sync.TrapNetworkId.Ensure(go, e.TrapNetId);
                    Sync.TrapNetworkId.DropPending(e.TrapNetId, pos);
                    WorldPhysicsSyncService.ApplyTrapState(go, e.Triggered, silentDisarm: e.Triggered);
                    applied++;
                }
            }
            finally
            {
                TraverseHack.SetExplicitFlag(prevNet);
            }
            ModLog.Event(LogCat.Session, "[BulkSync] Trap bulk applied=" + applied + " pending=" + pending);
        }

        internal void SendEntityDespawn(short entityId)
        {
            if (_net.Role != NetworkRole.Host || !_net.IsConnected || entityId == 0) return;
            EntitySyncLog.Event(() => "[HostDespawn] broadcast id=" + entityId);
            var msg = new EntityDespawnMessage { EntityId = entityId };
            _net.Broadcast(NetMessageType.EntityDespawn, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void HandleEntityDespawn(EntityDespawnMessage msg)
        {
            if (_net.Role != NetworkRole.Client) return;
            ClientEntityInterpolationService.ApplyHostDespawn(msg.EntityId);
        }

        internal void SendItemSpawn(ItemSpawnMessage msg)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(msg.PosX, msg.PosY, msg.PosZ))) return;
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            ModRuntime.LegacyInfo($"[ItemSpawn] sending {msg.ItemType} at {msg.PosX},{msg.PosY},{msg.PosZ}");
            // One-shot spawn: a lost Unreliable packet means the item never exists on that peer.
            _net.Broadcast(NetMessageType.ItemSpawn, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendThrowableSpawn(ThrowableSpawnMessage msg)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(msg.PosX, msg.PosY, msg.PosZ))) return;
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            _net.Broadcast(NetMessageType.ThrowableSpawn, w => msg.Serialize(w), LiteNetLib.DeliveryMethod.ReliableOrdered);
        }

        internal void SendDroppedItemSpawn(DroppedItemSpawnMessage msg)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(msg.PosX, msg.PosY, msg.PosZ))) return;
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            _net.Broadcast(NetMessageType.DroppedItemSpawn, w => msg.Serialize(w), LiteNetLib.DeliveryMethod.ReliableOrdered);
        }

        internal void SendDroppedItemPickup(DroppedItemPickupMessage msg)
        {
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            // Host ModeRemove fan: Guid already TryConsume'd by FinishGuidPickupClaim /
            // HandleDroppedItemPickup claim path. Do not double-Add here.
            _net.Broadcast(NetMessageType.DroppedItemPickup, w => msg.Serialize(w), LiteNetLib.DeliveryMethod.ReliableOrdered);
        }

        /// <summary>True if this GUID was already picked up (local or network).</summary>
        internal static bool IsDropGuidConsumed(string guid)
        {
            return !string.IsNullOrEmpty(guid) && LanNetworkManager.ConsumedDropGuids.Contains(guid);
        }

        /// <summary>Session consume — first Add wins (same-frame dual-grant gate).</summary>
        internal static bool TryConsumeDropGuid(string guid)
        {
            if (string.IsNullOrEmpty(guid)) return false;
            return LanNetworkManager.ConsumedDropGuids.Add(guid);
        }

        /// <summary>
        /// Host: send all live GUID-tagged ground drops to a late-joining peer.
        /// </summary>
        internal void SyncExistingDroppedItems(int targetPlayerId)
        {
            if (_net.Role != NetworkRole.Host || targetPlayerId <= 0) return;

            var list = new System.Collections.Generic.List<Players.DroppedItemIdentifier>(32);
            Players.DroppedItemIdentifier.CopyAll(list);
            int sent = 0;
            foreach (var ident in list)
            {
                if (ident == null || string.IsNullOrEmpty(ident.Id) || ident.gameObject == null)
                    continue;
                if (LanNetworkManager.ConsumedDropGuids.Contains(ident.Id))
                    continue;

                Inventory inv = ident.GetComponent<Inventory>();
                InvItemClass item = null;
                if (inv != null && inv.slots != null && inv.slots.Count > 0)
                    item = inv.slots[0].invItem;
                if (InvItemClass.isNull(item))
                    continue;

                Vector3 pos = ident.transform.position;
                Vector3 euler = ident.transform.eulerAngles;
                string prefab = "Items/DroppedItem";
                string n = ident.gameObject.name ?? "";
                if (n.IndexOf("water", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    prefab = "Items/DroppedItem_water";

                int ammo = 0;
                if (item.baseClass != null && item.baseClass.hasAmmo)
                    ammo = item.ammo;
                bool isRecipe = item.isRecipe;
                string wireType = isRecipe ? item.recipeFor : item.type;

                var msg = new DroppedItemSpawnMessage
                {
                    Guid = ident.Id,
                    PrefabPath = prefab,
                    PosX = pos.x,
                    PosY = pos.y,
                    PosZ = pos.z,
                    RotX = euler.x,
                    RotY = euler.y,
                    RotZ = euler.z,
                    ItemType = wireType,
                    Amount = Patches.ContainerSyncHelpers.EffectiveItemAmount(item),
                    Durability = item.durability,
                    Ammo = ammo,
                    IsRecipe = isRecipe,
                    Upgrades = Sync.InvItemUpgradeWire.CollectNames(item),
                    ShouldBeActive = item.shouldBeActive,
                    MountedLightCharge = Sync.InvItemTransferApply.MountedLightCharge(item),
                    NightmareExtras = Sync.InvItemTransferApply.CaptureExtras(item)
                };
                _net.SendToPlayer(targetPlayerId, NetMessageType.DroppedItemSpawn,
                    w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
                sent++;
            }

            if (sent > 0)
                ModRuntime.LegacyInfo($"[DroppedItem] Synced {sent} existing drop(s) to player {targetPlayerId}");
        }

        public void SendDoorState(DoorState door)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(door.PosX, door.PosY, door.PosZ))) return;
            if (!_net.IsConnected) return;
            // DialogHostApplyGuard: host replaying client dialogue close must fan out DoorState.
            if (LanNetworkManager.IsApplyingRemoteState && !HostApplyGuard.Active) return;
            var msg = WorldPhysicsSyncService.StampSnapshot(
                new PhysicsStateMessage { Doors = new[] { door } });
            _net.Broadcast(NetMessageType.PhysicsState, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        /// <summary>
        /// Host: when a client sends silent trap disarm, mint id if missing then fan-out
        /// so 2p host apply is not the only peer that sees the trap dead.
        /// </summary>
        public void SendTrapState(TrapState ts)
        {
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            BroadcastTrapState(ts);
        }

        /// <summary>
        /// Host: the trap state it settled from a client's TrapTriggered. That arrives while a
        /// message is being applied, where <see cref="SendTrapState"/> sends nothing: the sprung
        /// trap never reached the other players, and the client that stepped in never heard back.
        /// </summary>
        internal void BroadcastTrapState(TrapState ts)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(ts.PosX, ts.PosY, ts.PosZ))) return;
            if (!_net.IsConnected) return;
            var msg = WorldPhysicsSyncService.StampSnapshot(
                new PhysicsStateMessage { Traps = new[] { ts } });
            ModLog.Event(LogCat.World, "[TrapSync] sending trap triggered id=" + ts.TrapNetId
                + " silent=" + (ts.OccupantPlayerId == TrapState.OccupantSilentDisarm)
                + " at " + ts.PosX + "," + ts.PosY + "," + ts.PosZ
                + " role=" + _net.Role);
            _net.Broadcast(NetMessageType.PhysicsState, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        /// <summary>Host→peer: full known trap table for late join.</summary>
        internal void SendTrapBulkTo(int playerId)
        {
            if (_net.Role != NetworkRole.Host || playerId <= 0 || !_net.IsConnected)
                return;

            var list = BuildTrapBulkEntries(null, null, 0f, int.MaxValue);
            // The reader rejects more than MaxEntries per message (it used to silently drop them all),
            // so a big table goes out in chunks; the receiver applies each message independently.
            for (int offset = 0; offset < list.Count; offset += TrapBulkMessage.MaxEntries)
            {
                int n = System.Math.Min(TrapBulkMessage.MaxEntries, list.Count - offset);
                var bulk = new TrapBulkMessage { Entries = list.GetRange(offset, n).ToArray() };
                _net.SendToPlayer(playerId, NetMessageType.TrapBulk, w => bulk.Serialize(w), DeliveryMethod.ReliableOrdered);
            }
            ModLog.Event(LogCat.Session, "[BulkSync] Traps → p" + playerId + ": " + list.Count);
        }

        /// <summary>
        /// Host→peer: triggered / occupied traps under/near the pad. Pending trap
        /// applies age out at 30s — often before first <c>createLocation</c>.
        /// </summary>
        internal int SendTrapsNearLocationTo(int playerId, Location loc)
        {
            if (_net.Role != NetworkRole.Host || playerId <= 0 || !_net.IsConnected
                || loc == null)
                return 0;

            Transform root = loc.transform;
            Vector3 anchor = loc.playerSpawn != null
                ? loc.playerSpawn.transform.position
                : (root != null ? root.position : Vector3.zero);
            const float maxDistSqr = WorldLateJoinNetHandlers.PadResyncMaxDistSqr;
            var list = BuildTrapBulkEntries(root, anchor, maxDistSqr, 64);
            if (list.Count == 0)
                return 0;

            var bulk = new TrapBulkMessage { Entries = list.ToArray() };
            _net.SendToPlayer(playerId, NetMessageType.TrapBulk, w => bulk.Serialize(w),
                DeliveryMethod.ReliableOrdered);
            ModLog.Event(LogCat.Session,
                "[LocationSync] pad traps → p" + playerId + ": " + list.Count
                + " loc=" + (loc.gameObject != null ? loc.gameObject.name : loc.name));
            return list.Count;
        }

        private List<TrapBulkEntry> BuildTrapBulkEntries(
            Transform root, Vector3? anchorOrNull, float maxDistSqr, int maxSend)
        {
            bool padScoped = root != null || anchorOrNull.HasValue;
            Vector3 anchor = anchorOrNull ?? Vector3.zero;
            var list = new List<TrapBulkEntry>(32);

            foreach (var kv in Sync.TrapNetworkId.EnumerateRegistered())
            {
                if (list.Count >= maxSend) break;
                GameObject go = kv.Value;
                // Personal pads (the host's prologue, a solo dream) are not the world.
                if (go == null || PersonalPads.Contains(go.transform)) continue;
                if (padScoped && !IsTrapUnderOrNear(go.transform, root, anchor, maxDistSqr))
                    continue;
                Vector3 p = go.transform.position;
                Vector3 key = new Vector3(
                    Mathf.Round(p.x * 10f) / 10f,
                    Mathf.Round(p.y * 10f) / 10f,
                    Mathf.Round(p.z * 10f) / 10f);
                bool triggered = false;
                try
                {
                    var t = go.GetComponent<Trigger>();
                    if (t != null)
                        triggered = t.triggered;
                }
                catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }

                short occ = WorldPhysicsSyncService.ResolveTrapOccupant(kv.Key, key);
                list.Add(new TrapBulkEntry
                {
                    TrapNetId = kv.Key,
                    PosX = key.x,
                    PosY = key.y,
                    PosZ = key.z,
                    Triggered = triggered || ReadTrapTriggeredSafe(go),
                    OccupantPlayerId = occ
                });
            }

            foreach (var go in WorldPhysicsSyncService.GetKnownTrapsSnapshot())
            {
                if (list.Count >= maxSend) break;
                if (go == null || PersonalPads.Contains(go.transform)) continue;
                if (padScoped && !IsTrapUnderOrNear(go.transform, root, anchor, maxDistSqr))
                    continue;
                int id = Sync.TrapNetworkId.GetOrMintHost(go);
                bool already = false;
                for (int i = 0; i < list.Count; i++)
                    if (list[i].TrapNetId == id) { already = true; break; }
                if (already) continue;
                Vector3 p = go.transform.position;
                Vector3 key = new Vector3(
                    Mathf.Round(p.x * 10f) / 10f,
                    Mathf.Round(p.y * 10f) / 10f,
                    Mathf.Round(p.z * 10f) / 10f);
                list.Add(new TrapBulkEntry
                {
                    TrapNetId = id,
                    PosX = key.x,
                    PosY = key.y,
                    PosZ = key.z,
                    Triggered = ReadTrapTriggeredSafe(go),
                    OccupantPlayerId = WorldPhysicsSyncService.ResolveTrapOccupant(id, key)
                });
            }

            return list;
        }

        private static bool IsTrapUnderOrNear(
            Transform t, Transform root, Vector3 anchor, float maxDistSqr)
        {
            if (t == null) return false;
            if (root != null && (t == root || t.IsChildOf(root)))
                return true;
            if (root != null)
            {
                float dxRoot = t.position.x - root.position.x;
                float dzRoot = t.position.z - root.position.z;
                if (dxRoot * dxRoot + dzRoot * dzRoot <= maxDistSqr)
                    return true;
            }
            float dx = t.position.x - anchor.x;
            float dz = t.position.z - anchor.z;
            return dx * dx + dz * dz <= maxDistSqr;
        }

        private static bool ReadTrapTriggeredSafe(GameObject go)
        {
            if (go == null) return false;
            try
            {
                Trigger t = go.GetComponent<Trigger>();
                if (t != null) return t.triggered;
            }
            catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
            return false;
        }

    }
}
