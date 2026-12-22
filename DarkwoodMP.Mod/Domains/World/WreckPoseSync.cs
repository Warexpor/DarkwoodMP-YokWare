using System.Collections;
using System.Collections.Generic;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Sync
{
    /// <summary>
    /// A broken destructible lies in the same place for everyone. The blow that breaks a wardrobe
    /// (a shotgun blast) shoves the wreck after it broke, on the machine that broke it only; the
    /// others break their copy where it stood (BarricadeEvent). The free-body stream did not bring
    /// that slide over reliably, so the wreck lay apart by ten units and turned differently, and
    /// anything found by position (its loot, its repair) missed it. The breaking machine now waits
    /// until its wreck has come to rest and sends that pose (ItemPose); the others move their wreck
    /// there.
    /// </summary>
    internal static class WreckPoseSync
    {
        /// <summary>Speed under which a wreck counts as at rest.</summary>
        private const float RestSpeed = 0.1f;
        /// <summary>Checks in a row at rest before the pose is sent.</summary>
        private const int RestChecks = 3;
        /// <summary>A wreck still moving after this long is sent as it is.</summary>
        private const float MaxWaitSeconds = 5f;

        /// <summary>The item just broke here from a hit of this machine's own: send where it comes to rest.</summary>
        internal static void WatchLocalBreak(Item item, Vector3 breakPos)
        {
            if (item == null || !item.destructible || !item.destroyed)
                return;
            Controller ctrl = Singleton<Controller>.Instance;
            if (ctrl == null)
                return;
            ctrl.StartCoroutine(WaitAndSend(item, breakPos));
        }

        private static IEnumerator WaitAndSend(Item item, Vector3 breakPos)
        {
            float start = Time.time;
            int quiet = 0;
            Rigidbody rb = item != null ? item.GetComponent<Rigidbody>() : null;
            yield return new WaitForSeconds(0.3f);
            while (item != null && item.destroyed && Time.time - start < MaxWaitSeconds)
            {
                bool still = rb == null || rb.isKinematic
                    || (rb.velocity.sqrMagnitude < RestSpeed * RestSpeed
                        && rb.angularVelocity.sqrMagnitude < RestSpeed * RestSpeed);
                quiet = still ? quiet + 1 : 0;
                if (quiet >= RestChecks)
                    break;
                yield return new WaitForSeconds(0.1f);
            }
            if (item == null || !item.destroyed)
                yield break;
            if (!NetGuard.Connected(out LanNetworkManager net))
                yield break;
            Transform t = item.transform;
            Vector3 p = t.position;
            Vector3 r = t.eulerAngles;
            var msg = new ItemPoseMessage
            {
                SaveId = WorldQueryHelper.FurnitureSaveId(item.gameObject),
                Name = item.gameObject.name,
                BreakX = breakPos.x, BreakY = breakPos.y, BreakZ = breakPos.z,
                PosX = p.x, PosY = p.y, PosZ = p.z,
                RotX = r.x, RotY = r.y, RotZ = r.z
            };
            net.Broadcast(NetMessageType.ItemPose, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
            ModRuntime.LegacyInfo($"[WreckPose] TX {msg.Name} id={msg.SaveId} rest at {p} rot={r.y:F0} (broke at {breakPos})");
            RememberBreak(msg);
        }

        /// <summary>
        /// Destroyed furniture the breaking peer already announced (ItemPose): re-asserted
        /// periodically so a peer that missed the break (chunk unloaded, resolve failed)
        /// still retires its phantom instead of keeping it forever. Entries expire after
        /// <see cref="ReassertMaxAgeSec"/> (late-join bulk covers older breaks) and clear
        /// when the piece is repaired.
        /// </summary>
        private struct BrokenEntry
        {
            public int SaveId;
            public string Name;
            public Vector3 BreakPos;
            public Vector3 RestPos;
            public Vector3 RestRot;
            public float FirstSeen;
        }

        private static readonly List<BrokenEntry> _reassert = new List<BrokenEntry>(); // reset-in: Reset
        private static readonly HashSet<string> _warnedMissing = new HashSet<string>(); // reset-in: Reset
        private static float _nextReassertAt; // reset-in: Reset
        private const float ReassertIntervalSec = 60f;
        private const float ReassertMaxAgeSec = 600f;
        private const int ReassertMaxEntries = 128;

        internal static void Reset()
        {
            _reassert.Clear();
            _warnedMissing.Clear();
            _nextReassertAt = 0f;
        }

        private static void RememberBreak(ItemPoseMessage msg)
        {
            Vector3 breakPos = new Vector3(msg.BreakX, msg.BreakY, msg.BreakZ);
            for (int i = _reassert.Count - 1; i >= 0; i--)
            {
                BrokenEntry e = _reassert[i];
                if (msg.SaveId > 0 ? e.SaveId == msg.SaveId
                    : e.SaveId <= 0 && e.Name == msg.Name && (e.BreakPos - breakPos).sqrMagnitude < 4f)
                    _reassert.RemoveAt(i);
            }
            if (_reassert.Count >= ReassertMaxEntries)
                _reassert.RemoveAt(0);
            _reassert.Add(new BrokenEntry
            {
                SaveId = msg.SaveId,
                Name = msg.Name,
                BreakPos = breakPos,
                RestPos = new Vector3(msg.PosX, msg.PosY, msg.PosZ),
                RestRot = new Vector3(msg.RotX, msg.RotY, msg.RotZ),
                FirstSeen = Time.unscaledTime
            });
        }

        /// <summary>Forget a pending destroy re-assert: the piece stands again.</summary>
        internal static void ForgetReassert(Item item)
        {
            if (item == null || _reassert.Count == 0)
                return;
            int id = WorldQueryHelper.FurnitureSaveId(item.gameObject);
            string name = item.gameObject != null ? item.gameObject.name : item.name;
            Vector3 p = item.transform.position;
            for (int i = _reassert.Count - 1; i >= 0; i--)
            {
                BrokenEntry e = _reassert[i];
                if (id > 0 ? e.SaveId == id
                    : e.SaveId <= 0 && e.Name == name
                        && ((e.BreakPos - p).sqrMagnitude < 4f || (e.RestPos - p).sqrMagnitude < 4f))
                    _reassert.RemoveAt(i);
            }
        }

        /// <summary>Re-send remembered breaks; called once a second.</summary>
        internal static void TryFlushReasserts()
        {
            if (_reassert.Count == 0)
                return;
            float now = Time.unscaledTime;
            for (int i = _reassert.Count - 1; i >= 0; i--)
                if (now - _reassert[i].FirstSeen > ReassertMaxAgeSec)
                    _reassert.RemoveAt(i);
            if (_reassert.Count == 0 || now < _nextReassertAt)
                return;
            _nextReassertAt = now + ReassertIntervalSec;
            if (!NetGuard.Connected(out LanNetworkManager net))
                return;
            for (int i = 0; i < _reassert.Count; i++)
            {
                BrokenEntry e = _reassert[i];
                var msg = new ItemPoseMessage
                {
                    SaveId = e.SaveId,
                    Name = e.Name,
                    BreakX = e.BreakPos.x, BreakY = e.BreakPos.y, BreakZ = e.BreakPos.z,
                    PosX = e.RestPos.x, PosY = e.RestPos.y, PosZ = e.RestPos.z,
                    RotX = e.RestRot.x, RotY = e.RestRot.y, RotZ = e.RestRot.z
                };
                net.Broadcast(NetMessageType.ItemPose, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
            }
            ModRuntime.LegacyInfo($"[WreckPose] re-asserted {_reassert.Count} break(s)");
        }

        /// <summary>
        /// The others' copy of the broken piece. Furniture from the save carries the same save id
        /// on every machine, so the id with the same name is that piece wherever it stands here:
        /// a hat stand in the hideout stood more than 25 units from the host's copy on a client,
        /// the break (found by name near the spot) missed it, and it stayed whole there.
        /// </summary>
        internal static void Handle(ItemPoseMessage msg)
        {
            if (NetGuard.Connected(out LanNetworkManager net)
                && net.Role == NetworkRole.Client
                && !LanNetworkManager.ClientCanApplyWorldBulk())
                return;
            Vector3 breakPos = new Vector3(msg.BreakX, msg.BreakY, msg.BreakZ);
            Vector3 pos = new Vector3(msg.PosX, msg.PosY, msg.PosZ);
            // The name sent is the GameObject's (the item's own name can differ: the cottage's
            // hatted man is "kapelusznik" with the item name "epilog_man_idle_01").
            Item item = WorldQueryHelper.FindFurnitureItemBySaveId(msg.SaveId, msg.Name);
            if (item == null || !item.destructible)
                item = WorldQueryHelper.FindDestructibleItemByObjectName(msg.Name, breakPos, WorldPhysicsSyncService.ResolvedNameMaxDist);
            if (item == null)
            {
                string missKey = msg.SaveId > 0 ? msg.SaveId + ":" + msg.Name : msg.Name + ":" + Mathf.RoundToInt(breakPos.x) + "," + Mathf.RoundToInt(breakPos.z);
                if (_warnedMissing.Add(missKey))
                    ModLog.WarnRate(LogCat.World, "wreck-pose-miss:" + missKey,
                        "[WreckPose] no " + msg.Name + " (id " + msg.SaveId + ") near " + breakPos);
                return;
            }
            if (!item.destroyed)
            {
                // The break went by this copy (it stood elsewhere here): it breaks now, as the
                // break event would have done it.
                Vector3 here = item.transform.position;
                ModLog.Event(LogCat.World, "[WreckPose] " + item.name + " (id " + msg.SaveId + ") still whole here, "
                    + Mathf.RoundToInt(new Vector2(here.x - breakPos.x, here.z - breakPos.z).magnitude)
                    + " from where it broke: broken now");
                WorldPhysicsSyncService.RemoveObjectFromInterpolation(item.gameObject);
                LanNetworkManager.ProcessingBarricadeEvent = true;
                try
                {
                    item.health = 0;
                    item.die();
                }
                finally
                {
                    LanNetworkManager.ProcessingBarricadeEvent = false;
                }
                if (!item.destroyed)
                    return;
            }
            Quaternion rot = Quaternion.Euler(msg.RotX, msg.RotY, msg.RotZ);
            Vector3 from = item.transform.position;
            item.transform.SetPositionAndRotation(pos, rot);
            Rigidbody rb = item.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.position = pos;
                rb.rotation = rot;
                if (!rb.isKinematic)
                {
                    rb.velocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
            }
            WorldPhysicsSyncService.NoteRemoteRelocated(item.gameObject);
            ModRuntime.LegacyInfo($"[WreckPose] RX {item.name} moved {Vector3.Distance(from, pos):F1} to {pos} rot={msg.RotY:F0}");
        }
    }
}
