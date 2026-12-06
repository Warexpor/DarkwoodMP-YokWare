using System;
using System.Collections.Generic;
using DWMPHorde.Logging;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Location.SaveState.loadValues replaces the authored spawn with its saved object ID.
    /// If that ID cannot be resolved (or the save dropped the child entirely), restore or
    /// rebuild the authored PlayerSpawn before transportToLocation dereferences it and
    /// soft-locks on a black screen with inputs disabled.
    /// </summary>
    [HarmonyPatch(typeof(OutsideLocations), nameof(OutsideLocations.transportToLocation))]
    public static class OutsideLocationSpawnRepairPatch
    {
        private readonly struct AuthoredSpawn
        {
            public readonly Vector3 LocalPos;
            public readonly Quaternion LocalRot;

            public AuthoredSpawn(float x, float y, float z, float rx = 0f, float ry = 0f, float rz = 0f, float rw = 1f)
            {
                LocalPos = new Vector3(x, y, z);
                LocalRot = new Quaternion(rx, ry, rz, rw);
            }
        }

        // Exact Location.playerSpawn local transforms from the vanilla outside_*.unity scenes.
        private static readonly Dictionary<string, AuthoredSpawn> AuthoredSpawns = // process-scoped: immutable vanilla scene spawn table
            new Dictionary<string, AuthoredSpawn>(StringComparer.OrdinalIgnoreCase)
            {
                ["outside_bunker_underground_02"] = new AuthoredSpawn(-2615f, 0f, -449f, 0f, 0.21064427f, 0f, 0.97756284f),
                ["outside_bunker_underground_part2_01"] = new AuthoredSpawn(-2501f, 0f, -2159f),
                ["outside_church_underground_01"] = new AuthoredSpawn(-413f, 0f, -513.61475f),
                ["outside_church_underground_02"] = new AuthoredSpawn(-387f, 0f, -516f),
                ["outside_cottage_snail_01"] = new AuthoredSpawn(-187f, 0f, 130f),
                ["outside_doctor_house_01"] = new AuthoredSpawn(-3768.986f, 0f, -5629.6196f),
                ["outside_oneChance_01"] = new AuthoredSpawn(-3772f, 0f, 2397f),
                ["outside_roadToHome_01"] = new AuthoredSpawn(-4577f, 0f, -8190f),
                ["outside_underground_Ch2_01"] = new AuthoredSpawn(-3799f, 0f, -2520f),
                ["outside_village_ch1_01"] = new AuthoredSpawn(-431f, 0f, 3888f),
                ["outside_village_ch1_cottage01_underground_01"] = new AuthoredSpawn(505f, 0f, -61f),
                ["outside_village_ch2_cellar_01"] = new AuthoredSpawn(-783f, 0f, -55f),
                ["outside_well_underground_01"] = new AuthoredSpawn(-1979f, 0f, -2119f),
            };

        private static void Prefix(OutsideLocations __instance, string locationName)
        {
            if (__instance == null || __instance.spawnedLocations == null
                || string.IsNullOrEmpty(locationName)
                || !__instance.spawnedLocations.TryGetValue(locationName, out Location location)
                || location == null || location.playerSpawn != null)
                return;

            Transform spawn = location.transform.Find("PlayerSpawn");
            if (spawn != null)
            {
                location.playerSpawn = spawn.gameObject;
                ModLog.Event(LogCat.World, "[LocationSync] restored authored player spawn for '" + locationName + "'");
                return;
            }

            string trueName = Core.getTrueLocationName(locationName);
            if (!string.IsNullOrEmpty(trueName) && AuthoredSpawns.TryGetValue(trueName, out AuthoredSpawn authored))
            {
                location.playerSpawn = CreateSpawn(location.transform, authored.LocalPos, authored.LocalRot);
                ModLog.Event(LogCat.World,
                    "[LocationSync] rebuilt missing PlayerSpawn for '" + locationName
                    + "' at authored local " + authored.LocalPos);
                return;
            }

            PlayerSpawn nested = location.GetComponentInChildren<PlayerSpawn>(includeInactive: true);
            if (nested != null)
            {
                location.playerSpawn = nested.gameObject;
                ModLog.Event(LogCat.World,
                    "[LocationSync] restored nested PlayerSpawn '" + nested.name + "' for '" + locationName + "'");
                return;
            }

            location.playerSpawn = CreateSpawn(location.transform, Vector3.zero, Quaternion.identity);
            ModLog.Warn(LogCat.World,
                "[LocationSync] missing PlayerSpawn for unknown location '" + locationName
                + "' — created fallback spawn at location origin");
        }

        private static GameObject CreateSpawn(Transform parent, Vector3 localPos, Quaternion localRot)
        {
            var go = new GameObject("PlayerSpawn");
            go.transform.SetParent(parent, worldPositionStays: false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.AddComponent<PlayerSpawn>();
            try { Core.addToSaveable(go, isDynamic: true); }
            catch (Exception ex) { ModLog.Swallowed(ex); }
            return go;
        }
    }
}
