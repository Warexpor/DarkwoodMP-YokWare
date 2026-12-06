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
        private readonly struct AuthoredLocationSpec
        {
            public readonly Vector3 LocalPos;
            public readonly Quaternion LocalRot;
            // Conservative floor (~20% of authored Transform count) below which a saved pad is
            // missing its static scene hierarchy (e.g. sav/savs split) and must be respawned fresh.
            public readonly int MinTransforms;

            public AuthoredLocationSpec(int minTransforms, float x, float y, float z,
                float rx = 0f, float ry = 0f, float rz = 0f, float rw = 1f)
            {
                MinTransforms = minTransforms;
                LocalPos = new Vector3(x, y, z);
                LocalRot = new Quaternion(rx, ry, rz, rw);
            }
        }

        // Exact Location.playerSpawn local transforms and healthy size floors from vanilla outside_*.unity scenes.
        private static readonly Dictionary<string, AuthoredLocationSpec> AuthoredSpecs = // process-scoped: immutable vanilla scene table
            new Dictionary<string, AuthoredLocationSpec>(StringComparer.OrdinalIgnoreCase)
            {
                ["outside_bunker_underground_02"] = new AuthoredLocationSpec(50, -2615f, 0f, -449f, 0f, 0.21064427f, 0f, 0.97756284f),
                ["outside_bunker_underground_part2_01"] = new AuthoredLocationSpec(60, -2501f, 0f, -2159f),
                ["outside_church_underground_01"] = new AuthoredLocationSpec(25, -413f, 0f, -513.61475f),
                ["outside_church_underground_02"] = new AuthoredLocationSpec(25, -387f, 0f, -516f),
                ["outside_cottage_snail_01"] = new AuthoredLocationSpec(20, -187f, 0f, 130f),
                ["outside_doctor_house_01"] = new AuthoredLocationSpec(800, -3768.986f, 0f, -5629.6196f),
                ["outside_oneChance_01"] = new AuthoredLocationSpec(40, -3772f, 0f, 2397f),
                ["outside_roadToHome_01"] = new AuthoredLocationSpec(1500, -4577f, 0f, -8190f),
                ["outside_underground_Ch2_01"] = new AuthoredLocationSpec(50, -3799f, 0f, -2520f),
                ["outside_village_ch1_01"] = new AuthoredLocationSpec(2000, -431f, 0f, 3888f),
                ["outside_village_ch1_cottage01_underground_01"] = new AuthoredLocationSpec(150, 505f, 0f, -61f),
                ["outside_village_ch2_cellar_01"] = new AuthoredLocationSpec(60, -783f, 0f, -55f),
                ["outside_well_underground_01"] = new AuthoredLocationSpec(50, -1979f, 0f, -2119f),
            };

        /// <summary>
        /// If a saved non-dream outside location lost its static scene hierarchy (e.g. a sav/savs
        /// mismatch left an empty shell), destroy the broken entry so vanilla prepareLocation reloads
        /// the full scene fresh and saves a clean copy.
        /// </summary>
        internal static bool TryPurgeHollowedLocation(OutsideLocations ol, string locationName)
        {
            if (ol == null || ol.spawnedLocations == null || string.IsNullOrEmpty(locationName))
                return false;
            if (Dreams.Instance != null && (Dreams.Instance.dreamPrepared || Dreams.Instance.dreaming))
                return false;
            if (ol.playerInOutsideLocation
                && string.Equals(ol.currentLocationName, locationName, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!ol.spawnedLocations.TryGetValue(locationName, out Location location) || location == null)
                return false;

            string trueName = Core.getTrueLocationName(locationName);
            if (string.IsNullOrEmpty(trueName) || !AuthoredSpecs.TryGetValue(trueName, out AuthoredLocationSpec spec))
                return false;

            int transformCount = location.GetComponentsInChildren<Transform>(includeInactive: true).Length;
            bool missingSpawn = location.playerSpawn == null && location.transform.Find("PlayerSpawn") == null;
            if (transformCount >= spec.MinTransforms && !missingSpawn)
                return false;

            if (!Application.CanStreamedLevelBeLoaded(locationName))
                return false;

            ModLog.Warn(LogCat.World,
                "[LocationSync] outside location '" + locationName + "' is hollowed out (transforms="
                + transformCount + " < " + spec.MinTransforms + ", missingSpawn=" + missingSpawn
                + ") — purging so it respawns fresh from scene");
            ol.destroyLocation(locationName);
            return true;
        }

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
            if (!string.IsNullOrEmpty(trueName) && AuthoredSpecs.TryGetValue(trueName, out AuthoredLocationSpec authored))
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

    /// <summary>
    /// Before vanilla prepareLocation checks spawnedLocations, purge any hollowed-out outside
    /// location so vanilla reloads the full scene fresh (all houses, NPCs, triggers, and spawns).
    /// </summary>
    [HarmonyPatch(typeof(OutsideLocations), nameof(OutsideLocations.prepareLocation))]
    public static class OutsideLocationHollowRepairPatch
    {
        private static void Prefix(OutsideLocations __instance, string locationName)
        {
            OutsideLocationSpawnRepairPatch.TryPurgeHollowedLocation(__instance, locationName);
        }
    }
}
