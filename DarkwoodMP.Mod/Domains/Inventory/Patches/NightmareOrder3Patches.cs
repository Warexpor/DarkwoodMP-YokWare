using System.Collections.Generic;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>The host identifies which player a Tank is chasing for Nightmare's interaction gates.</summary>
    internal static class NightmareTankChaseGate
    {
        internal const string ChaseStarted = "NightmareTankChase=1";
        internal const string ChaseEnded = "NightmareTankChase=0";
        internal const string Reason = "tank_chase";

        private static readonly HashSet<int> _chasedPeers = new HashSet<int>(); // reset-in: Reset
        private static bool _localChased; // reset-in: Reset

        internal static void Reset()
        {
            _chasedPeers.Clear();
            _localChased = false;
        }

        internal static void ClearPeer(int playerId) => _chasedPeers.Remove(playerId);

        internal static bool IsChasingTank(Character c)
            => c != null && c.alive && c.behaviour == Character.Behaviour.chasingTarget
                && c.target != null && c.gameObject.activeInHierarchy && c.gameObject.name == "Tank"
                && !PersonalPads.Contains(c.transform);

        internal static bool LocalChasedByTank(Transform interaction)
            => _localChased && ClientWorldHelper.IsClient && interaction != null
                && Player.Instance != null && !PersonalPads.Contains(Player.Instance.transform)
                && !PersonalPads.Contains(interaction);

        internal static bool IsPeerChased(LanNetworkManager net, int playerId)
        {
            Transform body = net.GetProxy(playerId)?.transform;
            if (!InstalledGame.NightmareCoopEnabled || body == null || PersonalPads.Contains(body))
                return false;
            int count = CharacterTracker.CopyAll(out Character[] all);
            for (int i = 0; i < count; i++)
            {
                Character c = all[i];
                if (c != null && c.target == body && IsChasingTank(c))
                    return true;
            }
            return false;
        }

        internal static void SyncPeer(LanNetworkManager net, int playerId, bool chased)
        {
            if (!net.IsPeerReadyForGameplay(playerId))
                return;
            bool changed = chased ? _chasedPeers.Add(playerId) : _chasedPeers.Remove(playerId);
            if (!changed)
                return;
            var msg = new PlayerSpecialMessage { Method = chased ? ChaseStarted : ChaseEnded };
            net.SendToPlayer(playerId, NetMessageType.PlayerSpecial, msg.Serialize, DeliveryMethod.ReliableOrdered);
        }

        internal static void ApplyChase(bool chased) => _localChased = chased;

        internal static void ShowTooDangerous()
            => Player.Instance?.displayMessage(TooDangerousMessage());

        internal static string TooDangerousMessage()
        {
            LanguageCode lang = Language.CurrentLanguage();
            return lang == LanguageCode.ES ? "¡Justo ahora es demasiado peligroso!"
                : lang == LanguageCode.RU ? "Сейчас слишком опасно!"
                : lang == LanguageCode.PL ? "Teraz jest tu zbyt niebezpiecznie!"
                : lang == LanguageCode.DE ? "Es ist gerade zu gefährlich!"
                : lang == LanguageCode.ZH ? "现在太危险了！"
                : "It's too dangerous right now!";
        }
    }

    [HarmonyPatch(typeof(ItemMenu), nameof(ItemMenu.initialize))]
    internal static class NightmareItemMenuTankGatePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(Transform __0, ref int ___numberofIcons)
        {
            if (!NightmareTankChaseGate.LocalChasedByTank(__0) || __0.GetComponent<Item>() == null)
                return true;
            ___numberofIcons = 0;
            NightmareTankChaseGate.ShowTooDangerous();
            return false;
        }
    }

    [HarmonyPatch(typeof(Examinable), nameof(Examinable.examine))]
    internal static class NightmareExaminableTankGatePatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static bool Prefix(Examinable __instance)
        {
            if (Core.currentProfile?.chapter != 2 || !NightmareTankChaseGate.LocalChasedByTank(__instance.transform))
                return true;
            NightmareTankChaseGate.ShowTooDangerous();
            return false;
        }
    }
}
