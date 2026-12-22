using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using DWMPHorde.Logging;

namespace DWMPHorde.Networking
{
    /// <summary>
    /// Tiered on-disk history for character backups (chapter anchors, pre-chapter snapshots,
    /// per-day anchors, and spaced/major-jump rolling snapshots). Stored under
    /// <c>profN/character_history/</c> so routine saves can never permanently clobber an earlier
    /// chapter, day, or session state.
    /// </summary>
    public static partial class ClientStateBackup
    {
        internal const string HistorySubDir = "character_history";

        private static readonly HashSet<string> _archivedInSession = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // process-scoped: first-overwrite marker per backup stem
        private static readonly Dictionary<string, DateTime> _lastRollingUtc = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase); // process-scoped: rolling archive spacing clock

        internal sealed class CharacterBackupEntry
        {
            public string Path;
            public string KindTag;
            public int KindPriority;
            public bool IsLatest;
            public DateTime SortUtc;
            public ClientStateBackupData Data;
        }

        /// <summary>
        /// Archive the existing backup file at <paramref name="activeFilePath"/> right before it
        /// is overwritten by <paramref name="incomingJson"/>. Never throws into callers.
        /// </summary>
        internal static void ArchiveBeforeOverwrite(string activeFilePath, string incomingJson, ClientStateBackupData incoming)
        {
            try
            {
                if (string.IsNullOrEmpty(activeFilePath) || !File.Exists(activeFilePath))
                    return;

                string prevJson = File.ReadAllText(activeFilePath);
                if (string.IsNullOrEmpty(prevJson) || string.Equals(prevJson, incomingJson, StringComparison.Ordinal))
                    return;

                ClientStateBackupData prev = null;
                try { prev = DeserializeFromJson(prevJson); }
                catch (Exception ex) { ModLog.Swallowed(ex); return; }

                if (prev == null || !HasMeaningfulProgress(prev))
                    return;

                string profDir = Path.GetDirectoryName(activeFilePath);
                string stem = Path.GetFileNameWithoutExtension(activeFilePath);
                if (string.IsNullOrEmpty(profDir) || string.IsNullOrEmpty(stem))
                    return;

                string historyDir = Path.Combine(profDir, HistorySubDir);
                Directory.CreateDirectory(historyDir);

                bool chapterChanged = incoming != null && incoming.Chapter > 0 && prev.Chapter > 0
                    && incoming.Chapter != prev.Chapter;

                // Tier 1: per-chapter anchor (never evicted by saves in a later chapter) + frozen pre-chapter copy.
                if (prev.Chapter > 0)
                {
                    string chPath = Path.Combine(historyDir, stem + "__ch" + prev.Chapter + ".json");
                    CoopWorldCopyMeta.WriteAllTextAtomic(chPath, prevJson);
                    if (chapterChanged)
                    {
                        string prePath = Path.Combine(historyDir, stem + "__pre_ch" + incoming.Chapter + ".json");
                        CoopWorldCopyMeta.WriteAllTextAtomic(prePath, prevJson);
                    }
                }

                // Tier 2: per-day anchors, bounded to the newest MaxDayAnchors days.
                if (prev.Day > 0)
                {
                    string dayPath = Path.Combine(historyDir, stem + "__day" + prev.Day.ToString("D3", CultureInfo.InvariantCulture) + ".json");
                    CoopWorldCopyMeta.WriteAllTextAtomic(dayPath, prevJson);
                    PruneHistoryPattern(historyDir, stem + "__day*.json", ClientBackupHistoryPolicy.MaxDayAnchors);
                }

                // Tier 3: first-overwrite-in-session + spaced / major-jump rolling snapshots.
                DateTime nowUtc = DateTime.UtcNow;
                bool firstInSession = !_archivedInSession.Contains(stem);
                double minutesSinceLast = double.PositiveInfinity;
                if (_lastRollingUtc.TryGetValue(stem, out DateTime lastUtc))
                    minutesSinceLast = (nowUtc - lastUtc).TotalMinutes;

                bool levelChanged = incoming != null && incoming.CurrentLevel != prev.CurrentLevel;
                int prevSkills = prev.Skills?.Count ?? 0;
                int incSkills = incoming?.Skills?.Count ?? 0;
                bool skillsChanged = incoming != null && incSkills != prevSkills;
                int prevItems = (prev.InventoryItems?.Count ?? 0) + (prev.HotbarItems?.Count ?? 0);
                int incItems = (incoming?.InventoryItems?.Count ?? 0) + (incoming?.HotbarItems?.Count ?? 0);
                int itemDelta = incoming != null ? incItems - prevItems : 0;

                if (ClientBackupHistoryPolicy.ShouldWriteRollingSnapshot(
                        firstInSession, chapterChanged, levelChanged, skillsChanged, itemDelta, minutesSinceLast))
                {
                    DateTime stamp = TryParseBackupTimestamp(prev);
                    DateTime stampUtc = stamp != DateTime.MinValue
                        ? (stamp.Kind == DateTimeKind.Utc ? stamp : stamp.ToUniversalTime())
                        : nowUtc;
                    string snapName = stem + "__snap_" + stampUtc.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".json";
                    string snapPath = Path.Combine(historyDir, snapName);
                    if (File.Exists(snapPath))
                        snapPath = Path.Combine(historyDir, stem + "__snap_" + nowUtc.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) + ".json");
                    CoopWorldCopyMeta.WriteAllTextAtomic(snapPath, prevJson);
                    _archivedInSession.Add(stem);
                    _lastRollingUtc[stem] = nowUtc;
                    PruneHistoryPattern(historyDir, stem + "__snap_*.json", ClientBackupHistoryPolicy.MaxRollingSnapshots);
                }
            }
            catch (Exception ex)
            {
                ModLog.Warn(LogCat.Save, "[ClientBackup] history archive failed: " + ex.Message);
            }
        }

        private static void PruneHistoryPattern(string historyDir, string searchPattern, int maxKeep)
        {
            string[] files = Directory.GetFiles(historyDir, searchPattern);
            if (files.Length <= maxKeep)
                return;
            Array.Sort(files, (a, b) => string.Compare(Path.GetFileName(b), Path.GetFileName(a), StringComparison.OrdinalIgnoreCase));
            var names = new List<string>(files.Length);
            for (int i = 0; i < files.Length; i++)
                names.Add(files[i]);
            List<string> toDelete = ClientBackupHistoryPolicy.SelectFilesToPrune(names, maxKeep);
            for (int i = 0; i < toDelete.Count; i++)
            {
                try { File.Delete(toDelete[i]); }
                catch (Exception ex) { ModLog.Swallowed(ex); }
            }
        }

        /// <summary>
        /// List the active local self backup plus all archived snapshots for the current campaign,
        /// deduplicated and sorted with the active backup first then newest-first.
        /// </summary>
        internal static List<CharacterBackupEntry> ListLocalSelfBackupHistory()
        {
            var entries = new List<CharacterBackupEntry>();
            try
            {
                string selfPath = GetLocalSelfBackupPath();
                ClientStateBackupData latest = LoadLocalSelfBackupFile();
                if (latest != null)
                {
                    entries.Add(new CharacterBackupEntry
                    {
                        Path = selfPath,
                        KindTag = "Latest",
                        KindPriority = 0,
                        IsLatest = true,
                        SortUtc = EntrySortUtc(latest, selfPath),
                        Data = latest
                    });
                }

                string profDir = Path.GetDirectoryName(selfPath);
                string stem = Path.GetFileNameWithoutExtension(selfPath);
                string historyDir = !string.IsNullOrEmpty(profDir) ? Path.Combine(profDir, HistorySubDir) : null;
                if (!string.IsNullOrEmpty(historyDir) && !string.IsNullOrEmpty(stem) && Directory.Exists(historyDir))
                {
                    foreach (string file in Directory.GetFiles(historyDir, stem + "__*.json"))
                    {
                        ClientStateBackupData data = null;
                        try { data = TryReadBackup(file); }
                        catch (Exception ex) { ModLog.Swallowed(ex); continue; }
                        if (data == null || !MatchesCurrentCampaign(data) || !HasMeaningfulProgress(data)
                            || LooksLikeStaleBackupOnFreshWorld(data))
                            continue;
                        DescribeHistoryFile(Path.GetFileNameWithoutExtension(file), stem, data, out string tag, out int priority);
                        entries.Add(new CharacterBackupEntry
                        {
                            Path = file,
                            KindTag = tag,
                            KindPriority = priority,
                            IsLatest = false,
                            SortUtc = EntrySortUtc(data, file),
                            Data = data
                        });
                    }
                }

                // Deduplicate identical snapshots (e.g., same save archived as day anchor + chapter anchor),
                // preferring Latest > Pre-Ch > Ch > Day > Snapshot.
                entries.Sort((a, b) =>
                {
                    if (a.IsLatest != b.IsLatest) return a.IsLatest ? -1 : 1;
                    int cmp = b.SortUtc.CompareTo(a.SortUtc);
                    if (cmp != 0) return cmp;
                    return a.KindPriority.CompareTo(b.KindPriority);
                });

                var deduped = new List<CharacterBackupEntry>(entries.Count);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < entries.Count; i++)
                {
                    CharacterBackupEntry e = entries[i];
                    int items = (e.Data.InventoryItems?.Count ?? 0) + (e.Data.HotbarItems?.Count ?? 0);
                    string key = (e.Data.Timestamp ?? "") + "|" + e.Data.Chapter + "|" + e.Data.Day
                        + "|" + e.Data.CurrentLevel + "|" + e.Data.Experience + "|" + items
                        + "|" + (e.Data.Skills?.Count ?? 0);
                    if (seen.Add(key))
                        deduped.Add(e);
                }
                return deduped;
            }
            catch (Exception ex)
            {
                ModLog.Warn(LogCat.Save, "[ClientBackup] list history failed: " + ex.Message);
                return entries;
            }
        }

        private static DateTime EntrySortUtc(ClientStateBackupData data, string path)
        {
            DateTime ts = TryParseBackupTimestamp(data);
            if (ts != DateTime.MinValue)
                return ts.Kind == DateTimeKind.Utc ? ts : ts.ToUniversalTime();
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    return File.GetLastWriteTimeUtc(path);
            }
            catch (Exception ex) { ModLog.Swallowed(ex); }
            return DateTime.MinValue;
        }

        private static void DescribeHistoryFile(string fileNoExt, string stem, ClientStateBackupData data,
            out string tag, out int priority)
        {
            string suffix = fileNoExt.Length > stem.Length + 2
                ? fileNoExt.Substring(stem.Length + 2)
                : "";
            if (suffix.StartsWith("pre_ch", StringComparison.OrdinalIgnoreCase))
            {
                tag = "Pre-Ch" + suffix.Substring("pre_ch".Length);
                priority = 1;
            }
            else if (suffix.StartsWith("ch", StringComparison.OrdinalIgnoreCase))
            {
                tag = "Ch" + suffix.Substring(2);
                priority = 2;
            }
            else if (suffix.StartsWith("day", StringComparison.OrdinalIgnoreCase))
            {
                tag = "Day " + data.Day;
                priority = 3;
            }
            else
            {
                tag = "Backup";
                priority = 4;
            }
        }
    }
}
