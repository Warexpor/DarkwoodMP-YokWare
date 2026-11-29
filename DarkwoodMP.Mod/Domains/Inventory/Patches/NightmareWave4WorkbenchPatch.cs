using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// ITEM-GAP-11: Prevents clients from duplicating Day-1 Hideout-1 workbench starter stock
    /// into shared storage, applies bench3 640f light radius for passive observers, and
    /// broadcasts starter storage when host seeds it.
    /// </summary>
    [HarmonyPatch(typeof(Workbench), nameof(Workbench.refreshWorkbenchUpgrade))]
    internal static class NightmareWorkbenchSyncPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(Workbench __instance, out bool __state)
        {
            __state = false;
            if (__instance == null || !NetGuard.Connected(out LanNetworkManager net))
                return;
            if (PersonalPads.Contains(__instance.transform))
                return;

            Item item = __instance.GetComponent<Item>();
            if (item == null || item.health >= 666)
                return;

            if (net.Role == NetworkRole.Client)
            {
                // Host seeds Day-1 Hideout-1 workbench starter stock once and fans it via ContainerStateSync.
                item.health = 666;
                return;
            }
            __state = Core.currentProfile != null && Core.currentProfile.day == 1
                && __instance.currentLevel <= 1 && Core.currentProfile.chapter < 2;
        }

        private static void Postfix(Workbench __instance, bool __state)
        {
            if (__instance == null)
                return;
            if (__state && __instance.normalInventory != null && NetGuard.ConnectedHost(out LanNetworkManager net))
                ContainerStateFanout.Broadcast(net, __instance.normalInventory, evenIfEmpty: false);
        }

        internal static void ApplyBench3Light(int level)
        {
            if (level < 8 || PlayerPrefs.GetInt("bench3") != 1)
                return;
            Workbench[] benches = WorldQueryHelper.GetCachedSceneComponents<Workbench>();
            for (int i = 0; i < benches.Length; i++)
            {
                Workbench wb = benches[i];
                if (wb == null) continue;
                ItemLight il = wb.GetComponent<ItemLight>();
                if (il != null && il.light != null && il.light.LightRadius < 640f)
                    il.light.LightRadius = 640f;
            }
        }
    }

    /// <summary>
    /// ITEM-GAP-10: Host-authoritative Item.Update RN timers for Wardrobe 400f ChomperRed ambush
    /// (measures nearest living player instead of host-only Player.Instance) and suppresses
    /// client-local crate_inWater_01 / hole_inv_dynamic gas_flamable & Wardrobe ambush triggers.
    /// </summary>
    [HarmonyPatch(typeof(Item), "Update")]
    internal static class NightmareItemUpdatePatch
    {
        private static readonly AccessTools.FieldRef<Item, float> TimeDisabled =
            AccessTools.FieldRefAccess<Item, float>("timeDisabled");

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(Item __instance)
        {
            if (__instance == null || !__instance.disabled || !NetGuard.Connected(out LanNetworkManager net))
                return true;
            if (PersonalPads.Contains(__instance.transform))
                return true;
            if (net.Role == NetworkRole.Client)
            {
                string n = __instance.gameObject.name;
                if ((n == "crate_inWater_01" && !__instance.searched)
                    || n == "hole_inv_dynamic"
                    || (n.StartsWith("Wardrobe", StringComparison.Ordinal) && __instance.GetComponent<Locked>() != null
                        && __instance.health > 39 && __instance.health < 800))
                {
                    TimeDisabled(__instance) = Time.time;
                    return true;
                }
            }
            return true;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var trueDist = AccessTools.Method(typeof(Core), nameof(Core.trueDistance), new[] { typeof(Transform), typeof(Transform) });
            var nearestDist = AccessTools.Method(typeof(NightmareItemUpdatePatch), nameof(NearestPlayerDistance));
            int wardrobeIdx = code.FindIndex(op => op.opcode == OpCodes.Ldstr && Equals(op.operand, "Wardrobe"));
            if (wardrobeIdx < 0)
                return code;
            for (int i = wardrobeIdx + 1; i < code.Count && i < wardrobeIdx + 40; i++)
            {
                if (code[i].Calls(trueDist))
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = nearestDist;
                    break;
                }
            }
            return code;
        }

        private static float NearestPlayerDistance(Transform a, Transform localPlayer)
        {
            float best = localPlayer != null ? Core.trueDistance(a, localPlayer) : float.MaxValue;
            if (!NetGuard.ConnectedHost(out LanNetworkManager net) || a == null)
                return best;
            Vector3 pos = a.position;
            foreach (var kv in net.RemoteProxies)
            {
                RemotePlayerProxy proxy = kv.Value;
                if (proxy == null || proxy.CachedCharBase == null || !proxy.CachedCharBase.alive)
                    continue;
                if (NightmareWorldPad.ScopeOf(proxy.transform) != NightmareWorldPad.ScopeOf(a))
                    continue;
                float d = Vector3.Distance(pos, proxy.transform.position);
                if (d < best)
                    best = d;
            }
            return best;
        }
    }
}
