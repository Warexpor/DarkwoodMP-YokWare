using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using DWMPHorde.Networking;
using DWMPHorde.Sync;
using HarmonyLib;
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

        private static bool Prepare() => InstalledGame.IsNightmare;

        internal static void AddWeapon(ref PlayerAttackMessage message, InvItemClass item)
        {
            if (!InstalledGame.IsNightmare || InvItemClass.isNull(item))
                return;
            message.WeaponType = item.type;
            message.WeaponUpgrades = InvItemUpgradeWire.CollectNames(item);
        }

        internal readonly struct RemoteWeaponScope : IDisposable
        {
            private readonly bool _active;
            private readonly bool _previousRemote;
            private readonly InvItemClass _previousWeapon;

            internal RemoteWeaponScope(PlayerAttackMessage message)
            {
                _active = InstalledGame.IsNightmare;
                _previousRemote = _attackerIsRemote;
                _previousWeapon = _weapon;
                if (!_active)
                    return;

                InvItemClass weapon = null;
                if (!string.IsNullOrEmpty(message.WeaponType))
                {
                    InvItem template = Singleton<ItemsDatabase>.Instance?.getItem(message.WeaponType, false);
                    if (template != null)
                    {
                        weapon = new InvItemClass { type = template.type, baseClass = template };
                        InvItemUpgradeWire.Apply(weapon, message.WeaponUpgrades);
                    }
                }
                _weapon = weapon;
                _attackerIsRemote = true;
            }

            public void Dispose()
            {
                if (!_active)
                    return;
                _weapon = _previousWeapon;
                _attackerIsRemote = _previousRemote;
            }
        }

        private static InvItemClass WeaponOfAttacker(Player localPlayer)
            => _attackerIsRemote ? _weapon : localPlayer.currentItem;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var currentItem = AccessTools.Field(typeof(Player), nameof(Player.currentItem));
            var readWeapon = AccessTools.Method(typeof(NightmareAttackWeaponPatch), nameof(WeaponOfAttacker));
            int replaced = 0;
            foreach (var op in code)
            {
                if (!op.LoadsField(currentItem))
                    continue;
                op.opcode = OpCodes.Call;
                op.operand = readWeapon;
                replaced++;
            }
            if (replaced != 10)
                throw new InvalidOperationException("Reoccurring Nightmare hit weapon hooks did not match v1.1g.");
            return code;
        }
    }
}
