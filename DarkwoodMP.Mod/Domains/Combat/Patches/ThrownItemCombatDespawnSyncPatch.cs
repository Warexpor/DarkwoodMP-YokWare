using System;
using System.Collections.Generic;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Host combat ThrownItem that leaves the world (stick-into-char, water) must clear peer FX
    /// copies (an item that destroys itself on landing does that on every copy by itself).
    /// Client copies can land on different geometry and rest away from the host's copy. Use
    /// the throw's identity to remove the matching recoverable projectile when it has left the
    /// shared world, and to settle it at the host's resting place when it stuck instead.
    /// </summary>
    [HarmonyPatch(typeof(ThrownItem), "onCollide", typeof(Collider), typeof(Vector3))]
    public static class ThrownItemCombatDespawnSyncPatch
    {
        private struct State
        {
            public bool Track;
            public int InstanceId;
            public Vector3 Pos;
            public string ObjectName;
            public string ItemType;
            public int Amount;
            public float Durability;
            public int Ammo;
            public bool SelfDestroying;
        }

        [HarmonyPrefix]
        private static void Prefix(ThrownItem __instance, ref State __state)
        {
            __state = default;
            if (__instance == null || __instance.gameObject == null)
                return;
            if (NightmareThrowableLandingPatch.IsTracked(__instance))
                return;
            if (WorldPhysicsSyncService.IsMutedThrownFx(__instance.gameObject))
                return;
            if (TraverseHack.ApplyingFromNetwork)
                return;
            if (!NetGuard.ConnectedHost(out var net))
                return;
            // Only in-flight → land transitions. Saved / already-grounded skips.
            if (!__instance.thrown)
                return;

            __state.Track = true;
            __state.InstanceId = __instance.gameObject.GetInstanceID();
            // Destroyed by its own landing (molotov / gas bomb blast, destroyOnLand): every peer's
            // copy runs that same landing and removes itself. The removal sent from here reached
            // a peer's copy that had not landed yet (the host's copy can land first) and deleted it, so
            // the thrower saw no blast and heard nothing, only the host's fire appearing.
            Explodes expl = __instance.GetComponent<Explodes>();
            __state.SelfDestroying = __instance.destroyOnLand
                || (expl != null && expl.destroyOnExplode && __instance.GetComponent<ProxyItem>() == null);
            Tracked.Add(__state.InstanceId);
            __state.Pos = __instance.transform.position;
            DroppedItemSyncHelpers.CaptureWorldPickupItemMeta(
                __instance.GetComponent<Item>(),
                out __state.ItemType, out __state.Amount, out __state.Durability, out __state.Ammo);
            __state.ObjectName = !string.IsNullOrEmpty(__state.ItemType)
                ? __state.ItemType
                : __instance.gameObject.name;
        }

        // Instance ids of ThrownItems currently inside a tracked onCollide, and the subset whose
        // GameObject vanilla queued for destruction via Helpers.DestroyMe (water, stuck into a
        // character, destroyOnLand). Object.Destroy is deferred, so the instance is never fake-null
        // right after onCollide returns; the destroy request itself is the vanilla decision.
        private static readonly HashSet<int> Tracked = new HashSet<int>();
        private static readonly HashSet<int> DestroyQueued = new HashSet<int>();

        /// <summary>Session end: drop anything a torn-down onCollide never released.</summary>
        internal static void Reset()
        {
            Tracked.Clear();
            DestroyQueued.Clear();
        }

        internal static void NoteDestroyMe(GameObject go)
        {
            NightmareThrowableLandingPatch.NoteDestroy(go);
            if (Tracked.Count == 0 || go == null)
                return;
            int id = go.GetInstanceID();
            if (Tracked.Contains(id))
                DestroyQueued.Add(id);
        }

        // Finalizer (not Postfix): tracking must be released even if onCollide throws.
        [HarmonyFinalizer]
        private static void Finalizer(ThrownItem __instance, State __state, Exception __exception)
        {
            if (!__state.Track)
                return;
            int id = __state.InstanceId;
            Tracked.Remove(id);
            bool destroyQueued = DestroyQueued.Remove(id);
            if (__exception != null)
                return;

            bool tracked = __instance.TryGetComponent(out NightmareThrowableFlight flight) && flight.Id != 0;
            if (!destroyQueued || __state.SelfDestroying)
            {
                // Still in the world. A recoverable throw that stuck into the ground or a wall
                // can rest at a different spot on a peer's copy (its physics met other geometry),
                // leaving a ghost pickup the host does not have. Send the host's resting place.
                if (!tracked || !__instance.stickOnCollide)
                    return;
                Rigidbody stuckBody = __instance.GetComponent<Rigidbody>();
                if (stuckBody == null || !stuckBody.isKinematic)
                    return;
                if (!NetGuard.ConnectedHost(out var stuckNet))
                    return;

                Vector3 rest = __instance.transform.position;
                var landed = new ThrowableLandMessage
                {
                    ThrowId = flight.Id, OwnerId = flight.Owner, Destroyed = false, Stick = true,
                    X = rest.x, Y = rest.y, Z = rest.z, Yaw = __instance.transform.eulerAngles.y,
                    BurnRadius = __instance.burnRadius
                };
                stuckNet.SendToAll(NetMessageType.ThrowableLand, landed.Serialize, DeliveryMethod.ReliableOrdered);
                if (ModRuntime.VerboseLogging)
                    ModRuntime.LegacyInfo($"[ThrownLand] host stuck {__state.ObjectName} owner={flight.Owner} id={flight.Id} at {rest}");
                return;
            }

            if (!NetGuard.ConnectedHost(out var net))
                return;
            if (string.IsNullOrEmpty(__state.ObjectName))
                return;

            WorldPhysicsSyncService.TryConsumeWorldPickup(
                __state.Pos.x, __state.Pos.y, __state.Pos.z, __state.ObjectName);

            if (tracked)
            {
                var removal = new ThrowableLandMessage
                {
                    ThrowId = flight.Id, OwnerId = flight.Owner, Destroyed = true,
                    X = __state.Pos.x, Y = __state.Pos.y, Z = __state.Pos.z
                };
                net.SendToAll(NetMessageType.ThrowableLand, removal.Serialize, DeliveryMethod.ReliableOrdered);
                ModRuntime.LegacyInfo($"[ThrownDespawn] host removed {__state.ObjectName} owner={flight.Owner} id={flight.Id}");
                return;
            }

            net.SendWorldObjectRemoved(new WorldObjectRemovedMessage
            {
                PosX = __state.Pos.x,
                PosY = __state.Pos.y,
                PosZ = __state.Pos.z,
                ObjectName = __state.ObjectName,
                Mode = WorldObjectRemovedMessage.ModeRemove,
                ClaimedByPlayerId = net.LocalPlayerId,
                ItemType = __state.ItemType ?? "",
                Amount = __state.Amount > 0 ? __state.Amount : 1,
                Durability = __state.Durability,
                Ammo = __state.Ammo
            });
            ModRuntime.LegacyInfo($"[ThrownDespawn] host combat left world → WOR {__state.ObjectName} at {__state.Pos}");
        }
    }

    /// <summary>Records vanilla's destroy request for a ThrownItem inside a tracked onCollide.</summary>
    [HarmonyPatch(typeof(Helpers), "DestroyMe", typeof(GameObject))]
    internal static class ThrownItemDestroyMeTrackPatch
    {
        private static void Prefix(GameObject go) => ThrownItemCombatDespawnSyncPatch.NoteDestroyMe(go);
    }
}
