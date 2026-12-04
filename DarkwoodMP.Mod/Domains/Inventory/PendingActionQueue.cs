using System.Collections.Generic;
using System.Globalization;
using DWMPHorde.Networking;

namespace DWMPHorde.Sync
{
    /// <summary>
    /// Pure queue discipline for container edits held while their container is missing
    /// (chunk still loading). No game types: unit-testable. Order matters — edits must
    /// apply oldest-first, and every edit is kept (same-slot dedup drops real deltas).
    /// </summary>
    internal static class PendingActionQueue
    {
        internal struct Entry
        {
            public ContainerItemMessage Msg;
            public float QueuedAt;
        }

        internal static void Enqueue(List<Entry> queue, ContainerItemMessage msg, float now, int cap)
        {
            if (queue.Count >= cap)
                queue.RemoveAt(0);
            queue.Add(new Entry { Msg = msg, QueuedAt = now });
        }

        internal static bool IsExpired(Entry entry, float now, float maxAge) => now - entry.QueuedAt > maxAge;

        private static string PosKey(float x, float y, float z)
            => x.ToString("F2", CultureInfo.InvariantCulture) + "_"
                + y.ToString("F2", CultureInfo.InvariantCulture) + "_"
                + z.ToString("F2", CultureInfo.InvariantCulture);

        /// <summary>An applied snapshot is newer host truth: held edits for it are superseded.</summary>
        internal static void DropForContainer(List<Entry> queue, int saveId, float posX, float posY, float posZ)
        {
            if (queue.Count == 0)
                return;
            string posKey = PosKey(posX, posY, posZ);
            for (int i = queue.Count - 1; i >= 0; i--)
            {
                ContainerItemMessage m = queue[i].Msg;
                bool same = saveId > 0 && m.SaveId > 0
                    ? m.SaveId == saveId
                    : PosKey(m.PosX, m.PosY, m.PosZ) == posKey;
                if (same)
                    queue.RemoveAt(i);
            }
        }
    }
}
