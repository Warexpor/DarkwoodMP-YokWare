using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DWMPHorde.Logging;
using DWMPHorde.Networking.Steam;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>What the host decides about a client that reports AlreadyInWorld.</summary>
    internal enum PeerWorldVerdict
    {
        /// <summary>Same campaign and chapter (or the host has no world identity yet).</summary>
        Match,
        /// <summary>Same campaign, different chapter: re-share the host world to that peer.</summary>
        ResyncChapter,
        /// <summary>Different or unknown campaign, or a resync that did not converge: refuse.</summary>
        Reject
    }

    /// <summary>
    /// Handshake world identity (campaign + chapter) and stable PlayerId across a chapter
    /// resume. AlreadyInWorld is a claim; the host verifies it instead of trusting it.
    /// </summary>
    public sealed partial class LanNetworkManager
    {
        /// <summary>Host: seconds a rejected peer gets to leave on its own before the host drops it.</summary>
        private const float RejectedPeerDropDelaySec = 3f;

        /// <summary>Host: stable client key → PlayerId it held before the chapter teardown.</summary>
        private readonly Dictionary<string, int> _resumePlayerIdByKey = new Dictionary<string, int>(8);

        /// <summary>Host: stable keys (or "p{id}") already re-shared once this session.</summary>
        private readonly HashSet<string> _worldResyncedKeys = new HashSet<string>();

        private static string ShortCampaign(string id)
        {
            if (string.IsNullOrEmpty(id)) return "?";
            return id.Length > 8 ? id.Substring(0, 8) : id;
        }

        /// <summary>
        /// Identity of the world this machine currently has loaded. <paramref name="mint"/>:
        /// host stamps a CampaignId when missing (same call the world share uses); a client
        /// must never invent one, so it reports what the profile already carries.
        /// </summary>
        internal static void GetLocalWorldIdentity(bool mint, out string campaignId, out int chapterId)
        {
            campaignId = string.Empty;
            chapterId = 0;
            try
            {
                campaignId = (mint
                    ? CoopWorldCopyMeta.GetOrCreateCampaignIdForCurrentProfile()
                    : CoopWorldCopyMeta.TryGetCampaignIdForCurrentProfile()) ?? string.Empty;

                if (Singleton<WorldGenerator>.Instance != null)
                    chapterId = Singleton<WorldGenerator>.Instance.chapterID;
                if (chapterId <= 0 && Core.currentProfile != null)
                    chapterId = Core.currentProfile.chapter;
            }
            catch (System.Exception ex)
            {
                ModLog.Swallowed(ex);
                campaignId = string.Empty;
                chapterId = 0;
            }
        }

        /// <summary>Host: a world of its own is loaded, so a client's claimed world can be checked.</summary>
        private static bool HostHasWorldIdentity()
        {
            return !GameScreen.AtTitle && Core.currentProfile != null && NightmareChapterWorldReady();
        }

        private static bool NightmareChapterWorldReady() => !InstalledGame.IsNightmare
            || (!Patches.ChapterTransitionHelpers.IsChapterTransitionActive && !Core.loadingGame
                && !Core.doLoadChapterSave && Core.worldGenFinished());

        /// <summary>
        /// Host, once in-world: check the AlreadyInWorld claims made while it was still on the
        /// title, then start each peer's join as the handshake would have.
        /// </summary>
        private void VerifyDeferredWorldClaims()
        {
            if (_role != NetworkRole.Host || _session.Link.UnverifiedInWorldClaims.Count == 0 || !HostHasWorldIdentity())
                return;
            var claims = new List<KeyValuePair<int, HandshakeMessage>>(_session.Link.UnverifiedInWorldClaims);
            _session.Link.UnverifiedInWorldClaims.Clear();
            foreach (KeyValuePair<int, HandshakeMessage> claim in claims)
            {
                int playerId = claim.Key;
                HandshakeMessage handshake = claim.Value;
                if (!_session.Link.Handshaked.Contains(playerId))
                    continue;
                PeerWorldVerdict verdict = VerifyPeerWorldIdentity(playerId, handshake, out string reason, out int hostChapter);
                if (verdict == PeerWorldVerdict.Reject)
                {
                    RejectPeerWorld(playerId, hostChapter, reason);
                    Sync.PersonalPrologue.HostNoteGone(ClientStateBackup.SanitizeStableClientKey(handshake.StableClientKey));
                    continue;
                }
                bool trustedInWorld = verdict == PeerWorldVerdict.Match;
                if (!trustedInWorld)
                {
                    ModLog.Warn(LogCat.Session,
                        "Join pipeline phase 3: peer " + playerId + " claimed AlreadyInWorld but "
                        + reason + " — re-sharing host world instead of trusting it");
                    SendPeerWorldResync(playerId, hostChapter, handshake.StableClientKey);
                }
                RouteJoinedPeer(playerId, handshake.StableClientKey, trustedInWorld);
            }
        }

        /// <summary>
        /// Host: verify a client's claimed world. Only called when the client says
        /// AlreadyInWorld (title joiners always get the share anyway).
        /// </summary>
        private PeerWorldVerdict VerifyPeerWorldIdentity(int playerId, HandshakeMessage handshake,
            out string reason, out int hostChapter)
        {
            reason = null;
            hostChapter = 0;
            if (!HostHasWorldIdentity())
                return PeerWorldVerdict.Match; // host has no world of its own to compare against

            GetLocalWorldIdentity(mint: true, out string hostCampaign, out hostChapter);
            if (string.IsNullOrEmpty(hostCampaign))
                return PeerWorldVerdict.Match;

            if (string.IsNullOrEmpty(handshake.CampaignId))
            {
                reason = WorldSharePolicy.FormatWrongSave(
                    "your loaded world has no co-op campaign id — load your co-op copy of the host's world, "
                    + "or leave and rejoin from the title screen to download it");
                return PeerWorldVerdict.Reject;
            }

            if (!string.Equals(handshake.CampaignId, hostCampaign, System.StringComparison.OrdinalIgnoreCase))
            {
                ModLog.Warn(LogCat.Session,
                    "Peer " + playerId + " campaign mismatch: client="
                    + ShortCampaign(handshake.CampaignId) + " host=" + ShortCampaign(hostCampaign)
                    + " (client ch" + handshake.ChapterId + " host ch" + hostChapter
                    + " localGen=" + handshake.WorldGeneratedLocally + ")");
                reason = WorldSharePolicy.FormatWrongSave(
                    "your loaded world belongs to a different campaign than the host's — "
                    + "leave and rejoin from the title screen to download the host's world");
                return PeerWorldVerdict.Reject;
            }

            bool otherChapter = hostChapter > 0 && handshake.ChapterId > 0 && handshake.ChapterId != hostChapter;
            if (otherChapter || handshake.WorldGeneratedLocally)
            {
                string key = ClientStateBackup.SanitizeStableClientKey(handshake.StableClientKey)
                    ?? "p" + playerId;
                if (!_worldResyncedKeys.Add(key))
                {
                    reason = WorldSharePolicy.FormatWrongSave(
                        "your world is still chapter " + handshake.ChapterId + " after a resync; the host is in chapter "
                        + hostChapter + " — leave and rejoin from the title screen");
                    return PeerWorldVerdict.Reject;
                }
                reason = otherChapter
                    ? "client chapter " + handshake.ChapterId + " != host chapter " + hostChapter
                    : "client chapter " + handshake.ChapterId + " world was generated on the client, not shared";
                return PeerWorldVerdict.ResyncChapter;
            }

            return PeerWorldVerdict.Match;
        }

        /// <summary>Host: tell one peer to expect a world share for the host's chapter and load it on its own.</summary>
        private void SendPeerWorldResync(int playerId, int hostChapter, string rawStableKey)
        {
            // The peer drops the link to load the world and comes back: it keeps its PlayerId
            // (it came back as a new player, p3 → p5, after a chapter re-send).
            string key = ClientStateBackup.SanitizeStableClientKey(rawStableKey);
            if (!string.IsNullOrEmpty(key))
                _resumePlayerIdByKey[key] = playerId;
            SendToPlayer(playerId, NetMessageType.ChapterTransition, w => new ChapterTransitionMessage
            {
                ChapterId = hostChapter,
                LoadChapterSave = false,
                ExpectWorldShare = true,
                AckRequired = false
            }.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        /// <summary>
        /// Host: refuse a peer with a player-visible reason. The peer leaves on its own when it
        /// gets ChapterLoadGo(Proceed=false); the host drops it after a short grace if it does not.
        /// </summary>
        internal void RejectPeerWorld(int playerId, int chapterId, string reason)
        {
            if (_role != NetworkRole.Host || playerId <= 0 || !HasPeer(playerId))
                return;
            ModLog.Warn(LogCat.Session, "Peer " + playerId + " refused: " + reason);
            // From here on the peer is only waiting to leave: drop its traffic and stop streaming to it.
            _session.Link.Rejected.Add(playerId);
            if (_session.Link.Handshaked.Remove(playerId))
                _session.Link.HandshakeComplete = _session.Link.Handshaked.Count > 0;
            SendToPlayer(playerId, NetMessageType.ChapterLoadGo, w => new ChapterLoadGoMessage
            {
                ChapterId = chapterId,
                Proceed = false,
                Reason = reason
            }.Serialize(w), DeliveryMethod.ReliableOrdered);
            StartCoroutine(DropPeerAfterGrace(playerId, reason));
        }

        private IEnumerator DropPeerAfterGrace(int playerId, string reason)
        {
            float t = 0f;
            while (t < RejectedPeerDropDelaySec)
            {
                t += Time.unscaledDeltaTime;
                yield return null;
            }
            if (_role != NetworkRole.Host || !HasPeer(playerId))
                yield break;
            ModLog.Warn(LogCat.Session, "Refused peer " + playerId + " still connected — dropping");
            if (IsSteamSession)
            {
                DropSteamPeerAfterGraceInner(playerId, reason);
            }
            else if (_lanPeers.TryGetPeer(playerId, out NetPeer peer))
            {
                peer.Disconnect();
            }
        }

        [MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void DropSteamPeerAfterGraceInner(int playerId, string reason)
        {
            var table = _steamPeers as SteamPeerTable;
            var steam = _steam as SteamCoopTransport;
            if (table == null || steam == null)
                return;
            if (table.TryGetSteamId(playerId, out Steamworks.CSteamID sid))
            {
                steam.CloseSession(sid);
                HandleSteamPeerDisconnected(playerId, reason, lost: false);
            }
        }

        // --- stable PlayerId across a chapter resume ---

        /// <summary>Host: stable client key → current PlayerId for every keyed peer (before teardown).</summary>
        internal Dictionary<string, int> SnapshotStableKeyRoster()
        {
            var roster = new Dictionary<string, int>(_session.StableKeyByPlayer.Count);
            foreach (var kvp in _session.StableKeyByPlayer)
            {
                if (kvp.Key > 1 && !string.IsNullOrEmpty(kvp.Value) && HasPeer(kvp.Key))
                    roster[kvp.Value] = kvp.Key;
            }
            return roster;
        }

        /// <summary>
        /// Host, right after the resume rehost: remember each client's previous PlayerId by
        /// stable key and keep fresh provisional ids above them so an unrelated newcomer
        /// cannot take an id a returning client still owns.
        /// </summary>
        internal void ReservePlayerIdsForResume(Dictionary<string, int> roster)
        {
            _resumePlayerIdByKey.Clear();
            if (roster == null || roster.Count == 0)
                return;
            int max = 1;
            foreach (var kvp in roster)
            {
                if (kvp.Value <= 1 || string.IsNullOrEmpty(kvp.Key))
                    continue;
                _resumePlayerIdByKey[kvp.Key] = kvp.Value;
                if (kvp.Value > max) max = kvp.Value;
            }
            if (max >= _nextPlayerId)
                _nextPlayerId = max + 1;
            ModLog.Event(LogCat.Session,
                "[ChapterResume] reserved " + _resumePlayerIdByKey.Count + " PlayerId(s) for returning clients (next="
                + _nextPlayerId + ")");
        }

        /// <summary>Host: the PlayerId this stable key held before the chapter teardown, if still free.</summary>
        private bool TryTakeResumePlayerId(string rawStableKey, int provisionalId, out int previousId)
        {
            previousId = 0;
            if (_resumePlayerIdByKey.Count == 0)
                return false;
            string key = ClientStateBackup.SanitizeStableClientKey(rawStableKey);
            if (string.IsNullOrEmpty(key) || !_resumePlayerIdByKey.TryGetValue(key, out int wanted))
                return false;
            _resumePlayerIdByKey.Remove(key);
            if (wanted == provisionalId)
                return false;
            if (wanted <= 1 || wanted == _localPlayerId || HasPeer(wanted))
            {
                ModLog.Warn(LogCat.Session,
                    "[ChapterResume] previous PlayerId " + wanted + " unavailable — keeping p" + provisionalId);
                return false;
            }
            previousId = wanted;
            return true;
        }

        private void ResetWorldIdentityState()
        {
            _resumePlayerIdByKey.Clear();
            _worldResyncedKeys.Clear();
        }
    }
}
