using System;
using System.Collections.Generic;
using DWMPHorde;
using DWMPHorde.Audio;
using DWMPHorde.Logging;
using DWMPHorde.Patches;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>
    /// Per-frame Update / LateUpdate send and flush tick (split from main for ownership).
    /// </summary>
    public sealed partial class LanNetworkManager
    {
        private static PlayerStateMessage _playerStateOut; // process-scoped: the state BroadcastHot is writing
        private static readonly Action<NetWriter> WritePlayerStateOut = w => _playerStateOut.Serialize(w); // process-scoped: cached writer
        private static DragSyncMessage _dragOut; // process-scoped: the drag pose BroadcastHot is writing
        private static readonly Action<NetWriter> WriteDragOut = w => _dragOut.Serialize(w); // process-scoped: cached writer
        /// <summary>This drag's stop (quiet tick) went out reliably; the quiet ticks after it go unreliably.</summary>
        private bool _dragQuietReliableSent;

        private void Update()
        {
            Players.LocalGetUpHold.Tick(this);
            // A host is probed with no peers too: a session that lost its last client still runs
            // the host paths, and its frame trouble must show in the log.
            // A solo pilot run (DWMP_PILOT=solo...) is probed offline too: the single-player baseline.
            bool perf = _role == NetworkRole.Host
                || (_role == NetworkRole.Client && IsConnected && _session.Link.HandshakeComplete);
#if PILOT
            perf |= _role == NetworkRole.Offline && Sync.TestPilot.SoloProbe;
#endif
            ClientPerfProbe.SetActive(perf, _role);
            if (perf) ClientPerfProbe.FrameBegin();

            // Message handlers are isolated in ProcessInboundMessage; this catches what is left (a
            // peer connect/disconnect callback). LiteNetLib drops the remaining queued events of the
            // poll when one throws, but the rest of this frame (sends, Steam poll) must still run.
            if (perf) ClientPerfProbe.BeginUpdateSegment("pollEvents");
            try { _net?.PollEvents(); }
            catch (Exception ex)
            {
                if (NetLogThrottle.ShouldLog("pollevents-ex", 5f, out int dropped))
                    ModLog.Error(LogCat.Network,
                        "LiteNetLib PollEvents threw" + NetLogThrottle.SuppressedSuffix(dropped), ex);
            }
            if (perf) ClientPerfProbe.BeginUpdateSegment("steamPoll");
            EnsureSteamCallbacks();
            PollSteamBackend();
            if (perf) ClientPerfProbe.BeginUpdateSegment("pilotMenuNames");
#if PILOT
            Sync.TestPilot.Tick(this);
#endif
            Sync.PauseMenuSync.Tick(this);
            Sync.PlayerNames.Tick(this);
            if (perf) ClientPerfProbe.BeginUpdateSegment("lightProbe");
            StackedLightProbe.Tick(this);
            if (perf) ClientPerfProbe.BeginUpdateSegment("dialogFrameRate");
            Sync.DialogMirror.TickListener();
            BackgroundFrameRate.Tick(this);
            Sync.DialogHandInArbiter.TickClient(this);
            if (perf) ClientPerfProbe.BeginUpdateSegment("voice");
            Audio.VoiceChatService.Tick();
            DWMPHorde.SharedLives.Tick();
            if (perf) ClientPerfProbe.EndUpdateSegment();
            if (perf) ClientPerfProbe.MarkPoll();

            if (perf) ClientPerfProbe.BeginUpdateSegment("walkie");
            Items.WalkieItem.Tick();
            if (perf) ClientPerfProbe.EndUpdateSegment();

            if (perf) ClientPerfProbe.BeginUpdateSegment("flushPending");
            // Apply join bulk/deltas that arrived before Flags existed (menu → load)
            FlagHandlers.TryFlushPendingFlags();
            LocationEnterExitHandlers?.TryFlushPendingForceAnnounce();
            JournalHandlers.TryFlushPendingJournal();
            Sync.MultiplayerMapManager.TryFlushPendingDiscoveries();
            Sync.MultiplayerMapManager.ScanForDiscoveries();
            Sync.MapPinBoard.Tick();
            BulkSyncHandlers?.TryFlushPendingHideoutState();
            ContainerLootHandlers?.TryFlushPendingHideoutUpgrades();
            ContainerPendingHandlers?.TryFlushPendingEntityStates();
            ContainerPendingHandlers?.TryFlushPendingMissingActions();
            TradeHandlers.TryFlushPendingTradeInventories();
            LockHandlers.TryFlushPendingConstructibles();
            StationHandlers.TryFlushPendingSawStates();
            StationHandlers.TryFlushPendingFeederStates();
            StationHandlers.TryFlushPendingLureStates();
            ChainHandlers.TryFlushPendingChainStates();
            ShadowArmorHandlers.TryFlushPending();
            WorldBurnHandlers.TryFlushPending();
            Sync.StationSyncHelpers.FlushLureOutbox(force: false);
            BarricadeHandlers.TryFlushPendingBarricadeEvents();
            Sync.WreckPoseSync.TryFlushReasserts();
            NightHandlers.TryFlushPendingScenario();
            LockHandlers.TryFlushPendingLocks();
            Sync.WorldPhysicsSyncService.TryFlushPendingLights();
            Patches.NightmareLocationMutations.FlushPending(this);
            Patches.NightmareGeneratorExamineSync.TryFlushPendingStrips();
            Sync.TrapNetworkId.FlushPending(
                (p, n) => Sync.WorldPhysicsSyncService.FindTrapByPos(p, n),
                (go, trig, silent) => Sync.WorldPhysicsSyncService.ApplyTrapState(go, trig, silentDisarm: silent));
            Sync.WorldPhysicsSyncService.TickThrownLights();
            PlayerPresenceHandlers.TickClientCorpseSetup();
            if (perf)
            {
                ClientPerfProbe.SetPendingCounts(
                    StationHandlers.PendingLureCount,
                    LockHandlers.PendingLockCount,
                    Sync.WorldPhysicsSyncService.PendingLightCount,
                    Sync.TrapNetworkId.PendingCount,
                    StationHandlers.PendingFeederCount,
                    StationHandlers.PendingSawCount,
                    LockHandlers.PendingConstructibleCount);
            }
            TickHeavyLateJoinBulk();
            TickHostWorldShareWhenReady();
            TickSaveSyncBroadcast();
            Sync.QuestItemHandoff.Tick(this);
            Sync.OxygenTankParty.Tick(this);
            if (perf) ClientPerfProbe.EndUpdateSegment();

            if (perf) ClientPerfProbe.BeginUpdateSegment("peerRoster");
            TickPeerRosterGossip();
            TickHostMigrationRetry();
            TickMigrationSettle();
            TickSoftReconnectRetry();
            TickLinkLossReconnect();
            TickSteamUnauthTimeout();
            if (perf) ClientPerfProbe.EndUpdateSegment();

            if (perf) ClientPerfProbe.BeginUpdateSegment("gameEvents");
            GameEventHandlers.TryFlushPendingGameEvents();
            if (perf) ClientPerfProbe.EndUpdateSegment();

            if (perf) ClientPerfProbe.BeginUpdateSegment("meleeDebounce");
            CombatFxImpactHandlers?.TickMeleeHitDebounceCleanup();
            if (perf) ClientPerfProbe.EndUpdateSegment();

            if (!IsConnected || !_session.Link.HandshakeComplete
                || (_role == NetworkRole.Client && Sync.ChapterSessionResume.AwaitingAuthoritativeChapter > 0))
            {
                if (!IsConnected)
                    Players.PlayerCorpses.ClearAll();
                if (perf) ClientPerfProbe.MarkUpdateRest();
                return;
            }

            // Flush flag updates deferred by the cooldown.
            if (_role == NetworkRole.Host || _role == NetworkRole.Client)
            {
                if (perf) ClientPerfProbe.BeginUpdateSegment("flagSync");
                Patches.FlagSyncBoolPatch.TickFlush();
                Patches.FlagSyncIntPatch.TickFlush();
                if (perf) ClientPerfProbe.EndUpdateSegment();
            }

            _sendTimer += Time.deltaTime;

            // Bodies of players down until morning or the dream's end (own throttle; before the
            // dead-in-a-dream send gate below, which returns early).
            Players.PlayerCorpses.Tick(this);

            // Pause entity and physics traffic while the local client is loading a share, or while
            // the host broadcasts a world share to every peer. Single-peer late-join shares keep
            // the world streaming to already-playing peers (the joiner is muted via LoadingWorld).
            bool shareBusy = _worldSaveShare != null && _worldSaveShare.IsWorldStreamPaused;

            // Host: broadcast entity states to clients
            if (_role == NetworkRole.Host && !shareBusy)
            {
                if (perf) ClientPerfProbe.BeginUpdateSegment("entityBroadcast");
                EntityStateBroadcastService.Tick();
                Patches.HostLocationLeaveKeepRemotePatch.TickHost();
                Patches.LockBehindPartyGate.TickHost();
                if (perf) ClientPerfProbe.EndUpdateSegment();

                _proxyMaintenanceTimer += Time.deltaTime;
                if (_proxyMaintenanceTimer >= 0.5f)
                {
                    _proxyMaintenanceTimer = 0f;
                    if (perf) ClientPerfProbe.BeginUpdateSegment("proxyMaintenance");
                    WorldProxyLifecycleHandlers.ProxyMaintenanceTick();
                    if (perf) ClientPerfProbe.EndUpdateSegment();
                }

                if (perf) ClientPerfProbe.BeginUpdateSegment("timeShadow");
                _timeSyncTimer += Time.deltaTime;
                if (_timeSyncTimer >= TimeSyncInterval)
                {
                    _timeSyncTimer = 0f;
                    WorldWeatherTimeHandlers.SendTimeSyncTo(-1);
                }

                _shadowBroadcastTimer += Time.deltaTime;
                if (_shadowBroadcastTimer >= ShadowBroadcastInterval)
                {
                    _shadowBroadcastTimer = 0f;
                    WorldSendHandlers.BroadcastShadowStates();
                }
                if (perf) ClientPerfProbe.EndUpdateSegment();
            }

            // Both host and client send their local physics state:
            // - Host broadcasts to all clients (authoritative)
            // - Client sends to host so it can merge + forward
            // Skip while local player is in a dream -- dream objects don't exist
            // in the shared world and would cause phantom spawns on the other side.
            if (perf) ClientPerfProbe.BeginUpdateSegment("physTimer");
            _physicsSendTimer += Time.deltaTime;
            // Physics runs while awake; dream free bodies are also allowed.
            Player dragPlayer = Player.Instance;
            float physInterval = (dragPlayer != null && dragPlayer.dragging && dragPlayer.itemBeingDragged != null)
                ? DragPhysicsSendInterval
                : PhysicsSendInterval;
            bool physTick = _physicsSendTimer >= physInterval && !shareBusy;
            if (physTick)
                _physicsSendTimer = 0f;
            if (perf) ClientPerfProbe.EndUpdateSegment();

            if (physTick)
            {
                bool clientNotReady = _role == NetworkRole.Client
                    && (GameScreen.AtTitle || Core.loadingGame || !Core.coreStarted);
                if (!clientNotReady)
                {
                    if (perf) ClientPerfProbe.MarkUpdateRest();
                    bool built = Sync.WorldPhysicsSyncService.TryBuildWorldSnapshot(out var snap);
                    if (perf) ClientPerfProbe.MarkPhysBuild();
                    if (built)
                        SendPhysicsStateStream(snap, skipLoadingPeers: _role == NetworkRole.Host);
                }
                else if (perf)
                {
                    ClientPerfProbe.MarkUpdateRest();
                }
            }
            else if (perf)
            {
                ClientPerfProbe.MarkUpdateRest();
            }

            // Host still needs light PlayerState for proxies, but not mid-share
            if (shareBusy && _role == NetworkRole.Host)
                return;

            if (_sendTimer < SendInterval)
                return;

            Player local = Player.Instance;
            if (local == null)
                return;

            // Client join: do not emit PlayerState during title / LoadScene / before core
            // is ready. The host waits for the first in-world packet before
            // sending heavy bulk.
            if (_role == NetworkRole.Client
                && (GameScreen.AtTitle || Core.loadingGame || !Core.coreStarted))
                return;

            // Don't send position updates while dead in a dream (freezes proxy at death position)
            if (Sync.FinalDreamsceneManager.IsLocalDead)
                return;

            // Keep 30 Hz on average: the remainder carries over (reset to zero, a send landed on
            // the first frame past 33 ms after the last one: 25 a second at 75 or 100 fps, unevenly
            // spaced). After a hitch at most half a step carries, so a stall does not burst.
            _sendTimer -= SendInterval;
            if (_sendTimer > SendInterval * 0.5f)
                _sendTimer = SendInterval * 0.5f;
            Vector3 pos = local.transform.position;

            // When spectating, report original (saved) position to network so the remote
            // doesn't see the host's proxy teleport into the client and cause body-pushing
            var netPosOverride = Spectator.SpectatorModeController.Instance?.NetworkPositionOverride;
            if (netPosOverride.HasValue)
                pos = netPosOverride.Value;

            // Over the time that really passed since the last send (the beat varies with frames).
            float sentNow = Time.unscaledTime;
            float sinceSent = sentNow - _lastSentAt;
            if (sinceSent <= 0f || sinceSent > SendInterval * 4f)
                sinceSent = SendInterval;
            _lastSentAt = sentNow;
            Vector3 vel = (pos - _lastSentPosition) / sinceSent;
            _lastSentPosition = pos;

            // Host + clients: periodically sync wards / poison / bleed / skill flags to peers.
            // Include host effect flags so clients can present shadow and forest
            // spirit wards.
            if (perf) ClientPerfProbe.BeginUpdateSegment("nightVillage");
            Sync.NightVillage.Tick(this);
            if (perf) ClientPerfProbe.BeginUpdateSegment("peerItems");
            Sync.PeerItemPresence.Tick(this);
            if (perf) ClientPerfProbe.BeginUpdateSegment("oxygenQuest");
            Sync.QuestItemHandoff.TickClient(this);
            Sync.DreamRetry.Tick(this);
            Sync.MenuShield.Tick(this);
            if (perf) ClientPerfProbe.BeginUpdateSegment("desyncCheck");
            Sync.DesyncCheck.Tick(this);
            if (perf) ClientPerfProbe.BeginUpdateSegment("prologueWolf");
            Sync.PersonalPrologue.TickClient(this);
            Patches.WolfVisitorGhostSweep.TickClient(this);
            if (perf) ClientPerfProbe.BeginUpdateSegment("hostTicks");
            if (_role == NetworkRole.Host)
            {
                Patches.TraderRestockDefer.Tick();
                Sync.PeerNotices.HostTick(this);
                Patches.CombatMusicSync.Tick(this);
                EpilogueNetHandlers.EpilogueCredits.Tick(this);
                Sync.TrapLedger.Tick();
                WorldFxHandlers?.TickHeldClaims();
            }
            else
                WorldFxHandlers?.TickEarlySounds();

            if (perf) ClientPerfProbe.BeginUpdateSegment("effects");
            _effectSyncTimer += Time.deltaTime;
            bool effectKeepalive = _effectSyncTimer >= 2f;
            if (effectKeepalive)
                _effectSyncTimer = 0f;
            WorldProxyEffectHandlers.SendPlayerEffects(effectKeepalive);
            if (perf) ClientPerfProbe.BeginUpdateSegment("playerState");

            // Both sides: send own position to the other side at ~30 Hz
            string torsoClip = PlayerAnimationSnapshot.ReadTorsoClip(local);
            string legsClip = PlayerAnimationSnapshot.ReadLegsClip(local);
            // Dead local body (night OR day spectate): vanilla still plays get-up clips.
            // Force Death1 so peers never revive our proxy mid-spectate (day death used to
            // send Idle → premature proxy.alive and AI re-aggro on a corpse).
            // The frame belongs to the clip really playing: a get-up clip's frames sent under the
            // forced Death1 made watchers see the death clip run again during the respawn.
            short currentFrame = PlayerAnimationSnapshot.ReadCurrentFrame(local);
            if (DeathStateTracker.LocalNightDeath || (local != null && !local.alive))
            {
                if (!Players.SecondPlayerAnimController.IsDeathClip(torsoClip))
                    currentFrame = -1;
                torsoClip = "Death1";
                legsClip = "Death1";
            }

            var msg = new PlayerStateMessage
            {
                PlayerId = _localPlayerId,
                Sequence = ++_nextPlayerStateSequence,
                PosX = pos.x,
                PosY = pos.y,
                PosZ = pos.z,
                VelX = vel.x,
                VelZ = vel.z,
                LocomotionState = (byte)PlayerAnimationSnapshot.ReadLocomotion(local),
                FlipX = false, // The game uses rotation for this pose.
                Running = local.running && !DeathStateTracker.LocalNightDeath && local.alive,
                LegFacingY = PlayerAnimationSnapshot.ReadLegFacingY(local),
                ReverseLegs = PlayerAnimationSnapshot.ReadReverseLegs(local),
                TorsoFacingY = PlayerAnimationSnapshot.ReadTorsoFacingY(local),
                TorsoClip = torsoClip,
                LegsClip = legsClip,
                CurrentFrame = currentFrame,
                InBearTrap = local.inBearTrap,
                HasLightProtection = local.isInLight,
                HasNightShadows = local.skills != null && local.skills.NightShadows,
                AfterNightActive = Singleton<Controller>.Instance != null && Singleton<Controller>.Instance.isAfterNight,
                InOpenWorld = Patches.HostSharedClockPatch.LocalInOpenWorld(),
                ClockHeld = Patches.HostSharedClockPatch.LocalPersonalHold(),
                SeesVillager = Sync.NightVillage.LocalSeesVillager,
                Aiming = local.aiming,
                WalkieState = Audio.VoiceChatService.LocalWalkieState,
                ShadowArmorHealth = local.shadowArmor != null && local.shadowArmor.health > 0f ? local.shadowArmor.health : 0f,
                NightmareFlags = PackNightmarePlayerFlags(local),
                TrapNetId = local.inBearTrap ? Sync.LocalBearTrap.CurrentId(hostMint: _role == NetworkRole.Host) : 0
            };

            PackContinuousLights(ref msg, local);

            // Continue sending PlayerState to loading peers so their proxies
            // can be created before the rest of the join traffic.
            // while host muted PlayerState under skipLoadingPeers during world share / phase-3 mute.
            // A kept writer over a field: a lambda over msg made Update allocate on every frame.
            _playerStateOut = msg;
            BroadcastHot(NetMessageType.PlayerState, WritePlayerStateOut, skipLoadingPeers: false);
            _playerStateOut = default;
            Players.LocalGetUpHold.NoteStateSent(torsoClip);

            // Detect OutsideLocation (basement/bunker) transitions
            if (Singleton<OutsideLocations>.Instance != null)
            {
                bool inOutsideLoc = Singleton<OutsideLocations>.Instance.playerInOutsideLocation;
                string locName = Singleton<OutsideLocations>.Instance.currentLocationName ?? "";

                // While inside, send LocationEnter every ~3s so the
                // receiver can retry after an async location spawn completes.
                // Dreams: send once on enter or rename instead of every tick.
                _locationSyncCounter++;
                bool dreamLocActive = Sync.DreamSyncManager.IsLocalInPartyDream;
                bool locChanged = !_previousInOutsideLocation || locName != _previousLocationName;
                bool heartbeatRetry = !dreamLocActive && _locationSyncCounter >= 180;
                if (inOutsideLoc && (locChanged || heartbeatRetry))
                {
                    _locationSyncCounter = 0;
                    // Personal pads (the host's prologue, a solo dream) are not sent; no "sent" line every second.
                    bool held = Sync.PersonalPads.BlocksSend(NetMessageType.LocationEnter, _role);
                    if (!held && !string.IsNullOrEmpty(locName))
                    {
                        // Use the live dream pad name during the session, not the
                        // vanilla completed-location name.
                        string txName = dreamLocActive
                            ? Sync.DreamSyncManager.CanonicalDreamLocationName(locName)
                            : locName;
                        BroadcastHot(NetMessageType.LocationEnter,
                            w => new LocationEnterMessage
                            {
                                LocationName = txName,
                                PlayerId = _localPlayerId
                            }.Serialize(w),
                            DeliveryMethod.ReliableOrdered);
                        // Heartbeats are routine: only the change gets a line, or the
                        // log + redact cost repeats for every pad visit.
                        if (locChanged)
                            ModRuntime.LegacyInfo($"[LocationSync] sent LocationEnter: {txName} pid={_localPlayerId}");
                    }
                }

                // Exited the location (left the sub-location area)
                if (!inOutsideLoc && _previousInOutsideLocation)
                {
                    // Dream transport (dreamPrepared branch) never sets playerInOutsideLocation=true,
                    // so settle hooks set previous=true while live flag stays false → false Exit.
                    // While dreaming / EnteringDream, stay "inside" the dream pad.
                    bool stayInDreamPad = Sync.DreamSyncManager.IsLocalInPartyDream
                        || (Dreams.Instance != null && (Dreams.Instance.dreaming || Dreams.Instance.dreamPrepared))
                        || Core.EnteringDream;
                    // Soft-reconnect / mid OutsideLocations load: playerInOutsideLocation briefly
                    // false while ol.loading — do not fan LocationExit (membership gap / thrash).
                    // Do NOT key off pending ForceAnnounce alone: a real return-to-world must
                    // still emit Exit (OnLocalReturnedToWorld clears the sticky queue).
                    var olInst = Singleton<OutsideLocations>.Instance;
                    bool stayForLoading = Core.loadingGame
                        || (olInst != null && olInst.loading);
                    if (stayInDreamPad || stayForLoading)
                    {
                        inOutsideLoc = true;
                        if (string.IsNullOrEmpty(locName) && !string.IsNullOrEmpty(_previousLocationName))
                            locName = _previousLocationName;
                    }
                    else
                    {
                        Vector3 exitPos = local.transform.position;
                        BroadcastHot(NetMessageType.LocationExit,
                            w => new LocationExitMessage
                            {
                                PosX = exitPos.x,
                                PosY = exitPos.y,
                                PosZ = exitPos.z,
                                PlayerId = _localPlayerId
                            }.Serialize(w),
                            DeliveryMethod.ReliableOrdered);
                        ModRuntime.LegacyInfo($"[LocationSync] sent LocationExit pid={_localPlayerId} pos={exitPos}");
                    }
                }

                _previousInOutsideLocation = inOutsideLoc;
                _previousLocationName = locName;
            }

            // Host: also track own position locally for AI checks
            if (_role == NetworkRole.Host)
                PlayerPositionManager.ReportHostPosition(pos);

            // Shared drag: the local player holds a body another player drags. That player's
            // machine runs it; this one sends its walk input there instead of poses.
            if (local.dragging && local.itemBeingDragged != null
                && Sync.SharedDrag.TickFollowerSend(this, local))
            {
            }
            // Both sides: if dragging an object, sync its position at ~30 Hz
            else if (local.dragging && local.itemBeingDragged != null)
            {
                Item dragged = local.itemBeingDragged;
                if (!ReferenceEquals(dragged, _lastDraggedItem))
                    _dragQuietReliableSent = false; // another object: its stop is told again
                _lastDraggedItem = dragged;
                _lastDraggedItemName = dragged.gameObject.name;
                // Claim this object so other players can't grab it simultaneously
                PlayerInteractHandlers.DragClaims[_lastDraggedItemName] = _localPlayerId;
                // Keep scrape authority so host PhysicsState / DragSync echo cannot arm MOS.
                DWMPHorde.Audio.ItemMovingSoundHelper.NoteLocalPushAuthority(_lastDraggedItemName);

                // Scrape intent follows player movement, using the same gate as
                // body push rather than object position delta.
                // hinge jitter kept scrape armed for observers after the host stopped walking.
                float hSpeed = 0f;
                if (local.Rigidbody != null)
                {
                    Vector3 v = local.Rigidbody.velocity;
                    hSpeed = new Vector3(v.x, 0f, v.z).magnitude;
                }
                bool playerMoving = hSpeed >= DragScrapeStopSpeed;
                if (playerMoving)
                {
                    _dragScrapeQuietSince = -1f;
                    _dragScrapeActive = true;
                }
                else
                {
                    if (_dragScrapeQuietSince < 0f)
                        _dragScrapeQuietSince = Time.unscaledTime;
                    if (Time.unscaledTime - _dragScrapeQuietSince >= DragScrapeStopGrace)
                        _dragScrapeActive = false;
                }

                // The pose observers play back (RemoteDragTimeline), stamped with the moment
                // it shows. The rotation goes as Euler angles of the one quaternion; receivers
                // rebuild that quaternion and slerp it, never the angles.
                Transform dragT = dragged.transform;
                Vector3 dragPos = dragT.position;
                Vector3 dragEuler = dragT.rotation.eulerAngles;
                var dragMsg = new DragSyncMessage
                {
                    PosX = dragPos.x,
                    PosY = dragPos.y,
                    PosZ = dragPos.z,
                    RotX = dragEuler.x,
                    RotY = dragEuler.y,
                    RotZ = dragEuler.z,
                    IsDragging = true,
                    ObjectName = _lastDraggedItemName,
                    ItemType = dragged.invItem != null ? dragged.invItem.type : "",
                    ClaimedByPlayerId = _localPlayerId,
                    ScrapeActive = _dragScrapeActive,
                    SendTime = RemoteDragTimeline.StampFor(dragged.GetComponent<Rigidbody>()),
                    HasPose = true
                };
                Sync.SharedDrag.FillLeaderFields(ref dragMsg, dragged);
                // The scrape's stop must arrive (a lost one left observers on the last NoteMoving
                // loop until the release): the first quiet tick goes reliably. The quiet ticks
                // after it repeat the same pose and stop, so they go unreliably like the moving
                // ones (sent reliably 30 a second, they queued every reliable event behind them).
                DeliveryMethod dragDelivery = DeliveryMethod.Unreliable;
                if (_dragScrapeActive)
                    _dragQuietReliableSent = false;
                else if (!_dragQuietReliableSent)
                {
                    dragDelivery = DeliveryMethod.ReliableOrdered;
                    _dragQuietReliableSent = true;
                }
                _dragOut = dragMsg;
                BroadcastHot(NetMessageType.DragSync, WriteDragOut, dragDelivery);
                _dragOut = default;
                _wasDragging = true;
            }
            else if (_wasDragging)
            {
                // Backup if stopDragging never ran (edge cases). Prefer NotifyLocalDragEnded.
                NotifyLocalDragEnded(_lastDraggedItemName);
            }
            if (perf) ClientPerfProbe.EndUpdateSegment();
        }

        private static byte _nightmareFlagsCache; // process-scoped: recomputed at most twice a second
        private static float _nightmareFlagsAt = -999f; // process-scoped: with _nightmareFlagsCache
        private static int _beatBothCache; // process-scoped: PlayerPrefs read at most every few seconds
        private static float _beatBothAt = -999f; // process-scoped: with _beatBothCache
        private static byte PackNightmarePlayerFlags(Player local)
        {
            if (!InstalledGame.IsNightmare || local == null)
                return 0;
            float now = Time.unscaledTime;
            if (now - _nightmareFlagsAt < 0.5f)
                return _nightmareFlagsCache;
            _nightmareFlagsAt = now;
            byte flags = 0;
            if (local.Hotbar != null)
            {
                InvItemClass sweater = local.Hotbar.getItem("sweater", 0.01f);
                if (!InvItemClass.isNull(sweater) && sweater.durability > 0f
                    && sweater.upgrades?.Exists(u => u != null && u.name == "itemUpgrade_shovel_doubleEdge") == true)
                    flags |= PlayerStateMessage.NightmareFlagBlastSweater;
            }
            InvItemClass cur = local.currentItem;
            if (!InvItemClass.isNull(cur) && cur.upgrades != null)
            {
                if (cur.type == "weapon_flamethrower_homeMade"
                    && cur.upgrades.Exists(u => u != null && u.name == "itemUpgrade_betterMaterials"))
                    flags |= PlayerStateMessage.NightmareFlagFlameBetterMaterials;
                if (cur.type == "shovel"
                    && cur.upgrades.Exists(u => u != null && u.name == "itemUpgrade_shovel_doubleEdge"))
                    flags |= PlayerStateMessage.NightmareFlagDoubleEdgeShovel;
                if (Patches.ClientFireWeaponSoundPatch.HasNightmareSilencer(cur))
                    flags |= PlayerStateMessage.NightmareFlagSilencedFirearm;
            }
            if (now - _beatBothAt >= 5f)
            {
                _beatBothAt = now;
                try { _beatBothCache = PlayerPrefs.GetInt("BeatBoth"); }
                catch (Exception ex) { ModLog.Swallowed(ex); _beatBothCache = 0; }
            }
            if (_beatBothCache == 1)
                flags |= PlayerStateMessage.NightmareFlagBeatBoth;
            if (local.healthUpgrades > 0)
                flags |= PlayerStateMessage.NightmareFlagHealthUpgrade;
            if (local.staminaUpgrades > 0)
                flags |= PlayerStateMessage.NightmareFlagStaminaUpgrade;
            if (local.Inventory?.hasFreeSlots() == true)
                flags |= PlayerStateMessage.NightmareFlagFreeBagSlot;
            _nightmareFlagsCache = flags;
            return flags;
        }
    }
}
