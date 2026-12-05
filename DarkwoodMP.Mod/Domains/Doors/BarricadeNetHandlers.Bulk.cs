using DWMPHorde;
using DWMPHorde.Logging;
using DWMPHorde.Patches;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using System.Collections.Generic;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>Late-join / first-pad-enter barricade and destructible-item snapshots.</summary>
    internal sealed partial class BarricadeNetHandlers
    {
        /// <summary>Host join bulk: Door barricade and health state.</summary>
        internal int SendBarricadeDoorsTo(int targetPlayerId, int maxSend = 512)
        {
            if (_net.Role != NetworkRole.Host) return 0;
            int sent = 0;
            var pristine = InstalledGame.IsNightmare ? new List<Door>() : null;
            var currentBoards = InstalledGame.IsNightmare ? new HashSet<string>() : null;
            Door[] doors = WorldQueryHelper.GetCachedSceneComponents<Door>();
            for (int i = 0; i < doors.Length && sent < maxSend; i++)
            {
                Door door = doors[i];
                if (door == null) continue;
                // Personal pads (the host's prologue, a solo dream) are not the world.
                if (PersonalPads.Contains(door.transform)) continue;
                // The live twin at this position owns the state.
                if (WorldQueryHelper.IsInactiveTwin(door, doors)) continue;
                if (door.barricaded && !door.destroyed)
                    currentBoards?.Add(BarricadeSyncHelpers.RemovedBoardKey(WorldPos.Key(door.transform.position), 0));

                int reinforcedHealth = NightmareDoorReinforcementPatch.BaseHealthForWire(door);
                if (door.destroyed || door.barricaded || reinforcedHealth > 0
                    || (door.baseHealth > 0 && door.health < door.baseHealth))
                {
                    SendDoorSnapshot(door, reinforcedHealth, targetPlayerId);
                    sent++;
                }
                else if (door.health > 0 && door.baseHealth > 0)
                {
                    pristine?.Add(door);
                }
            }
            if (sent > 0)
                ModRuntime.LegacyInfo($"[BulkSync] Barricade doors → p{targetPlayerId}: {sent}");
            sent += BarricadeSyncHelpers.SendRemovedBoardsTo(_net, targetPlayerId, isWindow: 0, maxSend: maxSend - sent, currentBoards);
            // RN load and initialization can give a replica damage the authoritative door lacks.
            // Send whole doors after changes so these baselines cannot consume their capacity.
            if (pristine != null)
            {
                int count = System.Math.Min(maxSend - sent, pristine.Count);
                for (int i = 0; i < count; i++)
                    SendDoorSnapshot(pristine[i], 0, targetPlayerId);
                ModRuntime.LegacyInfo($"[BulkSync] RN intact doors → p{targetPlayerId}: {count}/{pristine.Count}");
                sent += count;
            }
            return sent;
        }

        private void SendDoorSnapshot(Door door, int reinforcedHealth, int targetPlayerId)
        {
            Vector3 p = WorldPos.Key(door.transform.position);
            bool boarded = !door.destroyed && door.barricaded;
            var msg = new BarricadeEventMessage
            {
                PosX = p.x, PosY = p.y, PosZ = p.z,
                IsWindow = 0,
                Action = door.destroyed ? BarricadeAction.Destroyed : boarded ? BarricadeAction.Built : BarricadeAction.Damaged,
                Health = boarded ? door.barricadeHealth : 0,
                PlayerBarricade = boarded && door.playerBarricade,
                MainHealth = BarricadeSyncHelpers.DoorMainHealthForWire(door),
                ReinforcedBaseHealth = reinforcedHealth,
                DamageAmount = -1,
                Fixture = InstalledGame.IsNightmare ? DoorFixture(door) : default
            };
            _net.SendBulkOrAll(NetMessageType.BarricadeEvent, w => msg.Serialize(w), targetPlayerId);
        }

        /// <summary>Host join bulk: Window barricade state.</summary>
        internal int SendBarricadeWindowsTo(int targetPlayerId, int maxSend = 512)
        {
            if (_net.Role != NetworkRole.Host) return 0;
            int sent = 0;
            var currentBoards = InstalledGame.IsNightmare ? new HashSet<string>() : null;
            Window[] windows = WorldQueryHelper.GetCachedSceneComponents<Window>();
            for (int i = 0; i < windows.Length && sent < maxSend; i++)
            {
                Window window = windows[i];
                if (window == null || (!window.barricaded && !InstalledGame.IsNightmare)) continue;
                if (PersonalPads.Contains(window.transform)) continue;
                // The live twin at this position owns the state (an inactive twin keeps its
                // authored boards and would re-board a window torn open on the host).
                if (WorldQueryHelper.IsInactiveTwin(window, windows)) continue;
                if (window.barricaded)
                    currentBoards?.Add(BarricadeSyncHelpers.RemovedBoardKey(WorldPos.Key(window.transform.position), 1));

                SendWindowSnapshot(window, targetPlayerId);
                sent++;
            }
            if (sent > 0)
                ModRuntime.LegacyInfo($"[BulkSync] Barricade windows → p{targetPlayerId}: {sent}");
            // Soft-reconnect / late-join: torn window boards (scan only sends Built).
            sent += BarricadeSyncHelpers.SendRemovedBoardsTo(_net, targetPlayerId, isWindow: 1, maxSend: maxSend - sent, currentBoards);
            return sent;
        }

        internal void SendNightmareLocationFixtures(Location location, int targetPlayerId = -1)
        {
            if (!InstalledGame.IsNightmare || _net.Role != NetworkRole.Host || location == null
                || PersonalPads.Contains(location.transform))
                return;
            if (location.doorsList != null)
                foreach (Door door in location.doorsList)
                    if (door != null)
                        SendDoorSnapshot(door, NightmareDoorReinforcementPatch.BaseHealthForWire(door), targetPlayerId);
            if (location.windowsList != null)
                foreach (Window window in location.windowsList)
                    if (window != null)
                        SendWindowSnapshot(window, targetPlayerId);
        }

        private void SendWindowSnapshot(Window window, int targetPlayerId)
        {
            Vector3 p = WorldPos.Key(window.transform.position);
            var msg = new BarricadeEventMessage
            {
                PosX = p.x, PosY = p.y, PosZ = p.z,
                IsWindow = 1,
                Action = window.barricaded ? BarricadeAction.Built : BarricadeAction.Damaged,
                Health = window.barricaded ? window.barricadeHealth : 0,
                PlayerBarricade = window.playerBarricade,
                MainHealth = BarricadeEventMessage.NoMainHealth,
                DamageAmount = -1,
                Fixture = InstalledGame.IsNightmare ? WindowFixture(window) : default
            };
            _net.SendBulkOrAll(NetMessageType.BarricadeEvent, w => msg.Serialize(w), targetPlayerId);
        }

        internal static NightmareFixtureState CaptureFixture(GameObject owner)
        {
            Locked locked = owner.GetComponent<Locked>();
            Padlock padlock = owner.GetComponent<Padlock>();
            return new NightmareFixtureState
            {
                Present = true,
                ObjectId = owner.GetComponent<SaveableObject>()?.uniqueId ?? 0,
                HasLock = locked != null,
                Locked = locked != null && locked.locked,
                NoLockedSound = locked != null && locked.noLockedSound,
                LockKey = locked?.keyType,
                LockedText = locked?.tryToOpenMessage,
                HasPadlock = padlock != null,
                PadlockLocked = padlock != null && padlock.locked,
                PadlockCombination = padlock?.combination
            };
        }

        private static NightmareFixtureState DoorFixture(Door door)
        {
            NightmareFixtureState state = CaptureFixture(door.gameObject);
            state.Type = (int)door.type;
            state.BaseHealth = door.baseHealth;
            state.BoardMaxHealth = door.maxBarricadeHealth;
            state.BoardState = door.barricadeState;
            state.Blocked = door.blocked;
            state.Opened = door.opened;
            state.HingeY = door.body != null ? door.body.eulerAngles.y : 0f;
            return state;
        }

        private static NightmareFixtureState WindowFixture(Window window)
        {
            NightmareFixtureState state = CaptureFixture(window.gameObject);
            state.Type = (int)window.type;
            state.BoardMaxHealth = window.barricadeMaxHealth;
            state.BoardState = window.barricadeState;
            state.Blocked = window.blocked;
            return state;
        }

        /// <summary>Host join bulk: destructible Item state.</summary>
        internal int SendBarricadeItemsTo(int targetPlayerId, int maxSend = 512, int maxItems = 256)
        {
            if (_net.Role != NetworkRole.Host) return 0;
            int sent = 0;
            int itemSent = 0;
            Item[] items = WorldQueryHelper.GetCachedSceneComponents<Item>();
            for (int i = 0; i < items.Length && itemSent < maxItems && sent < maxSend; i++)
            {
                Item item = items[i];
                if (item == null || item.gameObject == null || !item.gameObject.scene.IsValid())
                    continue;
                if (!item.destructible)
                    continue;
                if (PersonalPads.Contains(item.transform))
                    continue;

                bool repaired = !item.destroyed && _repairedItems.Contains(item);
                bool needSync = repaired || item.destroyed
                    || (item.maxHealth > 0 && item.health < item.maxHealth);
                if (!needSync)
                    continue;

                Vector3 p = item.transform.position;
                Vector3 key = new Vector3(
                    (float)System.Math.Round(p.x, 1),
                    (float)System.Math.Round(p.y, 1),
                    (float)System.Math.Round(p.z, 1));

                var msg = new BarricadeEventMessage
                {
                    PosX = key.x, PosY = key.y, PosZ = key.z,
                    IsWindow = 2,
                    Action = item.destroyed ? BarricadeAction.Destroyed
                        : repaired ? BarricadeAction.Built : BarricadeAction.Damaged,
                    Health = item.destroyed ? 0 : item.health,
                    PlayerBarricade = false,
                    MainHealth = BarricadeEventMessage.NoMainHealth,
                    DamageAmount = -1,
                    ItemName = item.name
                };
                _net.SendBulkOrAll(NetMessageType.BarricadeEvent, w => msg.Serialize(w), targetPlayerId);
                sent++;
                itemSent++;
            }
            if (itemSent > 0)
                ModRuntime.LegacyInfo($"[BulkSync] Barricade items → p{targetPlayerId}: {itemSent}");
            if (itemSent >= maxItems || sent >= maxSend)
                ModLog.Warn(LogCat.Session, $"[BulkSync] Barricade items → p{targetPlayerId}: cap {maxItems} reached, later damaged items not sent");
            return itemSent;
        }

        /// <summary>
        /// The item a damage event is about. At the sender's position first (XZ: this copy's Y
        /// often drifts after a body-push or layer offset). A hit also pushes furniture, and the
        /// sender's copy stops being reported once it breaks, so this copy can be left short of
        /// that position: then the nearest item of that name, within the range a pushed body's
        /// states are resolved by name.
        /// </summary>
        internal static Item ResolveEventItem(Vector3 pos, BarricadeEventMessage msg)
        {
            Item item = WorldQueryHelper.FindDestructibleItemXz(pos, ItemMatchRadius);
            // A name on the wire names the piece: a neighbor with another name is never
            // it (a wardrobe break once resolved to the chair standing next to it and broke
            // the wrong furniture on every peer). Only the named piece; null when absent
            // so the event waits for it instead of breaking something else.
            if (!string.IsNullOrEmpty(msg.ItemName))
            {
                if (item != null && item.name == msg.ItemName)
                    return item;
                return WorldQueryHelper.FindDestructibleItemByName(
                    msg.ItemName, pos, Sync.WorldPhysicsSyncService.ResolvedNameMaxDist);
            }
            return item;
        }

        internal void HandleItemDamageEvent(Vector3 pos, BarricadeEventMessage msg)
        {
            Item item = ResolveEventItem(pos, msg);

            if (item == null)
            {
                if (ModRuntime.VerboseLogging)
                    ModRuntime.LegacyInfo($"[ItemDmgEvent] no item found at {pos}");
                return;
            }

            if (ModRuntime.VerboseLogging)
                ModRuntime.LegacyInfo($"[ItemDmgEvent] found {item.name} health={item.health} destructible={item.destructible} destroyed={item.destroyed}");
            if (!item.destructible) return;

            bool playFx = msg.DamageAmount >= 0
                && ClientWorldMeleeRedirectHelper.ShouldSuppressApplyFx(2, pos) == false;

            if (msg.Action == BarricadeAction.Built)
            {
                // Join bulk: the host's copy was repaired since the save this world came from.
                if (item.destroyed)
                {
                    if (ModRuntime.VerboseLogging)
                        ModRuntime.LegacyInfo($"[ItemDmgEvent] repairing {item.name}");
                    Constructible site = item.GetComponent<Constructible>();
                    if (site != null && site.options != null && site.options.Count > 0)
                        site.construct(false, Mathf.Clamp(site.chosenOption, 0, site.options.Count - 1));
                    if (item.destroyed)
                        item.setNormalState();
                }
                if (msg.Health > 0)
                    Traverse.Create(item).Field("health").SetValue(msg.Health);
            }
            else if (msg.Action == BarricadeAction.Destroyed || (msg.Action == BarricadeAction.Damaged && msg.Health <= 0))
            {
                if (ModRuntime.VerboseLogging)
                    ModRuntime.LegacyInfo($"[ItemDmgEvent] destroying {item.name}");
                if (!item.destroyed)
                {
                    // Break it the way the sender's blow did, not by fiat: vanilla getHit
                    // runs the destroy sound, the debris, the death state and the onDeath
                    // trigger exactly as on the breaking machine. Break here where this
                    // copy stands; the wreck pose message settles it onto the sender's
                    // rest spot after. A raw die() skipped all of that, so the wreck
                    // appeared with no FX and no drops.
                    Sync.WorldPhysicsSyncService.RemoveObjectFromInterpolation(item.gameObject);
                    LanNetworkManager.ProcessingBarricadeEvent = true;
                    try
                    {
                        int dmg = msg.DamageAmount > 0 ? msg.DamageAmount : Mathf.Max(item.health, 0);
                        item.getHit(dmg, null, true);
                        if (!item.destroyed)
                        {
                            item.health = 0;
                            item.die();
                        }
                    }
                    finally
                    {
                        LanNetworkManager.ProcessingBarricadeEvent = false;
                    }
                }
            }
            else
            {
                if (ModRuntime.VerboseLogging)
                    ModRuntime.LegacyInfo($"[ItemDmgEvent] setting {item.name} health to {msg.Health}");
                Traverse.Create(item).Field("health").SetValue(msg.Health);
                if (playFx && item.hitParticlePrefabObject != null)
                {
                    Core.AddPrefab(item.hitParticlePrefabObject, item.transform.position,
                        Quaternion.Euler(90f, 0f, 0f), null);
                }
                if (!string.IsNullOrEmpty(item.hitSound))
                    DWMPHorde.Audio.WalledPositionalSound.Play(item.hitSound, item.transform.position, null);
            }
            HealthBarRefresh.IfShowing(item.gameObject);
        }
    }
}
