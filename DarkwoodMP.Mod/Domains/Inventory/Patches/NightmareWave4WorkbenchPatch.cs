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
    [HarmonyPatch(typeof(Workbench), nameof(Workbench.refreshWorkbenchUpgrade))]
    internal static class NightmareWorkbenchSyncPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(Workbench __instance, out int __state)
        {
            __state = -1;
            if (__instance == null || !NetGuard.Connected(out var net) || PersonalPads.Contains(__instance.transform))
                return;
            Item item = __instance.GetComponent<Item>();
            if (net.Role == NetworkRole.Client)
            {
                if (item != null && item.health < 666)
                    item.health = 666;
                return;
            }
            SeedStorage(net, __instance, net.LocalPlayerId);
            __state = __instance.normalInventory?.slots?.Count ?? -1;
        }

        private static void Postfix(Workbench __instance, int __state)
        {
            Inventory inv = __instance.normalInventory;
            if (__state >= 0 && inv?.slots?.Count != __state && NetGuard.ConnectedHost(out var net))
                ContainerStateFanout.Broadcast(net, inv, evenIfEmpty: true);
        }

        internal static bool PrepareRemoteStorage(LanNetworkManager net, int actorId, Inventory inv)
        {
            if (!InstalledGame.IsNightmare || !net.IsPeerReadyForGameplay(actorId)
                || !NightmareSharedToolPatch.WithinReach(net.GetProxy(actorId), inv))
                return false;
            Workbench wb = inv.GetComponentInParent<Workbench>();
            if (wb == null || inv != wb.normalInventory)
                return false;
            SeedStorage(net, wb, actorId);
            int level = Singleton<Controller>.Instance?.workbenchLevel ?? wb.currentLevel;
            int capacity = NightmareCampaignPolicy.WorkbenchCapacity(level, PlayerPrefs.GetInt("bench1"), inv.slots.Count);
            if (capacity > inv.slots.Count)
            {
                while (inv.slots.Count < capacity)
                    inv.addSlot();
                ContainerStateFanout.Broadcast(net, inv, evenIfEmpty: true);
            }
            return true;
        }

        private static void SeedStorage(LanNetworkManager net, Workbench wb, int actorId)
        {
            Item item = wb.GetComponent<Item>();
            if (item == null || item.health >= 666 || Core.currentProfile == null)
                return;
            var profile = Core.currentProfile;
            Inventory inv = wb.normalInventory;
            Location where = Location.getAtPos(wb.transform.position);
            item.health = 666;
            if (inv == null || !NightmareCampaignPolicy.ShouldSeedWorkbench(profile.day, profile.chapter,
                wb.currentLevel, where != null ? where.hideoutId : 0))
                return;

            if (profile.difficulty == GameProfile.Difficulty.normal)
                inv.addItemType("spring", 1);
            if (profile.difficulty <= GameProfile.Difficulty.hard)
                inv.addItemType("rag", 1);
            inv.addItemType("nail", 6);
            inv.addItemType("wood", 1);
            if (profile.int4 == 7)
            {
                inv.addItemType("noiseLure", 2);
                inv.addItemType("pincers", 1);
                inv.addItemType("lockpick", 1);
            }
            if (profile.bool4 && PlayerPrefs.GetInt("BeatGungHo") == 1)
            {
                if (actorId == net.LocalPlayerId)
                {
                    Player.Instance.Inventory.addItemType("acid", 1);
                    Player.Instance.Inventory.addItemType("firecraft_weaponParts", 1);
                }
                else
                {
                    var message = new PlayerSpecialMessage
                    {
                        Method = NightmareSharedDismantlePatch.GrantPrefix + "acid|1|firecraft_weaponParts|1"
                    };
                    net.SendToPlayer(actorId, NetMessageType.PlayerSpecial, message.Serialize, LiteNetLib.DeliveryMethod.ReliableOrdered);
                }
            }
            ContainerStateFanout.Broadcast(net, inv, evenIfEmpty: true);
        }

        private static int CapacityPreference(string key, Workbench wb)
            => ClientWorldHelper.IsClient && !PersonalPads.Contains(wb.transform) ? 1 : PlayerPrefs.GetInt(key);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var preference = AccessTools.Method(typeof(PlayerPrefs), nameof(PlayerPrefs.GetInt), new[] { typeof(string) });
            int cap = code.FindIndex(op => op.opcode == OpCodes.Ldstr && Equals(op.operand, "bench1"));
            if (cap < 0 || !code[cap + 1].Calls(preference))
                throw new InvalidOperationException("Nightmare workbench capacity gate changed.");
            code.Insert(cap + 1, new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[cap + 1]));
            code[cap + 2].opcode = OpCodes.Call;
            code[cap + 2].operand = AccessTools.Method(typeof(NightmareWorkbenchSyncPatch), nameof(CapacityPreference));
            return code;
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

    [HarmonyPatch(typeof(Workbench), nameof(Workbench.open))]
    internal static class NightmareWorkbenchStorageOpenPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Postfix(Workbench __instance)
        {
            Inventory inv = __instance.normalInventory;
            if (inv == null || PersonalPads.Contains(inv.transform)
                || !NetGuard.Connected(out var net) || net.Role != NetworkRole.Client)
                return;
            Vector3 pos = inv.transform.position;
            var request = new ContainerStateRequestMessage
            {
                PosX = pos.x, PosY = pos.y, PosZ = pos.z,
                SaveId = WorldQueryHelper.ContainerSaveId(inv), WorkbenchStorage = true
            };
            net.Send(NetMessageType.ContainerStateRequest, request.Serialize, LiteNetLib.DeliveryMethod.ReliableOrdered);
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
