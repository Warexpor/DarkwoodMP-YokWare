using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using LiteNetLib;
using Steamworks;
using UnityEngine;

namespace DWMPHorde.Networking.Steam
{
    /// <summary>
    /// Steam lobbies + SteamNetworkingSockets P2P for YokWare co-op.
    /// Same application framing as LAN (byte type + body); no LiteNetLib on this path.
    /// Requires the game's existing SteamManager (SteamAPI already Init).
    /// </summary>
    public sealed partial class SteamCoopTransport
    {
        private void OnConnectionStatusChanged(SteamNetConnectionStatusChangedCallback_t cb)
        {
            if (!_active)
                return;
            try
            {
                if (cb.m_info.m_hListenSocket != HSteamListenSocket.Invalid)
                    OnHostSideStatus(cb);
                else if (cb.m_hConn == _serverConn)
                    OnClientSideStatus(cb);
            }
            catch (Exception ex)
            {
                ModLog.Error(LogCat.Network, "Steam SNS status: " + ex.Message);
            }
        }

        private void OnHostSideStatus(SteamNetConnectionStatusChangedCallback_t cb)
        {
            CSteamID steamId = cb.m_info.m_identityRemote.GetSteamID();
            ESteamNetworkingConnectionState state = cb.m_info.m_eState;

            switch (state)
            {
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting:
                    if (LobbyAllowsSteamId(steamId))
                    {
                        AcceptHostConnection(cb.m_hConn);
                    }
                    else
                    {
                        // Member-list can lag after JoinLobby; park the connection and
                        // re-check in Poll() before rejecting. Cap parked handles and close any
                        // superseded parked handle for the same SteamID so handles never leak.
                        if (_pendingHostConnects.TryGetValue(steamId.m_SteamID, out PendingHostConnect prevParked)
                            && prevParked.Conn != cb.m_hConn)
                        {
                            try { SteamNetworkingSockets.CloseConnection(prevParked.Conn, CloseReasonGeneric, "replaced pending", false); }
                            catch (Exception ex) { ModLog.Swallowed(ex); /* tear */ }
                        }
                        else if (!_pendingHostConnects.ContainsKey(steamId.m_SteamID)
                            && _pendingHostConnects.Count >= MaxPendingHostConnects)
                        {
                            try { SteamNetworkingSockets.CloseConnection(cb.m_hConn, CloseReasonRejected, "pending cap", false); }
                            catch (Exception ex) { ModLog.Swallowed(ex); /* tear */ }
                            break;
                        }
                        _pendingHostConnects[steamId.m_SteamID] = new PendingHostConnect
                        {
                            Conn = cb.m_hConn,
                            Since = DateTime.UtcNow
                        };
                        ModLog.Event(LogCat.Network,
                            "Steam SNS pending " + steamId.m_SteamID + " (lobby list grace)");
                    }
                    break;

                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected:
                    SteamNetworkingSockets.SetConnectionPollGroup(cb.m_hConn, _pollGroup);
                    // The same player on a second connection while the first is still held here
                    // (its game restarted, or its side saw the link fail before this one did).
                    // The player behind the old one is gone: dropped now, so the new connection's
                    // first packet is a new player's and gets the host's handshake. Kept, the host
                    // went on treating it as the old player, never answered the handshake, and the
                    // rejoining client waited until it gave up, on every retry.
                    if (_connBySteamId.TryGetValue(steamId.m_SteamID, out HSteamNetConnection held)
                        && held != cb.m_hConn && held != HSteamNetConnection.Invalid)
                    {
                        ModLog.Warn(LogCat.Network,
                            "Steam SNS " + steamId.m_SteamID + " connected again on a new connection — the old one is dropped");
                        UntrackConn(held, steamId.m_SteamID);
                        try { SteamNetworkingSockets.CloseConnection(held, CloseReasonGeneric, "replaced by a new connection", false); }
                        catch (Exception ex) { ModLog.Swallowed(ex); /* tear */ }
                        _owner.OnSteamSessionFailed(steamId, closedByPeer: false);
                    }
                    TrackConn(cb.m_hConn, steamId.m_SteamID);
                    if (_knownLobbyPeers.Count >= MaxKnownLobbyPeers && !_knownLobbyPeers.Contains(steamId.m_SteamID))
                        _knownLobbyPeers.Clear();
                    _knownLobbyPeers.Add(steamId.m_SteamID);
                    ModLog.Event(LogCat.Network,
                        "Steam SNS peer connected " + steamId.m_SteamID + " — awaiting packets");
                    break;

                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer:
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                    ModLog.Warn(LogCat.Network,
                        "Steam SNS peer lost " + steamId.m_SteamID + ": " + cb.m_info.m_szEndDebug);
                    bool wasCurrentConn = UntrackConn(cb.m_hConn, steamId.m_SteamID);
                    // A connection in a closed/problem state still owns its handle until we close it.
                    // UntrackConn runs first, so the owner's CloseSession can no longer find it —
                    // closing here is the only place the handle is released (leaked one per peer loss).
                    try
                    {
                        SteamNetworkingSockets.CloseConnection(
                            cb.m_hConn, CloseReasonGeneric, "peer lost", false);
                    }
                    catch (Exception ex) { ModLog.Swallowed(ex); /* tear */ }
                    if (_pendingHostConnects.TryGetValue(steamId.m_SteamID, out PendingHostConnect parked)
                        && parked.Conn == cb.m_hConn)
                        _pendingHostConnects.Remove(steamId.m_SteamID);
                    // A stale handle closing (the peer already reconnected on a new one, e.g. the old
                    // connection only now timed out) must not tear down the live player.
                    if (wasCurrentConn)
                        _owner.OnSteamSessionFailed(steamId, closedByPeer: cb.m_info.m_eState
                            == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer);
                    else
                        ModLog.Event(LogCat.Network,
                            "Steam SNS stale connection for " + steamId.m_SteamID + " closed — peer is on a newer one");
                    break;
            }
        }

