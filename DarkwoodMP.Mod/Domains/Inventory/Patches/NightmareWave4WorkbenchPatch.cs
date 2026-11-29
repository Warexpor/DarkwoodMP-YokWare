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

    /// <summary>The host runs shared gas and wardrobe timers. Wardrobe ambushes pursue the player who triggered them.</summary>
    [HarmonyPatch(typeof(Item), "Update")]
    internal static class NightmareItemUpdatePatch
    {
        private const float WardrobeTriggerRadius = 400f;
        private static readonly AccessTools.FieldRef<Item, float> TimeDisabled =
            AccessTools.FieldRefAccess<Item, float>("timeDisabled");

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(Item __instance)
        {
            if (__instance == null || !__instance.disabled || !NetGuard.Connected(out var net)
                || net.Role != NetworkRole.Client || PersonalPads.Contains(__instance.transform))
                return;
            string name = __instance.gameObject.name;
            if ((name == "crate_inWater_01" && !__instance.searched) || name == "hole_inv_dynamic"
                || (name.StartsWith("Wardrobe", StringComparison.Ordinal) && __instance.GetComponent<Locked>() != null
                    && __instance.health > 39 && __instance.health < 800))
                TimeDisabled(__instance) = Time.time;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            var trueDist = AccessTools.Method(typeof(Core), nameof(Core.trueDistance), new[] { typeof(Transform), typeof(Transform) });
            var wait = AccessTools.Method(typeof(Controller), nameof(Controller.waitFramesAndRun), new[] { typeof(Action), typeof(int) });
            var ambush = AccessTools.Method(typeof(Item), "<Update>b__0_1");
            int wardrobeIdx = code.FindIndex(op => op.opcode == OpCodes.Ldstr && Equals(op.operand, "Wardrobe"));
            int distance = wardrobeIdx < 0 ? -1 : code.FindIndex(wardrobeIdx + 1, op => op.Calls(trueDist));
            int callback = distance < 0 || ambush == null ? -1 : code.FindIndex(distance + 1,
                op => op.opcode == OpCodes.Ldftn && Equals(op.operand, ambush));
            int schedule = callback + 3;
            if (callback < 0 || schedule >= code.Count || !code[schedule].Calls(wait)
                || code[distance + 1].opcode != OpCodes.Ldc_R4 || !Equals(code[distance + 1].operand, WardrobeTriggerRadius))
                throw new InvalidOperationException("Reoccurring Nightmare wardrobe ambush hooks changed.");

            LocalBuilder actor = generator.DeclareLocal(typeof(Transform));
            ReplaceCall(schedule, new CodeInstruction(OpCodes.Ldloc, actor), nameof(ScheduleAmbush));
            ReplaceCall(distance, new CodeInstruction(OpCodes.Ldloca, actor), nameof(FindTriggerDistance));
            return code;

            void ReplaceCall(int index, CodeInstruction loadActor, string hook)
            {
                CodeInstruction call = code[index];
                code.Insert(index, loadActor.MoveLabelsFrom(call));
                call.opcode = OpCodes.Call;
                call.operand = AccessTools.Method(typeof(NightmareItemUpdatePatch), hook);
            }
        }

        private static float FindTriggerDistance(Transform wardrobe, Transform localPlayer, out Transform actor)
        {
            actor = null;
            if (!NetGuard.ConnectedHost(out var net) || PersonalPads.Contains(wardrobe))
                return Core.trueDistance(wardrobe, localPlayer);
            actor = FindNearestActor(net, wardrobe, out float distance);
            return distance;
        }

        private static Transform FindNearestActor(LanNetworkManager net, Transform wardrobe, out float distance)
        {
            string scope = NightmareWorldPad.ScopeOf(wardrobe);
            Transform local = Player.Instance?.transform;
            Transform nearest = null;
            float best = WardrobeTriggerRadius;
            Consider(local);
            foreach (RemotePlayerProxy proxy in net.GetAllProxies())
                if (proxy != null)
                    Consider(proxy.transform);
            distance = best;
            return nearest;

            void Consider(Transform body)
            {
                if (!CanPursue(net, body, scope))
                    return;
                float candidate = Core.trueDistance(wardrobe, body);
                if (candidate < best)
                {
                    nearest = body;
                    best = candidate;
                }
            }
        }

        private static bool CanPursue(LanNetworkManager net, Transform actor, string scope)
        {
            if (actor == null || !actor.gameObject.activeInHierarchy || NightmareWorldPad.ScopeOf(actor) != scope)
                return false;
            if (actor.TryGetComponent(out RemotePlayerProxy proxy))
                return net.IsPeerReadyForGameplay(proxy.PlayerId) && net.GetProxy(proxy.PlayerId) == proxy
                    && proxy.CachedCharBase?.alive == true && !DeathStateTracker.IsRemoteDown(proxy.PlayerId);
            return Player.Instance != null && actor == Player.Instance.transform
                && Player.Instance.alive && !DeathStateTracker.LocalDown;
        }

        private static void ScheduleAmbush(Controller controller, Action nativeAmbush, int frames, Transform actor)
        {
            if (actor == null || !NetGuard.Host(out var net) || !(nativeAmbush.Target is Item wardrobe))
            {
                controller.waitFramesAndRun(nativeAmbush, frames);
                return;
            }
            var profile = Core.currentProfile;
            controller.waitFramesAndRun(() =>
            {
                if (wardrobe == null || Core.loadingGame || controller != Singleton<Controller>.Instance
                    || Core.currentProfile != profile || !NetGuard.Host(out var current) || current != net)
                    return;
                Transform target = CanPursue(net, actor, NightmareWorldPad.ScopeOf(wardrobe.transform))
                    ? actor : FindNearestActor(net, wardrobe.transform, out _);
                Character spawned = Singleton<CharacterSpawner>.Instance.spawnCharacterAround(wardrobe.gameObject,
                    Vector3.zero, 2f, "ChomperRed", !Core.isDay(), attackPlayer: false,
                    relentlessPursuit: true, canSpawnInside: true);
                if (spawned != null && !spawned.dummy && target != null)
                {
                    if (spawned.aggressiveness != Aggressiveness.defensive)
                        spawned.aggressiveness = Aggressiveness.attackOnSight;
                    PlayerTargetArbiter.Commit(spawned, target, "Nightmare wardrobe ambush");
                }
                wardrobe.getHit(1000, null);
            }, frames);
        }
    }
}
