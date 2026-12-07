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
    /// Uses the game's SteamManager, or the Steamworks runtime on a Steam-launched overhaul.
    /// </summary>
    public sealed partial class SteamCoopTransport
    {
        public const string LobbyKeyMod = "yokware";
        public const string LobbyKeyProto = "proto";
        /// <summary>The host's YokWare version, for a joiner on another protocol to be told which.</summary>
        public const string LobbyKeyVersion = "ver";
        public const string LobbyKeyName = "name";
        /// <summary>Darkwood Steam AppID.</summary>
        public const uint DarkwoodAppId = 274520;
        /// <summary>SNS virtual port (matches friend Yokyy SteamTransport).</summary>
        private const int VirtualPort = 17;
        private const int MaxMessagesPerPoll = 128;
        private const int CloseReasonGeneric = 1000;
        private const int CloseReasonRejected = 1001;
        private const int CloseReasonShutdown = 1003;
        /// <summary>k_nSteamNetworkingSend_Reliable</summary>
        private const int SendReliable = 8;
        /// <summary>k_nSteamNetworkingSend_Unreliable | NoNagle | NoDelay ≈ friend unreliable=0; use NoNagle(1)+NoDelay(4)=5</summary>
        private const int SendUnreliableNoDelay = 0 | 1 | 4;

        private readonly LanNetworkManager _owner;
        private readonly IntPtr[] _recvBuffer = new IntPtr[MaxMessagesPerPoll];
        private readonly Dictionary<ulong, HSteamNetConnection> _connBySteamId =
            new Dictionary<ulong, HSteamNetConnection>();
        private readonly Dictionary<uint, ulong> _steamIdByConn = new Dictionary<uint, ulong>();
        /// <summary>Reliable sends parked after k_EResultLimitExceeded, per connection, with their byte total.</summary>
        private sealed class ReliableOutbox
        {
            public readonly Queue<byte[]> Queue = new Queue<byte[]>();
            public long Bytes;
        }

        /// <summary>
        /// Parked reliable bytes one connection may hold. A peer that stops draining past this is
        /// stalled: it is dropped instead of growing host memory and replaying a stale backlog.
        /// Comfortably above a full world-share package.
        /// </summary>
        private const long MaxReliableOutboxBytes = 96L * 1024 * 1024;
        /// <summary>Global ceiling across all parked Steam outboxes so N stalled peers cannot OOM the host.</summary>
        private const long MaxTotalReliableOutboxBytes = 192L * 1024 * 1024;
        private const int MaxPendingHostConnects = 64;
        private const int MaxKnownLobbyPeers = 256;
        private const int MaxDrainBatchesPerPoll = 8;

        private readonly Dictionary<uint, ReliableOutbox> _reliableOutbox =
            new Dictionary<uint, ReliableOutbox>();
        private long _totalReliableOutboxBytes;

        private Callback<GameLobbyJoinRequested_t> _cbLobbyJoinRequested;
        private Callback<LobbyChatUpdate_t> _cbLobbyChatUpdate;
        private Callback<SteamNetConnectionStatusChangedCallback_t> _cbConnStatus;
        private CallResult<LobbyCreated_t> _crLobbyCreated;
        private CallResult<LobbyEnter_t> _crLobbyEnter;

        private CSteamID _lobbyId = CSteamID.Nil;
        private CSteamID _hostSteamId = CSteamID.Nil;
        /// <summary>
        /// Client reconnecting after a lost link: the host it had. A lobby whose owner is someone else
        /// now was left by that host, and joining it would dial a player who hosts nothing.
        /// </summary>
        internal CSteamID ReconnectExpectedHost = CSteamID.Nil;
        private HSteamListenSocket _listenSocket = HSteamListenSocket.Invalid;
        private HSteamNetPollGroup _pollGroup = HSteamNetPollGroup.Invalid;
        private HSteamNetConnection _serverConn = HSteamNetConnection.Invalid;
        private bool _active;
        private bool _hosting;
        private bool _clientTransportReady;
        private DateTime _clientConnectStartedUtc = DateTime.MinValue;
        private ulong _pendingLaunchLobby;

        private static readonly TimeSpan ClientConnectTimeout = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan HostLobbyGrace = TimeSpan.FromSeconds(12);

        // Connections the host has not yet accepted because the peer was not (yet)
        // visible in the lobby member list; member-list replication can lag after
        // JoinLobby. Re-checked in Poll(); rejected if still absent after the grace window.
        private struct PendingHostConnect { public HSteamNetConnection Conn; public DateTime Since; }
        private readonly Dictionary<ulong, PendingHostConnect> _pendingHostConnects = new Dictionary<ulong, PendingHostConnect>();
        /// <summary>Steam IDs already seen in this host session's lobby (fast-accepts phase-3/link-loss reconnects).</summary>
        private readonly HashSet<ulong> _knownLobbyPeers = new HashSet<ulong>();

        /// <summary>
        /// Steam IDs allowed to ConnectP2P during host-grant (roster survivors).
        /// Covers crash migration when the old lobby is gone and peers are not members yet.
        /// </summary>
        private readonly HashSet<ulong> _migrationAllow = new HashSet<ulong>();
        private DateTime _migrationAllowUntilUtc = DateTime.MinValue;

        public bool IsActive => _active;
        internal bool IsListeningForInvites => _cbLobbyJoinRequested != null;
        public bool IsHosting => _hosting;
        public CSteamID LobbyId => _lobbyId;
        public CSteamID HostSteamId => _hostSteamId;
        public string LobbyIdString => _lobbyId.IsValid() ? _lobbyId.m_SteamID.ToString() : "";
        public ulong PendingLaunchLobby => _pendingLaunchLobby;
        public const int MigrationVirtualPort = VirtualPort;

        public SteamCoopTransport(LanNetworkManager owner)
        {
            _owner = owner;
            ParseLaunchArgs();
        }

        public struct FriendLobby
        {
            public string Name;
            public ulong LobbyId;
            public int Members;
            public int MaxMembers;
            public string Version;
        }

        /// <summary>
        /// Steam friends who are in a lobby of this game right now (a host, or someone playing
        /// with one). Steam only reports a friend's lobby when it is public or friends-only.
        /// </summary>
        public static List<FriendLobby> FindFriendLobbies(int max)
        {
            var found = new List<FriendLobby>(Math.Min(max, 16));
            if (!IsSteamReady(out _))
                return found;
            try
            {
                AppId_t app = SteamUtils.GetAppID();
                int n = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
                for (int i = 0; i < n && found.Count < max; i++)
                {
                    CSteamID friend = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
                    if (!SteamFriends.GetFriendGamePlayed(friend, out FriendGameInfo_t info))
                        continue;
                    if (info.m_gameID.AppID() != app || !info.m_steamIDLobby.IsValid())
                        continue;
                    ulong lobby = info.m_steamIDLobby.m_SteamID;
                    bool seen = false;
                    for (int k = 0; k < found.Count; k++)
                        seen |= found[k].LobbyId == lobby;
                    if (seen)
                        continue;
                    string name = SteamFriends.GetFriendPersonaName(friend);
                    int members = 0;
                    int maxMembers = 0;
                    string version = "";
                    try
                    {
                        members = SteamMatchmaking.GetNumLobbyMembers(info.m_steamIDLobby);
                        maxMembers = SteamMatchmaking.GetLobbyMemberLimit(info.m_steamIDLobby);
                        version = SteamMatchmaking.GetLobbyData(info.m_steamIDLobby, LobbyKeyVersion) ?? "";
                        if (string.IsNullOrEmpty(version) && members == 0)
                            SteamMatchmaking.RequestLobbyData(info.m_steamIDLobby);
                    }
                    catch (Exception ex) { ModLog.Swallowed(ex); }
                    found.Add(new FriendLobby
                    {
                        Name = string.IsNullOrEmpty(name) ? lobby.ToString() : name,
                        LobbyId = lobby,
                        Members = members,
                        MaxMembers = maxMembers,
                        Version = version
                    });
                }
            }
            catch (Exception ex)
            {
                ModLog.Warn(LogCat.Network, "Steam friend lobbies: " + ex.Message);
            }
            return found;
        }

        public static bool IsSteamReady(out string failReason)
        {
            if (InstalledGame.SessionBlockReason is string block)
            {
                failReason = block;
                return false;
            }
            return IsSteamApiReady(out failReason);
        }

        internal static bool CanListenForInvites()
        {
            // A verified Steam install can receive the invitation before it has enabled co-op.
            return InstalledGame.IsNightmare && !InstalledGame.NightmareCoopEnabled
                ? NightmareSteamRuntime.IsSteamLaunch && IsSteamApiReady(out _)
                : IsSteamReady(out _);
        }

        private static bool IsSteamApiReady(out string failReason)
        {
            failReason = null;
            try
            {
                if (!SteamManager.Initialized && !NightmareSteamRuntime.TryInitialize())
                {
                    failReason = "SteamManager not initialized (launch via Steam / check steam_api).";
                    return false;
                }
                if (!SteamUser.BLoggedOn())
                {
                    failReason = "Steam user not logged on.";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                ModLog.Swallowed(ex);
                failReason = "Steam API unavailable: " + ex.Message;
                return false;
            }
        }

        public static CSteamID LocalSteamId()
        {
            try
            {
                // LAN character backups also ask for an identity on GOG or before Steam is ready.
                if (SteamAPI.GetHSteamUser().m_HSteamUser == 0)
                    return CSteamID.Nil;
                return SteamUser.GetSteamID();
            }
            catch (Exception ex) { ModLog.Swallowed(ex); return CSteamID.Nil; }
        }

        public ulong ConsumePendingLaunchLobby()
        {
            ulong id = _pendingLaunchLobby;
            _pendingLaunchLobby = 0;
            return id;
        }

        internal void SetPendingLaunchLobby(ulong lobbyId)
        {
            if (lobbyId != 0)
                _pendingLaunchLobby = lobbyId;
        }

        public void EnsureCallbacks()
        {
            EnsureInviteCallback();
            _cbLobbyChatUpdate ??= Callback<LobbyChatUpdate_t>.Create(OnLobbyChatUpdate);
            _cbConnStatus ??= Callback<SteamNetConnectionStatusChangedCallback_t>.Create(OnConnectionStatusChanged);
            _crLobbyCreated ??= CallResult<LobbyCreated_t>.Create(OnLobbyCreated);
            _crLobbyEnter ??= CallResult<LobbyEnter_t>.Create(OnLobbyEnter);
        }

        internal void EnsureInviteCallback()
        {
            if (_cbLobbyJoinRequested == null)
                _cbLobbyJoinRequested = Callback<GameLobbyJoinRequested_t>.Create(OnGameLobbyJoinRequested);
        }

        private void ParseLaunchArgs()
        {
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (string.Equals(args[i], "+connect_lobby", StringComparison.OrdinalIgnoreCase)
                        && ulong.TryParse(args[i + 1], out ulong lobby)
                        && lobby != 0)
                    {
                        _pendingLaunchLobby = lobby;
                        ModLog.Event(LogCat.Network,
                            "Steam launched via invite — pending lobby " + lobby);
                    }
                }
            }
            catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
        }

        /// <summary>
        /// Chapter resume: re-open SNS listen on a lobby this host kept through the scene load
        /// (returning clients rejoin the same lobby id). Falls back to a fresh lobby when the
        /// kept one is gone or no longer owned by this user.
        /// </summary>
        public bool StartHost(CSteamID reuseLobby)
        {
            if (!reuseLobby.IsValid())
                return StartHost();
            if (!IsSteamReady(out string fail))
            {
                ModLog.Error(LogCat.Network, "Steam host failed: " + fail);
                return false;
            }

            CSteamID owner = CSteamID.Nil;
            try { owner = SteamMatchmaking.GetLobbyOwner(reuseLobby); }
            catch (Exception ex) { ModLog.Swallowed(ex); /* lobby unknown */ }
            if (!owner.IsValid() || owner != LocalSteamId())
            {
                ModLog.Warn(LogCat.Network,
                    "Steam host resume: kept lobby " + reuseLobby.m_SteamID
                    + " is gone or not owned by this user — creating a new lobby (clients cannot rejoin the old id)");
                try { SteamMatchmaking.LeaveLobby(reuseLobby); }
                catch (Exception ex) { ModLog.Swallowed(ex); /* tear */ }
                return StartHost();
            }

            EnsureCallbacks();
            ShutdownInternal(leaveLobby: false);
            SteamRelay.WarmRelay();
            if (!CreateListenSocket())
                return false;

            _hosting = true;
            _active = true;
            _hostSteamId = LocalSteamId();
            _lobbyId = reuseLobby;
            ApplyHostLobbyData();
            ModLog.Event(LogCat.Network,
                "Steam host resume: re-listening on kept lobby " + _lobbyId.m_SteamID);
            _owner.OnSteamLobbyReady(_lobbyId, isHost: true);
            return true;
        }

        public bool StartHost()
        {
            if (!IsSteamReady(out string fail))
            {
                ModLog.Error(LogCat.Network, "Steam host failed: " + fail);
                return false;
            }

            EnsureCallbacks();
            ShutdownInternal(leaveLobby: true);

            SteamRelay.WarmRelay();
            if (!CreateListenSocket())
                return false;

            int max = Mathf.Clamp(ModConfig.MaxPlayers?.Value ?? 8, 2, 16);
            ELobbyType lobbyType = ResolveLobbyType();

            _hosting = true;
            _active = true;
            _hostSteamId = LocalSteamId();

            SteamAPICall_t call = SteamMatchmaking.CreateLobby(lobbyType, max);
            _crLobbyCreated.Set(call);
            ModLog.Event(LogCat.Network,
                "Steam host: CreateLobby type=" + lobbyType + " max=" + max + " SNS listen");
            return true;
        }

        private static ELobbyType ResolveLobbyType()
        {
            string raw = (ModConfig.SteamLobbyType?.Value ?? "friends").Trim().ToLowerInvariant();
            switch (raw)
            {
                case "public":
                    return ELobbyType.k_ELobbyTypePublic;
                case "private":
                    return ELobbyType.k_ELobbyTypePrivate;
                default:
                    return ELobbyType.k_ELobbyTypeFriendsOnly;
            }
        }

        private bool CreateListenSocket()
        {
            _listenSocket = SteamNetworkingSockets.CreateListenSocketP2P(VirtualPort, 0, null);
            if (_listenSocket == HSteamListenSocket.Invalid)
            {
                ModLog.Error(LogCat.Network, "CreateListenSocketP2P failed — is Steam running?");
                ShutdownInternal(leaveLobby: false);
                return false;
            }
            _pollGroup = SteamNetworkingSockets.CreatePollGroup();
            if (_pollGroup == HSteamNetPollGroup.Invalid)
            {
                ModLog.Error(LogCat.Network, "CreatePollGroup failed");
                ShutdownInternal(leaveLobby: false);
                return false;
            }
            return true;
        }

        public bool JoinLobby(CSteamID lobbyId)
        {
            if (!IsSteamReady(out string fail))
            {
                ModLog.Error(LogCat.Network, "Steam join failed: " + fail);
                return false;
            }
            if (!lobbyId.IsValid())
            {
                ModLog.Error(LogCat.Network, "Steam join failed: invalid lobby id.");
                return false;
            }

            EnsureCallbacks();
            ShutdownInternal(leaveLobby: true);
            SteamRelay.WarmRelay();

            _hosting = false;
            _active = true;
            _clientTransportReady = false;
            _clientConnectStartedUtc = DateTime.MinValue;
            _lobbyId = lobbyId;

            SteamAPICall_t call = SteamMatchmaking.JoinLobby(lobbyId);
            _crLobbyEnter.Set(call);
            ModLog.Event(LogCat.Network, "Steam join: JoinLobby " + lobbyId.m_SteamID);
            return true;
        }

        public bool TryParseLobbyId(string raw, out CSteamID lobbyId)
        {
            lobbyId = CSteamID.Nil;
            if (string.IsNullOrWhiteSpace(raw))
                return false;
            raw = raw.Trim();
            if (raw.StartsWith("steam://", StringComparison.OrdinalIgnoreCase))
            {
                string[] parts = raw.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    if (string.Equals(parts[i], "joinlobby", StringComparison.OrdinalIgnoreCase)
                        && i + 2 < parts.Length
                        && ulong.TryParse(parts[i + 2], out ulong lid))
                    {
                        lobbyId = new CSteamID(lid);
                        return lobbyId.IsValid();
                    }
                }
            }
            if (ulong.TryParse(raw, out ulong id))
            {
                lobbyId = new CSteamID(id);
                return lobbyId.IsValid();
            }
            return false;
        }

        public void Shutdown(bool leaveLobby = true)
        {
            ShutdownInternal(leaveLobby);
        }

        /// <summary>True while the Steam native layer can still be called (false after app teardown).</summary>
        private static bool SteamNativeReady()
        {
            try { return SteamAPI.GetHSteamUser().m_HSteamUser != 0; }
            catch (Exception ex) { ModLog.Swallowed(ex); return false; }
        }

        private void ShutdownInternal(bool leaveLobby)
        {
            // Steam shuts down before the mod's own teardown on quit; every native call below
            // would throw "Steamworks is not initialized" and log a swallowed warning.
            bool steamReady = SteamNativeReady();
            if (_active && steamReady)
            {
                try { _owner.CloseAllSteamSessions(); }
                catch (Exception ex) { ModLog.Swallowed(ex); /* tear */ }
            }

            CloseAllConnections();

            if (steamReady && _listenSocket != HSteamListenSocket.Invalid)
            {
                try { SteamNetworkingSockets.CloseListenSocket(_listenSocket); }
                catch (Exception ex) { ModLog.Swallowed(ex); /* tear */ }
                _listenSocket = HSteamListenSocket.Invalid;
            }
            if (steamReady && _pollGroup != HSteamNetPollGroup.Invalid)
            {
                try { SteamNetworkingSockets.DestroyPollGroup(_pollGroup); }
                catch (Exception ex) { ModLog.Swallowed(ex); /* tear */ }
                _pollGroup = HSteamNetPollGroup.Invalid;
            }

            if (leaveLobby)
            {
                if (steamReady)
                {
                    try { SteamFriends.ClearRichPresence(); }
                    catch (Exception ex) { ModLog.Swallowed(ex); /* tear */ }
                }
                if (steamReady && _lobbyId.IsValid())
                {
                    try { SteamMatchmaking.LeaveLobby(_lobbyId); }
                    catch (Exception ex) { ModLog.Swallowed(ex); /* tear */ }
                }
                _lobbyId = CSteamID.Nil;
                _migrationAllow.Clear();
                _migrationAllowUntilUtc = DateTime.MinValue;
            }

            _hostSteamId = CSteamID.Nil;
            _serverConn = HSteamNetConnection.Invalid;
            _active = false;
            _hosting = false;
            _clientTransportReady = false;
            _clientConnectStartedUtc = DateTime.MinValue;
            _reliableOutbox.Clear();
            _totalReliableOutboxBytes = 0;
            _stalledSteamIds.Clear();
            _pendingHostConnects.Clear();
            _knownLobbyPeers.Clear();
        }
    }
}
