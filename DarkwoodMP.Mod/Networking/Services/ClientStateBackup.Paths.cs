using System;
using System.IO;
using DWMPHorde.Logging;
using DWMPHorde.Sync;
using UnityEngine;

namespace DWMPHorde.Networking
{
    /// <summary>Disk paths and save/load IO for client character backups.</summary>
    public static partial class ClientStateBackup
    {
        /// <summary>Profile save directory for the active Darkwood profile (creates if needed).</summary>
        public static string GetProfileBackupDirectory()
        {
            string saveDir = Application.persistentDataPath + "/1_4Save";
            string profileName = "prof" + (Core.currentProfile?.id ?? 1);
            string dir = saveDir + "/" + profileName;
            try { Directory.CreateDirectory(dir); }
            catch (Exception ex)
            {
                if (ModRuntime.VerboseLogging)
                    ModRuntime.Log?.LogWarning($"[ClientStateBackup] mkdir failed: {ex.Message}");
            }
            return dir;
        }

        private static string SanitizeCampaignIdForPath(string campaignId)
        {
            if (string.IsNullOrEmpty(campaignId)) return null;
            // GUID "N" is hex-only; strip anything else for path safety.
            var sb = new System.Text.StringBuilder(campaignId.Length);
            for (int i = 0; i < campaignId.Length; i++)
            {
                char c = campaignId[i];
                if ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))
                    sb.Append(char.ToLowerInvariant(c));
            }
            return sb.Length > 0 ? sb.ToString() : null;
        }

        /// <summary>
        /// Host-side path for a remote client's backup, keyed by network PlayerId + campaign.
        /// Prefer <see cref="GetBackupFilePathForSteam"/> when SteamID64 is known —
        /// PlayerId reshuffles across cold sessions and restores the wrong inventory.
        /// </summary>
        public static string GetBackupFilePathForPlayer(int playerId)
        {
            if (playerId <= 0)
                return GetLocalSelfBackupPath();
            // Path lookup only: never mints or writes the meta file.
            string campaign = SanitizeCampaignIdForPath(
                CoopWorldCopyMeta.TryGetCampaignIdForCurrentProfile());
            if (string.IsNullOrEmpty(campaign))
                return GetProfileBackupDirectory() + "/client_backup_p" + playerId + ".json";
            return GetProfileBackupDirectory() + "/client_backup_p" + playerId + "_" + campaign + ".json";
        }

        /// <summary>
        /// Host-side path keyed by SteamID64 + campaign (stable across PlayerId reshuffles).
        /// </summary>
        public static string GetBackupFilePathForSteam(ulong steamId)
        {
            if (steamId == 0)
                return GetLocalSelfBackupPath();
            // Path lookup only: never mints or writes the meta file.
            string campaign = SanitizeCampaignIdForPath(
                CoopWorldCopyMeta.TryGetCampaignIdForCurrentProfile());
            if (string.IsNullOrEmpty(campaign))
                return GetProfileBackupDirectory() + "/client_backup_s" + steamId + ".json";
            return GetProfileBackupDirectory() + "/client_backup_s" + steamId + "_" + campaign + ".json";
        }

        /// <summary>Parse SteamID64 from backup JSON field; 0 if missing/invalid.</summary>
        public static ulong TryParseSteamId(string steamIdRaw)
        {
            if (string.IsNullOrEmpty(steamIdRaw)) return 0;
            return ulong.TryParse(steamIdRaw.Trim(), out ulong sid) ? sid : 0;
        }

        private static string GetLegacySteamBackupPath(ulong steamId) =>
            GetProfileBackupDirectory() + "/client_backup_s" + steamId + ".json";

        /// <summary>
        /// Local-only path for this machine's snapshot, keyed by current campaign.
        /// </summary>
        public static string GetLocalSelfBackupPath()
        {
            // Path lookup only: never mints or writes the meta file.
            string campaign = SanitizeCampaignIdForPath(
                CoopWorldCopyMeta.TryGetCampaignIdForCurrentProfile());
            if (string.IsNullOrEmpty(campaign))
                return GetProfileBackupDirectory() + "/client_backup_self.json";
            return GetProfileBackupDirectory() + "/client_backup_self_" + campaign + ".json";
        }

        /// <summary>
        /// This campaign's own-character snapshot is missing in the current profile: take the
        /// newest one another profile of this machine holds for the same campaign (with its
        /// "has a character" marker). The file name carries the campaign id, so an unscoped
        /// legacy file is never adopted.
        /// </summary>
        public static void AdoptSelfBackupFromOtherProfile(string selfPath, string markerSuffix)
        {
            try
            {
                if (string.IsNullOrEmpty(selfPath) || File.Exists(selfPath))
                    return;
                string name = Path.GetFileName(selfPath);
                if (name == "client_backup_self.json")
                    return;
                string saveDir = Application.persistentDataPath + "/1_4Save";
                if (!Directory.Exists(saveDir))
                    return;
                string own = Path.GetFullPath(Path.GetDirectoryName(selfPath));
                string best = null;
                DateTime bestAt = DateTime.MinValue;
                foreach (string dir in Directory.GetDirectories(saveDir, "prof*"))
                {
                    if (string.Equals(Path.GetFullPath(dir), own, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string candidate = Path.Combine(dir, name);
                    if (!File.Exists(candidate))
                        continue;
                    DateTime at = File.GetLastWriteTimeUtc(candidate);
                    if (best == null || at > bestAt)
                    {
                        best = candidate;
                        bestAt = at;
                    }
                }
                if (best == null)
                    return;
                File.Copy(best, selfPath, false);
                InvalidateSelfPeek();
                if (!string.IsNullOrEmpty(markerSuffix) && File.Exists(best + markerSuffix)
                    && !File.Exists(selfPath + markerSuffix))
                    File.Copy(best + markerSuffix, selfPath + markerSuffix, false);
                ModLog.Event(LogCat.Save,
                    "[ClientBackup] this campaign's character taken over from " + best);
            }
            catch (Exception ex)
            {
                ModRuntime.Log?.LogWarning("[ClientBackup] adopting a character from another profile failed: " + ex.Message);
            }
        }

        /// <summary>
        /// The party chose to start the chapter over (permadeath start-over reloads the chapter
        /// save for everyone). Every character snapshot of this profile (the host's per-client
        /// copies and this machine's own) is from before the wipe and would hand the reset world
        /// back its levels, skills and bags.
        /// </summary>
        public static void DiscardAllForChapterReload()
        {
            InvalidateSelfPeek();
            // The party wipe marked every peer's profile dead (vanilla PreparePermadeathVideo); only
            // the player who pressed "start over" had it cleared by vanilla. The profile menu deletes
            // a dead profile's slot on its next visit.
            try
            {
                if (Core.currentProfile != null && Core.currentProfile.dead)
                {
                    Core.currentProfile.dead = false;
                    Singleton<SaveManager>.Instance?.saveGameProfiles();
                    ModRuntime.LegacyInfo("[ClientBackup] chapter start-over — profile no longer marked dead");
                }
            }
            catch (Exception ex)
            {
                ModRuntime.Log?.LogWarning("[ClientBackup] clearing the dead mark failed: " + ex.Message);
            }
            // This campaign's own character in the other profiles of this machine too: the next
            // join adopts the newest of those when this profile has none
            // (AdoptSelfBackupFromOtherProfile), and it is from before the wipe.
            try
            {
                string selfName = Path.GetFileName(GetLocalSelfBackupPath());
                string saveDir = Application.persistentDataPath + "/1_4Save";
                if (selfName != "client_backup_self.json" && Directory.Exists(saveDir))
                {
                    foreach (string prof in Directory.GetDirectories(saveDir, "prof*"))
                    {
                        foreach (string f in Directory.GetFiles(prof, selfName + "*"))
                        {
                            try { File.Delete(f); }
                            catch (Exception ex) { ModRuntime.Log?.LogWarning("[ClientBackup] delete " + f + ": " + ex.Message); }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ModRuntime.Log?.LogWarning("[ClientBackup] chapter start-over discard (other profiles) failed: " + ex.Message);
            }
            try
            {
                string dir = GetProfileBackupDirectory();
                foreach (string f in Directory.GetFiles(dir, "client_backup*.json"))
                {
                    try { File.Delete(f); }
                    catch (Exception ex) { ModRuntime.Log?.LogWarning("[ClientBackup] delete " + f + ": " + ex.Message); }
                }
                ModRuntime.LegacyInfo("[ClientBackup] chapter start-over — character snapshots discarded");
            }
            catch (Exception ex)
            {
                ModRuntime.Log?.LogWarning("[ClientBackup] chapter start-over discard failed: " + ex.Message);
            }
        }

        /// <summary>Legacy single-file path (pre multi-client / pre-campaign). Load fallback only.</summary>
        public static string GetLegacyBackupFilePath()
        {
            return GetProfileBackupDirectory() + "/client_backup.json";
        }

        private static string GetLegacyPlayerBackupPath(int playerId) =>
            GetProfileBackupDirectory() + "/client_backup_p" + playerId + ".json";

        private static string GetLegacySelfBackupPath() =>
            GetProfileBackupDirectory() + "/client_backup_self.json";

        /// <summary>
        /// Older backups omit CampaignId. Stamp the current campaign and re-save
        /// so host stop rejecting with "file=(none)".
        /// </summary>
        private static ClientStateBackupData MigrateLegacyCampaignIfNeeded(
            ClientStateBackupData data, int playerIdForPath)
        {
            if (data == null) return null;
            if (MatchesCurrentCampaign(data))
                return data;

            string current = CoopWorldCopyMeta.TryGetCurrentCampaignId();
            if (string.IsNullOrEmpty(current) || !string.IsNullOrEmpty(data.CampaignId))
                return null; // mismatched non-empty id, or no campaign to adopt

            // Refuse BEFORE stamping CampaignId — empty-CampaignId Jul poison must not
            // become "matched" then slip past day>1 / fingerprint checks (hotbar/inv).
            if (LooksLikeLegacyPoisonSnapshot(data))
            {
                ModRuntime.LegacyInfo(
                    "[ClientBackup] refuse legacy migrate — empty-CampaignId poison/spoil snapshot");
                return null;
            }

            data.CampaignId = current;
            try
            {
                string json = SerializeToJson(data);
                if (playerIdForPath > 0)
                    SaveBackupFile(json, playerIdForPath);
                else
                    SaveLocalSelfBackupFile(json);
                ModRuntime.LegacyInfo(
                    $"[ClientBackup] migrated legacy backup → campaign {current}");
            }
            catch (Exception ex)
            {
                ModRuntime.Log?.LogWarning(
                    "[ClientBackup] legacy campaign migrate failed: " + ex.Message);
            }
            return data;
        }

        /// <summary>
        /// Save a remote client's backup on the host.
        /// Key order: SteamID64 → StableClientKey (LAN) → PlayerId (same-session soft reconnect).
        /// </summary>
        public static void SaveBackupFile(
            string json, int playerId, ulong steamId = 0, string stableClientKey = null)
        {
            try
            {
                ClientStateBackupData parsed = null;
                string stableKey = SanitizeStableClientKey(stableClientKey);
                try
                {
                    parsed = DeserializeFromJson(json);
                    if (parsed != null)
                    {
                        if (steamId == 0)
                            steamId = TryParseSteamId(parsed.SteamId);
                        if (string.IsNullOrEmpty(stableKey))
                            stableKey = SanitizeStableClientKey(parsed.StableClientKey);
                        if (steamId != 0
                            && (string.IsNullOrEmpty(parsed.SteamId)
                                || TryParseSteamId(parsed.SteamId) != steamId))
                        {
                            parsed.SteamId = steamId.ToString();
                            json = SerializeToJson(parsed);
                        }
                        if (!string.IsNullOrEmpty(stableKey)
                            && !string.Equals(parsed.StableClientKey, stableKey, StringComparison.OrdinalIgnoreCase))
                        {
                            parsed.StableClientKey = stableKey;
                            json = SerializeToJson(parsed);
                        }

                        string cur = CoopWorldCopyMeta.GetOrCreateCampaignIdForCurrentProfile();
                        if (!string.IsNullOrEmpty(cur)
                            && !string.Equals(parsed.CampaignId, cur, StringComparison.OrdinalIgnoreCase))
                        {
                            if (string.IsNullOrEmpty(parsed.CampaignId))
                            {
                                if (LooksLikeLegacyPoisonSnapshot(parsed))
                                {
                                    ModRuntime.LegacyInfo(
                                        "[ClientBackup] refuse save stamp — empty-CampaignId poison/spoil snapshot p"
                                        + playerId
                                        + (steamId != 0 ? " s" + steamId : "")
                                        + (stableKey != null ? " k" + stableKey.Substring(0, Math.Min(8, stableKey.Length)) : ""));
                                    return;
                                }
                                parsed.CampaignId = cur;
                                json = SerializeToJson(parsed);
                            }
                        }
                    }
                }
                catch (Exception ex) { ModLog.Swallowed(ex); /* keep raw json */ }

                string path;
                string keyTag;
                if (steamId != 0)
                {
                    path = GetBackupFilePathForSteam(steamId);
                    keyTag = " steam=" + steamId;
                    try
                    {
                        if (parsed == null)
                            parsed = DeserializeFromJson(json);
                        if (parsed != null && !string.IsNullOrEmpty(parsed.CampaignId))
                        {
                            string c = SanitizeCampaignIdForPath(parsed.CampaignId);
                            if (!string.IsNullOrEmpty(c))
                                path = GetProfileBackupDirectory() + "/client_backup_s" + steamId + "_" + c + ".json";
                        }
                    }
                    catch (Exception ex) { ModLog.Swallowed(ex); /* use GetBackupFilePathForSteam */ }
                }
                else if (!string.IsNullOrEmpty(stableKey))
                {
                    path = GetBackupFilePathForStableKey(stableKey);
                    keyTag = " k" + stableKey.Substring(0, Math.Min(8, stableKey.Length));
                    try
                    {
                        if (parsed == null)
                            parsed = DeserializeFromJson(json);
                        if (parsed != null && !string.IsNullOrEmpty(parsed.CampaignId))
                        {
                            string c = SanitizeCampaignIdForPath(parsed.CampaignId);
                            if (!string.IsNullOrEmpty(c))
                                path = GetProfileBackupDirectory() + "/client_backup_k" + stableKey + "_" + c + ".json";
                        }
                    }
                    catch (Exception ex) { ModLog.Swallowed(ex); /* use GetBackupFilePathForStableKey */ }
                }
                else
                {
                    path = GetBackupFilePathForPlayer(playerId);
                    keyTag = " player " + playerId;
                    try
                    {
                        if (parsed == null)
                            parsed = DeserializeFromJson(json);
                        if (parsed != null && !string.IsNullOrEmpty(parsed.CampaignId) && playerId > 0)
                        {
                            string c = SanitizeCampaignIdForPath(parsed.CampaignId);
                            if (!string.IsNullOrEmpty(c))
                                path = GetProfileBackupDirectory() + "/client_backup_p" + playerId + "_" + c + ".json";
                        }
                    }
                    catch (Exception ex) { ModLog.Swallowed(ex); /* use path from GetBackupFilePathForPlayer */ }
                }

                ArchiveBeforeOverwrite(path, json, parsed);
                CoopWorldCopyMeta.WriteAllTextAtomic(path, json);
                InvalidateSelfPeek();
                CampaignFiles.OnCharacterStored(path);
                ModRuntime.LegacyInfo($"[ClientBackup] saved{keyTag} → {path}");
                // A Steam player's LAN key file too: a later host of this world on LAN (a GOG copy)
                // finds the character by the key alone.
                if (steamId != 0 && !string.IsNullOrEmpty(stableKey))
                {
                    string keyPath = GetBackupFilePathForStableKey(stableKey);
                    string c = SanitizeCampaignIdForPath(parsed?.CampaignId);
                    if (!string.IsNullOrEmpty(c))
                        keyPath = GetProfileBackupDirectory() + "/client_backup_k" + stableKey + "_" + c + ".json";
                    CoopWorldCopyMeta.WriteAllTextAtomic(keyPath, json);
                    CampaignFiles.OnCharacterStored(keyPath);
                }
            }
            catch (Exception ex)
            {
                ModRuntime.Log?.LogError(
                    "[ClientBackup] failed to save"
                    + (steamId != 0 ? " steam=" + steamId : " player " + playerId)
                    + ": " + ex);
            }
        }

        /// <summary>Save this machine's local self backup (ManualSave / pre-load / exit).</summary>
        public static void SaveLocalSelfBackupFile(string json)
        {
            try
            {
                ClientStateBackupData incoming = null;
                // Never clobber a good self file with an empty collect (title/load race).
                try
                {
                    incoming = DeserializeFromJson(json);
                    if (incoming != null && !HasMeaningfulProgress(incoming))
                    {
                        var existing = TryReadBackup(GetLocalSelfBackupPath())
                            ?? TryReadBackup(GetLegacySelfBackupPath());
                        if (existing != null && HasMeaningfulProgress(existing)
                            && MatchesCurrentCampaign(existing))
                        {
                            ModRuntime.LegacyInfo(
                                "[ClientBackup] refuse overwrite local self with empty snapshot");
                            return;
                        }
                    }
                }
                catch (Exception ex) { ModLog.Swallowed(ex); /* write anyway */ }

                string path = GetLocalSelfBackupPath();
                try
                {
                    if (incoming != null && !string.IsNullOrEmpty(incoming.CampaignId))
                    {
                        string c = SanitizeCampaignIdForPath(incoming.CampaignId);
                        if (!string.IsNullOrEmpty(c))
                            path = GetProfileBackupDirectory() + "/client_backup_self_" + c + ".json";
                    }
                }
                catch (Exception ex) { ModLog.Swallowed(ex); /* default path */ }

                ArchiveBeforeOverwrite(path, json, incoming);
                CoopWorldCopyMeta.WriteAllTextAtomic(path, json);
                InvalidateSelfPeek();
                ModRuntime.LegacyInfo($"[ClientBackup] saved local self → {path}");
            }
            catch (Exception ex)
            {
                ModRuntime.Log?.LogError("[ClientBackup] failed to save local self: " + ex);
            }
        }

        /// <summary>
        /// Load host-stored backup for a peer (current campaign only).
        /// Prefer SteamID64 → StableClientKey → PlayerId (PlayerId only when
        /// <paramref name="allowPlayerIdFallback"/> — soft reconnect same session).
        /// </summary>
        public static ClientStateBackupData LoadBackupFileForPlayer(
            int playerId,
            ulong steamId = 0,
            string stableClientKey = null,
            bool allowPlayerIdFallback = true)
        {
            try
            {
                ClientStateBackupData data = null;
                string stableKey = SanitizeStableClientKey(stableClientKey);
                string tag = "p" + playerId
                    + (steamId != 0 ? " s" + steamId : "")
                    + (stableKey != null ? " k" + stableKey.Substring(0, Math.Min(8, stableKey.Length)) : "");

                if (steamId != 0 || !string.IsNullOrEmpty(stableKey))
                    data = ReadStoredCharacter(steamId, stableKey);
                if (data == null && allowPlayerIdFallback && playerId > 0)
                {
                    data = TryReadBackup(GetBackupFilePathForPlayer(playerId));
                    if (data == null)
                        data = TryReadBackup(GetLegacyPlayerBackupPath(playerId));
                }
                // One-shot migrate PlayerId-keyed → Steam / StableClientKey.
                if (data != null && (steamId != 0 || !string.IsNullOrEmpty(stableKey)))
                {
                    try
                    {
                        bool migrated = false;
                        if (steamId != 0 && TryParseSteamId(data.SteamId) != steamId)
                        {
                            data.SteamId = steamId.ToString();
                            migrated = true;
                        }
                        if (!string.IsNullOrEmpty(stableKey)
                            && !string.Equals(data.StableClientKey, stableKey, StringComparison.OrdinalIgnoreCase))
                        {
                            data.StableClientKey = stableKey;
                            migrated = true;
                        }
                        if (migrated)
                        {
                            SaveBackupFile(SerializeToJson(data), playerId, steamId, stableKey);
                            if (steamId != 0)
                                ModRuntime.LegacyInfo($"[ClientBackup] migrated {tag} → steam key");
                            else
                                ModRuntime.LegacyInfo($"[ClientBackup] migrated {tag} → LAN k key");
                        }
                    }
                    catch (Exception migEx)
                    {
                        ModRuntime.Log?.LogWarning(
                            "[ClientBackup] key migrate failed: " + migEx.Message);
                    }
                }
                // Never fall back to shared client_backup.json for a remote player id —
                // that file is host/self-shaped and caused wrong-player pushes (p5 got
                // host Jul-9 shotgun backup on 2026-09-26 dual-box).
                if (data == null) return null;
                data = MigrateLegacyCampaignIfNeeded(data, playerId);
                if (data == null)
                {
                    ModRuntime.LegacyInfo(
                        $"[ClientBackup] skip {tag} backup — campaign mismatch (file=(none/mismatched) current={(CoopWorldCopyMeta.TryGetCurrentCampaignId() ?? "(none)")})");
                    return null;
                }
                if (!HasMeaningfulProgress(data))
                {
                    ModRuntime.LegacyInfo($"[ClientBackup] skip {tag} backup — empty/no progress");
                    return null;
                }
                if (LooksLikeStaleBackupOnFreshWorld(data))
                {
                    ModRuntime.LegacyInfo(
                        $"[ClientBackup] skip {tag} backup — stale/legacy-poison snapshot");
                    return null;
                }
                return data;
            }
            catch (Exception ex)
            {
                ModRuntime.Log?.LogError(
                    "[ClientBackup] failed to load p" + playerId
                    + (steamId != 0 ? " s" + steamId : "") + ": " + ex);
                return null;
            }
        }

        /// <summary>Load local self backup for the current campaign; legacy fallback if unscoped.</summary>
        public static ClientStateBackupData LoadLocalSelfBackupFile() => LoadLocalSelfBackupFile(peek: false);

        /// <summary>
        /// <see cref="LoadLocalSelfBackupFile()"/> for a once-a-second menu check: a file is parsed
        /// again only when it changed (path, write time, size). The same checks run on every call;
        /// the result is for showing, not for restoring (it may be the same object as last time).
        /// </summary>
        public static ClientStateBackupData PeekLocalSelfBackupFile() => LoadLocalSelfBackupFile(peek: true);

        private static ClientStateBackupData LoadLocalSelfBackupFile(bool peek)
        {
            try
            {
                string path = GetLocalSelfBackupPath();
                ClientStateBackupData data = ReadSelfCandidate(path, peek);
                if (data == null)
                    data = ReadSelfCandidate(path = GetLegacySelfBackupPath(), peek);
                if (data == null)
                    data = ReadSelfCandidate(path = GetLegacyBackupFilePath(), peek);
                if (data == null) return null;
                string campaignBefore = data.CampaignId;
                data = MigrateLegacyCampaignIfNeeded(data, 0);
                // A migrate stamps the parsed object: the next peek parses the file again, as a
                // fresh load would (and retries the migrate if its write failed).
                if (peek && (data == null || !string.Equals(campaignBefore, data.CampaignId, StringComparison.Ordinal)))
                    _peekReads.Remove(path);
                if (data == null)
                {
                    ModRuntime.LegacyInfo(
                        $"[ClientBackup] skip local self — campaign mismatch (file=(none/mismatched) current={(CoopWorldCopyMeta.TryGetCurrentCampaignId() ?? "(none)")})");
                    return null;
                }
                if (!HasMeaningfulProgress(data))
                {
                    ModRuntime.LegacyInfo("[ClientBackup] skip local self — empty/no progress");
                    return null;
                }
                if (LooksLikeStaleBackupOnFreshWorld(data))
                {
                    ModRuntime.LegacyInfo(
                        "[ClientBackup] skip local self — stale/legacy-poison snapshot");
                    return null;
                }
                return data;
            }
            catch (Exception ex)
            {
                ModRuntime.Log?.LogError("[ClientBackup] failed to load local self: " + ex);
                return null;
            }
        }

        private sealed class PeekRead
        {
            public DateTime WrittenUtc;
            public long Length;
            public ClientStateBackupData Data;
        }

        // Parse cache for PeekLocalSelfBackupFile, keyed by the file's stamp.
        private static readonly System.Collections.Generic.Dictionary<string, PeekRead> _peekReads = new System.Collections.Generic.Dictionary<string, PeekRead>(StringComparer.Ordinal); // process-scoped: file-stamped parse cache

        /// <summary>A self-backup file was written or removed here: the next peek reads from disk.</summary>
        private static void InvalidateSelfPeek()
        {
            _peekReads.Clear();
            InvalidatePartyCache();
        }

        private static ClientStateBackupData ReadSelfCandidate(string path, bool peek)
        {
            if (!peek)
                return TryReadBackup(path);
            if (string.IsNullOrEmpty(path))
                return null;
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                _peekReads.Remove(path);
                return null;
            }
            DateTime written = info.LastWriteTimeUtc;
            long length = info.Length;
            if (_peekReads.TryGetValue(path, out PeekRead read) && read.WrittenUtc == written && read.Length == length)
                return read.Data;
            ClientStateBackupData data = DeserializeFromJson(File.ReadAllText(path));
            if (_peekReads.Count >= 8)
                _peekReads.Clear();
            _peekReads[path] = new PeekRead { WrittenUtc = written, Length = length, Data = data };
            return data;
        }

        private static ClientStateBackupData TryReadBackup(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return null;
            string json = File.ReadAllText(path);
            return DeserializeFromJson(json);
        }
    }
}
