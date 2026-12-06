using System;
using System.Collections.Generic;
using System.Globalization;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Host-authoritative sync for Reoccurring Nightmare's wandering deadly red light anomaly
    /// (<c>test/light_deadly_01_spawn</c> spawned from <c>WhereAmI.checkWhereAmI</c>):
    /// replicates the spawn to clients and streams its host-driven chase position while active.
    /// </summary>
    internal static class NightmareDeadlyLightSync
    {
        internal const string Prefix = "NightmareDeadlyLight:";
        private const string SpawnTag = "NightmareDeadlyLight:S|";
        private const string PosTag = "NightmareDeadlyLight:P|";
        private const string DespawnTag = "NightmareDeadlyLight:D|";

        private static int _nextId; // reset-in: Reset
        private static readonly Dictionary<int, ClientFollower> _clientFollowers = new Dictionary<int, ClientFollower>(); // reset-in: Reset

        internal static void Reset()
        {
            _nextId = 0;
            foreach (var kv in _clientFollowers)
            {
                if (kv.Value != null && kv.Value.gameObject != null)
                    UnityEngine.Object.Destroy(kv.Value.gameObject);
            }
            _clientFollowers.Clear();
        }

        internal static void AttachHost(GameObject go, Vector3 pos, Quaternion rot)
        {
            if (go == null || !NetGuard.ConnectedHost(out LanNetworkManager net))
                return;
            int id = ++_nextId;
            HostTracker tracker = go.AddComponent<HostTracker>();
            tracker.SyncId = id;
            tracker.LastSentPos = pos;

            var inv = CultureInfo.InvariantCulture;
            string payload = SpawnTag
                + id.ToString(inv) + "|"
                + pos.x.ToString("0.##", inv) + "|"
                + pos.y.ToString("0.##", inv) + "|"
                + pos.z.ToString("0.##", inv) + "|"
                + rot.eulerAngles.y.ToString("0.##", inv);
            var msg = new PlayerSpecialMessage { Method = payload };
            net.Broadcast(NetMessageType.PlayerSpecial, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
            ModRuntime.LegacyInfo($"[Nightmare] Deadly light #{id} spawned at {pos} — broadcast to peers");
        }

        internal static bool TryApplyClientMessage(string method)
        {
            if (string.IsNullOrEmpty(method) || !method.StartsWith(Prefix, StringComparison.Ordinal))
                return false;

            if (method.StartsWith(SpawnTag, StringComparison.Ordinal))
            {
                ApplyClientSpawn(method.Substring(SpawnTag.Length));
                return true;
            }
            if (method.StartsWith(PosTag, StringComparison.Ordinal))
            {
                ApplyClientPos(method.Substring(PosTag.Length));
                return true;
            }
            if (method.StartsWith(DespawnTag, StringComparison.Ordinal))
            {
                ApplyClientDespawn(method.Substring(DespawnTag.Length));
                return true;
            }
            return false;
        }

        private static void ApplyClientSpawn(string body)
        {
            if (Core.loadingGame || !LanNetworkManager.ClientCanApplyWorldBulk())
                return;
            string[] parts = body.Split('|');
            var inv = CultureInfo.InvariantCulture;
            if (parts.Length != 5
                || !int.TryParse(parts[0], NumberStyles.Integer, inv, out int id)
                || !float.TryParse(parts[1], NumberStyles.Float, inv, out float x)
                || !float.TryParse(parts[2], NumberStyles.Float, inv, out float y)
                || !float.TryParse(parts[3], NumberStyles.Float, inv, out float z)
                || !float.TryParse(parts[4], NumberStyles.Float, inv, out float rotY))
                return;

            if (_clientFollowers.TryGetValue(id, out ClientFollower existing) && existing != null)
            {
                existing.TargetPos = new Vector3(x, y, z);
                return;
            }

            Vector3 pos = new Vector3(x, y, z);
            bool prevNet = TraverseHack.GetExplicitFlag();
            TraverseHack.SetExplicitFlag(true);
            GameObject go;
            try
            {
                go = Core.AddPrefab(NightmareDailySpawnPatch.DeadlyLightPath, pos, Quaternion.Euler(90f, rotY, 0f), null);
            }
            finally
            {
                TraverseHack.SetExplicitFlag(prevNet);
            }
            if (go == null)
                return;

            ClientFollower follower = go.AddComponent<ClientFollower>();
            follower.SyncId = id;
            follower.TargetPos = pos;
            _clientFollowers[id] = follower;
            ModRuntime.LegacyInfo($"[Nightmare] Client spawned deadly light #{id} at {pos}");
        }

        private static void ApplyClientPos(string body)
        {
            string[] parts = body.Split('|');
            var inv = CultureInfo.InvariantCulture;
            if (parts.Length != 4
                || !int.TryParse(parts[0], NumberStyles.Integer, inv, out int id)
                || !float.TryParse(parts[1], NumberStyles.Float, inv, out float x)
                || !float.TryParse(parts[2], NumberStyles.Float, inv, out float y)
                || !float.TryParse(parts[3], NumberStyles.Float, inv, out float z))
                return;

            if (_clientFollowers.TryGetValue(id, out ClientFollower follower) && follower != null)
                follower.TargetPos = new Vector3(x, y, z);
        }

        private static void ApplyClientDespawn(string body)
        {
            var inv = CultureInfo.InvariantCulture;
            if (!int.TryParse(body, NumberStyles.Integer, inv, out int id))
                return;
            if (_clientFollowers.TryGetValue(id, out ClientFollower follower))
            {
                _clientFollowers.Remove(id);
                if (follower != null && follower.gameObject != null)
                    UnityEngine.Object.Destroy(follower.gameObject);
            }
        }

        private sealed class HostTracker : MonoBehaviour
        {
            private const float SendInterval = 0.1f;
            internal int SyncId;
            internal Vector3 LastSentPos;
            private float _nextSendTime;

            private void Update()
            {
                if (Time.unscaledTime < _nextSendTime)
                    return;
                _nextSendTime = Time.unscaledTime + SendInterval;
                if (!NetGuard.ConnectedHost(out LanNetworkManager net))
                    return;
                Vector3 pos = transform.position;
                if ((pos - LastSentPos).sqrMagnitude < 1f)
                    return;
                LastSentPos = pos;

                var inv = CultureInfo.InvariantCulture;
                string payload = PosTag
                    + SyncId.ToString(inv) + "|"
                    + pos.x.ToString("0.##", inv) + "|"
                    + pos.y.ToString("0.##", inv) + "|"
                    + pos.z.ToString("0.##", inv);
                var msg = new PlayerSpecialMessage { Method = payload };
                net.Broadcast(NetMessageType.PlayerSpecial, w => msg.Serialize(w), DeliveryMethod.Unreliable);
            }

            private void OnDestroy()
            {
                if (SyncId <= 0 || !NetGuard.ConnectedHost(out LanNetworkManager net))
                    return;
                var msg = new PlayerSpecialMessage { Method = DespawnTag + SyncId.ToString(CultureInfo.InvariantCulture) };
                net.Broadcast(NetMessageType.PlayerSpecial, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
            }
        }

        private sealed class ClientFollower : MonoBehaviour
        {
            internal int SyncId;
            internal Vector3 TargetPos;

            private void Update()
            {
                Vector3 cur = transform.position;
                Vector3 diff = TargetPos - cur;
                if (diff.sqrMagnitude > 400f * 400f)
                    transform.position = TargetPos;
                else if (diff.sqrMagnitude > 0.01f)
                    transform.position = Vector3.Lerp(cur, TargetPos, Mathf.Clamp01(Time.deltaTime * 12f));
            }

            private void OnDestroy()
            {
                if (_clientFollowers.TryGetValue(SyncId, out ClientFollower cur) && cur == this)
                    _clientFollowers.Remove(SyncId);
            }
        }
    }
}
