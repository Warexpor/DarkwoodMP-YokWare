using System;
using System.Collections.Generic;
using System.IO;
using DWMPHorde.Logging;
using HarmonyLib;
using Pathfinding;
using Pathfinding.Serialization;
using UnityEngine;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Strips <c>null</c> slots from the graph array passed to
    /// <see cref="AstarSerializer.SerializeGraphs"/> without mutating <c>AstarData.graphs</c>
    /// in memory. Vanilla <c>AstarData.RemoveGraph</c> (called when leaving dreams or outside
    /// locations) nulls out the removed slot, which writes <c>null</c> into <c>meta.json</c>
    /// and trips <c>TinyJsonDeserializer</c>'s comma bug on the next load.
    /// </summary>
    [HarmonyPatch(typeof(AstarSerializer), nameof(AstarSerializer.SerializeGraphs), new[] { typeof(NavGraph[]) })]
    public static class AstarSerializerCompactGraphsPatch
    {
        private static void Prefix(ref NavGraph[] _graphs)
        {
            if (_graphs == null || _graphs.Length == 0)
                return;

            NavGraph[] compacted = AstarGraphSavePolicy.CompactNonNull(_graphs);
            if (!ReferenceEquals(compacted, _graphs))
            {
                int dropped = _graphs.Length - compacted.Length;
                ModLog.Event(LogCat.Save,
                    "[AstarSave] compacted " + dropped + " null graph slot(s) before saving ("
                    + _graphs.Length + " → " + compacted.Length + ")");
                _graphs = compacted;
            }
        }
    }

    /// <summary>
    /// Repairs saves that were already written with <c>null</c> slots in <c>meta.json</c>:
    /// <c>TinyJsonDeserializer</c> leaves the trailing comma unconsumed after <c>null</c> in
    /// <c>List&lt;string&gt;</c>, inserting a spurious <c>""</c> entry that shifts every later
    /// graph's guid and typeName and throws a guid mismatch that wipes all graphs to empty.
    /// </summary>
    [HarmonyPatch(typeof(AstarSerializer), "DeserializeMeta")]
    public static class AstarSerializerDeserializeMetaRepairPatch
    {
        private static void Postfix(ref GraphMeta __result)
        {
            if (__result == null)
                return;

            int fixedGuids = AstarGraphSavePolicy.RepairMetaStringList(__result.guids, __result.graphs);
            int fixedTypes = AstarGraphSavePolicy.RepairMetaStringList(__result.typeNames, __result.graphs);
            if (fixedGuids > 0 || fixedTypes > 0)
            {
                ModLog.Warn(LogCat.Save,
                    "[AstarSave] repaired null-hole comma shift in meta.json (graphs="
                    + __result.graphs + " guidsFixed=" + fixedGuids + " typesFixed=" + fixedTypes + ")");
            }
        }
    }

    /// <summary>
    /// Logs a clear error if <see cref="AstarData.DeserializeGraphs(byte[])"/> yields 0 graphs
    /// from non-empty save data (vanilla swallows the exception to Unity's Player.log only and
    /// silently leaves every enemy unable to move).
    /// </summary>
    [HarmonyPatch(typeof(AstarData), nameof(AstarData.DeserializeGraphs), new[] { typeof(byte[]) })]
    public static class AstarDataDeserializeGraphsDiagnosticPatch
    {
        private static void Postfix(AstarData __instance, byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0 || __instance == null)
                return;

            int nonNull = AstarGraphSavePolicy.CountNonNull(__instance.graphs);
            if (nonNull == 0)
            {
                ModLog.Error(LogCat.Save,
                    "[AstarSave] DeserializeGraphs produced 0 graphs from " + bytes.Length
                    + " bytes — enemies will not be able to pathfind");
            }
        }
    }

    /// <summary>
    /// Refuses to overwrite an existing <c>savs.dat</c> in a generated world when live A*
    /// pathfinding graphs are empty, preventing a bad load from wiping the save and backup on disk.
    /// </summary>
    [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.saveStatic))]
    public static class SaveManagerStaticEmptyGraphGuardPatch
    {
        private static bool Prefix(SaveManager __instance)
        {
            if (__instance == null || __instance.neverSaveStatic)
                return true;
            if (AstarPath.active == null || AstarPath.active.astarData == null)
                return true;

            bool isRandomGen = Singleton<WorldGenerator>.Instance != null;
            string localPath = __instance.localStaticFile;
            string staticPath = __instance.staticFile;
            bool exists = (!string.IsNullOrEmpty(localPath) && File.Exists(localPath))
                || (!string.IsNullOrEmpty(staticPath) && File.Exists(staticPath));
            int nonNull = AstarGraphSavePolicy.CountNonNull(AstarPath.active.astarData.graphs);

            if (AstarGraphSavePolicy.ShouldBlockEmptyGraphStaticSave(isRandomGen, exists, nonNull))
            {
                ModLog.Error(LogCat.Save,
                    "[AstarSave] refused to overwrite existing savs.dat with 0 pathfinding graphs");
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Auto-recovers saves whose <c>savs.dat</c> was previously overwritten with 0 pathfinding
    /// graphs. Runs right before <see cref="WorldGrid.registerOnStartObjects"/> during
    /// <see cref="SaveManager.Load"/>: temporarily activates inactive non-character cullables
    /// (and spawned locations) so every wall/tree/rock collider is present for the physics scan,
    /// rebuilds the 9 overworld <see cref="GridGraph"/>s via <see cref="WorldGenerator.scanPaths"/>
    /// plus any spawned outside-location graphs, restores every object's exact active state, and
    /// marks <see cref="OutsideLocations.addedNewLocation"/> so the next save persists the
    /// repaired <c>savs.dat</c>.
    /// </summary>
    [HarmonyPatch(typeof(WorldGrid), nameof(WorldGrid.registerOnStartObjects))]
    public static class WorldGridRebuildMissingAstarGraphsOnLoadPatch
    {
        private const int VanillaObstacleLayerMask = 25198592;

        private static void Prefix(WorldGrid __instance)
        {
            if (AstarPath.active == null || AstarPath.active.astarData == null)
                return;

            WorldGenerator wg = Singleton<WorldGenerator>.Instance;
            int nonNull = AstarGraphSavePolicy.CountNonNull(AstarPath.active.astarData.graphs);
            if (!AstarGraphSavePolicy.ShouldRebuildMissingGraphsOnLoad(Core.loadingGame, wg != null, nonNull))
                return;

            ModLog.Warn(LogCat.Save,
                "[AstarSave] loaded save has 0 pathfinding graphs — rebuilding from world geometry");

            var reactivated = new List<GameObject>(256);
            try
            {
                // Activate inactive world/location static geometry so A* physics checks see walls,
                // trees, fences, and rocks even if the save was written while distant nodes were culled.
                if (__instance != null && __instance.grids != null)
                {
                    for (int g = 0; g < __instance.grids.Count; g++)
                    {
                        var grid = __instance.grids[g];
                        if (grid?.cullables == null)
                            continue;
                        for (int i = 0; i < grid.cullables.Count; i++)
                        {
                            CullableObject co = grid.cullables[i];
                            if (co == null)
                                continue;
                            GameObject go = co.gameObject;
                            if (go == null || go.activeSelf)
                                continue;
                            if (co.GetComponent<Character>() != null)
                                continue;
                            go.SetActive(true);
                            reactivated.Add(go);
                        }
                    }
                }

                OutsideLocations outside = Singleton<OutsideLocations>.Instance;
                if (outside != null && outside.spawnedLocations != null)
                {
                    foreach (var kv in outside.spawnedLocations)
                    {
                        Location loc = kv.Value;
                        if (loc == null || loc.gameObject == null || loc.gameObject.activeSelf)
                            continue;
                        loc.gameObject.SetActive(true);
                        reactivated.Add(loc.gameObject);
                    }
                }

                Physics.SyncTransforms();
                wg.scanPaths();

                int outsideRebuilt = RebuildOutsideLocationGraphs(outside);
                int totalGraphs = AstarGraphSavePolicy.CountNonNull(AstarPath.active.astarData.graphs);

                if (outside != null && totalGraphs > 0)
                    outside.addedNewLocation = true;

                ModLog.Event(LogCat.Save,
                    "[AstarSave] rebuilt " + totalGraphs + " pathfinding graph(s) (outside="
                    + outsideRebuilt + ", reactivated=" + reactivated.Count
                    + "); next save will persist repaired savs.dat");
            }
            catch (Exception ex)
            {
                ModLog.Error(LogCat.Save, "[AstarSave] failed to rebuild missing pathfinding graphs", ex);
            }
            finally
            {
                for (int i = reactivated.Count - 1; i >= 0; i--)
                {
                    if (reactivated[i] != null)
                        reactivated[i].SetActive(false);
                }
            }
        }

        private static int RebuildOutsideLocationGraphs(OutsideLocations outside)
        {
            if (outside == null || outside.spawnedLocations == null)
                return 0;

            int built = 0;
            foreach (var kv in outside.spawnedLocations)
            {
                string locName = kv.Key;
                Location loc = kv.Value;
                if (string.IsNullOrEmpty(locName) || loc == null)
                    continue;
                if (AstarPath.active.astarData.GetGraph(locName) != null)
                    continue;

                LocationPreset preset = LocationPreset.getPreset(locName);
                if (preset != null && preset.noPathfinding)
                    continue;

                GridGraph gridGraph = (GridGraph)AstarPath.active.astarData.CreateGraph(typeof(GridGraph));
                gridGraph.name = locName;
                gridGraph.center = loc.transform.position;
                gridGraph.neighbours = IntPtr.Size == 4 ? NumNeighbours.Four : NumNeighbours.Eight;
                gridGraph.nodeSize = 40f;
                if (preset != null)
                {
                    preset.applyPathfinding(gridGraph, (int)loc.transform.rotation.eulerAngles.y);
                }
                else
                {
                    gridGraph.width = 200;
                    gridGraph.depth = 200;
                    gridGraph.UpdateSizeFromWidthDepth();
                }
                gridGraph.cutCorners = false;
                gridGraph.collision.diameter = 1f;
                gridGraph.collision.mask = VanillaObstacleLayerMask;
                gridGraph.collision.heightMask = VanillaObstacleLayerMask;
                gridGraph.collision.unwalkableWhenNoGround = false;
                AstarPath.active.astarData.AddGraph(gridGraph);

                int idx = Array.IndexOf(AstarPath.active.graphs, gridGraph);
                if (idx >= 0)
                    AstarPath.active.ScanLoop(null, 1 << idx);
                built++;
            }
            return built;
        }
    }
}
