using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection.Emit;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Host-authoritative sync for Cripple's custom Small Wheels hand-in (welcome_opening_CUSTOM):
    /// consumes wheelsSmall once, adds +100/+150 shared rep once, expands Cripple to 27 slots
    /// and adds the 11 RN reward items, then broadcasts rep + stock to all peers.
    /// </summary>
    internal static class NightmareCrippleWheelsSync
    {
        internal const string HandInPrefix = "CrippleWheelsHandIn:";
        private static bool _handedIn; // reset-in: Reset
        private static bool _fromCustomFn; // reset-in: Reset

        internal struct BoardState
        {
            public NPC Npc;
            public int WheelCount;
        }

        internal static BoardState CaptureBoard(DialogueWindow window)
        {
            if (!InstalledGame.NightmareCoopEnabled || !NetGuard.Connected(out _)
                || LanNetworkManager.IsApplyingRemoteState || DialogHostApplyGuard.DialogueApplyActive
                || window.npc == null || window.npc.name != "cripple"
                || window.currentDialogue?.fullName?.EndsWith("_CUSTOM", StringComparison.Ordinal) != true
                || Traverse.Create(window).Field("currentBoard").GetValue<int>() != 0)
                return default;

            return new BoardState { Npc = window.npc, WheelCount = CountWheels() };
        }

        private static int CountWheels()
        {
            Player player = Player.Instance;
            return (player?.Inventory?.getItemAmount("wheelsSmall") ?? 0)
                + (player?.Hotbar?.getItemAmount("wheelsSmall") ?? 0);
        }

        internal static void AfterBoard(BoardState state)
        {
            if (state.Npc == null || CountWheels() >= state.WheelCount || !NetGuard.Connected(out LanNetworkManager net))
                return;

            bool fromCustom = ConsumeCustomFn();
            if (net.Role == NetworkRole.Host)
                HostBroadcastAfterLocalHandIn(state.Npc);
            else if (net.Role == NetworkRole.Client)
                SendClientHandIn(net, fromCustom);
        }

        internal static void Reset()
        {
            _handedIn = false;
            _fromCustomFn = false;
        }

        internal static void NoteCustomFn() => _fromCustomFn = true;
        internal static bool ConsumeCustomFn()
        {
            bool v = _fromCustomFn;
            _fromCustomFn = false;
            return v;
        }

        internal static bool HandleHostMessage(LanNetworkManager net, string method)
        {
            if (net == null || net.Role != NetworkRole.Host || string.IsNullOrEmpty(method)
                || !method.StartsWith(HandInPrefix, StringComparison.Ordinal))
                return false;

            int sender = net.CurrentReceivePlayerId;
            if (sender <= 0 || _handedIn)
                return true;

            bool fromCustom = method.Length > HandInPrefix.Length && method[HandInPrefix.Length] == '1';
            NPC cripple = FindCripple();
            if (cripple == null || !DialogMirror.HostInTalk(NpcRef.Of(cripple), sender))
                return true;

            _handedIn = true;
            int repGain = fromCustom ? 150 : 100;
            cripple.reputation += repGain;
            Flags flags = Singleton<Flags>.Instance;
            Flags.NPCState state = flags != null ? flags.getNPCState(cripple.name) : null;
            if (state != null)
            {
                state.reputation = cripple.reputation;
                NpcAttackedIdSync.BroadcastFromHost(cripple.name, state.reputation, state.attackedID,
                    hasDead: true, dead: state.dead, deadId: state.deadID);
            }

            GrantCrippleWheelRewards(cripple);
            TradeInventorySync.BroadcastNpcInventory(cripple);
            ModRuntime.LegacyInfo($"[TradeSync] host committed Cripple wheelsSmall hand-in for p{sender} (+{repGain} rep, 11 rewards)");
            return true;
        }

        internal static void HostBroadcastAfterLocalHandIn(NPC cripple)
        {
            if (cripple == null || !NetGuard.ConnectedHost(out _))
                return;
            _handedIn = true;
            Flags flags = Singleton<Flags>.Instance;
            Flags.NPCState state = flags != null ? flags.getNPCState(cripple.name) : null;
            if (state != null)
            {
                state.reputation = cripple.reputation;
                NpcAttackedIdSync.BroadcastFromHost(cripple.name, state.reputation, state.attackedID,
                    hasDead: true, dead: state.dead, deadId: state.deadID);
            }
            TradeInventorySync.BroadcastNpcInventory(cripple);
        }

        internal static void SendClientHandIn(LanNetworkManager net, bool fromCustom)
        {
            if (net == null || net.Role != NetworkRole.Client || _handedIn)
                return;
            _handedIn = true;
            var msg = new PlayerSpecialMessage { Method = HandInPrefix + (fromCustom ? "1" : "0") };
            net.Send(NetMessageType.PlayerSpecial, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        private static void GrantCrippleWheelRewards(NPC npc)
        {
            if (npc?.inventory == null)
                return;
            if (npc.inventory.slots != null)
            {
                while (npc.inventory.slots.Count < 27)
                    npc.inventory.addSlot();
            }
            TryAdd(npc.inventory, "junk", 2);
            TryAdd(npc.inventory, "shiny_rock", 1);
            TryAdd(npc.inventory, "invPlus_01", 1);
            TryAdd(npc.inventory, "soup_01", 1);
            TryAdd(npc.inventory, "playerUpgradeIngredient", 1);
            TryAdd(npc.inventory, "ammo_single_shotgun", 2);
            TryAdd(npc.inventory, "lockpick", 1);
            TryAdd(npc.inventory, "tape", 1);
            TryAdd(npc.inventory, "firecraft_tubularMagazine", 1);
            TryAdd(npc.inventory, "flare", 2);
            TryAdd(npc.inventory, "chitin", 1);
        }

        private static void TryAdd(Inventory inv, string type, int amount)
        {
            if (inv.hasFreeSlots())
                inv.addItemType(type, amount);
        }

        private static NPC FindCripple()
        {
            NPC[] npcs = WorldQueryHelper.GetCachedSceneComponents<NPC>();
            for (int i = 0; i < npcs.Length; i++)
            {
                if (npcs[i] != null && npcs[i].name == "cripple")
                    return npcs[i];
            }
            return null;
        }
    }

    [HarmonyPatch(typeof(DialogueWindow), "myCustomFunction")]
    internal static class NightmareCrippleCustomFnPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(DialogueWindow __instance, out int __state)
        {
            __state = __instance?.npc != null ? __instance.npc.reputation : int.MinValue;
            if (__instance?.npc?.name == "cripple" && NetGuard.Connected(out _))
                NightmareCrippleWheelsSync.NoteCustomFn();
        }

        private static void Postfix(DialogueWindow __instance, int __state)
        {
            // Client must not keep speculative +50 rep; host broadcasts authoritative rep.
            if (__state != int.MinValue && __instance?.npc != null && ClientWorldHelper.IsClient)
                __instance.npc.reputation = __state;
        }
    }

    [HarmonyPatch(typeof(DialogueWindow), nameof(DialogueWindow.displayDialogue), new[] { typeof(string) })]
    internal static class NightmareCrippleDisplayDialoguePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(DialogueWindow __instance, string dialogueName, out int __state)
        {
            __state = dialogueName == "welcome_opening_CUSTOM" && __instance?.npc != null
                ? __instance.npc.reputation
                : int.MinValue;
        }

        private static void Postfix(DialogueWindow __instance, int __state)
        {
            if (__state != int.MinValue && __instance?.npc != null && ClientWorldHelper.IsClient)
                __instance.npc.reputation = __state;
        }
    }

    /// <summary>
    /// Dismantling from shared storage consumes the host's item before the actor receives any scrap.
    /// </summary>
    [HarmonyPatch(typeof(InvItemClass), nameof(InvItemClass.use))]
    internal static class NightmareSharedDismantlePatch
    {
        internal const string GrantPrefix = "ContainerDismantleGrant:";

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private struct State
        {
            public Inventory Inv;
            public Dictionary<int, SlotSnapshot> Before;
        }

        private static bool IsDismantleType(string type)
            => type == "weapon_pistol_03_oneShot" || type == "weapon_shotgun_05_oneShot"
                || type == "beartrap" || type == "chainTrap" || type == "firecraft_tubularMagazine";

        private static bool Prefix(InvItemClass __instance, out State __state)
        {
            __state = default;
            if (__instance == null || !IsDismantleType(__instance.type))
                return true;
            if (!NetGuard.Connected(out LanNetworkManager net) || LanNetworkManager.IsApplyingRemoteState)
                return true;
            if (!ContainerSyncHelpers.IsContainer(__instance.slot))
                return true;
            Inventory inv = __instance.slot.inventory;
            if (inv == null || PersonalPads.Contains(inv.transform))
                return true;
            if (net.Role == NetworkRole.Client)
            {
                ContainerSyncHelpers.SendContainerAction(ContainerAction.DismantleItem, inv.transform.position,
                    inv.slots.IndexOf(__instance.slot), __instance.type, 1, __instance.durability, __instance.ammo,
                    upgrades: InvItemUpgradeWire.CollectNames(__instance), nightmareExtras: InvItemTransferApply.CaptureExtras(__instance));
                return false;
            }
            __state.Inv = inv;
            __state.Before = ContainerSnapshotHelper.TakeSnapshot(inv);
            return true;
        }

        private static void Postfix(State __state)
        {
            if (__state.Inv != null && __state.Before != null)
                ContainerSnapshotHelper.SendFullDiff(__state.Inv, __state.Before);
        }

        internal static void Commit(LanNetworkManager net, Inventory inv, ContainerItemMessage msg)
        {
            int playerId = net.CurrentReceivePlayerId;
            var actor = net.GetProxy(playerId);
            if (!InstalledGame.NightmareCoopEnabled || !net.IsPeerReadyForGameplay(playerId)
                || actor?.CachedCharBase?.alive != true || !ContainerSyncHelpers.IsContainer(inv)
                || Player.Instance == null || PersonalPads.Contains(inv.transform)
                || NightmareWorldPad.ScopeOf(actor.transform) != NightmareWorldPad.ScopeOf(inv.transform)
                || NightmareContainerOpenPatch.IsTankChasingActor(actor)
                || msg.Amount != 1 || msg.IsRecipe || !msg.NightmareExtras.Present
                || !ContainerLootNetHandlers.TryHostValidateContainerTake(inv, msg, out _))
                return;

            Vector3 at = actor.transform.position;
            Collider collider = inv.GetComponent<Collider>();
            Vector3 nearest = collider != null ? collider.ClosestPoint(at) : inv.transform.position;
            if (Vector3.Distance(at, nearest) > NightmareContainerOpenPatch.SelectableDistance(Player.Instance))
                return;

            InvItemClass item = inv.slots[msg.SlotIndex].invItem;
            if (item.type != msg.ItemType || !IsDismantleType(item.type) || !item.useRequirementsMet())
                return;
            var rewards = new List<string>();
            if (item.recipeFor == "RecycleMe" || item.type == "firecraft_tubularMagazine"
                || item.type == "chainTrap" || item.type == "beartrap")
                rewards.Add("junk|1");
            switch (item.type)
            {
                case "chainTrap":
                    rewards.Add(UnityEngine.Random.value < 0.5f ? "chain_well|1" : "spring|1");
                    break;
                case "beartrap":
                    rewards.Add(UnityEngine.Random.value < 0.6f ? "spring|1" : "nail|" + UnityEngine.Random.Range(2, 4));
                    break;
                case "firecraft_tubularMagazine":
                    rewards.Add("ammo_single_shotgun|3");
                    break;
            }
            if (item.baseClass.itemsAfterUsing != null)
                foreach (var reward in item.baseClass.itemsAfterUsing)
                    if (reward?.item != null && reward.amount > 0)
                        rewards.Add(reward.item.type + "|" + reward.amount.ToString(CultureInfo.InvariantCulture));

            item.removeAmount(1);
            ContainerStateFanout.Broadcast(net, inv, evenIfEmpty: true);
            if (rewards.Count == 0)
                return;
            var grant = new PlayerSpecialMessage { Method = GrantPrefix + string.Join("|", rewards) };
            net.SendToPlayer(playerId, NetMessageType.PlayerSpecial, w => grant.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal static void ApplyGrant(string message)
        {
            Inventory bag = Player.Instance?.Inventory;
            if (bag == null)
                return;
            string[] fields = message.Substring(GrantPrefix.Length).Split('|');
            for (int i = 0; i + 1 < fields.Length; i += 2)
            {
                if (!int.TryParse(fields[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int count) || count <= 0)
                    continue;
                bag.addItemTypeToPlayer(fields[i], count, dropIfNoRoom: true);
                Singleton<UI>.Instance?.journal?.showJournalInfoPopup("InvItem", fields[i]);
            }
            Player.Instance.refreshRecipes();
        }
    }

    /// <summary>
    /// ITEM-GAP-05: Toolbox / Acid / 9V Battery drag onto a shared-container target
    /// snapshots the target container before/after and sends ContainerAction diffs.
    /// </summary>
    [HarmonyPatch(typeof(InventoryController), "stackOrSwampItems")]
    internal static class NightmareSharedDragMutatePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private struct State
        {
            public Inventory Inv;
            public Dictionary<int, SlotSnapshot> Before;
        }

        private static bool IsSharedTargetTool(string type)
            => type == "toolbox" || type == "acid" || type == "battery9v";

        private static void Prefix(InvItemClass destItem, InvItemClass sourceItem, out State __state)
        {
            __state = default;
            if (InvItemClass.isNull(destItem) || InvItemClass.isNull(sourceItem))
                return;
            if (!IsSharedTargetTool(sourceItem.type))
                return;
            if (!NetGuard.Connected(out _) || LanNetworkManager.IsApplyingRemoteState)
                return;
            if (!ContainerSyncHelpers.IsContainer(destItem.slot))
                return;
            Inventory inv = destItem.slot.inventory;
            if (inv == null || PersonalPads.Contains(inv.transform))
                return;
            __state.Inv = inv;
            __state.Before = ContainerSnapshotHelper.TakeSnapshot(inv);
        }

        private static void Postfix(State __state)
        {
            if (__state.Inv != null && __state.Before != null)
                ContainerSnapshotHelper.SendDiff(__state.Inv, __state.Before);
        }
    }

    /// <summary>
    /// ITEM-GAP-06: Preserve vanilla prefab baseClass.maxAmount when Strong/Vigor is not active
    /// and compute Strong-aware effective stack capacity for cross-peer transfers.
    /// </summary>
    [HarmonyPatch(typeof(InvItemClass), nameof(InvItemClass.refresh))]
    internal static class NightmareStrongStackPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static readonly Dictionary<string, int> VanillaMaxAmounts = new Dictionary<string, int>(64); // process-scoped: immutable vanilla prefab defaults

        internal static int EffectiveMaxAmount(InvItem def)
        {
            if (def == null)
                return 1;
            int baseMax = def.maxAmount;
            if (!def.stackable)
                return Math.Max(1, baseMax);
            if (!InstalledGame.IsNightmare)
                return baseMax;
            if (baseMax < 5)
                return Math.Max(baseMax, def.isAmmo ? 3 : 4);
            switch (baseMax)
            {
                case 5: return 6;
                case 10: return 12;
                case 15: return 20;
                case 50: return 60;
                default: return baseMax;
            }
        }

        private static void Prefix(InvItemClass __instance)
        {
            if (__instance == null || __instance.baseClass == null || !__instance.baseClass.stackable)
                return;
            string key = __instance.baseClass.type;
            if (string.IsNullOrEmpty(key))
                return;
            if (!VanillaMaxAmounts.TryGetValue(key, out int vanilla))
            {
                VanillaMaxAmounts[key] = __instance.baseClass.maxAmount;
                vanilla = __instance.baseClass.maxAmount;
            }
            bool localStrong = Player.Instance != null && Player.Instance.skills != null && Player.Instance.skills.Strong;
            if (!localStrong && __instance.baseClass.maxAmount != vanilla)
                __instance.baseClass.maxAmount = vanilla;
        }
    }

    /// <summary>
    /// ITEM-GAP-07: Knife_thrown pickup destroys nearby shiny_rock_obj_01 locally in RN;
    /// broadcast WorldObjectRemoved so all peers and late-joiners retire the marker too.
    /// </summary>
    [HarmonyPatch(typeof(Inventory), nameof(Inventory.getNextFreeSlotInPlayer))]
    internal static class NightmareKnifeShinyRockPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var destroy = AccessTools.Method(typeof(UnityEngine.Object), nameof(UnityEngine.Object.Destroy), new[] { typeof(UnityEngine.Object) });
            int marker = code.FindIndex(op => op.opcode == OpCodes.Ldstr && Equals(op.operand, "shiny_rock_obj_01"));
            int call = marker >= 0 ? code.FindIndex(marker + 1, op => op.Calls(destroy)) : -1;
            if (call < 0)
                throw new InvalidOperationException("Reoccurring Nightmare thrown knife marker destruction changed.");
            code[call].operand = AccessTools.Method(typeof(NightmareKnifeShinyRockPatch), nameof(DestroyAndBroadcast));
            return code;
        }

        private static void DestroyAndBroadcast(UnityEngine.Object target)
        {
            if (target is GameObject rock && NetGuard.Connected(out LanNetworkManager net)
                && !LanNetworkManager.IsApplyingRemoteState && !PersonalPads.Contains(rock.transform))
            {
                Vector3 pos = rock.transform.position;
                net.SendWorldObjectRemoved(new WorldObjectRemovedMessage
                {
                    PosX = pos.x,
                    PosY = pos.y,
                    PosZ = pos.z,
                    ObjectName = rock.name,
                    Mode = WorldObjectRemovedMessage.ModeRemove
                });
            }
            UnityEngine.Object.Destroy(target);
        }
    }

    /// <summary>
    /// ITEM-GAP-08: Empty deathDrop containers strip their Selectable component locally in RN.
    /// Broadcast a seal notice so peers strip Selectable on non-DeathDrop deathDrop containers too.
    /// </summary>
    [HarmonyPatch(typeof(Inventory), nameof(Inventory.hide))]
    internal static class NightmareDeathDropSelectablePatch
    {
        internal const string SealPrefix = "DeathDropSealed:";

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Prefix(Inventory __instance, out bool __state)
        {
            __state = __instance != null && __instance.invType == Inventory.InvType.deathDrop
                && !__instance.removeWhenEmpty
                && __instance.GetComponent<Selectable>() != null
                && __instance.getAllItems().Count == 0;
        }

        private static void Postfix(Inventory __instance, bool __state)
        {
            if (!__state || __instance == null || !NetGuard.Connected(out LanNetworkManager net))
                return;
            if (LanNetworkManager.IsApplyingRemoteState || PersonalPads.Contains(__instance.transform))
                return;
            Vector3 p = __instance.transform.position;
            var inv = CultureInfo.InvariantCulture;
            var msg = new PlayerSpecialMessage
            {
                Method = SealPrefix
                    + p.x.ToString("0.##", inv) + "|"
                    + p.y.ToString("0.##", inv) + "|"
                    + p.z.ToString("0.##", inv)
            };
            if (net.Role == NetworkRole.Host)
                net.Broadcast(NetMessageType.PlayerSpecial, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
            else
                net.Send(NetMessageType.PlayerSpecial, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal static bool HandleMessage(LanNetworkManager net, string method)
        {
            if (string.IsNullOrEmpty(method) || !method.StartsWith(SealPrefix, StringComparison.Ordinal))
                return false;
            string[] parts = method.Substring(SealPrefix.Length).Split('|');
            if (parts.Length != 3)
                return true;
            var invCulture = CultureInfo.InvariantCulture;
            if (!float.TryParse(parts[0], NumberStyles.Float, invCulture, out float x)
                || !float.TryParse(parts[1], NumberStyles.Float, invCulture, out float y)
                || !float.TryParse(parts[2], NumberStyles.Float, invCulture, out float z))
                return true;
            Vector3 pos = new Vector3(x, y, z);
            Inventory target = WorldQueryHelper.FindNearest<Inventory>(pos, 2.5f);
            if (target != null && target.invType == Inventory.InvType.deathDrop && target.getAllItems().Count == 0)
            {
                Selectable sel = target.GetComponent<Selectable>();
                if (sel != null)
                    UnityEngine.Object.Destroy(sel);
                if (net != null && net.Role == NetworkRole.Host)
                {
                    var relay = new PlayerSpecialMessage { Method = method };
                    net.SendToAllExcept(net.CurrentReceivePlayerId, NetMessageType.PlayerSpecial,
                        w => relay.Serialize(w), DeliveryMethod.ReliableOrdered);
                }
            }
            return true;
        }
    }
}