        private void OnClientSideStatus(SteamNetConnectionStatusChangedCallback_t cb)
        {
            ESteamNetworkingConnectionState state = cb.m_info.m_eState;
            if (state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected)
            {
                _clientTransportReady = true;
                _clientConnectStartedUtc = DateTime.MinValue;
                TrackConn(_serverConn, _hostSteamId.m_SteamID);
                ModLog.Event(LogCat.Network, "Steam SNS connected to host — starting handshake");
                _owner.OnSteamLobbyReady(_lobbyId, isHost: false);
                return;
            }

            if (state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer
                || state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally)
            {
                string detail = cb.m_info.m_szEndDebug ?? state.ToString();
                ModLog.Warn(LogCat.Network, "Steam SNS connection lost: " + detail);
                // Pre-handshake: no peer map yet; tear down via lobby-failed (StopNetwork).
                if (!_clientTransportReady)
                    _owner.OnSteamLobbyFailed("SNS connection lost: " + detail);
                else
                    _owner.OnSteamSessionFailed(_hostSteamId);
            }
        }

        private bool LobbyAllowsSteamId(CSteamID steamId)
        {
            if (!steamId.IsValid())
                return false;
            // Host-grant survivors or peers already admitted to this session reconnect before
            // Steam's lobby member list catches up.
            if (MigrationAllows(steamId) || _knownLobbyPeers.Contains(steamId.m_SteamID))
                return true;
            if (!_lobbyId.IsValid())
                return false;
            int n = SteamMatchmaking.GetNumLobbyMembers(_lobbyId);
            for (int i = 0; i < n; i++)
            {
                if (SteamMatchmaking.GetLobbyMemberByIndex(_lobbyId, i) == steamId)
                    return true;
            }
            // Host-only lobby (no members listed yet): the connecting peer is the first
            // joiner whose member-list entry has not replicated; allow through the grace
            // window instead of refusing them out of hand.
            return n == 0;
        }

        private void AcceptHostConnection(HSteamNetConnection conn)
        {
            if (SteamNetworkingSockets.AcceptConnection(conn) != EResult.k_EResultOK)
            {
                SteamNetworkingSockets.CloseConnection(
                    conn, CloseReasonGeneric, "accept failed", false);
            }
        }

        private void ResolvePendingHostConnects()
        {
            var resolved = new List<ulong>();
            foreach (var kvp in _pendingHostConnects)
            {
                if (LobbyAllowsSteamId(new CSteamID(kvp.Key)))
                {
                    AcceptHostConnection(kvp.Value.Conn);
                    ModLog.Event(LogCat.Network, "Steam SNS accepted " + kvp.Key + " (lobby list resolved)");
                    resolved.Add(kvp.Key);
                }
                else if (DateTime.UtcNow - kvp.Value.Since > HostLobbyGrace)
                {
                    SteamNetworkingSockets.CloseConnection(
                        kvp.Value.Conn, CloseReasonRejected, "not in lobby", false);
                    ModLog.Warn(LogCat.Network,
                        "Steam SNS refused " + kvp.Key + " (not in lobby after grace)");
                    resolved.Add(kvp.Key);
                }
            }
            foreach (ulong id in resolved)
                _pendingHostConnects.Remove(id);
        }

        private void TrackConn(HSteamNetConnection conn, ulong steamId)
        {
            if (conn == HSteamNetConnection.Invalid || steamId == 0)
                return;
            _connBySteamId[steamId] = conn;
            _steamIdByConn[conn.m_HSteamNetConnection] = steamId;
        }

    }
}
