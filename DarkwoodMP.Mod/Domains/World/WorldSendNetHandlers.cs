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
    /// <summary>Misc world outbound sends (shadows, FX, sticky props, player) composed for 0.8.</summary>
    internal sealed class WorldSendNetHandlers
    {
        private readonly LanNetworkManager _net;

        internal WorldSendNetHandlers(LanNetworkManager net)
        {
            _net = net ?? throw new System.ArgumentNullException(nameof(net));
        }

        internal void SendShadowEvent(ShadowEventMessage msg)
        {
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            _net.Broadcast(NetMessageType.ShadowEvent, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendShadowSpawn(ShadowSpawnMessage msg)
        {
            if (!_net.IsConnected) return;
            _net.Broadcast(NetMessageType.ShadowSpawn, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendShadowStateUpdate(ShadowStateUpdateMessage msg)
        {
            if (!_net.IsConnected) return;
            // Alive ticks: Unreliable OK. Death flag must be reliable so clients
            // do not keep ghost shadows after UnregisterShadow.
            bool isDead = (msg.Flags & 2) != 0;
            _net.Broadcast(NetMessageType.ShadowStateUpdate, w => msg.Serialize(w),
                isDead ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Unreliable);
        }

        /// <summary>
        /// Host: forget a shadow. A final dead update goes out first so clients play Death1 and drop
        /// the lookup.
        /// </summary>
        internal void UnregisterShadow(short id)
        {
            if (!_net.Shadows.TryRemove(id, out ShadowCreature sc) || sc == null)
                return;
            Vector3 p = sc.transform.position;
            SendShadowStateUpdate(new ShadowStateUpdateMessage
            {
                ShadowId = id,
                PosX = p.x,
                PosY = p.y,
                PosZ = p.z,
                RotY = sc.transform.rotation.eulerAngles.y,
                DistanceToPlayer = sc.distanceToPlayer,
                Flags = 2 // dead
            });
        }

        internal void BroadcastShadowStates()
        {
            if (_net.Role != NetworkRole.Host) return;
            if (!_net.IsConnected) return;
            if (_net.Shadows.Tracked.Count == 0) return;

            // Clean dead/null shadows (send death first), broadcast living ones.
            List<short> deadIds = null;
            foreach (var kvp in _net.Shadows.Tracked)
            {
                if (kvp.Value == null || kvp.Value.dead)
                {
                    if (deadIds == null) deadIds = new List<short>();
                    deadIds.Add(kvp.Key);
                    if (kvp.Value != null)
                    {
                        Vector3 p = kvp.Value.transform.position;
                        SendShadowStateUpdate(new ShadowStateUpdateMessage
                        {
                            ShadowId = kvp.Key,
                            PosX = p.x,
                            PosY = p.y,
                            PosZ = p.z,
                            RotY = kvp.Value.transform.rotation.eulerAngles.y,
                            DistanceToPlayer = kvp.Value.distanceToPlayer,
                            Flags = 2
                        });
                    }
                    continue;
                }

                var sc = kvp.Value;
                var msg = new ShadowStateUpdateMessage
                {
                    ShadowId = kvp.Key,
                    PosX = sc.transform.position.x,
                    PosY = sc.transform.position.y,
                    PosZ = sc.transform.position.z,
                    RotY = sc.transform.rotation.eulerAngles.y,
                    DistanceToPlayer = sc.distanceToPlayer,
                    Flags = 0
                };
                SendShadowStateUpdate(msg);
            }

            if (deadIds != null)
            {
                for (int i = 0; i < deadIds.Count; i++)
                    _net.Shadows.Tracked.Remove(deadIds[i]);
            }
        }

        /// <summary>
        /// Host: re-send ShadowEvent + all tracked shadows to a late joiner.
        /// </summary>
        internal void SendShadowsTo(int targetPlayerId)
        {
            if (_net.Role != NetworkRole.Host) return;
            if (_net.Shadows.Tracked.Count == 0) return;

            _net.SendBulkOrAll(NetMessageType.ShadowEvent,
                w => new ShadowEventMessage { OwnerId = 0 }.Serialize(w), targetPlayerId);

            int sent = 0;
            foreach (var kvp in _net.Shadows.Tracked)
            {
                ShadowCreature sc = kvp.Value;
                if (sc == null || sc.dead) continue;

                var info = sc.GetComponent<ShadowSyncInfo>();
                byte shadowType = info != null ? info.ShadowType : (byte)0;
                Vector3 p = sc.transform.position;
                var msg = new ShadowSpawnMessage
                {
                    ShadowId = kvp.Key,
                    ShadowType = shadowType,
                    PosX = p.x,
                    PosY = p.y,
                    PosZ = p.z,
                    RotY = sc.transform.rotation.eulerAngles.y,
                    DistanceToPlayer = sc.distanceToPlayer,
                    Flags = 0
                };
                _net.SendBulkOrAll(NetMessageType.ShadowSpawn, w => msg.Serialize(w), targetPlayerId);
                sent++;
            }

            ModRuntime.LegacyInfo(targetPlayerId > 0
                ? $"[BulkSync] Sent {sent} shadows to player {targetPlayerId}"
                : $"[BulkSync] Sent {sent} shadows to all clients");
        }

        internal void SendScenarioSync(ScenarioSyncMessage msg)
        {
            if (!_net.IsConnected) return;
            _net.Broadcast(NetMessageType.ScenarioSync, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendScenarioEventFired(string scenarioName, int nightId, int eventIndex, string anchors, string anchorActors)
        {
            if (!_net.IsConnected) return;
            var msg = new ScenarioEventFiredMessage { ScenarioName = scenarioName, NightId = nightId, EventIndex = eventIndex, Anchors = anchors, AnchorActors = anchorActors };
            _net.Broadcast(NetMessageType.ScenarioEventFired, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendEntityBurning(short entityId, bool isBurning, float burnTime = 0, float modifier = 0, float interval = 0)
        {
            if (!_net.IsConnected) return;
            var msg = new EntityBurningMessage { EntityId = entityId, IsBurning = isBurning, BurnTime = burnTime, Modifier = modifier, Interval = interval };
            _net.Broadcast(NetMessageType.EntityBurning, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendLiquidStopBurning(Vector3 pos)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(pos)) return;
            if (!_net.IsConnected) return;
            var msg = new LiquidStopBurningMessage { PosX = pos.x, PosY = pos.y, PosZ = pos.z };
            _net.Broadcast(NetMessageType.LiquidStopBurning, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendPlayerBurning(bool isBurning, float burnTime = 0, bool special = false)
        {
            if (!_net.IsConnected) return;
            var msg = new PlayerBurningMessage { IsBurning = isBurning, BurnTime = burnTime, Special = special };
            _net.Broadcast(NetMessageType.PlayerBurning, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendExplosionSpawnObject(string prefabName, Vector3 pos, Vector3 rot)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(pos)) return;
            if (!_net.IsConnected) return;
            var msg = new ExplosionSpawnObjectMessage { PrefabName = prefabName, PosX = pos.x, PosY = pos.y, PosZ = pos.z, RotX = rot.x, RotY = rot.y, RotZ = rot.z };
            _net.Broadcast(NetMessageType.ExplosionSpawnObject, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendConstructible(ConstructibleMessage msg)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(msg.PosX, msg.PosY, msg.PosZ))) return;
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            _net.Broadcast(NetMessageType.ConstructibleConstruction, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendInteractiveItemSwitch(InteractiveItemSwitchMessage msg)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(msg.PosX, msg.PosY, msg.PosZ))) return;
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            _net.Broadcast(NetMessageType.InteractiveItemSwitch, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendPadlockUnlock(PadlockUnlockMessage msg)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(msg.PosX, msg.PosY, msg.PosZ))) return;
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState && !HostApplyGuard.Active) return;
            _net.Broadcast(NetMessageType.PadlockUnlock, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendLockedUnlock(LockedUnlockMessage msg)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(msg.PosX, msg.PosY, msg.PosZ))) return;
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState && !HostApplyGuard.Active) return;
            _net.Broadcast(NetMessageType.LockedUnlock, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendGameEventsFired(GameEventsFiredMessage msg)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(msg.PosX, msg.PosY, msg.PosZ))) return;
            if (!_net.IsConnected) return;
            // ProcessInboundMessage holds LanNetworkManager.IsApplyingRemoteState for DialogNpcLock Release.
            // HostFireNpcCloseDialogue runs under DialogHostApplyGuard and MUST fan out
            // Leave-door GEs must not return early after logging "fired"; the client door
            // otherwise remains stuck.
            if (LanNetworkManager.IsApplyingRemoteState && !HostApplyGuard.Active) return;
            _net.Broadcast(NetMessageType.GameEventsFired, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendHideoutUpgrade(HideoutUpgradeMessage msg)
        {
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            msg.PlayerId = _net.LocalPlayerId;
            _net.Broadcast(NetMessageType.HideoutUpgrade, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendGeneratorState(GeneratorState gs)
        {
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            var msg = Sync.WorldPhysicsSyncService.StampSnapshot(
                new PhysicsStateMessage { Generators = new[] { gs } });
            _net.Broadcast(NetMessageType.PhysicsState, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendLightState(LightStateMessage ls)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(ls.PosX, ls.PosY, ls.PosZ))) return;
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            if (_net.Role == NetworkRole.Host)
                Sync.WorldPhysicsSyncService.HostNoteLightState(ls);
            // World light state is sticky; lost Unreliable packets permanently desync lamps.
            _net.Broadcast(NetMessageType.LightState, w => ls.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendWorldObjectRemoved(WorldObjectRemovedMessage msg)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(msg.PosX, msg.PosY, msg.PosZ))) return;
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            // Disarm destroy path used to fire TrapDestroy + disarm-postfix + progressBar
            // (3x WorldObjectRemoved would cause peer scan thrash and NRE). One wire send per key.
            if (!Sync.WorldPhysicsSyncService.TryClaimOutboundObjectRemove(msg.PosX, msg.PosY, msg.PosZ, msg.ObjectName))
                return;
            if (_net.Role == NetworkRole.Host)
                Sync.WorldPhysicsSyncService.HostNoteRemovedSinceSave(msg);
            // One-shot removal (claims, trap disarm): a lost Unreliable packet leaves the object alive on a peer.
            _net.Broadcast(NetMessageType.WorldObjectRemoved, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendPlayerLightState(PlayerLightStateMessage msg, DeliveryMethod method = DeliveryMethod.Unreliable, int targetPlayerId = -1)
        {
            if (!_net.IsConnected) return;
            if (targetPlayerId > 0)
            {
                _net.SendToPlayer(targetPlayerId, NetMessageType.PlayerLightState, w => msg.Serialize(w), method);
                return;
            }
            if (LanNetworkManager.IsApplyingRemoteState) return;
            _lastLightSent = true;
            _lastLightOn = msg.LightOn;
            _lastLightFlash = msg.IsFlashlight;
            _lastLightEmitter = msg.HasLightEmitter;
            _lastLightItem = msg.HasItemLight;
            _lastLightAmbient = msg.HasAmbientLight;
            _lastLightType = msg.ItemType ?? "";
            _lastLightRadius = msg.LightRadius;
            _net.Broadcast(NetMessageType.PlayerLightState, w => msg.Serialize(w), method);
        }

        // The local player's light as last put on the wire (any path).
        private bool _lastLightSent;
        private bool _lastLightOn, _lastLightFlash, _lastLightEmitter, _lastLightItem, _lastLightAmbient;
        private string _lastLightType = "";
        private float _lastLightRadius;

        private bool SameAsLastLightSent(PlayerLightStateMessage msg)
            => _lastLightSent
               && _lastLightOn == msg.LightOn && _lastLightFlash == msg.IsFlashlight
               && _lastLightEmitter == msg.HasLightEmitter && _lastLightItem == msg.HasItemLight
               && _lastLightAmbient == msg.HasAmbientLight
               && _lastLightType == (msg.ItemType ?? "")
               && Mathf.Abs(_lastLightRadius - msg.LightRadius) < 0.5f;

        /// <param name="onlyIfChanged">Vanilla's own light refresh (Player.modifyLightDot runs at
        /// every hotbar and bag change): nothing is sent while the light is what the peers already
        /// have. It went out reliable each time, twenty in a row while sorting a bag.</param>
        internal void SyncCurrentLightState(bool onlyIfChanged = false, int targetPlayerId = -1)
        {
            Player local = Player.Instance;
            if (local == null) return;
            // BuildLightState already packs lantern ambient + held torch/flash.
            var msg = LightStateHelper.BuildLightState(local);

            // Save-loaded lantern: lightDot may still be default if modifyLightDot never
            // re-ran. It scanned activeItems but only activated ambient lights,
            // not every lightRadius.
            if (!msg.HasAmbientLight)
            {
                try
                {
                    foreach (var activeItem in Player.Instance.activeItems)
                    {
                        if (activeItem == null || !activeItem.activated || activeItem.baseClass == null)
                            continue;
                        if (LightStateHelper.IsLanternItem(activeItem)
                            || (activeItem.baseClass.lightRadius > 0f
                                && activeItem.baseClass.lightEmitter == null
                                && !activeItem.baseClass.isFlashlight))
                        {
                            msg.HasAmbientLight = true;
                            msg.LightOn = true;
                            msg.LightRadius = activeItem.baseClass.lightRadius > 0f
                                ? activeItem.baseClass.lightRadius
                                : 650f;
                            msg.LightIntensity = 1f;
                            msg.LightColorR = 1f;
                            msg.LightColorG = 1f;
                            msg.LightColorB = 1f;
                            if (string.IsNullOrEmpty(msg.ItemType))
                                msg.ItemType = activeItem.type ?? "lantern";
                            break;
                        }
                    }
                }
                catch (System.Exception ex)
                {
                    ModLog.Warn(LogCat.World, $"[Light] activeItems scan failed: {ex.Message}");
                }
            }

            if (onlyIfChanged && targetPlayerId <= 0 && SameAsLastLightSent(msg))
                return;

            ModLog.Event(LogCat.World,
                $"[Light] TX SyncCurrent on={msg.LightOn} type={msg.ItemType ?? "-"} flash={msg.IsFlashlight} emit={msg.HasLightEmitter} ambient={msg.HasAmbientLight} r={msg.LightRadius:F0}");
            SendPlayerLightState(msg, DeliveryMethod.ReliableOrdered, targetPlayerId);
        }

        internal void SendExplosionTrigger(ExplosionTriggerMessage msg)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(msg.PosX, msg.PosY, msg.PosZ))) return;
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            // Must be reliable; lost barrel or molotov triggers desync combat and effects.
            _net.Broadcast(NetMessageType.ExplosionTrigger, w => msg.Serialize(w),
                DeliveryMethod.ReliableOrdered);
        }

        internal void SendPlayerAudio(PlayerAudioMessage msg, bool ownOutcome = false)
        {
            if (!_net.IsConnected) return;
            if (!ownOutcome && LanNetworkManager.IsApplyingRemoteState) return;
            // One-shots and stop signals must not drop under lossy LAN.
            _net.Broadcast(NetMessageType.PlayerAudio, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendGasTrailSpawn(GasTrailSpawnMessage msg)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(msg.PosX, msg.PosY, msg.PosZ))) return;
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            _net.Broadcast(NetMessageType.GasTrailSpawn, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendMeleeWorldHit(MeleeWorldHitMessage msg)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(msg.PosX, msg.PosY, msg.PosZ))) return;
            if (!_net.IsConnected) return;
            if (_net.Role != NetworkRole.Client) return;
            _net.Broadcast(NetMessageType.MeleeWorldHit, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendGasIgnite(GasIgniteMessage msg)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(msg.PosX, msg.PosY, msg.PosZ))) return;
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            _net.Broadcast(NetMessageType.GasIgnite, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendSawState(SawStateMessage msg)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(msg.PosX, msg.PosY, msg.PosZ))) return;
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            _net.Broadcast(NetMessageType.SawState, w => msg.Serialize(w), LiteNetLib.DeliveryMethod.ReliableOrdered);
        }

        internal void SendPlayerAnimation(PlayerAnimationMessage msg)
        {
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            _net.Broadcast(NetMessageType.PlayerAnimation, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        /// <returns>True when it went out.</returns>
        internal bool SendPlayerAnimLibrary(PlayerAnimLibraryMessage msg, int targetPlayerId = -1)
        {
            if (!_net.IsConnected) return false;
            // No IsApplyingRemoteState gate: the library is always the local player's own look.
            // A dream started by the host's message (the doctor dream's antagonist look) and a
            // replayed clothes event switch it inside an apply scope, and that switch was dropped,
            // so the others kept seeing the player's normal sprite.
            // Reliable: weapon sprite library must not drop (one-shot equip event)
            if (targetPlayerId > 0)
                _net.SendToPlayer(targetPlayerId, NetMessageType.PlayerAnimLibrary, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
            else
                _net.Broadcast(NetMessageType.PlayerAnimLibrary, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
            return true;
        }

        /// <summary>
        /// Sticky: re-broadcast the local torso library (late join / proxy create race).
        /// Mirrors <see cref="SyncCurrentLightState"/>.
        /// </summary>
        internal void SyncCurrentAnimLibrary(int targetPlayerId = -1)
        {
            if (!_net.IsConnected) return;
            Player local = Player.Instance;
            if (local == null || local.torsoAnimator == null || local.torsoAnimator.Library == null)
                return;
            string libName = local.torsoAnimator.Library.name;
            if (string.IsNullOrEmpty(libName)) return;
            SendPlayerAnimLibrary(new PlayerAnimLibraryMessage { LibraryName = libName }, targetPlayerId);
            ModRuntime.Log?.LogDebug("[AnimLib] SyncCurrent library: " + libName);
        }

        internal void SendBulletImpact(BulletImpactMessage msg)
        {
            // A personal pad (the host's prologue, a solo dream) is not the shared world.
            if (PersonalPads.Contains(new Vector3(msg.PosX, msg.PosY, msg.PosZ))) return;
            if (!_net.IsConnected) return;
            // A player's own getHit blood for a hit that arrived over the network is still theirs to send.
            if (LanNetworkManager.IsApplyingRemoteState && Patches.HitscanBloodPatch.OwnHitDepth == 0) return;
            _net.Broadcast(NetMessageType.BulletImpact, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal void SendPlayerFiredWeapon(PlayerFiredWeaponMessage msg)
        {
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            _net.Broadcast(NetMessageType.PlayerFiredWeapon, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        /// <summary>
        /// Deliver damage to a specific remote player. Prefer this over broadcast;
        /// multi-client broadcast would apply the same hit to every peer.
        /// </summary>
        internal void SendDamagePlayer(int victimPlayerId, DamagePlayerMessage msg)
        {
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            if (victimPlayerId <= 0) return;
            _net.SendToPlayer(victimPlayerId, NetMessageType.DamagePlayer, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        /// <summary>Broadcast is only safe for single-client sessions. Prefer the player-ID overload.</summary>
        internal void SendDamagePlayer(DamagePlayerMessage msg)
        {
            if (!_net.IsConnected) return;
            if (LanNetworkManager.IsApplyingRemoteState) return;
            // Route to the only connected client when possible; otherwise no-op for multi-peer.
            if (_net.PeerCount == 1)
            {
                foreach (int peerId in _net.EnumeratePeerIds())
                {
                    _net.SendToPlayer(peerId, NetMessageType.DamagePlayer, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
                    return;
                }
            }
            if (_net.PeerCount > 1)
            {
                ModRuntime.Log?.LogWarning("[DamagePlayer] broadcast skipped — use SendDamagePlayer(playerId, msg) for multi-client");
                return;
            }
            _net.Broadcast(NetMessageType.DamagePlayer, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

    }
}
