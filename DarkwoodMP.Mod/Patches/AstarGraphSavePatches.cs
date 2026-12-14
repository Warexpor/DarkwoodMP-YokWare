using System.IO;
using DWMPHorde.Logging;
using HarmonyLib;
using Pathfinding;
using Pathfinding.Serialization;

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
}
