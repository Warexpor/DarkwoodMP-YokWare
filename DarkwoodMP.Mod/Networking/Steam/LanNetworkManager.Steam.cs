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
    ///
    /// Steam-less installs (Epic) never load the Steamworks assembly: every Steamworks type in
    /// this file lives in a NoInlining inner method or a Steam-only call chain, while the outer
    /// entry points run on plain numbers and bail out when the backend is unavailable.
    /// </summary>
    public sealed partial class LanNetworkManager
    {
        private object _steam; // SteamCoopTransport, created only when the Steamworks assembly loads
        private ConnectionBackend _backend = ConnectionBackend.None;
        /// <summary>Steam SNS peers by player id (created in Awake, Steam installs only).</summary>
        private IPeerTable _steamPeers;

        private bool HostRequiresPassword()
        {
            string key = ActiveConnectionKey();
            return !string.IsNullOrEmpty(key) && !string.Equals(key, PluginInfo.Name, StringComparison.Ordinal);
        }

        /// <summary>Unverified Steam peers get nothing but the handshake while this is true.</summary>
        private bool SteamPasswordGateActive() => _role == NetworkRole.Host && HostRequiresPassword();

        /// <summary>The active backend's peer table.</summary>
        private IPeerTable Peers => IsSteamSession && _steamPeers != null ? (IPeerTable)_steamPeers : _lanPeers;

        /// <summary>A lobby member that never sends a valid Handshake is dropped, freeing its player slot.</summary>
        private const float SteamUnauthGraceSec = 20f;

        private void TickSteamUnauthTimeout()
        {
            if (_steamPeers == null || _role != NetworkRole.Host)
                return;
            TickSteamUnauthTimeoutInner();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void TickSteamUnauthTimeoutInner()
        {
            var table = (SteamPeerTable)_steamPeers;
            if (table == null || !table.HasUnauthenticated)
                return;
            List<int> expired = table.CollectExpiredUnauthenticated(UnityEngine.Time.unscaledTime, SteamUnauthGraceSec);
            if (expired == null)
                return;
            foreach (int playerId in expired)
            {
                ModLog.Warn(LogCat.Network,
                    "Steam peer p" + playerId + " never proved the host password within "
                    + (int)SteamUnauthGraceSec + "s — dropped");
                RemovePeerSlot(playerId);
                _session.Link.Handshaked.Remove(playerId);
                _session.Link.Rejected.Remove(playerId);
                _session.Link.LoadingWorld.Remove(playerId);
                _session.Link.CoopReconnect.Remove(playerId);
                _session.Link.AwaitingLateJoinBulk.Remove(playerId);
                _session.Link.PendingHeavyLateJoinBulk.Remove(playerId);
                _session.Link.UnverifiedInWorldClaims.Remove(playerId);
                _session.Link.LastPlayerStateSequence.Remove(playerId);
                _session.Link.LastPhysicsStateSequence.Remove(playerId);
                _session.Link.LastReliablePhysicsStateSequence.Remove(playerId);
                ClearStableClientKey(playerId);
            }
        }

        private ulong _currentReceiveSteamId;

        /// <summary>
        /// Steam lobby id of the last client join (0 = last join was LAN, or none). Survives StopNetwork
        /// so ENTER WORLD can still arm the phase-3 reconnect after the transfer link already dropped.
        /// </summary>
        internal ulong LastClientSteamLobbyId { get; private set; }

        public ConnectionBackend Backend => _backend;
        public bool IsSteamSession => _backend == ConnectionBackend.Steam;

        /// <summary>SteamID64 of the peer whose message is currently being handled (0 if LAN/none).</summary>
        internal ulong CurrentReceiveSteamId64 => _currentReceiveSteamId;

        /// <summary>Host map: network PlayerId → SteamID64 when this is a Steam session.</summary>
        internal bool TryGetSteamIdForPlayer(int playerId, out ulong steamId)
        {
            steamId = 0;
            if (!IsSteamSession || playerId <= 0 || _steamPeers == null)
                return false;
            return TryGetSteamIdForPlayerInner(playerId, out steamId);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TryGetSteamIdForPlayerInner(int playerId, out ulong steamId)
        {
            steamId = 0;
            var table = _steamPeers as SteamPeerTable;
            if (table == null)
                return false;
            if (!table.TryGetSteamId(playerId, out CSteamID sid) || !sid.IsValid() || sid.m_SteamID == 0)
                return false;
            steamId = sid.m_SteamID;
            return true;
        }

        public string SteamLobbyIdText
        {
            get
            {
                if (!ModRuntime.SteamworksAvailable || _steam == null)
                    return "";
                return SteamLobbyIdTextInner();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private string SteamLobbyIdTextInner()
        {
            var steam = (SteamCoopTransport)_steam;
            return steam != null && steam.LobbyId.IsValid()
                ? steam.LobbyIdString
                : "";
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void CreateSteamPeerTableInner()
        {
            _steamPeers = new SteamPeerTable(() => GetOrCreateSteamTransport(), SteamPasswordGateActive);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private SteamCoopTransport GetOrCreateSteamTransport()
        {
            if (_steam == null)
                _steam = new SteamCoopTransport(this);
            return (SteamCoopTransport)_steam;
        }

        internal int PeerCount => Peers.Count;

        /// <summary>
        /// Player ids that may receive session traffic: refused peers and (Steam) lobby members that
        /// have not proved the host password are left out; they only get messages sent to them by id.
        /// </summary>
        internal IEnumerable<int> EnumeratePeerIds()
        {
            IPeerTable peers = Peers;
            IReadOnlyList<int> ids = peers.Ids;
            for (int i = 0; i < ids.Count; i++)
            {
                int id = ids[i];
                if (!peers.IsRoutable(id))
                    continue;
                if (_session.Link.Rejected.Count > 0 && _session.Link.Rejected.Contains(id))
                    continue;
                yield return id;
            }
        }

        internal bool HasPeer(int playerId) => Peers.Contains(playerId);

        /// <summary>Host: kick a connected peer with a clear reason.</summary>
        internal void KickPeer(int playerId)
        {
            if (_role != NetworkRole.Host || playerId <= 0 || playerId == _localPlayerId || !HasPeer(playerId))
                return;
            ModLog.Event(LogCat.Session, "Host kicking player " + playerId + " (" + Sync.PlayerNames.Shown(playerId) + ")");
            RejectPeerWorld(playerId, 0, "Kicked by host.");
        }

        /// <summary>Host: ping in ms to <paramref name="playerId"/>, or -1 when unavailable.</summary>
        internal int GetPeerPingMs(int playerId)
        {
            if (playerId <= 0 || playerId == _localPlayerId)
                return -1;
            if (IsSteamSession)
                return ModRuntime.SteamworksAvailable ? GetSteamPeerPingMsInner(playerId) : -1;
            return _lanPeers.TryGetPeer(playerId, out NetPeer peer) && peer != null ? peer.Ping : -1;
        }

        /// <summary>Client: ping in ms to the host, or -1 when unavailable.</summary>
        internal int GetHostPingMs()
        {
            if (_role != NetworkRole.Client)
                return -1;
            if (IsSteamSession)
                return ModRuntime.SteamworksAvailable ? GetSteamHostPingMsInner() : -1;
            int hostId = _hostPlayerId > 0 ? _hostPlayerId : 1;
            return _lanPeers.TryGetPeer(hostId, out NetPeer peer) && peer != null ? peer.Ping : -1;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private int GetSteamPeerPingMsInner(int playerId)
        {
            var table = _steamPeers as SteamPeerTable;
            var steam = _steam as SteamCoopTransport;
            if (table == null || steam == null || !table.TryGetSteamId(playerId, out CSteamID sid))
                return -1;
            return steam.GetPeerPingMs(sid);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private int GetSteamHostPingMsInner()
        {
            var steam = _steam as SteamCoopTransport;
            return steam != null ? steam.GetClientHostPingMs() : -1;
        }

        private void RemovePeerSlot(int playerId)
        {
            if (IsSteamSession)
            {
                RemoveSteamPeerSlotInner(playerId);
                return;
            }
            _lanPeers.Remove(playerId);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void RemoveSteamPeerSlotInner(int playerId)
        {
            var table = _steamPeers as SteamPeerTable;
            if (table != null && table.TryGetSteamId(playerId, out CSteamID sid))
            {
                table.Remove(playerId);
                var steam = _steam as SteamCoopTransport;
                if (steam != null)
                    steam.CloseSession(sid);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool VerifySteamJoinPasswordInner(int playerId, HandshakeMessage handshake)
        {
            var table = _steamPeers as SteamPeerTable;
            if (table == null)
                return false;
            ulong sid = _currentReceiveSteamId;
            if (!string.Equals(handshake.ConnectionKey ?? string.Empty,
                    ActiveConnectionKey(), StringComparison.Ordinal))
            {
                ModLog.Warn(LogCat.Network,
                    "Steam peer " + playerId + " refused — wrong host password");
                RejectPeerWorld(playerId, 0, "Wrong host password. Ask the host for the password and set it in your settings.");
                return false;
            }
            table.MarkPasswordOk(sid);
            table.ClearUnauthenticated(playerId);
            return true;
        }

        private void ClearAllPeerSlots()
        {
            _lanPeers.Clear();
            if (_steamPeers != null)
                _steamPeers.Clear();
            _currentReceiveSteamId = 0;
            if (IsSteamSession)
                ClearSteamPeerSlotsInner();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ClearSteamPeerSlotsInner()
        {
            var table = _steamPeers as SteamPeerTable;
            var steam = _steam as SteamCoopTransport;
            if (table == null)
                return;
            IReadOnlyList<int> steamIds = table.Ids;
            for (int i = 0; i < steamIds.Count; i++)
            {
                if (table.TryGetSteamId(steamIds[i], out CSteamID sid) && steam != null)
                    steam.CloseSession(sid);
            }
            table.Clear();
        }

        /// <summary>Host: Steam lobby + SteamNetworkingSockets listen. Separate from <see cref="StartHost"/>.</summary>
        /// <param name="reuseLobbyId">
        /// Chapter resume: the lobby this host kept open through the scene load (0 = create a new one).
        /// Returning clients rejoin that same id, so it must survive.
        /// </param>
        public void StartHostSteam(ulong reuseLobbyId = 0)
        {
            _inviteWhenLobbyReady = false;
            // Half-applied patches would sync half the game: refuse to start a session.
            if (!ModRuntime.CanStartSession(out string patchBlock)) { StatusText = patchBlock; return; }
            // Chapter resume keeps the existing lobby open through teardown; calling StopNetwork()
            // with keepSteamLobby=false calls SteamMatchmaking.LeaveLobby on the kept id even while
            // inactive, destroying the lobby right before StartHost re-listens on it.
            StopNetwork(keepSteamLobby: reuseLobbyId != 0);
            if (!ModRuntime.SteamworksAvailable)
            {
                StopNetwork();
                StatusText = "Steam unavailable: this install has no Steamworks library (LAN still works).";
                return;
            }
            if (!SteamBackend.IsSteamReady(out string fail))
            {
                // Full stop, not a bare role flip: a soft reconnect kept the session state
                // (SessionSettings, death marks, pendings) that must not leak into an offline world.
                StopNetwork();
                StatusText = "Steam unavailable: " + fail;
                return;
            }

            _role = NetworkRole.Host;
            _localPlayerId = 1;
            _hostPlayerId = 1;
            _backend = ConnectionBackend.Steam;
            _sessionConnectionKey = Config.ModConfig.GetHostConnectionKey();
            NoteSessionPort(0);
            StartHostSteamInner(reuseLobbyId);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void StartHostSteamInner(ulong reuseLobbyId)
        {
            // Ensure SNS callbacks exist before StartHost so +connect_lobby is parsed.
            if (_steam == null)
                _steam = new SteamCoopTransport(this);
            var steam = (SteamCoopTransport)_steam;

            if (!steam.StartHost(new CSteamID(reuseLobbyId)))
            {
                StatusText = "Steam host failed";
                _role = NetworkRole.Offline;
                _backend = ConnectionBackend.None;
                return;
            }

            // Kept lobby re-listened: OnSteamLobbyReady already set the status.
            if (!steam.LobbyId.IsValid())
                StatusText = "Steam host — creating lobby…";
            ModLog.Event(LogCat.Network,
                "Hosting via Steam SNS | " + PluginInfo.DisplayVersion
                + " proto=" + PluginInfo.ProtocolVersion
                + " maxPlayers=" + (Config.ModConfig.MaxPlayers?.Value ?? 8));
        }

        /// <summary>Client: join a YokWare Steam lobby by id (ulong or steam://joinlobby/…).</summary>
        public void ConnectSteam(string lobbyIdRaw)
        {
            // Half-applied patches would sync half the game: refuse to start a session.
            if (!ModRuntime.CanStartSession(out string patchBlock)) { StatusText = patchBlock; return; }
            if (!SteamBackend.TryParseLobbyId(lobbyIdRaw, out ulong lobbyId))
            {
                StatusText = "That is not a Steam lobby id";
                ModLog.Error(LogCat.Network, "ConnectSteam: bad lobby id '" + lobbyIdRaw + "'");
                return;
            }
            ConnectSteamLobby(lobbyId);
        }

        public void ConnectSteamLobby(ulong lobbyId)
        {
            // Overlay invites, launch arguments and reconnects enter directly here.
            if (!ModRuntime.CanStartSession(out string patchBlock)) { StatusText = patchBlock; return; }
            if (Sync.PersonalPrologue.BlocksManualJoin(out string prologueBlock)) { StatusText = prologueBlock; return; }
            if (!ModRuntime.SteamworksAvailable || lobbyId == 0)
            {
                StopNetwork();
                StatusText = "Steam unavailable: this install has no Steamworks library (LAN still works).";
                return;
            }
            JoinRefusedText = null;
            LastClientSteamLobbyId = lobbyId;
            bool softReconnect = false;
            try
            {
                softReconnect = !GameScreen.AtTitle && Player.Instance != null && !Core.loadingGame;
            }
            catch (Exception ex) { ModLog.Swallowed(ex); softReconnect = false; }

            if (softReconnect)
            {
                ModLog.Event(LogCat.Network, "ConnectSteam soft reconnect (keep world)");
                SoftTearForReconnect("steam phase3 soft reconnect", leaveSteamLobby: true);
                NoteSoftReconnectAttempt(null, 0, lobbyId);
            }
            else
            {
                StopNetwork();
            }

            if (!SteamBackend.IsSteamReady(out string fail))
            {
                // Full stop, not a bare role flip: a soft reconnect kept the session state
                // (SessionSettings, death marks, pendings) that must not leak into an offline world.
                StopNetwork();
                StatusText = "Steam unavailable: " + fail;
                return;
            }

            _role = NetworkRole.Client;
            _hostPlayerId = 1;
            _backend = ConnectionBackend.Steam;
            if (!softReconnect || string.IsNullOrEmpty(_sessionConnectionKey))
                _sessionConnectionKey = Config.ModConfig.GetJoinConnectionKey();
            NoteSessionPort(0);
            ConnectSteamLobbyInner(lobbyId, softReconnect);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ConnectSteamLobbyInner(ulong lobbyId, bool softReconnect)
        {
            if (_steam == null)
                _steam = new SteamCoopTransport(this);
            var steam = (SteamCoopTransport)_steam;
            if (!steam.JoinLobby(new CSteamID(lobbyId)))
            {
                StopNetwork();
                StatusText = "Steam join failed";
                _role = NetworkRole.Offline;
                _backend = ConnectionBackend.None;
                return;
            }

            StatusText = "Steam joining lobby…";
            ModLog.Event(LogCat.Network,
                "Connecting via Steam lobby " + lobbyId
                + " | " + PluginInfo.DisplayVersion + " proto=" + PluginInfo.ProtocolVersion
                + (softReconnect ? " (soft)" : ""));
        }

        public void InviteSteamFriends()
        {
            if (!IsSteamSession || _role != NetworkRole.Host)
                return;
            InviteSteamFriendsInner();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void InviteSteamFriendsInner()
        {
            var steam = _steam as SteamCoopTransport;
            if (steam != null)
                steam.OpenInviteOverlay();
        }

        private bool _inviteWhenLobbyReady; // reset-in: StartHostSteam
        private bool _steamInviteBlockedByCompatibility; // reset-in: ConsumeSteamInviteBlockedByCompatibility

        /// <summary>
        /// Host pressed "Steam" in the menu: open Steam's invite dialog as soon as the lobby
        /// exists (it is created a moment after hosting starts).
        /// </summary>
        public void InviteSteamFriendsWhenReady()
        {
            if (!IsSteamSession || _role != NetworkRole.Host || !ModRuntime.SteamworksAvailable)
                return;
            InviteSteamFriendsWhenReadyInner();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void InviteSteamFriendsWhenReadyInner()
        {
            var steam = _steam as SteamCoopTransport;
            if (steam == null)
                return;
            if (steam.LobbyId.IsValid())
                steam.OpenInviteOverlay();
            else
                _inviteWhenLobbyReady = true;
        }

        /// <summary>Listen for overlay invites before the player opens Host or Join.</summary>
        public void EnsureSteamCallbacks()
        {
            if (!ModRuntime.SteamworksAvailable)
                return;
            EnsureSteamCallbacksInner();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void EnsureSteamCallbacksInner()
        {
            var steam = _steam as SteamCoopTransport;
            if (SteamBackend.CanListenForInvites())
            {
                if (steam == null || !steam.IsListeningForInvites)
                {
                    if (_steam == null)
                        _steam = new SteamCoopTransport(this);
                    ((SteamCoopTransport)_steam).EnsureInviteCallback();
                }
                // On Nightmare, SteamManager is not running while offline; pump callbacks after
                // subscribing so a queued GameLobbyJoinRequested_t is never drained before listening.
                NightmareSteamRuntime.PumpCallbacks();
            }
        }

        internal void JoinSteamInvite(CSteamID lobbyId)
        {
            bool atTitle = true;
            bool inWorld = false;
            try
            {
                atTitle = GameScreen.AtTitle;
                inWorld = Player.Instance != null || Core.loadingGame;
            }
            catch (Exception ex) { ModLog.Swallowed(ex); }

            if (!atTitle)
            {
                if (!inWorld)
                {
                    // Boot/splash before the title menu is up: queue it for TryConsumeSteamLaunchLobby.
                    var steam = _steam as SteamCoopTransport;
                    if (steam != null)
                        steam.SetPendingLaunchLobby(lobbyId.m_SteamID);
                    ModLog.Event(LogCat.Session,
                        "Steam invite queued until title screen (lobby=" + lobbyId.m_SteamID + ")");
                    return;
                }
                ModLog.Event(LogCat.Session,
                    "Steam invite ignored while in-world — return to the title screen first (lobby=" + lobbyId.m_SteamID + ")");
                MainMenuMultiplayerInject.Flash("Return to the title screen to join a Steam invite");
                ChatHud.AddSystemLine(Loc.T("Return to the title screen to join a Steam invite"));
                return;
            }

            _steamInviteBlockedByCompatibility = ModRuntime.SessionStartBlockReason != null;
            ConnectSteamLobby(lobbyId.m_SteamID);
            if (_role == NetworkRole.Client)
            {
                MainMenuMultiplayerInject.NotifyExternalSteamJoinStarted();
            }
            else if (!_steamInviteBlockedByCompatibility)
            {
                MainMenuMultiplayerInject.NotifySteamInviteFailed(StatusText);
            }
        }

        internal bool HasSteamInviteBlockedByCompatibility => _steamInviteBlockedByCompatibility;

        internal bool ConsumeSteamInviteBlockedByCompatibility()
        {
            bool blocked = _steamInviteBlockedByCompatibility;
            _steamInviteBlockedByCompatibility = false;
            return blocked;
        }

        /// <summary>One-shot: join lobby from Steam `+connect_lobby` launch arg while offline on title.</summary>
        public bool TryConsumePendingSteamLaunchLobby()
        {
            if (_role != NetworkRole.Offline || !ModRuntime.SteamworksAvailable)
                return false;
            return TryConsumePendingSteamLaunchLobbyInner();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TryConsumePendingSteamLaunchLobbyInner()
        {
            if (_steam == null)
                _steam = new SteamCoopTransport(this);
            var steam = (SteamCoopTransport)_steam;
            ulong lobby = steam.ConsumePendingLaunchLobby();
            if (lobby == 0)
                return false;
            ModLog.Event(LogCat.Session, "Steam +connect_lobby → join " + lobby);
            JoinSteamInvite(new CSteamID(lobby));
            return true;
        }

        // --- callbacks from SteamCoopTransport ---

        internal void OnSteamLobbyReady(CSteamID lobbyId, bool isHost)
        {
            OnSteamLobbyReadyInner(lobbyId.m_SteamID, isHost);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void OnSteamLobbyReadyInner(ulong lobbyId, bool isHost)
        {
            if (_backend != ConnectionBackend.Steam)
                return;

            if (isHost)
            {
                StatusText = "Steam hosting lobby " + lobbyId;
                ModLog.BannerSessionStart();
                // Persist last lobby id for UI convenience.
                if (Config.ModConfig.SteamLobbyId != null)
                    Config.ModConfig.SteamLobbyId.Value = lobbyId.ToString();
                if (_inviteWhenLobbyReady)
                {
                    _inviteWhenLobbyReady = false;
                    var steam = _steam as SteamCoopTransport;
                    if (steam != null)
                        steam.OpenInviteOverlay();
                }
                return;
            }

            // Client: map host steam id and run client peer-join (sends Handshake).
            var steam2 = _steam as SteamCoopTransport;
            if (steam2 == null)
            {
                StatusText = "Steam: no transport";
                StopNetwork();
                return;
            }
            CSteamID hostSid = steam2.HostSteamId;
            if (!hostSid.IsValid())
            {
                StatusText = "Steam: no host steam id";
                StopNetwork();
                return;
            }

            int hostKey = _hostPlayerId > 0 ? _hostPlayerId : 1;
            var table = _steamPeers as SteamPeerTable;
            if (table != null)
                table.Set(hostKey, hostSid);
            steam2.AcceptSession(hostSid);
            CompleteClientPeerJoin();
            StatusText = _migrationInProgress
                ? "Steam migrating — handshaking…"
                : "Steam connected — handshaking…";
        }

        internal void OnSteamLobbyFailed(string reason)
        {
            StatusText = "Steam lobby failed: " + reason;
            ModLog.Error(LogCat.Network, "Steam lobby failed: " + reason);
            // In-world reconnect: the lobby may simply not be back yet — bounded retry first.
            if (_role == NetworkRole.Client && !_suppressHostMigration && !_migrationInProgress
                && _softReconnectTries > 0)
            {
                OnClientLinkFailed("Steam lobby failed: " + reason);
                return;
            }
            _suppressHostMigration = true;
            // Full tear so peer maps / lobby / role cannot stick half-open.
            StopNetwork();
            StatusText = "Steam lobby failed: " + reason;
        }

        /// <summary>
        /// The lobby's host is on another YokWare version: the join ends here, said why. Not a
        /// lobby failure (no reconnect retry, and the join screen read "the Steam lobby is gone").
        /// </summary>
        internal void OnSteamVersionRefused(string why)
        {
            ModLog.Error(LogCat.Network, "Steam join refused: " + why);
            _suppressHostMigration = true;
            StopNetwork();
            StatusText = why;
            JoinRefusedText = why;
        }

        internal void OnSteamHostLeftLobby()
        {
            if (_backend != ConnectionBackend.Steam || _role != NetworkRole.Client)
                return;
            if (_suppressHostMigration)
                return;
            if (_migrationInProgress)
                return;
            if (IsReconnectingToHost)
            {
                OnLinkLossHostGone("host left the lobby");
                return;
            }
            ModLog.Event(LogCat.Network, "Steam host left lobby — attempting host grant");
            TryBeginHostMigration("steam host left lobby");
        }

        /// <param name="closedByPeer">The other side closed the connection itself (it left); otherwise it was lost.</param>
        internal void OnSteamSessionFailed(CSteamID remote, bool closedByPeer = false)
        {
            OnSteamSessionFailedInner(remote.m_SteamID, closedByPeer);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void OnSteamSessionFailedInner(ulong remoteId, bool closedByPeer)
        {
            if (_backend != ConnectionBackend.Steam)
                return;
            var table = _steamPeers as SteamPeerTable;
            if (table != null && table.TryGetPlayerId(remoteId, out int playerId))
            {
                HandleSteamPeerDisconnected(playerId, closedByPeer ? "SNS closed by peer" : "SNS fail", lost: !closedByPeer);
                return;
            }

            // Client mid-join: SNS died before OnSteamLobbyReady mapped the host peer.
            if (_role == NetworkRole.Client)
            {
                ModLog.Warn(LogCat.Network, "Steam SNS fail before peer map — tearing join");
                if (!_suppressHostMigration && !_migrationInProgress && _softReconnectTries > 0)
                {
                    OnClientLinkFailed("Steam SNS failed");
                    return;
                }
                _suppressHostMigration = true;
                StopNetwork();
                StatusText = "Steam SNS failed";
            }
        }

        internal void CloseAllSteamSessions()
        {
            if (_steamPeers == null)
                return;
            CloseAllSteamSessionsInner();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void CloseAllSteamSessionsInner()
        {
            var table = _steamPeers as SteamPeerTable;
            var steam = _steam as SteamCoopTransport;
            if (table == null || steam == null)
                return;
            IReadOnlyList<int> ids = table.Ids;
            for (int i = 0; i < ids.Count; i++)
            {
                if (!table.TryGetSteamId(ids[i], out CSteamID sid))
                    continue;
                try { steam.CloseSession(sid); }
                catch (Exception ex) { ModLog.Swallowed(ex); /* tear */ }
            }
        }
    }
}
