using System.Collections.Generic;
using DWMPHorde.Networking;
using DWMPHorde.Sync;

namespace DWMPHorde
{
    /// <summary>
    /// What the YokWare add-on plugins (the optional manual saves) may use of the co-op mod: the
    /// game's language, the session state, the world-save rules, the crash-safe save-set copy and
    /// the gameplay-input lock. Menu screens come from <see cref="YokWare.VanillaMenu.Vm"/>.
    /// </summary>
    public static class AddOnApi
    {
        /// <summary>The game's language code (EN, RU, …), as the co-op mod's own text uses it.</summary>
        public static string Language => Loc.Language;

        /// <summary>The co-op mod's own Russian for <paramref name="english"/> (English when it has none).</summary>
        public static string Translate(string english) => Loc.T(english);

        /// <summary>In a co-op session (hosting, joined, or connecting).</summary>
        public static bool InSession => ModRuntime.Network != null && ModRuntime.Network.Role != NetworkRole.Offline;

        /// <summary>The client role continues to belong to the host's world while the link reconnects.</summary>
        public static bool IsClient => ModRuntime.Network != null && ModRuntime.Network.Role == NetworkRole.Client;

        /// <summary>Why the world must not be saved right now (night death, dream, prologue, …), or null.</summary>
        public static string WorldSaveBlockReason()
            => WorldSaveGuards.GetWorldSaveBlockReason() ?? WorldSaveGuards.GetExtraCheckpointBlockReason();

        /// <summary>The game is quitting: nothing may be saved any more.</summary>
        public static bool Quitting => WorldSaveGuards.IsQuitting;

        /// <summary>Every file of a save folder (sav.dat, savch.dat, …) read in one go.</summary>
        public static List<KeyValuePair<string, byte[]>> ReadSaveSet(string dir)
            => WorldSaveShareService.ReadLocalSaveSet(dir);

        /// <summary>Include the current Nightmare rules and local progress in a manual slot's file swap.</summary>
        public static void CaptureNightmareCheckpoint(List<KeyValuePair<string, byte[]>> files)
        {
            if (!InstalledGame.IsNightmare || Core.currentProfile == null)
                return;
            NightmareCheckpoint checkpoint = NightmareCheckpoint.Capture(Core.currentProfile);
            if (!checkpoint.IsValid)
                throw new System.IO.InvalidDataException("Invalid Nightmare campaign values");
            files.RemoveAll(file => file.Key == NightmareCheckpoint.FileName);
            files.Add(new KeyValuePair<string, byte[]>(NightmareCheckpoint.FileName, checkpoint.Serialize()));
        }

        /// <summary>
        /// Make <paramref name="dir"/> hold exactly <paramref name="files"/> through the crash-safe swap
        /// (all of it, or the folder untouched).
        /// </summary>
        public static bool TryReplaceSaveSet(string dir, List<KeyValuePair<string, byte[]>> files, out string error)
            => WorldSaveShareService.TryReplaceSaveSet(dir, files, out error);

        /// <summary>Write a small text file through a temp file and a rename (never half-written).</summary>
        public static void WriteTextAtomic(string path, string text) => CoopWorldCopyMeta.WriteAllTextAtomic(path, text);

        /// <summary>
        /// Another copy of a profile is about to be loaded offline: it is a different save instance,
        /// so it gets a new campaign id (no co-op backup of another copy may apply to it), and the
        /// mod's world state of the session before is dropped.
        /// </summary>
        public static void BeforeOfflineLoad(int profileId)
        {
            CoopWorldCopyMeta.MintNewCampaignId(profileId);
            ResetForOfflineLoad();
        }

        /// <summary>Restore a manual slot and its campaign identity before loading the native scene.</summary>
        public static bool TryRestoreManualSaveSet(string directory, List<KeyValuePair<string, byte[]>> files, out string error)
        {
            GameProfile profile = Core.currentProfile;
            if (!InstalledGame.IsNightmare || profile == null)
            {
                if (!TryReplaceSaveSet(directory, files, out error))
                    return false;
                BeforeOfflineLoad(profile?.id ?? 0);
                return true;
            }

            var meta = new CoopWorldCopyMeta
            {
                CampaignId = System.Guid.NewGuid().ToString("N"),
                IsCoopCopy = false,
                OwnCampaign = true,
                Note = "Restored manual save slot."
            };
            NightmareCheckpoint checkpoint = null;
            int index = files.FindIndex(file => file.Key == NightmareCheckpoint.FileName);
            if (index >= 0)
            {
                checkpoint = NightmareCheckpoint.Deserialize(System.Text.Encoding.UTF8.GetString(files[index].Value));
                checkpoint.CampaignId = meta.CampaignId;
                files[index] = new KeyValuePair<string, byte[]>(NightmareCheckpoint.FileName, checkpoint.Serialize());
            }
            files.Add(new KeyValuePair<string, byte[]>(CoopWorldCopyMeta.FileName, meta.Serialize()));
            if (!TryReplaceSaveSet(directory, files, out error))
                return false;
            ResetForOfflineLoad();
            if (checkpoint != null)
                checkpoint.Apply(profile);
            else
                Logging.ModLog.Event(Logging.LogCat.Save, "[Nightmare] manual slot has no campaign checkpoint");
            return true;
        }

        private static void ResetForOfflineLoad()
        {
            NightmareCampaign.ClearPreferences();
            WorldPhysicsSyncService.Reset();
            DreamSyncManager.OnDisconnected();
            MultiplayerMapManager.Reset();
        }

        /// <summary>
        /// A slot was just saved into <paramref name="slotDir"/>: it keeps every player's character
        /// and the co-op records of this save with it (see <see cref="CampaignFiles"/>).
        /// </summary>
        public static void SaveCoopFilesInto(int profileId, string slotDir) => CampaignFiles.CopyIntoSlot(profileId, slotDir);

        /// <summary>After <see cref="BeforeOfflineLoad"/>: the slot's characters and records go back into the profile.</summary>
        public static void RestoreCoopFilesFrom(int profileId, string slotDir) => CampaignFiles.RestoreFromSlot(profileId, slotDir);

        /// <summary>Hold vanilla gameplay input while <paramref name="owner"/>'s screen takes the keyboard.</summary>
        public static void HoldInput(string owner, bool held) => UiInputLock.Set(owner, held);
    }
}
