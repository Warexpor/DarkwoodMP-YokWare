using System;
using System.Collections.Generic;
using System.Globalization;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using DWMPHorde.Sync;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Host-authoritative sync for Reoccurring Nightmare's hidden Generator examine loot
    /// (Examinable.examine on Generator* items): ensures only the examining player receives
    /// the single rolled item and every peer (including late joiners) removes the Examinable
    /// component so the generator cannot be looted multiple times.
    /// </summary>
    internal static class NightmareGeneratorExamineSync
    {
        internal const string LootPrefix = "NightmareGenLoot:";
        internal const string StripPrefix = "NightmareGenStrip:";

        private struct StrippedGenerator
        {
            public Vector3 Pos;
            public string Name;
        }

        private static readonly List<StrippedGenerator> _stripped = new List<StrippedGenerator>(); // reset-in: Reset
        private static readonly List<StrippedGenerator> _pendingStrips = new List<StrippedGenerator>(); // reset-in: Reset

        internal static void Reset()
        {
            _stripped.Clear();
            _pendingStrips.Clear();
        }

        internal static bool IsNightmareGenerator(Examinable examinable)
            => InstalledGame.NightmareCoopEnabled
                && examinable != null
                && examinable.gameObject != null
                && examinable.gameObject.name.StartsWith("Generator", StringComparison.Ordinal)
                && examinable.GetComponent<Item>() != null;

        internal static bool IsGeneratorObjectName(string name)
            => InstalledGame.NightmareCoopEnabled
                && !string.IsNullOrEmpty(name)
                && name.StartsWith("Generator", StringComparison.Ordinal);

        /// <summary>
        /// Exact RN v1.1g Generator hidden-loot table (40% playerUpgradeIngredient,
        /// else 30% ring2, else chitin).
        /// </summary>
        internal static string RollGeneratorReward(float roll1, float roll2)
            => NightmareCampaignPolicy.RollGeneratorExamineReward(roll1, roll2);

        internal static bool IsAllowedReward(string itemType)
            => itemType == "playerUpgradeIngredient" || itemType == "ring2" || itemType == "chitin";

        internal static string LocalizedGeneratorMessage(LanguageCode lang)
        {
            return lang == LanguageCode.ES ? "Hay algo inusual debajo del motor del generador."
                : lang == LanguageCode.RU ? "Что-то странное находится под мотором генератора."
                : lang == LanguageCode.PL ? "Pod silnikiem generatora znajduje się coś dziwnego."
                : lang == LanguageCode.DE ? "Da ist etwas Seltsames unter dem Generator."
                : lang == LanguageCode.ZH ? "发电机电机下面有什么不寻常的东西。"
                : "There's something unusual underneath the generator motor.";
        }

        internal static bool TryHostCommitRemote(LanNetworkManager net, int requesterId, Examinable best)
        {
            if (!IsNightmareGenerator(best) || net == null || net.Role != NetworkRole.Host)
                return false;

            RemotePlayerProxy actor = net.GetProxy(requesterId);
            Player local = Player.Instance;
            if (actor == null || local == null || !net.IsPeerReadyForGameplay(requesterId)
                || actor.CachedCharBase?.alive != true
                || PersonalPads.Contains(best.transform)
                || NightmareWorldPad.ScopeOf(actor.transform) != NightmareWorldPad.ScopeOf(best.transform))
            {
                return true;
            }

            if (!NightmareContainerOpenPatch.IsWithinInteractReach(
                actor.transform, best, local, NightmareContainerOpenPatch.RemoteProxyReachLagMargin))
            {
                return true;
            }

            Vector3 pos = best.transform.position;
            string objectName = best.gameObject.name;

            DialogHostApplyGuard.RunHostWorldFanoutForPlayer(requesterId, () =>
                Core.sendTriggerInfo(best.gameObject, EventTrigger.Type.onExamine));

            string reward = RollGeneratorReward(UnityEngine.Random.Range(0f, 1f), UnityEngine.Random.Range(0f, 1f));
            UnityEngine.Object.Destroy(best);

            RecordAndBroadcastStrip(net, pos, objectName);

            var lootMsg = new PlayerSpecialMessage { Method = LootPrefix + reward };
            net.SendToPlayer(requesterId, NetMessageType.PlayerSpecial, w => lootMsg.Serialize(w), DeliveryMethod.ReliableOrdered);
            ModRuntime.LegacyInfo($"[ExamineSync] RN generator loot committed for p{requesterId}: {reward} at {pos}");
            return true;
        }

        internal static void RecordAndBroadcastStrip(LanNetworkManager net, Vector3 pos, string objectName)
        {
            if (net == null || net.Role != NetworkRole.Host || string.IsNullOrEmpty(objectName))
                return;
            if (!ContainsEntry(_stripped, pos, objectName))
                _stripped.Add(new StrippedGenerator { Pos = pos, Name = objectName });

            var msg = new PlayerSpecialMessage { Method = FormatStripPayload(pos, objectName) };
            net.Broadcast(NetMessageType.PlayerSpecial, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal static void SendStripToPeer(LanNetworkManager net, int playerId, Vector3 pos, string objectName)
        {
            if (net == null || net.Role != NetworkRole.Host || playerId <= 0 || string.IsNullOrEmpty(objectName))
                return;
            var msg = new PlayerSpecialMessage { Method = FormatStripPayload(pos, objectName) };
            net.SendToPlayer(playerId, NetMessageType.PlayerSpecial, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
        }

        internal static void SendStrippedTo(LanNetworkManager net, int playerId)
        {
            if (net == null || net.Role != NetworkRole.Host || playerId <= 0 || _stripped.Count == 0)
                return;
            for (int i = 0; i < _stripped.Count; i++)
            {
                StrippedGenerator entry = _stripped[i];
                var msg = new PlayerSpecialMessage { Method = FormatStripPayload(entry.Pos, entry.Name) };
                net.SendToPlayer(playerId, NetMessageType.PlayerSpecial, w => msg.Serialize(w), DeliveryMethod.ReliableOrdered);
            }
        }

        internal static void ApplyClientLoot(string method)
        {
            if (string.IsNullOrEmpty(method) || !method.StartsWith(LootPrefix, StringComparison.Ordinal))
                return;
            string itemType = method.Substring(LootPrefix.Length);
            if (!IsAllowedReward(itemType))
                return;

            Player local = Player.Instance;
            if (local == null)
                return;

            local.displayMessage(LocalizedGeneratorMessage(Language.CurrentLanguage()));
            if (local.Inventory != null)
            {
                InvItemClass added = local.Inventory.addItemTypeToPlayer(itemType, 1, dropIfNoRoom: true);
                if (!InvItemClass.isNull(added))
                    Singleton<UI>.Instance?.journal?.showJournalInfoPopup("InvItem", itemType);
            }
            local.refreshRecipes();
        }

        internal static void ApplyClientStrip(string method)
        {
            if (!TryParseStripPayload(method, out Vector3 pos, out string name))
                return;
            if (TryStripLocal(pos, name))
                return;
            if (!ContainsEntry(_pendingStrips, pos, name) && _pendingStrips.Count < 64)
                _pendingStrips.Add(new StrippedGenerator { Pos = pos, Name = name });
        }

        internal static void TryFlushPendingStrips()
        {
            if (_pendingStrips.Count == 0)
                return;
            for (int i = _pendingStrips.Count - 1; i >= 0; i--)
            {
                if (TryStripLocal(_pendingStrips[i].Pos, _pendingStrips[i].Name))
                    _pendingStrips.RemoveAt(i);
            }
        }

        private static bool TryStripLocal(Vector3 pos, string name)
        {
            Examinable target = WorldQueryHelper.FindNearestByName<Examinable>(pos, name, 3f);
            if (target == null)
                return false;
            UnityEngine.Object.Destroy(target);
            return true;
        }

        internal static string FormatStripPayload(Vector3 pos, string objectName)
        {
            var inv = CultureInfo.InvariantCulture;
            return StripPrefix
                + pos.x.ToString("0.##", inv) + "|"
                + pos.y.ToString("0.##", inv) + "|"
                + pos.z.ToString("0.##", inv) + "|"
                + objectName;
        }

        internal static bool TryParseStripPayload(string method, out Vector3 pos, out string name)
        {
            pos = Vector3.zero;
            name = null;
            if (string.IsNullOrEmpty(method) || !method.StartsWith(StripPrefix, StringComparison.Ordinal))
                return false;
            string[] parts = method.Substring(StripPrefix.Length).Split('|');
            if (parts.Length != 4 || string.IsNullOrEmpty(parts[3]))
                return false;
            var inv = CultureInfo.InvariantCulture;
            if (!float.TryParse(parts[0], NumberStyles.Float, inv, out float x)
                || !float.TryParse(parts[1], NumberStyles.Float, inv, out float y)
                || !float.TryParse(parts[2], NumberStyles.Float, inv, out float z))
                return false;
            pos = new Vector3(x, y, z);
            name = parts[3];
            return true;
        }

        private static bool ContainsEntry(List<StrippedGenerator> list, Vector3 pos, string name)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Name, name, StringComparison.Ordinal)
                    && Vector3.SqrMagnitude(list[i].Pos - pos) < 4f)
                    return true;
            }
            return false;
        }
    }
}
