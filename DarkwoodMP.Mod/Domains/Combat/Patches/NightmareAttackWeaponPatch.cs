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
    /// <summary>The overhaul's damage and bleeding rolls look up the weapon of Player.Instance.</summary>
    [HarmonyPatch(typeof(Character), nameof(Character.getHit),
        typeof(float), typeof(Transform), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool))]
    internal static class NightmareAttackWeaponPatch
    {
        private static bool _attackerIsRemote; // process-scoped: synchronous scope disposed by the hit handler
        private static InvItemClass _weapon; // process-scoped: synchronous scope disposed by the hit handler
        private static AttackFlags _flags; // process-scoped: synchronous scope disposed by the hit handler

        [Flags]
        private enum AttackFlags : byte
        {
            Aiming = 1,
            Attacking = 2,
            Special = 4,
            Rush = 8,
            InCombat = 16,
            Strong = 32,
            BrotherHat = 64,
            UpgradedSweater = 128,
        }

        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        internal static void CaptureAttack(ref PlayerAttackMessage message, Player player)
        {
            if (!InstalledGame.IsNightmare || player == null)
                return;

            InvItemClass item = player.currentItem;
            if (!InvItemClass.isNull(item))
            {
                message.WeaponType = item.type;
                message.WeaponUpgrades = InvItemUpgradeWire.CollectNames(item);
            }

            AttackFlags flags = 0;
            if (player.aiming) flags |= AttackFlags.Aiming;
            if (player.attacking) flags |= AttackFlags.Attacking;
            if (player.specialAttacking) flags |= AttackFlags.Special;
            if (message.IsMelee && PlayerPrefs.GetInt("ThrustAttack") == 1) flags |= AttackFlags.Rush;
            if (player.InCombat) flags |= AttackFlags.InCombat;
            if (player.skills != null && player.skills.Strong) flags |= AttackFlags.Strong;
            if (player.Hotbar != null)
            {
                if (!InvItemClass.isNull(player.Hotbar.getItem("hat_brother", 0f)))
                    flags |= AttackFlags.BrotherHat;
                InvItemClass sweater = player.Hotbar.getItem("sweater", 0.01f);
                if (!InvItemClass.isNull(sweater) && sweater.durability > 0f
                    && sweater.upgrades?.Exists(upgrade => upgrade != null && upgrade.name == "itemUpgrade_lighter") == true)
                    flags |= AttackFlags.UpgradedSweater;
            }
            message.NightmareAttackFlags = (byte)flags;
        }

        internal readonly struct RemoteWeaponScope : IDisposable
        {
            private readonly bool _active;
            private readonly bool _previousRemote;
            private readonly InvItemClass _previousWeapon;
            private readonly AttackFlags _previousFlags;

            internal RemoteWeaponScope(PlayerAttackMessage message)
            {
                _active = InstalledGame.IsNightmare;
                _previousRemote = _attackerIsRemote;
                _previousWeapon = _weapon;
                _previousFlags = _flags;
                if (!_active)
                    return;

                _weapon = CreateAttackItem(message.WeaponType, message.WeaponUpgrades);
                _flags = (AttackFlags)message.NightmareAttackFlags;
                _attackerIsRemote = true;
            }

            public void Dispose()
            {
                if (!_active)
                    return;
                _weapon = _previousWeapon;
                _flags = _previousFlags;
                _attackerIsRemote = _previousRemote;
            }
        }

        private static InvItemClass WeaponOfAttacker(Player localPlayer)
            => _attackerIsRemote ? _weapon : localPlayer.currentItem;

        private static bool Aiming(Player player) => _attackerIsRemote ? HasFlag(AttackFlags.Aiming) : player.aiming;
        private static bool Attacking(Player player) => _attackerIsRemote ? HasFlag(AttackFlags.Attacking) : player.attacking;
        private static bool SpecialAttack(Player player) => _attackerIsRemote ? HasFlag(AttackFlags.Special) : player.specialAttacking;
        private static bool InCombat(Player player) => _attackerIsRemote ? HasFlag(AttackFlags.InCombat) : player.InCombat;
        private static bool Strong(PlayerSkills skills) => _attackerIsRemote ? HasFlag(AttackFlags.Strong) : skills.Strong;
        private static int RushAttack(string key) => _attackerIsRemote ? (HasFlag(AttackFlags.Rush) ? 1 : 0) : PlayerPrefs.GetInt(key);
        private static bool HasFlag(AttackFlags flag) => (_flags & flag) != 0;

        private static InvItemClass AttackGear(Inventory hotbar, string type, float minimumDurability)
        {
            if (!_attackerIsRemote)
                return hotbar.getItem(type, minimumDurability);
            if (type == "hat_brother" && HasFlag(AttackFlags.BrotherHat))
                return CreateAttackItem(type, null);
            if (type != "sweater" || !HasFlag(AttackFlags.UpgradedSweater))
                return null;
            return CreateAttackItem(type, new[] { "itemUpgrade_lighter" });
        }

        private static InvItemClass CreateAttackItem(string type, string[] upgrades)
        {
            if (string.IsNullOrEmpty(type))
                return null;
            InvItem template = Singleton<ItemsDatabase>.Instance?.getItem(type, false);
            if (template == null)
                return null;
            var item = new InvItemClass { type = template.type, baseClass = template, durability = 1f };
            InvItemUpgradeWire.Apply(item, upgrades);
            return item;
        }

        private static bool RoutePersonalMutator()
        {
            if (!_attackerIsRemote)
                return false;
            if (NetGuard.ConnectedHost(out var net) && net.CurrentReceivePlayerId > 0)
                net.SendToPlayer(net.CurrentReceivePlayerId, NetMessageType.NightmareHitMutator, _ => { },
                    DeliveryMethod.ReliableOrdered);
            return true;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            Replace(code, AccessTools.Field(typeof(Player), nameof(Player.currentItem)), nameof(WeaponOfAttacker), 10);
            Replace(code, AccessTools.Field(typeof(Player), nameof(Player.aiming)), nameof(Aiming), 1);
            Replace(code, AccessTools.Field(typeof(Player), nameof(Player.attacking)), nameof(Attacking), 1);
            Replace(code, AccessTools.Field(typeof(Player), nameof(Player.specialAttacking)), nameof(SpecialAttack), 4);
            Replace(code, AccessTools.PropertyGetter(typeof(Player), nameof(Player.InCombat)), nameof(InCombat), 1);
            Replace(code, AccessTools.PropertyGetter(typeof(PlayerSkills), nameof(PlayerSkills.Strong)), nameof(Strong), 1);
            Replace(code, AccessTools.Method(typeof(Inventory), "getItem", new[] { typeof(string), typeof(float) }),
                nameof(AttackGear), 2);
            Replace(code, AccessTools.Method(typeof(PlayerPrefs), nameof(PlayerPrefs.GetInt), new[] { typeof(string) }),
                nameof(RushAttack), 2, "ThrustAttack");

            // The next byPlayer-only branch rolls a personal buff using the attacker's
            // cooldown, skills, and current effects. Relay it to that player at this point.
            int mutator = code.FindIndex(op => Equals(op.operand, "randomBuff"));
            var mode = AccessTools.Field(typeof(GameProfile), nameof(GameProfile.int4));
            int condition = mutator > 0 ? code.FindLastIndex(mutator - 1, op => op.LoadsField(mode)) : -1;
            if (condition < 0 || !code[condition + 1].LoadsConstant(8)
                || !(code[condition + 2].operand is Label endOfMutator))
                throw new InvalidOperationException("Reoccurring Nightmare personal hit mutator hook did not match v1.1g.");
            code.Insert(condition + 3, new CodeInstruction(OpCodes.Call,
                AccessTools.Method(typeof(NightmareAttackWeaponPatch), nameof(RoutePersonalMutator))));
            code.Insert(condition + 4, new CodeInstruction(OpCodes.Brtrue, endOfMutator));
            return code;
        }

        private static void Replace(List<CodeInstruction> code, System.Reflection.MemberInfo original,
            string replacement, int expected, string precedingString = null)
        {
            var method = AccessTools.Method(typeof(NightmareAttackWeaponPatch), replacement);
            int replaced = 0;
            for (int i = 0; i < code.Count; i++)
            {
                var op = code[i];
                if (!Equals(op.operand, original)
                    || (precedingString != null && (i == 0 || !Equals(code[i - 1].operand, precedingString))))
                    continue;
                op.opcode = OpCodes.Call;
                op.operand = method;
                replaced++;
            }
            if (replaced != expected)
                throw new InvalidOperationException($"Reoccurring Nightmare hit hook {replacement} matched {replaced}, expected {expected}.");
        }
    }
}
