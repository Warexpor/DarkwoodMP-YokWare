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
        /// <summary>
        /// Message types whose content is the sender's own presence / presentation, not something the
        /// host validates. If the host's local apply of these throws (proxy not built yet, scene
        /// mid-load) the other peers should still get them. Every other forwardable type is a world
        /// mutation the host must have applied before telling anyone else.
        /// </summary>
        private static readonly HashSet<NetMessageType> _senderAuthoritativeRelay = new HashSet<NetMessageType> // process-scoped: constant type set
        {
            NetMessageType.PlayerLightState,
            NetMessageType.PlayerAnimation,
            NetMessageType.PlayerAnimLibrary,
            NetMessageType.PlayerEffectSync,
            NetMessageType.PlayerAudio,
            NetMessageType.PlayerFiredWeapon,
            NetMessageType.PlayerBurning,
            NetMessageType.BulletImpact,
            NetMessageType.GasTrailSpawn,
        };


        /// <summary>
        /// High-rate or ephemeral relayed message types that peers still downloading/loading the world
        /// cannot apply (sticky state is replayed once ready via ReplayStickyPlayerStateTo).
        /// </summary>
        private static readonly HashSet<NetMessageType> _skipLoadingRelay = new HashSet<NetMessageType> // process-scoped: constant type set
        {
            NetMessageType.DragSync,
            NetMessageType.CoHold,
            NetMessageType.DoorSwing,
            NetMessageType.PlayerAudio,
            NetMessageType.PlayerAnimation,
            NetMessageType.PlayerEffectSync,
            NetMessageType.PlayerFiredWeapon,
            NetMessageType.PlayerBurning,
            NetMessageType.BulletImpact,
            NetMessageType.GasTrailSpawn,
        };

        private static long StickyKey(int playerId, NetMessageType type)
            => ((long)playerId << 8) | (byte)type;

        /// <summary>Host: forget a leaver's cached presentation state.</summary>
        private void ClearStickyPlayerPayloads(int playerId)
        {
            _session.StickyPlayerPayloads.Remove(StickyKey(playerId, NetMessageType.PlayerLightState));
            _session.StickyPlayerPayloads.Remove(StickyKey(playerId, NetMessageType.PlayerAnimLibrary));
            _session.StickyPlayerPayloads.Remove(StickyKey(playerId, NetMessageType.PlayerEffectSync));
        }

        /// <summary>
        /// Host → late joiner: every other client's last light state, anim library and effect state, wrapped
        /// the same way live relays are (RemotePlayerForward) so the joiner attributes them to the right proxy.
        /// </summary>
        private void ReplayStickyPlayerStateTo(int joinerId)
        {
            if (_session.StickyPlayerPayloads.Count == 0)
                return;
            foreach (var kv in _session.StickyPlayerPayloads)
            {
                int origin = (int)(kv.Key >> 8);
                var innerType = (NetMessageType)(byte)(kv.Key & 0xFF);
                if (origin == joinerId || origin <= 1 || !HasPeer(origin) || kv.Value == null)
                    continue;
                var fwd = new RemotePlayerForwardMessage
                {
                    OriginalPlayerId = origin,
                    InnerType = (byte)innerType,
                    InnerPayload = kv.Value
                };
                SendToPlayer(joinerId, NetMessageType.RemotePlayerForward,
                    w => fwd.Serialize(w), DeliveryMethod.ReliableOrdered);
            }
        }

        /// <summary>Inbound handler per message type (deserialize + handle), filled once in Awake.</summary>
        private readonly Dictionary<NetMessageType, Action<NetReader>> _inboundHandlers =
            new Dictionary<NetMessageType, Action<NetReader>>();

        /// <summary>Recycled reader for inbound packet dispatch (eliminates per-packet NetReader/byte[] allocs).</summary>
        private readonly NetReader _inboundReader = new NetReader();

        /// <summary>Recycled writer for host-stamped relays (eliminates per-packet NetWriter/CopyData allocs).</summary>
        private NetWriter _relayWriter = new NetWriter();
        private bool _hasRelayOverride;

        /// <summary>Register a typed handler: the body is deserialized, then handed over.</summary>
        private void On<T>(NetMessageType type, Func<NetReader, T> deserialize, Action<T> handle)
            => OnRaw(type, reader => handle(deserialize(reader)));

        /// <summary>Register a handler that works on the raw reader (stamping, custom relay).</summary>
        private void OnRaw(NetMessageType type, Action<NetReader> handle)
        {
            if (_inboundHandlers.ContainsKey(type))
                throw new InvalidOperationException("Duplicate inbound handler for " + type);
            _inboundHandlers[type] = handle;
        }

        /// <summary>Message types the dispatcher handles (tests / diagnostics).</summary>
        internal ICollection<NetMessageType> HandledMessageTypes => _inboundHandlers.Keys;

        private void RegisterInboundHandlers()
        {
            _inboundHandlers.Clear();
            RegisterSessionHandlers();
            RegisterCombatHandlers();
            RegisterPlayersHandlers();
            RegisterWorldHandlers();
            RegisterDialogueDreamHandlers();
        }

        /// <summary>Delivery method of the message being dispatched (relays keep it).</summary>
        private DeliveryMethod _currentReceiveMethod = DeliveryMethod.ReliableOrdered;

        /// <summary>Delivery method of the message being dispatched; ReliableOrdered outside dispatch.</summary>
        internal DeliveryMethod CurrentReceiveMethod => _currentReceiveMethod;

        /// <summary>
        /// Host: the generic relay forwards this re-serialised, sender-stamped body instead of the raw
        /// client payload (which could claim another player's id). Uses a recycled writer so hot relays
        /// (DragSync, CoHold, DoorSwing) do not allocate per packet.
        /// </summary>
        private void RelayStamped(Action<NetWriter> write)
        {
            _relayWriter.Reset();
            write(_relayWriter);
            _hasRelayOverride = true;
        }

        /// <summary>Begin writing a host-stamped relay payload directly into the recycled writer.</summary>
        private NetWriter BeginRelayStamped()
        {
            _relayWriter.Reset();
            _hasRelayOverride = true;
            return _relayWriter;
        }

        /// <summary>
        /// Relays keep unreliable streams unreliable: re-sending a 30 Hz sample stream reliably would
        /// queue every reliable event behind stale samples on a lossy link.
        /// </summary>
        internal static DeliveryMethod RelayMethodFor(DeliveryMethod inbound)
            => inbound == DeliveryMethod.Unreliable || inbound == DeliveryMethod.Sequenced
                ? inbound
                : DeliveryMethod.ReliableOrdered;

        /// <summary>
        /// Host gate run before any handler: traffic from a refused peer, gameplay traffic from a peer
        /// that has not completed its Handshake, and host-only types sent by a client are dropped.
        /// </summary>
        private bool HostAcceptsInbound(NetMessageType type)
        {
            if (_role != NetworkRole.Host)
                return true;
            string why = null;
            if (_currentReceivePlayerId <= 0)
                why = "unknown peer";
            else if (_session.Link.Rejected.Contains(_currentReceivePlayerId))
                why = "refused peer";
            else if (type != NetMessageType.Handshake && !_session.Link.Handshaked.Contains(_currentReceivePlayerId))
                why = "no handshake yet";
            else if (_hostOnlyTypes.Contains(type))
                why = "host-only type";
            if (why == null)
                return true;
            if (NetLogThrottle.ShouldLog("inbound-gate:" + (int)type + ":" + _currentReceivePlayerId, 10f, out int dropped))
                ModLog.Warn(LogCat.Network,
                    "Dropping " + type + " from p" + _currentReceivePlayerId + " (" + why + ")"
                    + NetLogThrottle.SuppressedSuffix(dropped));
            return false;
        }

        /// <summary>Shared LAN/Steam inbound dispatch (type + body slice after framing byte).</summary>
        private void ProcessInboundMessage(NetMessageType type, byte[] buffer, int offset, int length, DeliveryMethod inboundMethod)
        {
            // Per-message state is set here and cleared on the way out, whatever happens, so nothing a
            // handler (or code running outside dispatch) leaves behind applies to the next packet, and
            // CurrentReceivePlayerId is never a stale sender outside dispatch.
            _suppressForwardThisMessage = false;
            _hasRelayOverride = false;
            _currentReceiveMethod = inboundMethod;
            if (_role == NetworkRole.Client)
                _lastHostRxAt = Time.unscaledTime;
            try
            {
                if (!HostAcceptsInbound(type))
                    return;
                if (!DispatchAndDecideRelay(type, buffer, offset, length, out byte[] relayBuf, out int relayOffset, out int relayLen))
                    return;
                RelayToOtherClients(type, relayBuf, relayOffset, relayLen, inboundMethod);
            }
            finally
            {
                _suppressForwardThisMessage = false;
                _hasRelayOverride = false;
                if (_relayWriter.Capacity > MaxKeptPacketBytes)
                    _relayWriter = new NetWriter();
                _currentReceiveMethod = DeliveryMethod.ReliableOrdered;
                _currentReceivePlayerId = -1;
                _currentReceivePeer = null;
            }
        }

        /// <summary>
        /// Runs the handler and decides the relay. Host relay of a client message is independent of the
        /// host's local apply only for sender-authoritative presence; for everything else a handler
        /// that threw means the host never applied the mutation, so fanning it out would desync the
        /// clients from the host. A packet we could not parse (InvalidDataException) or no handler
        /// claimed is never relayed, and a handler that asked to swallow the forward
        /// (_suppressForwardThisMessage) is honored.
        /// </summary>
        private bool DispatchAndDecideRelay(NetMessageType type, byte[] buffer, int offset, int length,
            out byte[] relayBuf, out int relayOffset, out int relayLen)
        {
            bool relay = true;
            relayBuf = buffer;
            relayOffset = offset;
            relayLen = length;
            NetworkApplyGuard.Enter();
            try
            {
                try
                {
                    if (_inboundHandlers.TryGetValue(type, out Action<NetReader> handle))
                    {
                        _inboundReader.Reset(buffer, offset, length);
                        handle(_inboundReader);
                    }
                    else
                    {
                        relay = false;
                        if (NetLogThrottle.ShouldLog("unhandled:" + (int)type, 10f, out int dropped))
                            ModLog.Warn(LogCat.Network,
                                "Unhandled message type: " + type + " (" + (int)type + ")"
                                + NetLogThrottle.SuppressedSuffix(dropped));
                    }
                }
                catch (InvalidDataException ex)
                {
                    relay = false;
                    if (NetLogThrottle.ShouldLog("malformed:" + (int)type + ":" + _currentReceivePlayerId, 5f, out int dropped))
                        ModLog.Warn(
                            LogCat.Network,
                            "Rejected malformed " + type + " packet from p"
                            + _currentReceivePlayerId + " (" + length
                            + " bytes): " + ex.Message + NetLogThrottle.SuppressedSuffix(dropped));
                }
                catch (Exception ex)
                {
                    // One bad handler must not escape PollEvents (aborts the frame for every
                    // peer) or the Steam poll loop.
                    if (_role == NetworkRole.Host && !_senderAuthoritativeRelay.Contains(type))
                        relay = false;
                    // Built only when it will be logged: ex.ToString() per packet was the hot cost.
                    if (NetLogThrottle.ShouldLog("dispatch-ex:" + (int)type, 5f, out int dropped))
                        ModLog.Warn(
                            LogCat.Network,
                            "Handler for " + type + " from p" + _currentReceivePlayerId
                            + " threw (" + length + " bytes)"
                            + (relay ? "" : " — not relayed") + ": " + ex
                            + NetLogThrottle.SuppressedSuffix(dropped));
                }
            }
            finally
            {
                NetworkApplyGuard.Exit();
            }

            if (_suppressForwardThisMessage)
                relay = false;
            if (_hasRelayOverride)
            {
                relayBuf = _relayWriter.RawBuffer;
                relayOffset = 0;
                relayLen = _relayWriter.Length;
            }
            return relay;
        }

        /// <summary>Host: fan a client message out to the other clients (3+ players).</summary>
        private void RelayToOtherClients(NetMessageType type, byte[] bodyBuf, int bodyOffset, int bodyLen, DeliveryMethod inboundMethod)
        {
            int sender = _currentReceivePlayerId;
            if (_role != NetworkRole.Host || sender <= 0)
                return;

            // Sticky per-client presentation state, replayed to later joiners (copied out of the
            // transient packet slice only on these infrequent state changes).
            if (sender > 1 && (type == NetMessageType.PlayerLightState
                || type == NetMessageType.PlayerAnimLibrary
                || type == NetMessageType.PlayerEffectSync))
            {
                byte[] copy = new byte[bodyLen];
                if (bodyLen > 0)
                    Buffer.BlockCopy(bodyBuf, bodyOffset, copy, 0, bodyLen);
                _session.StickyPlayerPayloads[StickyKey(sender, type)] = copy;
            }

            if (!_forwardableMap.TryGetValue(type, out var fwdKind))
                return;
            DeliveryMethod method = RelayMethodFor(inboundMethod);
            bool skipLoading = _skipLoadingRelay.Contains(type);
            // The body is written by kept delegates from these fields (no closure per relay): the
            // packet is built before anything is sent, and a writer here never sends itself.
            if (fwdKind == ForwardableKind.Direct)
            {
                // PutRaw is already the message body; a length prefix would break deserializers.
                _relayRawBuf = bodyBuf;
                _relayRawOffset = bodyOffset;
                _relayRawLen = bodyLen;
                try { SendToAllExcept(sender, type, WriteRelayRaw, method, skipLoadingPeers: skipLoading); }
                finally
                {
                    _relayRawBuf = null;
                    _relayRawOffset = 0;
                    _relayRawLen = 0;
                }
            }
            else
            {
                _relayFwdSender = sender;
                _relayFwdType = (byte)type;
                _relayRawBuf = bodyBuf;
                _relayRawOffset = bodyOffset;
                _relayRawLen = bodyLen;
                try { SendToAllExcept(sender, NetMessageType.RemotePlayerForward, WriteRelayForward, method, skipLoadingPeers: skipLoading); }
                finally
                {
                    _relayFwdSender = 0;
                    _relayFwdType = 0;
                    _relayRawBuf = null;
                    _relayRawOffset = 0;
                    _relayRawLen = 0;
                }
            }
        }

        private static byte[] _relayRawBuf; // process-scoped: body slice RelayToOtherClients is writing
        private static int _relayRawOffset; // process-scoped: offset in _relayRawBuf
        private static int _relayRawLen; // process-scoped: length in _relayRawBuf
        private static int _relayFwdSender; // process-scoped: original sender id for RemotePlayerForward
        private static byte _relayFwdType; // process-scoped: inner type for RemotePlayerForward
        private static readonly Action<NetWriter> WriteRelayRaw = w => w.PutRaw(_relayRawBuf, _relayRawOffset, _relayRawLen); // process-scoped: cached writer
        private static readonly Action<NetWriter> WriteRelayForward = w => RemotePlayerForwardMessage.WriteSlice(w, _relayFwdSender, _relayFwdType, _relayRawBuf, _relayRawOffset, _relayRawLen); // process-scoped: cached writer
    }
}
