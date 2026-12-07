using System;
using System.Collections.Generic;
using System.IO;
using DWMPHorde;
using DWMPHorde.Audio;
using DWMPHorde.Logging;
using DWMPHorde.Sync;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Networking
{
    public sealed partial class LanNetworkManager
    {
        /// <summary>Inbound handlers: Session.</summary>
        private void RegisterSessionHandlers()
        {
            On(NetMessageType.Handshake, HandshakeMessage.Deserialize, m => HandleHandshake(m));
            On(NetMessageType.SessionSettings, SessionSettingsMessage.Deserialize, m => HandleSessionSettings(m));
            On(NetMessageType.DesyncDigest, DesyncDigestMessage.Deserialize, m => Sync.DesyncCheck.ClientOnDigest(this, m));
            On(NetMessageType.DesyncDetailRequest, DesyncDetailRequestMessage.Deserialize,
                m => Sync.DesyncCheck.HostOnDetailRequest(this, _currentReceivePlayerId, m));
            On(NetMessageType.DesyncDetail, DesyncDetailMessage.Deserialize, m => Sync.DesyncCheck.ClientOnDetail(this, m));
            On(NetMessageType.DesyncReport, DesyncReportMessage.Deserialize,
                m => Sync.DesyncCheck.HostOnReport(this, _currentReceivePlayerId, m));
            On(NetMessageType.WorldSession, WorldSessionMessage.Deserialize, m => HandleWorldSession(m));
            On(NetMessageType.SaveSync, SaveSyncMessage.Deserialize, m => HandleSaveSync(m));
            On(NetMessageType.TimeSync, TimeSyncMessage.Deserialize, m => WorldWeatherTimeHandlers.HandleTimeSync(m));
            On(NetMessageType.SleepEndRequest, SleepEndRequestMessage.Deserialize, m => NightHandlers.HandleSleepEndRequest(m));
            On(NetMessageType.AfterNightEndRequest, AfterNightEndRequestMessage.Deserialize, m => NightHandlers.HandleAfterNightEndRequest(m));
            On(NetMessageType.PeerRoster, PeerRosterMessage.Deserialize, m => HandlePeerRoster(m));
            On(NetMessageType.HostHandoff, HostHandoffMessage.Deserialize, m => HandleHostHandoff(m));
            On(NetMessageType.ScenarioSync, ScenarioSyncMessage.Deserialize, m => NightHandlers.HandleScenarioSync(m));
            On(NetMessageType.ScenarioEventFired, ScenarioEventFiredMessage.Deserialize, m => NightHandlers.HandleScenarioEventFired(m));
            On(NetMessageType.FlagSync, FlagSyncMessage.Deserialize, m => FlagHandlers.HandleFlagSync(m));
            On(NetMessageType.DreamSessionBulk, DreamSessionBulkMessage.Deserialize, m => DreamHandlers.HandleDreamSessionBulk(m));
            On(NetMessageType.ClientStateBackup, ClientStateBackupMessage.Deserialize, m => HandleClientStateBackup(m));
            On(NetMessageType.PartyCharacter, PartyCharacterMessage.Deserialize, m => SaveHandlers.HandlePartyCharacter(m));
            On(NetMessageType.GameEventsBulk, GameEventsBulkMessage.Deserialize, m => GameEventHandlers.HandleGameEventsBulk(m));
            On(NetMessageType.HideoutUpgrade, HideoutUpgradeMessage.Deserialize, m => ContainerLootHandlers.HandleHideoutUpgrade(m));
            On(NetMessageType.JournalBulkSync, JournalBulkSyncMessage.Deserialize, m => JournalHandlers.HandleJournalBulkSync(m));
            On(NetMessageType.ContainerStateRequest, ContainerStateRequestMessage.Deserialize, m => ContainerDeathDropHandlers.HandleContainerStateRequest(m));
            On(NetMessageType.WorkbenchCraft, WorkbenchCraftMessage.Deserialize, m => Patches.NightmareWorkbenchCraftPatch.Receive(this, m));
            On(NetMessageType.ContainerStateSync, ContainerStateSyncMessage.Deserialize, m => ContainerPendingHandlers.HandleContainerStateSync(m));
            On(NetMessageType.ContainerTakeDenied, ContainerTakeDeniedMessage.Deserialize, m => ContainerLootHandlers.HandleContainerTakeDenied(m));
            On(NetMessageType.ReputationSync, ReputationSyncMessage.Deserialize, m => ContainerLootHandlers.HandleReputationSync(m));
            On(NetMessageType.WeatherSync, WeatherSyncMessage.Deserialize, m => WorldWeatherTimeHandlers.HandleWeatherSync(m));
            On(NetMessageType.FlagBulkSync, FlagBulkSyncMessage.Deserialize, m => FlagHandlers.HandleFlagBulkSync(m));
            On(NetMessageType.ReputationBulkSync, ReputationBulkSyncMessage.Deserialize, m => BulkSyncHandlers.HandleReputationBulkSync(m));
            On(NetMessageType.ScenarioStateSync, ScenarioSyncMessage.Deserialize, m => BulkSyncHandlers.HandleScenarioStateSync(m));
            On(NetMessageType.ScenarioStateBulk, ScenarioStateBulkMessage.Deserialize, m => BulkSyncHandlers.HandleScenarioStateBulk(m));
            On(NetMessageType.HideoutStateSync, HideoutStateSyncMessage.Deserialize, m => BulkSyncHandlers.HandleHideoutStateSync(m));
            On(NetMessageType.WorkbenchLevelSync, WorkbenchLevelMessage.Deserialize, m => BulkSyncHandlers.HandleWorkbenchLevelSync(m));
            On(NetMessageType.MapStateSync, MapStateSyncMessage.Deserialize, m => BulkSyncHandlers.HandleMapStateSync(m));
            On(NetMessageType.PlayerSkillsSync, PlayerSkillsSyncMessage.Deserialize, m => BulkSyncHandlers.HandlePlayerSkillsSync(m));
            On(NetMessageType.WorldSaveBegin, WorldSaveBeginMessage.Deserialize, m => _worldSaveShare?.HandleBegin(m));
            On(NetMessageType.WorldSaveChunk, WorldSaveChunkMessage.Deserialize, m => _worldSaveShare?.HandleChunk(m));
            On(NetMessageType.WorldSaveEnd, WorldSaveEndMessage.Deserialize, m => _worldSaveShare?.HandleEnd(m));
            On(NetMessageType.WorldRequest, WorldRequestMessage.Deserialize, m => HandleWorldRequest(m));
            On(NetMessageType.HostWorldReady, HostWorldReadyMessage.Deserialize, m => HandleHostWorldReady(m));
            OnRaw(NetMessageType.ChatMessage, reader =>
            {
                var chat = ChatMessagePayload.Deserialize(reader);
                if (_role == NetworkRole.Host && _currentReceivePlayerId > 0)
                {
                    chat.SenderId = _currentReceivePlayerId;
                    chat.SenderName = PlayerNames.ForRoster(this, _currentReceivePlayerId);
                }
                // Sanitize peer input (Yokyy had no length/content clamp)
                if (chat.Message != null && chat.Message.Length > 160)
                    chat.Message = chat.Message.Substring(0, 160);
                if (chat.SenderName != null && chat.SenderName.Length > 32)
                    chat.SenderName = chat.SenderName.Substring(0, 32);
                // Skip echo of our own send (we already drew locally)
                if (chat.SenderId != _localPlayerId)
                {
                    // A HUD failure must not cost the other peers the relay below.
                    try { ChatHud.OnRemote(chat); }
                    catch (System.Exception ex)
                    {
                        ModLog.Warn(LogCat.Network, "ChatHud.OnRemote failed: " + ex.Message);
                    }
                }
                // Relay the sanitised, host-stamped body, not the raw payload (client-claimed
                // SenderId, no length clamp).
                if (_role == NetworkRole.Host && _currentReceivePlayerId > 0)
                    chat.Serialize(BeginRelayStamped());
            });
            OnRaw(NetMessageType.VoiceData, reader =>
            {
                var voice = VoiceDataMessage.Deserialize(reader);
                if (_role == NetworkRole.Host && _currentReceivePlayerId > 0)
                {
                    int sender = _currentReceivePlayerId;
                    voice.PlayerId = sender;
                    Audio.VoiceChatService.OnVoiceData(voice);
                    SuppressRelay();
                    RelayVoiceToAudiblePeers(sender, ref voice);
                    return;
                }
                Audio.VoiceChatService.OnVoiceData(voice);
            });
        }

        private static VoiceDataMessage _voiceRelayOut; // process-scoped: voice packet being routed to audible peers
        private static readonly Action<NetWriter> WriteVoiceRelayOut = w => _voiceRelayOut.Serialize(w); // process-scoped: cached writer

        /// <summary>
        /// Host: route a client's 50 Hz voice frame only to peers who can actually hear it
        /// (skipping LoadingWorld peers and distant non-walkie peers, while preserving full proximity,
        /// walkie, nearby-radio, and spectator audibility).
        /// </summary>
        private void RelayVoiceToAudiblePeers(int senderId, ref VoiceDataMessage voice)
        {
            IPeerTable peers = Peers;
            IReadOnlyList<int> ids = peers.Ids;
            if (ids.Count == 0)
                return;

            bool isWalkie = (voice.Flags & VoiceDataMessage.FlagWalkie) != 0;
            bool endOfSpurt = (voice.Flags & VoiceDataMessage.FlagEndOfSpurt) != 0;
            bool hasTalkerPos = TryGetPeerPositionForRouting(senderId, out Vector3 talkerPos);
            VoiceProjection proj = (VoiceProjection)VoiceDataMessage.UnpackProjection(voice.Flags);
            float hostScale = Mathf.Clamp((Config.ModConfig.VoiceMaxDistance?.Value ?? 2000f) / 2000f, 0.25f, 4f);
            float maxDist = VoiceCodec.ProfileFor(proj).MaxDist * Mathf.Max(hostScale, 1.5f) + 400f;
            float maxDistSq = maxDist * maxDist;

            // Build the framed voice packet once in the pooled writer.
            _voiceRelayOut = voice;
            NetWriter packet = BuildPacket(NetMessageType.VoiceData, WriteVoiceRelayOut);
            _voiceRelayOut = default;
            try
            {
                byte[] buf = packet.RawBuffer;
                int len = packet.Length;
                for (int i = 0; i < ids.Count; i++)
                {
                    int peerId = ids[i];
                    if (peerId == senderId || !peers.IsRoutable(peerId) || IsRejectedPeer(peerId)
                        || _session.Link.LoadingWorld.Contains(peerId))
                        continue;

                    if (!endOfSpurt && hasTalkerPos && !CanPeerHearVoice(peerId, talkerPos, maxDistSq, isWalkie))
                        continue;

                    peers.Send(peerId, buf, len, DeliveryMethod.Unreliable);
                }
            }
            finally
            {
                ReturnPacket(packet);
            }
        }

        /// <summary>
        /// Host: route the host's own 50 Hz voice frame only to peers who can actually hear it
        /// (same earshot/walkie/spectator rules as client voice relays, skipping LoadingWorld peers).
        /// </summary>
        internal void SendHostVoiceToAudiblePeers(Action<NetWriter> writeBody, byte flags)
        {
            if (_role != NetworkRole.Host)
            {
                Broadcast(NetMessageType.VoiceData, writeBody, DeliveryMethod.Unreliable);
                return;
            }
            if (Sync.PersonalPads.BlocksSend(NetMessageType.VoiceData, _role))
                return;

            IPeerTable peers = Peers;
            IReadOnlyList<int> ids = peers.Ids;
            if (ids.Count == 0)
                return;

            bool isWalkie = (flags & VoiceDataMessage.FlagWalkie) != 0;
            bool endOfSpurt = (flags & VoiceDataMessage.FlagEndOfSpurt) != 0;
            bool hasTalkerPos = Player.Instance != null;
            Vector3 talkerPos = hasTalkerPos ? Player.Instance.transform.position : Vector3.zero;
            VoiceProjection proj = (VoiceProjection)VoiceDataMessage.UnpackProjection(flags);
            float hostScale = Mathf.Clamp((Config.ModConfig.VoiceMaxDistance?.Value ?? 2000f) / 2000f, 0.25f, 4f);
            float maxDist = VoiceCodec.ProfileFor(proj).MaxDist * Mathf.Max(hostScale, 1.5f) + 400f;
            float maxDistSq = maxDist * maxDist;

            NetWriter packet = BuildPacket(NetMessageType.VoiceData, writeBody);
            try
            {
                byte[] buf = packet.RawBuffer;
                int len = packet.Length;
                for (int i = 0; i < ids.Count; i++)
                {
                    int peerId = ids[i];
                    if (!peers.IsRoutable(peerId) || IsRejectedPeer(peerId)
                        || _session.Link.LoadingWorld.Contains(peerId))
                        continue;

                    if (!endOfSpurt && hasTalkerPos && !CanPeerHearVoice(peerId, talkerPos, maxDistSq, isWalkie))
                        continue;

                    peers.Send(peerId, buf, len, DeliveryMethod.Unreliable);
                }
            }
            finally
            {
                ReturnPacket(packet);
            }
        }

        private bool TryGetPeerPositionForRouting(int playerId, out Vector3 pos)
        {
            if (RemoteProxies.TryGetValue(playerId, out var proxy) && proxy != null)
            {
                pos = proxy.transform.position;
                return true;
            }
            return PlayerPositionManager.TryGetRemote(playerId, out pos, out _, maxAge: 10f);
        }

        private bool CanPeerHearVoice(int peerId, Vector3 talkerPos, float proxDistSq, bool isWalkie)
        {
            // Dead or spectating peers may be listening at a distant teammate's position.
            if (DeathStateTracker.IsRemoteDown(peerId))
                return true;
            if (RemoteProxies.TryGetValue(peerId, out var proxy) && proxy != null)
            {
                if (proxy.RemoteSpectating)
                    return true;
                if (proxy.CachedCharBase != null && (!proxy.CachedCharBase.alive || proxy.CachedCharBase.invisible))
                    return true;
            }
            if (!TryGetPeerPositionForRouting(peerId, out Vector3 peerPos))
                return true;

            float dx = peerPos.x - talkerPos.x;
            float dz = peerPos.z - talkerPos.z;
            if (dx * dx + dz * dz <= proxDistSq)
                return true;

            if (!isWalkie)
                return false;

            // Own walkie is live.
            if (RemotePlayers.TryGetValue(peerId, out var peerState) && peerState != null
                && WalkieStates.Live(peerState.WalkieState))
                return true;

            // Near another live walkie carrier (host or another remote peer).
            const float nearRadioMarginSq = 620f * 620f; // NearRadioRange (320) + generous margin
            if (WalkieStates.Live(Audio.VoiceChatService.LocalWalkieState) && Player.Instance != null)
            {
                Vector3 hp = Player.Instance.transform.position;
                float hdx = peerPos.x - hp.x;
                float hdz = peerPos.z - hp.z;
                if (hdx * hdx + hdz * hdz <= nearRadioMarginSq)
                    return true;
            }
            foreach (var kv in RemotePlayers)
            {
                if (kv.Key == peerId || kv.Value == null || !WalkieStates.Live(kv.Value.WalkieState))
                    continue;
                if (TryGetPeerPositionForRouting(kv.Key, out Vector3 carrierPos))
                {
                    float cdx = peerPos.x - carrierPos.x;
                    float cdz = peerPos.z - carrierPos.z;
                    if (cdx * cdx + cdz * cdz <= nearRadioMarginSq)
                        return true;
                }
            }
            return false;
        }
    }
}
