using System;
using System.Collections.Generic;
using System.Text;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using LiteNetLib;

namespace DWMPHorde.Sync
{
    /// <summary>
    /// The names players go by (Multiplayer > Settings > Name), for the name over a player's head
    /// and the chat. A client tells the host its name after the handshake and whenever it changes
    /// (<see cref="NetMessageType.PlayerName"/>); the host hands every name out with the peer roster
    /// (<see cref="PeerRosterEntry.Name"/>), so a late joiner and a promoted host know them all.
    /// </summary>
    internal static class PlayerNames
    {
        public const int MaxLength = 24;

        /// <summary>Host: names the clients reported, by player id.</summary>
        private static readonly Dictionary<int, string> _reported = new Dictionary<int, string>(); // reset-in: Reset
        /// <summary>Everyone's name from the latest roster (host and clients alike).</summary>
        private static readonly Dictionary<int, string> _roster = new Dictionary<int, string>(); // reset-in: Reset
        /// <summary>Stable per-player tags (e.g. s:&lt;steamId&gt;) from the latest roster for volume keying.</summary>
        private static readonly Dictionary<int, string> _stableTags = new Dictionary<int, string>(); // reset-in: Reset
        /// <summary>The name last told to the host (client) or put in the roster (host).</summary>
        private static string _sent; // reset-in: Reset
        private static readonly Dictionary<int, string> _fallbackCache = new Dictionary<int, string>(8); // reset-in: Reset
        private static bool _fallbackRu; // reset-in: Reset

        public static void Reset()
        {
            _reported.Clear();
            _roster.Clear();
            _stableTags.Clear();
            _sent = null;
            _fallbackCache.Clear();
            _fallbackRu = false;
        }

        private static string _steamName; // process-scoped: the Steam account's name, read once

        /// <summary>
        /// This player's name: the configured one, cleaned for the wire and the game font. Left at
        /// the default, a Steam player goes by their Steam name.
        /// </summary>
        internal static string LocalName()
        {
            string raw = ModConfig.PlayerName != null ? ModConfig.PlayerName.Value : null;
            if (_localName != null && ReferenceEquals(raw, _localRaw))
                return _localName;
            string name = Clean(raw);
            bool fromSteam = string.IsNullOrEmpty(name) || name == "Player";
            if (fromSteam)
                name = SteamName();
            string result = string.IsNullOrEmpty(name) ? "Player" : name;
            // Kept until the config value changes; a Steam name not known yet (Steam not up) is asked again.
            if (!fromSteam || _steamName != null)
            {
                _localRaw = raw;
                _localName = result;
            }
            return result;
        }

        private static string _localRaw; // process-scoped: the config value _localName was built from
        private static string _localName; // process-scoped: rebuilt when the config value changes

        private static string SteamName()
        {
            if (_steamName != null)
                return _steamName;
            string got = Networking.Steam.SteamBackend.TryGetPersonaName();
            if (got == null)
                return null;
            _steamName = got;
            return _steamName;
        }

        /// <summary>Trimmed, control characters dropped, at most <see cref="MaxLength"/> characters.</summary>
        internal static string Clean(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "";
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                if (char.IsControl(c))
                    continue;
                sb.Append(c);
            }
            string s = sb.ToString().Trim();
            return s.Length > MaxLength ? s.Substring(0, MaxLength).TrimEnd() : s;
        }

        /// <summary>
        /// The name shown for player <paramref name="playerId"/>: the one they go by, or
        /// "Player N" while it is unknown or still the default.
        /// </summary>
        internal static string Shown(int playerId)
        {
            var net = ModRuntime.Network;
            string name = null;
            if (!_roster.TryGetValue(playerId, out name) && net != null && playerId == net.LocalPlayerId)
                name = LocalName();
            if (string.IsNullOrEmpty(name) || name == "Player")
            {
                bool ru = Loc.Russian;
                if (ru != _fallbackRu)
                {
                    _fallbackRu = ru;
                    _fallbackCache.Clear();
                }
                if (!_fallbackCache.TryGetValue(playerId, out string cached))
                {
                    cached = (ru ? "Игрок " : "Player ") + playerId;
                    _fallbackCache[playerId] = cached;
                }
                return cached;
            }
            return name;
        }

