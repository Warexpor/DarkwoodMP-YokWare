using System;
using System.Collections.Generic;
using DWMPHorde;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Patches;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>Barricade + item-damage handlers composed for 0.8.</summary>
    internal sealed partial class BarricadeNetHandlers
    {
        private readonly LanNetworkManager _net;

        internal const int MaxPendingBarricadeEvents = 64;

        /// <summary>
        /// A destructible Item is matched this close (XZ) to the event position. The message
        /// carries no name or type, so a wide radius adopted any other destructible within 25 m
        /// (the wrong crate was destroyed / damaged); a tight one plus the destructible flag is the
        /// strongest identity available.
        /// </summary>
        internal const float ItemMatchRadius = 2f;

        private const float PendingFlushIntervalSec = 1f;

        /// <summary>
        /// Vanilla <c>Door/Window.setBarricadeState</c> reads the LOCAL player's build state: in
        /// dismantle mode it refunds wood and nails to the local player and tears the board down
        /// instead, and while the local player hammers it ends that player's build early. Another
        /// player's barricade is applied with the local build state out of the way.
        /// </summary>
        private static void ApplyRemoteBarricade(Action apply)
        {
            ConstructionIcon icon = Singleton<ConstructionMenu>.Instance != null
                ? Singleton<ConstructionMenu>.Instance.currentConstruction : null;
            string savedType = icon != null ? icon.type : null;
            Player p = Player.Instance;
            bool savedHammering = p != null && p.hammering;
            bool savedDone = p != null && p.doneBuilding;
            try
            {
                if (icon != null && savedType == "dismantle")
                    icon.type = "none";
                if (p != null)
                    p.hammering = false;
                apply();
            }
            finally
            {
                if (icon != null && savedType == "dismantle")
                    icon.type = savedType;
                if (p != null)
                {
                    p.hammering = savedHammering;
                    p.doneBuilding = savedDone;
                }
            }
        }
        private const float PendingMaxAgeSec = 30f;

        private struct PendingBarricade
        {
            public BarricadeEventMessage Msg;
            public float QueuedAt;
        }

        private readonly List<PendingBarricade> _pendingBarricadeEvents = new List<PendingBarricade>();
        private float _nextPendingFlushAt;

        internal BarricadeNetHandlers(LanNetworkManager net)
        {
            _net = net ?? throw new System.ArgumentNullException(nameof(net));
        }

        /// <summary>
        /// Host: broken items a player repaired this session. A joiner's world is the last
        /// save, where such an item may still be broken; the item bulk tells them it is whole.
        /// </summary>
        private readonly HashSet<Item> _repairedItems = new HashSet<Item>();

        internal void NoteItemRepaired(Item item)
        {
            if (item != null && _net.Role == NetworkRole.Host)
            {
                _repairedItems.Add(item);
                // A repaired piece stands again: stop re-asserting its break.
                Sync.WreckPoseSync.ForgetReassert(item);
            }
        }

        internal void ClearPendingBarricades()
        {
            _repairedItems.Clear();
            _pendingBarricadeEvents.Clear();
            BarricadeSyncHelpers.ClearRemovedBoards();
        }

        internal void HandleBarricadeEvent(BarricadeEventMessage msg)
        {
            if (msg.Fixture.Present && (_net.Role == NetworkRole.Host || !InstalledGame.IsNightmare))
            {
                _net.SuppressRelay();
                return;
            }
            if (msg.Action == BarricadeAction.Reinforced && !AcceptReinforcement(msg))
            {
                _net.SuppressRelay();
                return;
            }
            if (_net.Role == NetworkRole.Host && msg.Action != BarricadeAction.Reinforced
                && msg.ReinforcedBaseHealth != 0)
            {
                _net.SuppressRelay();
                return;
            }
            // Host: latch peer-sourced board tear-downs for late-join (local Send already notes).
            if (_net.Role == NetworkRole.Host && msg.IsWindow <= 1)
            {
                Vector3 key = new Vector3(
                    (float)System.Math.Round(msg.PosX, 1),
                    (float)System.Math.Round(msg.PosY, 1),
                    (float)System.Math.Round(msg.PosZ, 1));
                if (msg.Action == BarricadeAction.Destroyed)
                    BarricadeSyncHelpers.NoteBoardRemoved(key, msg.IsWindow);
                else if (msg.Action == BarricadeAction.Built)
                    BarricadeSyncHelpers.NoteBoardBuilt(key, msg.IsWindow);
            }
            ApplyBarricadeEvent(msg, queueIfMissing: true);
        }

        private bool AcceptReinforcement(BarricadeEventMessage msg)
        {
            if (!InstalledGame.IsNightmare || msg.IsWindow != 0)
                return false;
            if (_net.Role != NetworkRole.Host)
                return true;
            if (msg.MainHealth != NightmareDoorReinforcementPatch.ReinforcedHealth
                || msg.ReinforcedBaseHealth != NightmareDoorReinforcementPatch.ReinforcedBaseHealth)
                return false;
            var proxy = _net.GetProxy(_net.CurrentReceivePlayerId);
            var pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            Door door = WorldQueryHelper.FindDoorByPos(pos);
            if (door == null || proxy == null || PersonalPads.Contains(door.transform))
                return false;
            if (door.type == NightmareDoorReinforcementPatch.ReinforcedDoor || door.destroyed)
            {
                // An intervening world change won the race with this player's animation.
                msg.MainHealth = BarricadeSyncHelpers.DoorMainHealthForWire(door);
                msg.ReinforcedBaseHealth = NightmareDoorReinforcementPatch.BaseHealthForWire(door);
                _net.SendToPlayer(_net.CurrentReceivePlayerId, NetMessageType.BarricadeEvent,
                    w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
                return false;
            }
            return true;
        }

        internal void ApplyBarricadeEvent(BarricadeEventMessage msg, bool queueIfMissing)
        {
            if (ModRuntime.VerboseLogging) ModRuntime.LegacyInfo($"[Barr] HANDLE type={msg.IsWindow} act={msg.Action} hp={msg.Health} pos=({msg.PosX:F1},{msg.PosY:F1},{msg.PosZ:F1}) mainHp={msg.MainHealth}");
            bool wasProcessing = LanNetworkManager.ProcessingBarricadeEvent;
            LanNetworkManager.ProcessingBarricadeEvent = true;
            // The hit / destroy sounds below are this peer's replay of the sender's Door.getHit;
            // they are never forwarded (also from the pending flush, which runs outside Dispatch).
            DWMPHorde.Audio.ReplayOwnedSound.Enter();
            try
            {
                Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);

                if (msg.IsWindow == 2)
                {
                    // Match door/window: queue until the pad/chunk wakes (fresh
                    // OutsideLocations.spawnLocation). HandleItemDamageEvent alone
                    // dropped Destroyed crates when the Item was not spawned yet.
                    if (ResolveEventItem(pos, msg) == null)
                    {
                        if (queueIfMissing)
                            QueuePendingBarricade(msg);
                        else if (ModRuntime.VerboseLogging)
                            ModRuntime.LegacyInfo($"[Barr] item not found at {pos}");
                        return;
                    }
                    HandleItemDamageEvent(pos, msg);
                    return;
                }

                if (msg.IsWindow == 0)
                {
                    Door door = FindFixtureDoor(pos, msg.Fixture);
                    if (door == null)
                    {
                        if (queueIfMissing)
                            QueuePendingBarricade(msg);
                        else if (ModRuntime.VerboseLogging)
                            ModRuntime.LegacyInfo($"[Barr] door not found at {pos}");
                        return;
                    }
                    if (queueIfMissing)
                        ApplyOlderPendingBarricades(msg);
                    if (ModRuntime.VerboseLogging) ModRuntime.LegacyInfo($"[Barr] found door={door.name} barricaded={door.barricaded} hp={door.barricadeHealth}");

                    if (msg.Fixture.Present)
                    {
                        door.type = (Door.Type)msg.Fixture.Type;
                        door.baseHealth = msg.Fixture.BaseHealth;
                        door.maxBarricadeHealth = msg.Fixture.BoardMaxHealth;
                        door.setName();
                    }
                    else if (InstalledGame.IsNightmare && msg.ReinforcedBaseHealth > 0)
                    {
                        door.type = NightmareDoorReinforcementPatch.ReinforcedDoor;
                        door.baseHealth = msg.ReinforcedBaseHealth;
                        door.setName();
                    }

                    if (msg.Action == BarricadeAction.Reinforced)
                    {
                        if (msg.MainHealth <= 0 && !door.destroyed)
                            door.destroyDoor(silently: true);
                        door.health = msg.MainHealth;
                        MaybeAlertHostRemoteHammer(msg, door.transform.position);
                    }
                    else if (msg.Action == BarricadeAction.Built)
                    {
                        door.playerBarricade = msg.PlayerBarricade;
                        // Health == 0 means the door was restored from destroyed
                        // (player built a new door in an empty doorway, no barricade).
                        if (msg.Health <= 0 && door.destroyed)
                        {
                            door.unDestroy();
                            if (ModRuntime.VerboseLogging) ModRuntime.LegacyInfo($"[Barr] door restored from destroyed");
                        }
                        else
                        {
                            // Normal barricade build. setToBarricaded -> setBarricadeState.
                            // If door was destroyed, first call only restores (unDestroy),
                            // second call applies the barricade.
                            ApplyRemoteBarricade(() =>
                            {
                                door.setToBarricaded();
                                if (!door.barricaded)
                                    door.setToBarricaded();
                            });
                            // setToBarricaded fills the barricade; a join bulk or a re-sent build
                            // carries its real health.
                            if (door.barricaded && msg.Health > 0)
                                door.barricadeHealth = msg.Health;
                            if (msg.MainHealth > 0 && !door.destroyed)
                                door.health = msg.MainHealth;
                            if (ModRuntime.VerboseLogging) ModRuntime.LegacyInfo($"[Barr] door barricade applied (destroyed={door.destroyed} barricaded={door.barricaded})");
                        }
                        MaybeAlertHostRemoteHammer(msg, door.transform.position);
                    }
                    else
                    {
                        // Bulk/state snapshots use DamageAmount < 0 (no combat FX at all).
                        bool combatHit = msg.DamageAmount >= 0;
                        // A striking client already played the hit FX of its own swing (melee
                        // redirect) — only that hit FX is muted. The break FX (destroyBarricade /
                        // destroyDoor) are never predicted, so the striker hears and sees its door
                        // break like everyone else.
                        bool playHitFx = combatHit
                            && !DWMPHorde.Patches.ClientWorldMeleeRedirectHelper.ShouldSuppressApplyFx(0, pos);

                        // Same sounds as vanilla Door.getHit on the sender: one destroy sound when
                        // the barricade or the door breaks (played by destroyBarricade /
                        // destroyDoor themselves), otherwise one hit — the metal clang for a metal
                        // door the hit could not damage, the wood hit for everything else.
                        int barricadeBefore = door.barricadeHealth;
                        bool broke = false;
                        if (msg.Action == BarricadeAction.Destroyed)
                        {
                            if (door.barricaded)
                            {
                                door.destroyBarricade(silent: !combatHit);
                                broke = true;
                            }
                            if (ModRuntime.VerboseLogging) ModRuntime.LegacyInfo($"[Barr] door destroyed");
                            MaybeAlertHostRemoteHammer(msg, door.transform.position);
                        }
                        else if (msg.Action == BarricadeAction.Damaged)
                        {
                            if (door.barricaded)
                            {
                                door.barricadeHealth = msg.Health;
                                if (door.barricadeHealth <= 0)
                                {
                                    door.destroyBarricade(silent: !combatHit);
                                    broke = true;
                                }
                            }
                            if (ModRuntime.VerboseLogging) ModRuntime.LegacyInfo($"[Barr] door damaged hp={msg.Health}");
                        }

                        // Main door health. A broken door's health is at or below zero (vanilla
                        // subtracts the whole hit: 4 - 8 = -4), so "carried" is NoMainHealth, not
                        // ">= 0" — the old gate dropped every break and the door stayed whole on
                        // every peer but the host.
                        if (msg.MainHealth != BarricadeEventMessage.NoMainHealth)
                        {
                            if (msg.MainHealth <= 0 && (!msg.Fixture.Present || msg.Action == BarricadeAction.Destroyed))
                            {
                                // Vanilla Door.getHit calls destroyDoor on every hit that leaves
                                // health <= 0, also on an already broken doorway; a snapshot only
                                // breaks a door that is still whole here.
                                bool wasDestroyed = door.destroyed;
                                if (!wasDestroyed || combatHit)
                                    door.destroyDoor(silently: !combatHit || broke);
                                door.health = msg.MainHealth;
                                if (ModRuntime.VerboseLogging) ModRuntime.LegacyInfo($"[Barr] door main destroyed hp={msg.MainHealth} wasDestroyed={wasDestroyed}");
                            }
                            else
                            {
                                int healthBefore = door.health;
                                if (msg.Fixture.Present && door.destroyed)
                                    door.unDestroy();
                                door.health = msg.MainHealth;
                                if (playHitFx && !broke && !door.destroyed && door.body != null)
                                {
                                    bool undamaged = healthBefore == msg.MainHealth && barricadeBefore == door.barricadeHealth;
                                    if (door.type == Door.Type.metal && undamaged)
                                    {
                                        AudioController.Play("door_hit_metal", door.transform);
                                    }
                                    else
                                    {
                                        Core.AddPrefab("particles/door_hit_melee", door.body.position,
                                            Quaternion.Euler(90f, 0f, 0f), null, worldSpace: true);
                                        AudioController.Play("woodenObject_hit", door.body);
                                    }
                                }
                            }
                        }

                        // A blow's knock-back on an open door is applied by the striker's machine and
                        // reaches the others as that machine's swing (DoorSwing).
                    }
                    if (msg.Fixture.Present)
                    {
                        door.barricadeState = msg.Fixture.BoardState;
                        door.playerBarricade = msg.PlayerBarricade;
                        door.blocked = msg.Fixture.Blocked;
                        if (!door.barricaded && !door.destroyed && door.opened != msg.Fixture.Opened)
                            TraverseHack.SetDoorOpened(door, msg.Fixture.Opened, bodyRotY: msg.Fixture.HingeY);
                        ApplyFixtureLocks(door.gameObject, msg.Fixture);
                    }
                    HealthBarRefresh.IfShowing(door.gameObject);
                }
                else
                {
                    // Window (type 1)
                    Window window = FindFixtureWindow(pos, msg.Fixture);
                    if (window == null)
                    {
                        if (queueIfMissing)
                            QueuePendingBarricade(msg);
                        else if (ModRuntime.VerboseLogging)
                            ModRuntime.LegacyInfo($"[Barr] window not found at {pos}");
                        return;
                    }
                    if (queueIfMissing)
                        ApplyOlderPendingBarricades(msg);
                    if (msg.Fixture.Present)
                    {
                        window.type = (Window.Type)msg.Fixture.Type;
                        window.barricadeMaxHealth = msg.Fixture.BoardMaxHealth;
                        window.blocked = msg.Fixture.Blocked;
                    }
                    if (ModRuntime.VerboseLogging) ModRuntime.LegacyInfo($"[Barr] found window={window.name} barricaded={window.barricaded} hp={window.barricadeHealth}");

                    // vanilla setBarricadeState / destroyBarricade for graph tags + sprites
                    if (msg.Action == BarricadeAction.Built)
                    {
                        window.barricadeState = 3;
                        // destHealth 0 => full max in vanilla; join bulk sends actual HP (>0 when boarded).
                        // byPlayer=false avoids gainSaturation / construction side effects on remote apply.
                        int destHp = msg.Health > 0 ? msg.Health : 0;
                        ApplyRemoteBarricade(() => window.setBarricadeState(destHp, byPlayer: false));
                        window.playerBarricade = msg.PlayerBarricade;
                        if (ModRuntime.VerboseLogging) ModRuntime.LegacyInfo($"[Barr] window barricade via setBarricadeState hp={destHp}");
                        MaybeAlertHostRemoteHammer(msg, window.transform.position);
                    }
                    else if (msg.Action == BarricadeAction.Destroyed)
                    {
                        if (window.barricaded)
                            window.destroyBarricade(silent: true);
                        if (ModRuntime.VerboseLogging) ModRuntime.LegacyInfo($"[Barr] window destroyBarricade");
                        MaybeAlertHostRemoteHammer(msg, window.transform.position);
                    }
                    else if (msg.Action == BarricadeAction.Damaged)
                    {
                        if (msg.Health <= 0)
                        {
                            if (window.barricaded)
                                window.destroyBarricade(silent: true);
                        }
                        else if (window.barricaded)
                        {
                            window.barricadeHealth = msg.Health;
                        }
                        if (ModRuntime.VerboseLogging) ModRuntime.LegacyInfo($"[Barr] window damaged/destroyed hp={msg.Health}");
                    }
                    if (msg.Fixture.Present)
                    {
                        window.barricadeState = msg.Fixture.BoardState;
                        window.playerBarricade = msg.PlayerBarricade;
                        ApplyFixtureLocks(window.gameObject, msg.Fixture);
                    }
                    HealthBarRefresh.IfShowing(window.gameObject);
                }
            }
            finally
            {
                DWMPHorde.Audio.ReplayOwnedSound.Exit();
                LanNetworkManager.ProcessingBarricadeEvent = wasProcessing;
            }
        }

        private static Door FindFixtureDoor(Vector3 at, NightmareFixtureState fixture)
            => WorldQueryHelper.FindFurnitureBySaveId<Door>(fixture.ObjectId, at, 2f)
                ?? WorldQueryHelper.FindDoorByPos(at);

        private static Window FindFixtureWindow(Vector3 at, NightmareFixtureState fixture)
            => WorldQueryHelper.FindFurnitureBySaveId<Window>(fixture.ObjectId, at, 2f)
                ?? WorldQueryHelper.FindWindowByPos(at);

        internal static void ApplyFixtureLocks(GameObject owner, NightmareFixtureState fixture)
        {
            Locked locked = owner.GetComponent<Locked>();
            if (fixture.HasLock)
            {
                if (locked == null)
                    locked = owner.AddComponent<Locked>();
                locked.locked = fixture.Locked;
                locked.noLockedSound = fixture.NoLockedSound;
                locked.keyType = fixture.LockKey;
                locked.tryToOpenMessage = fixture.LockedText;
            }
            else if (locked != null)
            {
                locked.locked = false;
                UnityEngine.Object.Destroy(locked);
            }

            Padlock padlock = owner.GetComponent<Padlock>();
            if (fixture.HasPadlock)
            {
                if (padlock == null)
                    padlock = owner.AddComponent<Padlock>();
                padlock.combination = fixture.PadlockCombination;
                padlock.locked = fixture.PadlockLocked;
            }
            else if (padlock != null)
            {
                padlock.locked = false;
                UnityEngine.Object.Destroy(padlock);
            }
        }

        /// <summary>
        /// Host: mirror vanilla HammerWork <c>alertInArea(player, 500f)</c> when
        /// remote barricade apply skips the anim. Prefer sender proxy; else object.
        /// </summary>
        private void MaybeAlertHostRemoteHammer(BarricadeEventMessage msg, Vector3 fallbackPos)
        {
            if (_net.Role != NetworkRole.Host || msg.IsWindow > 1) return;
            // Built+byPlayer = plank; Destroyed+DamageAmount&lt;0 = dismantle (not combat).
            bool hammerNoise = (msg.Action == BarricadeAction.Built && msg.PlayerBarricade)
                || msg.Action == BarricadeAction.Reinforced
                || (msg.Action == BarricadeAction.Destroyed && msg.DamageAmount < 0);
            if (!hammerNoise) return;

            Vector3 alertPos = fallbackPos;
            int sender = _net.CurrentReceivePlayerId;
            if (sender > 0)
            {
                RemotePlayerProxy proxy = _net.GetProxy(sender);
                if (proxy != null && proxy.transform != null)
                    alertPos = proxy.transform.position;
            }
            Character.alertInArea(alertPos, 500f, dangerousSound: false, 1f);
        }

        internal void QueuePendingBarricade(BarricadeEventMessage msg)
        {
            if (InstalledGame.IsNightmare && msg.IsWindow <= 1)
            {
                if (msg.Fixture.Present)
                    _pendingBarricadeEvents.RemoveAll(entry => SameBarricadeTarget(entry.Msg, msg));
                AddPendingBarricade(msg);
                return;
            }
            // Replace same rounded position + type
            for (int i = _pendingBarricadeEvents.Count - 1; i >= 0; i--)
            {
                var p = _pendingBarricadeEvents[i].Msg;
                if (SameBarricadeTarget(p, msg))
                {
                    if (msg.Action == BarricadeAction.Reinforced && p.Action != BarricadeAction.Reinforced)
                    {
                        msg.Action = p.Action;
                        msg.Health = p.Health;
                        msg.PlayerBarricade = p.PlayerBarricade;
                    }
                    else if (msg.ReinforcedBaseHealth == 0 && p.ReinforcedBaseHealth > 0)
                    {
                        msg.ReinforcedBaseHealth = p.ReinforcedBaseHealth;
                        if (msg.MainHealth == BarricadeEventMessage.NoMainHealth)
                            msg.MainHealth = p.MainHealth;
                    }
                    _pendingBarricadeEvents.RemoveAt(i);
                }
            }
            AddPendingBarricade(msg);
        }

        private static bool SameBarricadeTarget(BarricadeEventMessage left, BarricadeEventMessage right)
            => left.IsWindow == right.IsWindow
                && Mathf.Abs(left.PosX - right.PosX) < 0.15f
                && Mathf.Abs(left.PosY - right.PosY) < 0.15f
                && Mathf.Abs(left.PosZ - right.PosZ) < 0.15f;

        private void ApplyOlderPendingBarricades(BarricadeEventMessage incoming)
        {
            if (!InstalledGame.IsNightmare)
                return;
            for (int i = 0; i < _pendingBarricadeEvents.Count;)
            {
                var entry = _pendingBarricadeEvents[i];
                if (!SameBarricadeTarget(entry.Msg, incoming))
                {
                    i++;
                    continue;
                }
                _pendingBarricadeEvents.RemoveAt(i);
                if (!incoming.Fixture.Present && Time.unscaledTime - entry.QueuedAt <= PendingMaxAgeSec)
                    ApplyBarricadeEvent(entry.Msg, queueIfMissing: false);
            }
        }

        private void AddPendingBarricade(BarricadeEventMessage msg)
        {
            if (_pendingBarricadeEvents.Count >= MaxPendingBarricadeEvents)
                _pendingBarricadeEvents.RemoveAt(0);
            _pendingBarricadeEvents.Add(new PendingBarricade
            {
                Msg = msg,
                QueuedAt = Time.unscaledTime
            });
            if (ModRuntime.VerboseLogging)
                ModRuntime.LegacyInfo($"[Barr] queued event type={msg.IsWindow} act={msg.Action}");
        }

        /// <summary>
        /// Called every frame from LanNetworkManager.Tick. Each pending entry costs an
        /// OverlapSphere (and a cached scene scan on a miss), up to 64 of them, so the work is gated
        /// here to once per second, and entries whose object never loaded expire after 30s.
        /// </summary>
        internal void TryFlushPendingBarricadeEvents()
        {
            if (_pendingBarricadeEvents.Count == 0) return;
            float now = Time.unscaledTime;
            if (now < _nextPendingFlushAt) return;
            _nextPendingFlushAt = now + PendingFlushIntervalSec;

            for (int i = 0; i < _pendingBarricadeEvents.Count;)
            {
                var entry = _pendingBarricadeEvents[i];
                if (now - entry.QueuedAt > PendingMaxAgeSec)
                {
                    _pendingBarricadeEvents.RemoveAt(i);
                    if (ModRuntime.VerboseLogging)
                        ModRuntime.LegacyInfo($"[Barr] pending event expired type={entry.Msg.IsWindow}");
                    continue;
                }
                var msg = entry.Msg;
                Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
                bool found = msg.IsWindow == 0
                    ? FindFixtureDoor(pos, msg.Fixture) != null
                    : msg.IsWindow == 1
                        ? FindFixtureWindow(pos, msg.Fixture) != null
                        : msg.IsWindow == 2
                            && ResolveEventItem(pos, msg) != null;
                if (!found)
                {
                    i++;
                    continue;
                }
                _pendingBarricadeEvents.RemoveAt(i);
                ApplyBarricadeEvent(msg, queueIfMissing: false);
            }
        }
    }
}
