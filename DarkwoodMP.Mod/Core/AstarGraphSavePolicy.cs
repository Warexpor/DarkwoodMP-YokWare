using System.Collections.Generic;

namespace DWMPHorde
{
    /// <summary>
    /// Pure helpers for keeping A* Pathfinding static-save serialization and deserialization
    /// intact across dream/location graph removals.
    /// </summary>
    public static class AstarGraphSavePolicy
    {
        /// <summary>Counts non-null entries in a graph array.</summary>
        public static int CountNonNull<T>(T[] graphs) where T : class
        {
            if (graphs == null || graphs.Length == 0)
                return 0;
            int count = 0;
            for (int i = 0; i < graphs.Length; i++)
            {
                if (graphs[i] != null)
                    count++;
            }
            return count;
        }

        /// <summary>
        /// Returns <paramref name="graphs"/> unchanged when it has no null holes; otherwise
        /// returns a compacted copy containing only non-null graphs in their original order.
        /// Vanilla <c>AstarData.RemoveGraph</c> leaves <c>null</c> slots in <c>graphs[]</c>,
        /// which serialize as <c>null</c> entries in <c>meta.json</c> and break A*'s
        /// <c>TinyJsonDeserializer</c> on the next load.
        /// </summary>
        public static T[] CompactNonNull<T>(T[] graphs) where T : class
        {
            if (graphs == null || graphs.Length == 0)
                return graphs;

            int nonNull = CountNonNull(graphs);
            if (nonNull == graphs.Length)
                return graphs;

            T[] compacted = new T[nonNull];
            int dst = 0;
            for (int i = 0; i < graphs.Length; i++)
            {
                if (graphs[i] != null)
                    compacted[dst++] = graphs[i];
            }
            return compacted;
        }

        /// <summary>
        /// Repairs <c>GraphMeta.guids</c> / <c>GraphMeta.typeNames</c> corrupted by A*'s
        /// <c>TinyJsonDeserializer</c> when reading a <c>null</c> entry followed by a comma in a
        /// JSON string list (it returns <c>null</c> without consuming the comma, causing the next
        /// iteration to read an extra empty string <c>""</c> and shift every subsequent index).
        /// Returns the number of spurious empty entries removed.
        /// </summary>
        public static int RepairMetaStringList(List<string> list, int expectedGraphCount)
        {
            if (list == null || expectedGraphCount < 0 || list.Count <= expectedGraphCount)
                return 0;

            int removed = 0;
            for (int i = list.Count - 1; i >= 0 && list.Count > expectedGraphCount; i--)
            {
                if (list[i] != null && list[i].Length == 0)
                {
                    list.RemoveAt(i);
                    removed++;
                }
            }
            return removed;
        }

        /// <summary>
        /// True when a random-generation world has 0 live pathfinding graphs and a static save
        /// file already exists on disk — overwriting it would permanently wipe the world's
        /// pathfinding data.
        /// </summary>
        public static bool ShouldBlockEmptyGraphStaticSave(
            bool isRandomGenerationWorld,
            bool staticFileExistsOnDisk,
            int nonNullGraphCount)
        {
            return isRandomGenerationWorld && staticFileExistsOnDisk && nonNullGraphCount <= 0;
        }

        /// <summary>
        /// True when a random-generation save finished loading its world objects with 0 live
        /// pathfinding graphs, so we should rebuild the overworld and outside-location graphs
        /// from the loaded scene geometry before <c>WorldGrid</c> culls distant objects.
        /// </summary>
        public static bool ShouldRebuildMissingGraphsOnLoad(
            bool loadingGame,
            bool hasWorldGenerator,
            int nonNullGraphCount)
        {
            return loadingGame && hasWorldGenerator && nonNullGraphCount <= 0;
        }
    }
}
