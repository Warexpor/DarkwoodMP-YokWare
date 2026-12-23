using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    [HarmonyPatch(typeof(DialogueWindow), nameof(DialogueWindow.openTrade))]
    internal static class NightmareTradeOpenPatch
    {
        private static DialogueWindow _pending; // reset-in: Reset
        private static int _requestId; // reset-in: Reset
        private static bool _initializingStock; // process-scoped: restored in HandleOpenRequest

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        internal static void Reset()
        {
            _pending = null;
            _requestId = 0;
        }

        private static bool NeedsStock(NPC npc)
        {
            if (npc?.inventory?.slots == null || Core.currentProfile == null)
                return false;
            int capacity = npc.inventory.slots.Count;
            return (capacity == 3 && Core.currentProfile.chapter == 2) || (capacity < 8 && npc.name == "cripple");
        }

        internal static void EnsureCrippleShop(NPC npc)
        {
            if (!InstalledGame.IsNightmare || npc?.name != "cripple")
                return;
            npc.wantsToTrade = true;
            npc.trader = true;
            if (npc.itemCategories != null && npc.itemCategories.Count < 2)
            {
                npc.itemCategories.Add(InvItem.Category.junk);
                npc.itemCategories.Add(InvItem.Category.consumable);
            }
            if (npc.inventory != null)
                npc.inventory.invType = Inventory.InvType.shop;
        }

        private static bool Prefix(DialogueWindow __instance, out bool __state)
        {
            __state = false;
            if (_initializingStock || __instance.tweening || !NeedsStock(__instance.npc)
                || !NetGuard.Connected(out var net))
                return true;
            if (net.Role == NetworkRole.Host)
            {
                EnsureCrippleShop(__instance.npc);
                __state = true;
                return true;
            }
            PeerItemPresence.SendFullLocalInventory();
            _pending = __instance;
            _requestId = _requestId == int.MaxValue ? 1 : _requestId + 1;
            NpcRef target = NpcRef.Of(__instance.npc);
            var request = new TradeInventorySyncMessage
            {
                NpcName = target.Name, InDream = target.Dream, HasPos = true,
                PosX = target.Pos.x, PosY = target.Pos.y, PosZ = target.Pos.z,
                OpenRequestId = _requestId,
                ActorVitalUpgrades = (byte)((Player.Instance.healthUpgrades > 0 ? PlayerStateMessage.NightmareFlagHealthUpgrade : 0)
                    | (Player.Instance.staminaUpgrades > 0 ? PlayerStateMessage.NightmareFlagStaminaUpgrade : 0))
            };
            net.Send(NetMessageType.TradeInventorySync, w => request.Serialize(w), DeliveryMethod.ReliableOrdered);
            return false;
        }

        private static void Postfix(DialogueWindow __instance, bool __state)
        {
            if (__state && !NeedsStock(__instance.npc))
                TradeInventorySync.BroadcastNpcInventory(__instance.npc);
        }

        internal static void HandleOpenRequest(LanNetworkManager net, TradeInventorySyncMessage request)
        {
            int actor = net.CurrentReceivePlayerId;
            NPC npc = InstalledGame.IsNightmare && request.HasPos && actor > 0 && net.IsPeerReadyForGameplay(actor)
                ? TradeInventorySync.FindNpcByName(request) : null;
            DialogueWindow window = Singleton<UI>.Instance?.dialogueWindow;
            bool eligible = npc?.inventory != null && window != null && DialogMirror.HostInTalk(NpcRef.Of(npc), actor);
            if (eligible && NeedsStock(npc))
            {
                EnsureCrippleShop(npc);
                NPC previous = window.npc;
                window.npc = npc;
                _initializingStock = true;
                GeFireActorContext.Push(actor);
                byte? previousUpgrades = NightmareTraderRollPatch.OpeningVitalUpgrades;
                NightmareTraderRollPatch.OpeningVitalUpgrades = request.ActorVitalUpgrades;
                try
                {
                    window.openTrade();
                }
                finally
                {
                    NightmareTraderRollPatch.OpeningVitalUpgrades = previousUpgrades;
                    GeFireActorContext.Pop();
                    _initializingStock = false;
                    window.npc = previous;
                }
                TradeInventorySync.BroadcastNpcInventory(npc);
            }
            var reply = eligible ? TradeInventorySync.BuildMessage(npc) : default;
            reply.OpenRequestId = eligible && !NeedsStock(npc) ? request.OpenRequestId : -request.OpenRequestId;
            net.SendToPlayer(actor, NetMessageType.TradeInventorySync, w => reply.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal static void CancelOpen(int requestId)
        {
            if (_requestId == requestId)
                _pending = null;
        }

        internal static void FinishOpen(NPC npc, int requestId)
        {
            if (requestId <= 0 || _requestId != requestId || _pending == null || _pending.npc != npc)
                return;
            DialogueWindow window = _pending;
            _pending = null;
            if (window.opened && !window.tweening && !NeedsStock(npc) && Player.Instance != null && !Player.Instance.inShop)
            {
                bool prevAllow = DialogMirror.AllowOwnerCaptureDuringApply;
                DialogMirror.AllowOwnerCaptureDuringApply = true;
                try { window.openTrade(); }
                finally { DialogMirror.AllowOwnerCaptureDuringApply = prevAllow; }
            }
        }

        private static bool InitializingStock() => _initializingStock;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            var profile = AccessTools.Field(typeof(Core), nameof(Core.currentProfile));
            var npc = AccessTools.Field(typeof(DialogueWindow), nameof(DialogueWindow.npc));
            var scoped = AccessTools.Method(typeof(NightmareTradeOpenPatch), nameof(InitializingStock));
            int start = code.FindIndex(instruction => profile != null && instruction.LoadsField(profile));
            int end = code.FindLastIndex(instruction => instruction.operand is MethodInfo method
                && method.Name == nameof(Component.GetComponent) && method.IsGenericMethod
                && method.GetGenericArguments()[0] == typeof(Inventory)) - 2;
            if (start <= 0 || end <= start || code[end].opcode != OpCodes.Ldarg_0
                || !code[end + 1].LoadsField(npc) || code[code.Count - 1].opcode != OpCodes.Ret)
                throw new InvalidOperationException("Nightmare trade stock block changed");

            Label stock = generator.DefineLabel();
            Label exit = generator.DefineLabel();
            code[start].labels.Add(stock);
            code[code.Count - 1].labels.Add(exit);
            code.InsertRange(end, new[]
            {
                new CodeInstruction(OpCodes.Call, scoped).MoveLabelsFrom(code[end]),
                new CodeInstruction(OpCodes.Brtrue, exit)
            });
            code.InsertRange(0, new[]
            {
                new CodeInstruction(OpCodes.Call, scoped),
                new CodeInstruction(OpCodes.Brtrue, stock)
            });
            return code;
        }
    }
}
