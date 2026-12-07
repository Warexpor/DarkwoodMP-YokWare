using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DWMPHorde.Logging;
using DWMPHorde.Networking.Steam;
using LiteNetLib;
using Steamworks;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>
    /// Steam SNS backend, separate from LiteNetLib LAN. Both transports use the same Horde messages.
    /// Host migration uses SteamID roster + ConnectP2P (same elect/promote as LAN).
    /// </summary>
    public sealed partial class LanNetworkManager
    {
        /// <summary>
        /// Steam-only call chain: every caller lives inside SteamCoopTransport, which never loads
        /// on installs without the Steamworks library. Keep it that way — no LAN-side caller.
        /// </summary>
        internal void OnSteamPacket(CSteamID remote, byte typeByte, byte[] body, bool reliable)
        {
            if (_backend != ConnectionBackend.Steam || body == null)
                return;

            var table = _steamPeers as SteamPeerTable;
            // Host: first packet from unknown steam user → register peer (like OnPeerConnected).
            if (_role == NetworkRole.Host && (table == null || !table.IsKnown(remote.m_SteamID)))
            {
                if (!TryHostAcceptSteamPeer(remote))
                    return;
            }

            if (table == null || !table.TryGetPlayerId(remote.m_SteamID, out int playerId))
            {
                // Client: first packet from the host may arrive before the map; bind the host.
                var steam = _steam as SteamCoopTransport;
                if (_role == NetworkRole.Client && steam != null && steam.HostSteamId.IsValid() && remote == steam.HostSteamId)
                {
                    table?.Set(1, remote);
                    playerId = 1;
                }
                else
                {
                    return;
                }
            }

            DispatchSteamPayload(remote, playerId, (NetMessageType)typeByte, body,
                reliable ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Unreliable);
        }

        private bool TryHostAcceptSteamPeer(CSteamID remote)
        {
            int maxPlayers = Config.ModConfig.MaxPlayers?.Value ?? 8;
            if (maxPlayers < 2) maxPlayers = 8;
            // Host counts as 1.
            var table = _steamPeers as SteamPeerTable;
            var steam = _steam as SteamCoopTransport;
            if (table == null || steam == null)
                return false;
            if (table.Count + 1 >= maxPlayers)
            {
                ModLog.Warn(LogCat.Network, "Steam reject " + remote.m_SteamID + " — full");
                steam.CloseSession(remote);
                return false;
            }

            bool allowDreamJoin = Config.ModConfig.AllowJoinDuringDream != null
                && Config.ModConfig.AllowJoinDuringDream.Value;
            // A migration survivor is not a new player: it is still on the dream pad.
            bool survivor = IsMigrationSurvivorAddress(remote.m_SteamID.ToString());
            if (!survivor && !Sync.DreamSession.IsEnding
                && (Sync.DreamSyncManager.IsDreamEntryWindow
                    || (!allowDreamJoin
                        && (Sync.DreamSession.ShouldRejectNewConnections || Sync.DreamSyncManager.IsDreamActive))))
            {
                ModLog.Warn(LogCat.Network, "Steam reject " + remote.m_SteamID + " — dream join blocked");
                steam.CloseSession(remote);
                return false;
            }

            steam.AcceptSession(remote);
            int playerId = _nextPlayerId++;
            table.Set(playerId, remote);

            if (_session.Link.Handshaked.Count == 0)
                _session.Link.HandshakeComplete = false;
            StatusText = $"Steam player {playerId} connected";
            ModLog.Event(LogCat.Network,
                $"Steam player {playerId} connected sid={remote.m_SteamID} (peers={table.Count})");

            if (HostRequiresPassword())
                table.MarkUnauthenticated(playerId, UnityEngine.Time.unscaledTime);

            SendHostHandshake(playerId);
            return true;
        }

        private void SendHostHandshake(int playerId)
        {
            SendToPlayer(playerId, NetMessageType.Handshake, w =>
            {
                new HandshakeMessage
                {
                    ProtocolVersion = PluginInfo.ProtocolVersion,
                    PlayerId = (short)playerId,
                    HostPlayerId = (short)_localPlayerId,
                    Edition = InstalledGame.Edition,
                }.Serialize(w);
            }, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>Send the world identity once the host has accepted the peer's handshake.</summary>
        private void CompleteHostPeerJoin(int playerId)
        {
            WorldSessionMessage session = _worldSync.BuildHostSession();
            SendToPlayer(playerId, NetMessageType.WorldSession, w => session.Serialize(w),
                DeliveryMethod.ReliableOrdered);

            if (HostHasShareableWorld())
            {
                ModLog.Event(LogCat.Session,
                    "Peer " + playerId + " connected while host fully in-world — "
                    + "deferring gameplay bulk until after handshake / world share");
            }
            else
            {
                // Title / mid-load joiners: do NOT dump sticky bulk yet — wait for
                // HostWorldReady + handshake AlreadyInWorld / share pipeline.
                ModLog.Event(LogCat.Session,
                    "Peer " + playerId + " connected while host not fully in-world — "
                    + "holding late-join bulk until host ready or phase-3 reconnect");
            }

            Connected?.Invoke();
        }

        /// <summary>Shared client post-connect (outbound Handshake) for LAN and Steam.</summary>
        private void CompleteClientPeerJoin()
        {
            _session.Link.HandshakeComplete = false;
            _session.Link.Handshaked.Clear();

            bool alreadyInWorld = ClientReportsAlreadyInWorld() || _migrationInProgress;
            short preferredId = _localPlayerId > 0 ? (short)_localPlayerId : (short)0;
            string lanKey = ClientStateBackup.GetOrCreateLanClientKey() ?? string.Empty;
            // Join pipeline: the offline load (or vanilla menu code during it) can move
            // Core.currentProfile off the committed slot. Pin it back now so the handshake
            // reports the downloaded world's campaign instead of a stale slot's.
            if (alreadyInWorld && !Sync.ChapterSessionResume.WasHost
                && Sync.ChapterSessionResume.JoinSlotId > 0)
            {
                try
                {
                    int want = Sync.ChapterSessionResume.JoinSlotId;
                    if (Core.currentProfile == null || Core.currentProfile.id != want)
                    {
                        GameProfile pinned = null;
                        if (Core.profiles != null)
                        {
                            for (int i = 0; i < Core.profiles.Count; i++)
                            {
                                if (Core.profiles[i] != null && Core.profiles[i].id == want)
                                {
                                    pinned = Core.profiles[i];
                                    break;
                                }
                            }
                        }
                        if (pinned != null)
                        {
                            int was = Core.currentProfile != null ? Core.currentProfile.id : 0;
                            Core.currentProfile = pinned;
                            try
                            {
                                var sm = Singleton<SaveManager>.Instance;
                                if (sm != null)
                                    sm.updateFilePaths();
                            }
                            catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
                            ModLog.Event(LogCat.Session,
                                "Handshake slot pin: loading moved current profile from prof" + was + " — pinned back to prof" + want);
                        }
                        else
                        {
                            ModLog.Warn(LogCat.Session,
                                "Handshake slot pin: committed prof" + want + " not in profile list");
                        }
                    }
                }
                catch (Exception ex) { ModLog.Warn(LogCat.Session, "Handshake slot pin failed: " + ex.Message); }
                finally { Sync.ChapterSessionResume.ClearJoinSlot(); }
            }
            // Identity of the world we actually have loaded; the host verifies AlreadyInWorld against it.
            GetLocalWorldIdentity(mint: false, out string worldCampaignId, out int worldChapterId);
            Broadcast(NetMessageType.Handshake, w =>
            {
                new HandshakeMessage
                {
                    ProtocolVersion = PluginInfo.ProtocolVersion,
                    PlayerId = preferredId,
                    AlreadyInWorld = alreadyInWorld,
                    StableClientKey = lanKey,
                    CampaignId = worldCampaignId,
                    ChapterId = worldChapterId,
                    ConnectionKey = IsSteamSession ? ActiveConnectionKey() : string.Empty,
                    WorldGeneratedLocally = alreadyInWorld && (Patches.ClientChapterWorld.GeneratedLocally
                        || Sync.ChapterSessionResume.AwaitingAuthoritativeChapter > 0),
                    Edition = InstalledGame.Edition,
                }.Serialize(w);
            }, DeliveryMethod.ReliableOrdered);

            if (alreadyInWorld)
                ModLog.Event(LogCat.Session,
                    "Join pipeline phase 3: co-op reconnect (AlreadyInWorld) — host should skip share");

            if (Sync.ChapterSessionResume.AwaitingAuthoritativeChapter == 0)
            {
                SyncCurrentLightState();
                SyncCurrentAnimLibrary();
            }
            Connected?.Invoke();
        }

        private void DispatchSteamPayload(CSteamID remote, int playerId, NetMessageType type, byte[] body,
            DeliveryMethod deliveryMethod)
        {
            // Steam has no connection-request key like LiteNetLib: until a peer's Handshake proved the
            // host password, nothing it sends is processed (it could otherwise drive host handlers).
            var table = _steamPeers as SteamPeerTable;
            if (_role == NetworkRole.Host && HostRequiresPassword()
                && type != NetMessageType.Handshake && (table == null || !table.IsPasswordOk(remote.m_SteamID)))
            {
                if (NetLogThrottle.ShouldLog("steam-unauth:" + remote.m_SteamID, 10f, out int dropped))
                    ModLog.Warn(LogCat.Network,
                        "Dropping " + type + " from unauthenticated Steam peer p" + playerId
                        + " (password not yet verified)" + NetLogThrottle.SuppressedSuffix(dropped));
                return;
            }

            _currentReceivePeer = null;
            _currentReceiveSteamId = remote.m_SteamID;
            _currentReceivePlayerId = playerId;
            if (IsConnected)
                ClientPerfProbe.NotePacketRx(type);
            try
            {
                ProcessInboundMessage(type, body, 0, body.Length, deliveryMethod);
            }
            finally
            {
                _currentReceiveSteamId = 0;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void HandleSteamPeerDisconnected(int playerId, string reason, bool lost)
        {
            // Reuse LAN disconnect cleanup by synthesizing the host branch.
            ModLog.Event(LogCat.Network, $"Steam player {playerId} disconnected: " + reason);

            // Same N-peer claim release as LAN OnPeerDisconnected.
            if (playerId > 0)
                PlayerInteractHandlers?.ReleaseDragClaimsForDisconnectedPlayer(
                    playerId, broadcastStop: _role == NetworkRole.Host);

            if (_role == NetworkRole.Host)
            {
                if (playerId > 0)
                {
                    // Remove Steam slot first so roster build excludes the leaver.
                    RemovePeerSlot(playerId);
                    OnHostPeerDisconnectedGameplay(playerId, removeLanSlot: false, reasonTag: "steam peer disconnect", lost: lost);
                    int remaining = (_steamPeers as SteamPeerTable)?.Count ?? 0;
                    StatusText = $"Steam player {playerId} left ({remaining} remaining)";
                }
            }
            else
            {
                if (_suppressHostMigration)
                    return;
                // Lost (not closed by the host): dial the same host again first.
                if (lost && TryBeginLinkLossReconnect(reason, null))
                    return;
                // Client lost host SNS; use the same grant path as a LAN peer drop.
                TryBeginHostMigration("steam host SNS lost");
            }
        }

        private void PollSteamBackend()
        {
            if (_backend != ConnectionBackend.Steam)
                return;
            PollSteamBackendInner();
        }

        [MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void PollSteamBackendInner()
        {
            NightmareSteamRuntime.PumpCallbacks();
            var steam = _steam as SteamCoopTransport;
            if (steam == null || !steam.IsActive)
                return;
            steam.Poll();
        }

        private void ShutdownSteamBackend(bool leaveLobby = true)
        {
            if (_steam != null)
                ShutdownSteamTransportInner(leaveLobby);
            // Always wipe Steam routing so a later LAN session cannot leak Steam ids.
            // Host-grant reconnect rebuilds the map after ConnectP2PDirect / promote.
            if (_steamPeers != null)
                _steamPeers.Clear();
            _currentReceiveSteamId = 0;
            if (_backend == ConnectionBackend.Steam)
                _backend = ConnectionBackend.None;
        }

        [MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void ShutdownSteamTransportInner(bool leaveLobby)
        {
            var steam = _steam as SteamCoopTransport;
            if (steam != null)
                steam.Shutdown(leaveLobby);
        }

        private void DisconnectCurrentReceivePeer()
        {
            if (_currentReceivePeer != null)
            {
                _currentReceivePeer.Disconnect();
                return;
            }
            if (_currentReceiveSteamId == 0)
                return;
            DisconnectSteamReceivePeerInner(_currentReceiveSteamId);
        }

        [MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void DisconnectSteamReceivePeerInner(ulong steamId)
        {
            var steam = _steam as SteamCoopTransport;
            var table = _steamPeers as SteamPeerTable;
            if (steam == null || table == null)
                return;
            steam.CloseSession(new CSteamID(steamId));
            if (table.TryGetPlayerId(steamId, out int pid))
                HandleSteamPeerDisconnected(pid, "protocol mismatch", lost: false);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private int TryRebindPreferredSteamPlayerId(int provisionalId, int preferredId, ulong steamId,
            bool reservedForResume)
        {
            if (preferredId <= 0 || preferredId == provisionalId || steamId == 0)
                return provisionalId;
            if (preferredId == _localPlayerId)
                return provisionalId;
            var table = _steamPeers as SteamPeerTable;
            if (table == null || table.Contains(preferredId))
                return provisionalId;
            if (!reservedForResume
                && !TryConsumeMigrationReservation(preferredId, steamId.ToString()))
                return provisionalId;

            if (!table.Rebind(provisionalId, preferredId))
                return provisionalId;
            RebindPlayerIdState(provisionalId, preferredId);

            ModLog.Event(LogCat.Network,
                "Steam rebind peer id " + provisionalId + " → preferred " + preferredId);
            return preferredId;
        }
    }
}
