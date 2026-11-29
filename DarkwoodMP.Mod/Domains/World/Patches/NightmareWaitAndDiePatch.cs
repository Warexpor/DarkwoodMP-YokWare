using System;
using System.Globalization;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Host-authoritative expiry for Reoccurring Nightmare WaitAndDie branches:
    /// - NoiseLure world explosion (longevity != 3.5f)
    /// - expObj_nightMushroom_01 / NightWorm 6s Selectable strip + disarm interrupt
    /// - fire_flamesV2_campFire direct Destroy
    /// Clients skip the local RN expiry on world copies and follow host broadcasts.
    /// </summary>
    internal static class NightmareWaitAndDieSync
    {
        internal const string StripPrefix = "WaitAndDieStrip:";

        internal static bool IsHeldLocalNoiseLure(GameObject go)
        {
            if (go == null || Player.Instance == null || go != Player.Instance.heldItem)
                return false;
            ThrownItem thrown = go.GetComponent<ThrownItem>();
            return thrown != null && !thrown.thrown;
        }

        internal static bool IsMushroomOrWorm(GameObject go)
            => go != null && (go.name == "expObj_nightMushroom_01" || go.name == "NightWorm");

        internal static bool IsCampFire(GameObject go)
            => go != null && go.name == "fire_flamesV2_campFire";

        internal static bool IsWorldNoiseLure(GameObject go)
            => go != null && go.name == "NoiseLure" && !IsHeldLocalNoiseLure(go);

        internal static void BroadcastStripSelectable(LanNetworkManager net, GameObject go)
        {
            if (net == null || go == null)
                return;
            Vector3 p = go.transform.position;
            var inv = CultureInfo.InvariantCulture;
            var msg = new PlayerSpecialMessage
            {
                Method = StripPrefix + go.name + "|"
                    + p.x.ToString("0.##", inv) + "|"
                    + p.y.ToString("0.##", inv) + "|"
                    + p.z.ToString("0.##", inv)
            };
            net.Broadcast(NetMessageType.PlayerSpecial, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal static void ApplyClientStripSelectable(string payload)
        {
            if (string.IsNullOrEmpty(payload) || !payload.StartsWith(StripPrefix, StringComparison.Ordinal))
                return;
            string[] parts = payload.Substring(StripPrefix.Length).Split('|');
            if (parts.Length != 4)
                return;
            var inv = CultureInfo.InvariantCulture;
            if (!float.TryParse(parts[1], NumberStyles.Float, inv, out float x)
                || !float.TryParse(parts[2], NumberStyles.Float, inv, out float y)
                || !float.TryParse(parts[3], NumberStyles.Float, inv, out float z))
                return;
            Vector3 pos = new Vector3(x, y, z);
            GameObject target = WorldQueryHelper.FindNearestByName<WaitAndDie>(pos, parts[0], 3f)?.gameObject;
            if (target != null)
            {
                Selectable sel = target.GetComponent<Selectable>();
                if (sel != null)
                    UnityEngine.Object.Destroy(sel);
            }
            Player local = Player.Instance;
            if (local != null && local.disarmingTrap && Vector3.Distance(pos, local.transform.position) < 200f)
            {
                local.interruptProgressBar();
                local.stopAllPerformingActionAnims();
                local.stopWhatImDoing();
                local.selectCurrentHotbarSlot();
            }
        }
    }

    [HarmonyPatch(typeof(WaitAndDie), "Update")]
    internal static class NightmareWaitAndDieUpdatePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(WaitAndDie __instance)
        {
            if (__instance == null || !NetGuard.Connected(out LanNetworkManager net))
                return true;
            if (PersonalPads.Contains(__instance.transform))
                return true;
            if (net.Role != NetworkRole.Client || LanNetworkManager.IsApplyingRemoteState)
                return true;
            if (NightmareWaitAndDieSync.IsWorldNoiseLure(__instance.gameObject)
                || NightmareWaitAndDieSync.IsMushroomOrWorm(__instance.gameObject)
                || NightmareWaitAndDieSync.IsCampFire(__instance.gameObject))
            {
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(WaitAndDie), "die")]
    internal static class NightmareWaitAndDieDiePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(WaitAndDie __instance)
        {
            if (__instance == null || !NetGuard.Connected(out LanNetworkManager net))
                return true;
            if (PersonalPads.Contains(__instance.transform))
                return true;
            if (!NightmareWaitAndDieSync.IsMushroomOrWorm(__instance.gameObject))
                return true;
            if (net.Role == NetworkRole.Client)
                return LanNetworkManager.IsApplyingRemoteState;
            NightmareWaitAndDieSync.BroadcastStripSelectable(net, __instance.gameObject);
            return true;
        }
    }

    [HarmonyPatch(typeof(WaitAndDie), "die2")]
    internal static class NightmareWaitAndDieDie2Patch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(WaitAndDie __instance)
        {
            if (__instance == null || !NetGuard.Connected(out LanNetworkManager net))
                return true;
            if (PersonalPads.Contains(__instance.transform))
                return true;
            bool tracked = NightmareWaitAndDieSync.IsWorldNoiseLure(__instance.gameObject)
                || NightmareWaitAndDieSync.IsMushroomOrWorm(__instance.gameObject)
                || NightmareWaitAndDieSync.IsCampFire(__instance.gameObject);
            if (!tracked)
                return true;
            if (net.Role == NetworkRole.Client)
                return LanNetworkManager.IsApplyingRemoteState;

            Vector3 p = __instance.transform.position;
            net.SendWorldObjectRemoved(new WorldObjectRemovedMessage
            {
                PosX = p.x,
                PosY = p.y,
                PosZ = p.z,
                ObjectName = __instance.gameObject.name,
                Mode = WorldObjectRemovedMessage.ModeRemove
            });
            return true;
        }
    }
}
