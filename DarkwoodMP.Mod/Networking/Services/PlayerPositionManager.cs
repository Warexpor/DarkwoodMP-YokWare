using System.Collections.Generic;
using UnityEngine;

namespace DWMPHorde.Networking
{
    public static class PlayerPositionManager
    {
        private struct RemotePlayerState
        {
            public Vector3 Position;
            public float RotY;
            public float LastUpdateTime;
        }

        private static Vector3 _hostPos;
        private static readonly Dictionary<int, RemotePlayerState> _remotePlayers = new Dictionary<int, RemotePlayerState>();

        public static void ReportHostPosition(Vector3 pos)
        {
            _hostPos = pos;
        }

        public static void UpdateRemotePlayer(int playerId, Vector3 pos, float rotY)
        {
            _remotePlayers[playerId] = new RemotePlayerState
            {
                Position = pos,
                RotY = rotY,
                LastUpdateTime = Time.time
            };
        }

        /// <summary>Last known remote pose if updated within maxAge seconds.</summary>
        public static bool TryGetRemote(int playerId, out Vector3 pos, out float rotY, float maxAge = 8f)
        {
            pos = default;
            rotY = 0f;
            if (!_remotePlayers.TryGetValue(playerId, out RemotePlayerState st))
                return false;
            if (Time.time - st.LastUpdateTime > maxAge)
                return false;
            pos = st.Position;
            rotY = st.RotY;
            return true;
        }

        public static bool HasRemotePlayer
        {
            get
            {
                if (_remotePlayers.Count == 0) return false;
                float now = Time.time;
                foreach (var kvp in _remotePlayers)
                    if (now - kvp.Value.LastUpdateTime < 3f)
                        return true;
                return false;
            }
        }

        /// <summary>Get all remote player positions (stale entries excluded).</summary>
        public static IEnumerable<Vector3> GetAllRemotePositions()
        {
            foreach (var sample in FreshRemoteSamples())
                yield return sample.Value;
        }

        internal static IEnumerable<KeyValuePair<int, Vector3>> FreshRemoteSamples()
        {
            float now = Time.time;
            foreach (var kvp in _remotePlayers)
            {
                if (now - kvp.Value.LastUpdateTime < 3f)
                    yield return new KeyValuePair<int, Vector3>(kvp.Key, kvp.Value.Position);
            }
        }

        /// <summary>
        /// Any fresh remote (the <see cref="GetAllRemotePositions"/> set) within <paramref name="range"/>
        /// of <paramref name="at"/> on both axes: x against x, z against the grid's y (WorldGrid node
        /// positions are XZ in a Vector2). No iterator: called per grid node.
        /// </summary>
        public static bool AnyFreshRemoteNear(Vector2 at, float range)
        {
            float now = Time.time;
            foreach (var kvp in _remotePlayers)
            {
                if (now - kvp.Value.LastUpdateTime >= 3f) continue;
                Vector3 p = kvp.Value.Position;
                if (Mathf.Abs(p.x - at.x) <= range && Mathf.Abs(p.z - at.y) <= range)
                    return true;
            }
            return false;
        }

        public static Vector3 GetNearestPlayerPosition(Vector3 fromPos)
        {
            Vector3 nearest = _hostPos;
            float nearestSq = Vector3.SqrMagnitude(_hostPos - fromPos);
            foreach (var kvp in _remotePlayers)
            {
                if ((Time.time - kvp.Value.LastUpdateTime) >= 3f) continue;
                float d = Vector3.SqrMagnitude(kvp.Value.Position - fromPos);
                if (d < nearestSq)
                {
                    nearest = kvp.Value.Position;
                    nearestSq = d;
                }
            }
            return nearest;
        }

        /// <summary>Returns true if any player (host or remote) is within sqrDist of fromPos (XZ).</summary>
        public static bool IsAnyPlayerWithinSq(Vector3 fromPos, float sqrDist)
        {
            float dxh = _hostPos.x - fromPos.x;
            float dzh = _hostPos.z - fromPos.z;
            if (dxh * dxh + dzh * dzh < sqrDist) return true;
            foreach (var kvp in _remotePlayers)
            {
                if ((Time.time - kvp.Value.LastUpdateTime) >= 3f) continue;
                Vector3 p = kvp.Value.Position;
                float dx = p.x - fromPos.x;
                float dz = p.z - fromPos.z;
                if (dx * dx + dz * dz < sqrDist) return true;
            }
            return false;
        }

        /// <summary>Returns true if any remote player is within sqrDist of fromPos (XZ).</summary>
        public static bool IsAnyRemoteWithinSq(Vector3 fromPos, float sqrDist)
        {
            float now = Time.time;
            foreach (var kvp in _remotePlayers)
            {
                if (now - kvp.Value.LastUpdateTime >= 3f) continue;
                Vector3 p = kvp.Value.Position;
                float dx = p.x - fromPos.x;
                float dz = p.z - fromPos.z;
                if (dx * dx + dz * dz < sqrDist) return true;
            }
            return false;
        }

        public static float SqrDistanceToNearestPlayer(Vector3 fromPos)
        {
            float dxh = _hostPos.x - fromPos.x;
            float dzh = _hostPos.z - fromPos.z;
            float d = dxh * dxh + dzh * dzh;
            foreach (var kvp in _remotePlayers)
            {
                if ((Time.time - kvp.Value.LastUpdateTime) >= 3f) continue;
                Vector3 p = kvp.Value.Position;
                float dx = p.x - fromPos.x;
                float dz = p.z - fromPos.z;
                float dr = dx * dx + dz * dz;
                if (dr < d) d = dr;
            }
            return d;
        }

        public static void RemovePlayer(int playerId)
        {
            _remotePlayers.Remove(playerId);
            Audio.VoiceChatService.RemoveSpeaker(playerId);
        }

        public static void Clear()
        {
            _remotePlayers.Clear();
            _hostPos = Vector3.zero;
        }
    }
}
