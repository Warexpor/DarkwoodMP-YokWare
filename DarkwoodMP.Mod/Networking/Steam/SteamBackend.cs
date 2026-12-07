using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DWMPHorde;
using DWMPHorde.Logging;

namespace DWMPHorde.Networking.Steam
{
    /// <summary>
    /// The only door between the mod and the Steamworks library. Every Steamworks type lives
    /// behind a NoInlining inner method, so machines without the Steamworks assembly (Epic
    /// installs) never load it: the outer checks run with plain strings and numbers, and the
    /// Steam backend simply reports unavailable while LAN carries on.
    /// </summary>
    internal static class SteamBackend
    {
        internal static bool Available => ModRuntime.SteamworksAvailable;

        /// <summary>A Steam lobby id without any Steamworks type in the signature.</summary>
        internal struct SteamFriendLobby
        {
            public string Name;
            public ulong LobbyId;
            public int Members;
            public int MaxMembers;
            public string Version;
        }

        internal static bool IsSteamReady(out string failReason)
        {
            if (!Available)
            {
                failReason = "Steam unavailable on this install (no Steamworks library) — LAN still works.";
                return false;
            }
            return IsSteamReadyInner(out failReason);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsSteamReadyInner(out string failReason)
            => SteamCoopTransport.IsSteamReady(out failReason);

        internal static bool CanListenForInvites()
        {
            if (!Available)
                return false;
            return CanListenForInvitesInner();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool CanListenForInvitesInner()
            => SteamCoopTransport.CanListenForInvites();

        internal static List<SteamFriendLobby> FindFriendLobbies(int max)
        {
            var found = new List<SteamFriendLobby>(max);
            if (!Available)
                return found;
            return FindFriendLobbiesInner(max);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<SteamFriendLobby> FindFriendLobbiesInner(int max)
        {
            var found = new List<SteamFriendLobby>(Math.Min(max, 16));
            foreach (SteamCoopTransport.FriendLobby f in SteamCoopTransport.FindFriendLobbies(max))
                found.Add(new SteamFriendLobby
                {
                    Name = f.Name,
                    LobbyId = f.LobbyId,
                    Members = f.Members,
                    MaxMembers = f.MaxMembers,
                    Version = f.Version
                });
            return found;
        }

        internal static void CopyToClipboard(string text)
        {
            if (!Available)
                return;
            CopyToClipboardInner(text);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CopyToClipboardInner(string text)
            => SteamCoopTransport.CopyToClipboard(text);

        internal static bool OverlayEnabled()
        {
            if (!Available)
                return false;
            return OverlayEnabledInner();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool OverlayEnabledInner()
            => SteamCoopTransport.OverlayEnabled();

        internal static bool OpenFriendsOverlay()
        {
            if (!Available)
                return false;
            return OpenFriendsOverlayInner();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool OpenFriendsOverlayInner()
            => SteamCoopTransport.OpenFriendsOverlay();

        internal static ulong LocalSteamId64()
        {
            if (!Available)
                return 0;
            return LocalSteamId64Inner();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ulong LocalSteamId64Inner()
        {
            try
            {
                var sid = SteamCoopTransport.LocalSteamId();
                return sid.m_SteamID;
            }
            catch (Exception ex)
            {
                ModLog.Swallowed(ex);
                return 0;
            }
        }

        internal static bool IsLocalMemberOf(ulong lobbyId)
        {
            if (!Available || lobbyId == 0)
                return false;
            return IsLocalMemberOfInner(lobbyId);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsLocalMemberOfInner(ulong lobbyId)
        {
            try
            {
                return SteamCoopTransport.IsLocalMemberOf(new Steamworks.CSteamID(lobbyId));
            }
            catch (Exception ex)
            {
                ModLog.Swallowed(ex);
                return false;
            }
        }

        internal static void LeaveLobby(ulong lobbyId)
        {
            if (!Available || lobbyId == 0)
                return;
            LeaveLobbyInner(lobbyId);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LeaveLobbyInner(ulong lobbyId)
        {
            try { Steamworks.SteamMatchmaking.LeaveLobby(new Steamworks.CSteamID(lobbyId)); }
            catch (Exception ex) { ModLog.Swallowed(ex); /* Steam gone */ }
        }

        internal static bool TryParseLobbyId(string raw, out ulong lobbyId)
        {
            lobbyId = 0;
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
                        && ulong.TryParse(parts[i + 2], out ulong lid)
                        && lid != 0)
                    {
                        lobbyId = lid;
                        return true;
                    }
                }
                return false;
            }
            return ulong.TryParse(raw, out lobbyId) && lobbyId != 0;
        }

        internal static string TryGetPersonaName()
        {
            if (!Available)
                return null;
            return TryGetPersonaNameInner();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string TryGetPersonaNameInner()
        {
            try
            {
                if (!SteamManager.Initialized)
                    return null;
                return Steamworks.SteamFriends.GetPersonaName();
            }
            catch (Exception ex)
            {
                ModLog.Swallowed(ex);
                return null;
            }
        }
    }
}
