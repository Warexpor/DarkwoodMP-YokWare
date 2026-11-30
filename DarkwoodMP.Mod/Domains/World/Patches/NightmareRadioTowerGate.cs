using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Host-authoritative Reoccurring Nightmare Radio Tower underground entrance gate
    /// (CustomCursorAction.activate + Examinable.examine):
    /// blocks access if spot_sub_church_ruins_01 is present in sub_radioTower or if
    /// the requesting actor lacks oxygenTank_full and gasmask.
    /// </summary>
    internal static class NightmareRadioTowerGate
    {
        internal const string GateMsgPrefix = "NightmareGateMsg:";
        internal const string ReasonChurchForce = "church_force";
        internal const string ReasonGas = "radio_gas";

        internal static bool IsRadioTowerEntrance(string objectName)
            => string.Equals(objectName, "med_undergroundch2entrance_01_enter", StringComparison.OrdinalIgnoreCase);

        internal static bool IsBlocked(GameObject entrance, int actorPlayerId, bool checkChurchSpot, out string reasonCode)
        {
            reasonCode = null;
            if (!InstalledGame.NightmareCoopEnabled || entrance == null || !IsRadioTowerEntrance(entrance.name))
                return false;

            Location loc = ResolveRadioTowerLocation(entrance);
            if (loc == null || !string.Equals(loc.name, "sub_radioTower", StringComparison.OrdinalIgnoreCase))
                return false;

            if (checkChurchSpot && loc.objects != null)
            {
                for (int i = 0; i < loc.objects.Count; i++)
                {
                    if (loc.objects[i] != null
                        && string.Equals(loc.objects[i].name, "spot_sub_church_ruins_01", StringComparison.OrdinalIgnoreCase))
                    {
                        reasonCode = ReasonChurchForce;
                        return true;
                    }
                }
            }

            if (!ActorHasBreather(actorPlayerId))
            {
                reasonCode = ReasonGas;
                return true;
            }
            return false;
        }

        internal static bool ActorHasBreather(int actorPlayerId)
        {
            LanNetworkManager net = ModRuntime.Network;
            bool isLocal = net == null || actorPlayerId <= 0 || actorPlayerId == net.LocalPlayerId;
            if (isLocal)
            {
                Inventory inv = Player.Instance?.Inventory;
                if (inv == null)
                    return true;
                return inv.getItemInPlayer("oxygenTank_full") != null
                    || inv.getItemInPlayer("gasmask", 0.01f) != null;
            }

            var bag = PeerItemPresence.CopyOf(actorPlayerId);
            if (bag == null)
                return false;
            return (bag.TryGetValue("oxygenTank_full", out int tank) && tank > 0)
                || (bag.TryGetValue("gasmask", out int mask) && mask > 0);
        }

        internal static void SendGateMessageToPeer(LanNetworkManager net, int playerId, string reasonCode)
        {
            if (net == null || playerId <= 0 || string.IsNullOrEmpty(reasonCode))
                return;
            var msg = new PlayerSpecialMessage { Method = GateMsgPrefix + reasonCode };
            net.SendToPlayer(playerId, NetMessageType.PlayerSpecial, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal static void ApplyClientGateMessage(string method)
        {
            if (Player.Instance == null || string.IsNullOrEmpty(method)
                || !method.StartsWith(GateMsgPrefix, StringComparison.Ordinal))
                return;
            string code = method.Substring(GateMsgPrefix.Length);
            string text = LocalizedMessage(code);
            if (!string.IsNullOrEmpty(text))
                Player.Instance.displayMessage(text);
        }

        internal static string LocalizedMessage(string reasonCode)
        {
            if (reasonCode == NightmareTankChaseGate.Reason)
                return NightmareTankChaseGate.TooDangerousMessage();
            LanguageCode lang = Language.CurrentLanguage();
            if (reasonCode == ReasonChurchForce)
            {
                return lang == LanguageCode.ES ? "Una fuerza misteriosa bloquea el acceso."
                    : lang == LanguageCode.RU ? "Мистическая сила не даёт пройти."
                    : lang == LanguageCode.PL ? "Tajemnicza siła blokuje przejście."
                    : lang == LanguageCode.DE ? "Eine unbekannte Kraft hält mich auf."
                    : lang == LanguageCode.ZH ? "一股神秘的力量堵住了通道。"
                    : "A mysterious force blocks access.";
            }
            if (reasonCode == ReasonGas)
            {
                return lang == LanguageCode.ES ? "El sótano está lleno de algún tipo de gas. Necesito un aparato respiratorio para continuar."
                    : lang == LanguageCode.RU ? "Подвал заполнен каким-то газом. Мне понадобится дыхательный аппарат, чтобы пройти."
                    : lang == LanguageCode.PL ? "Piwnica jest wypełniona jakimś gazem. Żeby iść dalej, potrzebuję aparatu oddechowego."
                    : lang == LanguageCode.DE ? "Der Keller ist voller Gas. Ich brauche etwas um darin atmen zu können."
                    : lang == LanguageCode.ZH ? "地下室里充满了某种气体。我需要某种呼吸装置才能继续前进。"
                    : "The basement is filled with some kind of gas. I'll need a breathing apparatus to proceed.";
            }
            return null;
        }

        private static Location ResolveRadioTowerLocation(GameObject entrance)
        {
            Location loc = Location.getSubAtPos(entrance.transform.position);
            if (loc != null && string.Equals(loc.name, "sub_radioTower", StringComparison.OrdinalIgnoreCase))
                return loc;
            loc = entrance.transform.GetLocation();
            if (loc != null && string.Equals(loc.name, "sub_radioTower", StringComparison.OrdinalIgnoreCase))
                return loc;
            loc = Location.getAtPos(entrance.transform.position);
            if (loc != null && string.Equals(loc.name, "sub_radioTower", StringComparison.OrdinalIgnoreCase))
                return loc;
            return null;
        }
    }

    [HarmonyPatch(typeof(Examinable), nameof(Examinable.examine))]
    internal static class NightmareExaminableGatePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var opEquality = AccessTools.Method(typeof(string), "op_Equality", new[] { typeof(string), typeof(string) });
            var filter = AccessTools.Method(typeof(NightmareExaminableGatePatch), nameof(ShouldRunLocalRadioTowerGate));
            var attackers = AccessTools.Field(typeof(Player), nameof(Player.charactersAttackingMe));
            var readAttackers = AccessTools.Method(typeof(NightmareExaminableGatePatch), nameof(LocalAttackers));
            int patched = 0;
            int reads = 0;
            foreach (var op in code)
            {
                if (!op.LoadsField(attackers))
                    continue;
                op.opcode = OpCodes.Call;
                op.operand = readAttackers;
                reads++;
            }
            for (int i = 1; i < code.Count; i++)
            {
                if (Equals(code[i - 1].operand, "sub_radioTower") && code[i].Calls(opEquality))
                {
                    code.Insert(i + 1, new CodeInstruction(OpCodes.Call, filter));
                    patched++;
                    break;
                }
            }
            if (patched != 1 || reads == 0)
                throw new InvalidOperationException("Nightmare Examinable.examine interaction gates changed");
            return code;
        }

        // The host validates the requesting player's chase before replaying their examine.
        private static List<Character> LocalAttackers(Player player)
            => HostApplyGuard.Active && GeFireActorContext.PeekOr(0) > 0 ? null : player.charactersAttackingMe;

        private static bool ShouldRunLocalRadioTowerGate(bool locationMatched)
        {
            if (!locationMatched)
                return false;
            // Remote examine already validated against the requesting actor in ExaminableNetHandlers.
            if (HostApplyGuard.Active && GeFireActorContext.PeekOr(0) > 0)
                return false;
            return true;
        }
    }
}
