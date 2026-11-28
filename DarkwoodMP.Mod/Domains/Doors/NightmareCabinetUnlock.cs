using System;
using DWMPHorde.Networking;
using DWMPHorde.Patches;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Sync
{
    internal sealed class NightmareCabinetUnlock : MonoBehaviour
    {
        internal Locked.SaveState NativeState;

        internal static bool IsCabinet(Item item)
            => InstalledGame.IsNightmare && Core.currentProfile?.chapter < 2 && item != null
                && item.health > 999 && item.name.StartsWith("Wardrobe", StringComparison.Ordinal);

        internal static void Record(Item item, Locked.SaveState state)
        {
            NightmareCabinetUnlock marker = item.GetComponent<NightmareCabinetUnlock>()
                ?? item.gameObject.AddComponent<NightmareCabinetUnlock>();
            marker.NativeState = state;
        }

        internal LockedUnlockMessage Describe()
        {
            Vector3 pos = WorldPos.Key(transform.position);
            return new LockedUnlockMessage
            {
                PosX = pos.x, PosY = pos.y, PosZ = pos.z,
                RemovedCabinetLock = true, CabinetName = gameObject.name,
                SaveId = WorldQueryHelper.FurnitureSaveId(gameObject),
                Pad = NightmareWorldPad.ScopeOf(transform)
            };
        }

        internal static void Apply(Item item, Locked locked, Locked.SaveState state)
        {
            if (item.GetComponent<Examinable>() == null)
                item.gameObject.AddComponent<Examinable>().examined = true;
            if (locked != null)
            {
                locked.locked = false;
                Destroy(locked);
            }
            state.locked = false;
            Record(item, state);
        }
    }

    [HarmonyPatch(typeof(Locked.SaveState), nameof(Locked.SaveState.loadValues))]
    internal static class NightmareCabinetLoadPatch
    {
        private static bool Prepare() => InstalledGame.IsNightmare;

        private static void Postfix(Locked.SaveState __instance, Locked __0)
        {
            Item item = __0 != null ? __0.GetComponent<Item>() : null;
            if (!__instance.locked && NightmareCabinetUnlock.IsCabinet(item))
                NightmareCabinetUnlock.Apply(item, __0, __instance);
        }
    }

    [HarmonyPatch(typeof(SaveManager.SavedObj), nameof(SaveManager.SavedObj.StoreObject))]
    internal static class NightmareCabinetSavePatch
    {
        private static bool Prepare() => InstalledGame.IsNightmare;

        private static void Postfix(SaveManager.SavedObj __instance, GameObject __0)
        {
            var marker = __0 != null ? __0.GetComponent<NightmareCabinetUnlock>() : null;
            if (marker != null && __0.GetComponent<Locked>()?.locked != true)
                __instance.lockS = marker.NativeState;
        }
    }
}
