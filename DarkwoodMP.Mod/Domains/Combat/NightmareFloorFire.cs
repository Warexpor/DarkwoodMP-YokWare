using System.Collections.Generic;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    internal static class NightmareFloorFire
    {
        private const string Prefab = "particles/fire_flamesv2_campfire";
        private static uint _nextId; // process-scoped: monotonic identity for host-created fires
        private static readonly Dictionary<uint, LiveFire> Fires = new(); // reset-in: Reset

        private sealed class LiveFire
        {
            public GameObject Object;
            public NightmareFloorFireMessage State;
            public float ExpiresAt;
        }

        internal static void Reset() => Fires.Clear();

        internal static void SpawnFromImpact(LanNetworkManager net, Vector3 at, int actorId)
        {
            var state = new NightmareFloorFireMessage
            {
                Id = ++_nextId,
                ActorId = actorId,
                X = at.x,
                Y = at.y,
                Z = at.z,
                Scale = Random.Range(0.3f, 0.4f),
                Remaining = 14f + Random.value * 4f,
                Fade = 5f + Random.value
            };
            if (Spawn(state))
                net.Broadcast(NetMessageType.NightmareFloorFire, state.Serialize, DeliveryMethod.ReliableOrdered);
        }

        internal static void Receive(NightmareFloorFireMessage state)
        {
            if (InstalledGame.IsNightmare && LanNetworkManager.ClientCanApplyWorldBulk())
                Spawn(state);
        }

        internal static void SendActiveTo(LanNetworkManager net, int playerId)
        {
            ForgetExpired();
            foreach (LiveFire fire in Fires.Values)
            {
                var state = fire.State;
                state.Remaining = fire.ExpiresAt - Time.unscaledTime;
                if (state.Remaining > 0f)
                    net.SendToPlayer(playerId, NetMessageType.NightmareFloorFire, state.Serialize, DeliveryMethod.ReliableOrdered);
            }
        }

        private static bool Spawn(NightmareFloorFireMessage state)
        {
            if (state.Id == 0 || !(state.Remaining > 0f && state.Remaining <= 18f)
                || !(state.Fade >= 5f && state.Fade <= 6f) || !(state.Scale >= 0.3f && state.Scale <= 0.4f)
                || !CombatAuthorityPolicy.IsFinitePosition(state.X, state.Y, state.Z))
                return false;

            ForgetExpired();
            if (Fires.ContainsKey(state.Id))
                return false;

            Vector3 at = new Vector3(state.X, state.Y, state.Z);
            GameObject fire = Core.AddPrefab(Prefab, at, Quaternion.identity, null, worldSpace: true);
            if (fire == null)
            {
                ModLog.Error(LogCat.Combat, "Nightmare floor fire prefab could not be created");
                return false;
            }
            fire.transform.localScale *= state.Scale;
            fire.AddComponent(new WaitAndDie
            {
                longevity = state.Remaining,
                fadeTime = state.Fade,
                permanent = false,
                timeScaleIndependent = true
            });
            foreach (Flame flame in fire.GetComponentsInChildren<Flame>(true))
                flame.gameObject.AddComponent<FlameOrigin>().PlayerId = state.ActorId;
            Fires[state.Id] = new LiveFire
            {
                Object = fire,
                State = state,
                ExpiresAt = Time.unscaledTime + state.Remaining
            };
            return true;
        }

        private static void ForgetExpired()
        {
            float now = Time.unscaledTime;
            foreach (var entry in new List<KeyValuePair<uint, LiveFire>>(Fires))
                if (entry.Value.Object == null || entry.Value.ExpiresAt + entry.Value.State.Fade <= now)
                    Fires.Remove(entry.Key);
        }
    }
}