        /// <summary>Every frame: a client tells the host its name; a host whose own name changed re-sends the roster.</summary>
        internal static void Tick(LanNetworkManager net)
        {
            if (net == null || !net.IsConnected || !net.IsHandshakeComplete)
            {
                // A reconnect (or a new host after a migration) is told again.
                _sent = null;
                return;
            }
            string name = LocalName();
            if (name == _sent)
                return;
            _sent = name;
            if (net.Role == NetworkRole.Client)
            {
                var msg = new PlayerNameMessage { Name = name };
                net.Broadcast(NetMessageType.PlayerName, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
                ModLog.Event(LogCat.Session, "[Names] told the host this player's name: " + name);
            }
            else if (net.Role == NetworkRole.Host)
            {
                net.BroadcastPeerRoster();
            }
        }

        /// <summary>Host: a client's name.</summary>
        internal static void HandleName(LanNetworkManager net, PlayerNameMessage msg)
        {
            if (net == null || net.Role != NetworkRole.Host)
                return;
            int id = net.CurrentReceivePlayerId;
            if (id <= 0 || id == net.LocalPlayerId)
                return;
            string name = Clean(msg.Name);
            if (_reported.TryGetValue(id, out string old) && old == name)
                return;
            // First word from this player, and no roster names it (a promoted host hears the
            // names of players it already knows again): a new joiner.
            bool joining = old == null && !_roster.ContainsKey(id);
            _reported[id] = name;
            if (joining)
                PeerNotices.HostJoining(net, id, name);
            ModLog.Event(LogCat.Session, "[Names] p" + id + " goes by " + name);
            net.BroadcastPeerRoster();
        }

        /// <summary>Host: a peer left.</summary>
        internal static void HostPeerLeft(int playerId) => _reported.Remove(playerId);

        /// <summary>Host: the name <paramref name="playerId"/> sent, or null before it sent one.</summary>
        internal static string ReportedName(int playerId)
            => _reported.TryGetValue(playerId, out string name) ? name : null;

        /// <summary>Host: the name to put in the roster for <paramref name="playerId"/>.</summary>
        internal static string ForRoster(LanNetworkManager net, int playerId)
        {
            if (net != null && playerId == net.LocalPlayerId)
                return LocalName();
            if (_reported.TryGetValue(playerId, out string name))
                return name;
            // A promoted host has not heard its peers yet: keep what the old host's roster said.
            return _roster.TryGetValue(playerId, out name) ? name : "";
        }

        /// <summary>Host: append (2), (3) to duplicate player names in PlayerId order.</summary>
        internal static void DisambiguateRosterNames(List<PeerRosterEntry> entries)
        {
            if (entries == null || entries.Count < 2)
                return;
            var order = new List<int>(entries.Count);
            for (int i = 0; i < entries.Count; i++)
                order.Add(i);
            order.Sort((a, b) => entries[a].PlayerId.CompareTo(entries[b].PlayerId));

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int k = 0; k < order.Count; k++)
            {
                int idx = order[k];
                PeerRosterEntry e = entries[idx];
                string baseName = Clean(e.Name);
                if (string.IsNullOrEmpty(baseName) || string.Equals(baseName, "Player", StringComparison.OrdinalIgnoreCase))
                    continue;
                string candidate = baseName;
                if (!used.Add(candidate))
                {
                    int n = 2;
                    while (true)
                    {
                        string suffix = " (" + n + ")";
                        int maxBase = Math.Max(1, MaxLength - suffix.Length);
                        string trimmed = baseName.Length > maxBase ? baseName.Substring(0, maxBase).TrimEnd() : baseName;
                        candidate = trimmed + suffix;
                        if (used.Add(candidate))
                            break;
                        n++;
                    }
                    e.Name = candidate;
                    entries[idx] = e;
                }
            }
        }

        /// <summary>Stable per-player key for saved voice volumes (SteamID tag when available, else shown name).</summary>
        internal static string StableVolumeKey(int playerId)
        {
            if (_stableTags.TryGetValue(playerId, out string tag) && !string.IsNullOrEmpty(tag))
                return tag;
            return Shown(playerId);
        }

        /// <summary>Host and clients: the names in the roster just applied.</summary>
        internal static void ApplyRoster(PeerRosterEntry[] entries)
        {
            _roster.Clear();
            _stableTags.Clear();
            if (entries == null)
                return;
            for (int i = 0; i < entries.Length; i++)
            {
                int pid = entries[i].PlayerId;
                if (pid <= 0)
                    continue;
                if (!string.IsNullOrEmpty(entries[i].Name))
                    _roster[pid] = Clean(entries[i].Name);
                string addr = entries[i].Address;
                if (!string.IsNullOrEmpty(addr) && ulong.TryParse(addr, out ulong sid) && sid >= 76561197960265728UL)
                    _stableTags[pid] = "s:" + sid;
            }
        }
    }
}
