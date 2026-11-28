using System;
using System.IO;
using System.Text;
using DWMPHorde.Logging;
using DWMPHorde.Sync;
using HarmonyLib;
using Newtonsoft.Json;

namespace DWMPHorde.Networking
{
    internal sealed class NightmareCheckpoint
    {
        internal const string FileName = "dwmp_nightmare.json";

        public int Difficulty;
        public NightmareProfileOptions Campaign;
        public int? SyringeProgress;
        public int? ShadowHint;
        public string CampaignId;

        internal static NightmareCheckpoint Capture(GameProfile profile)
        {
            NightmareProfileOptions campaign = NightmareCampaign.CaptureProfile(profile);
            NightmareCampaign.CapturePreferences(ref campaign);
            return new NightmareCheckpoint
            {
                Difficulty = (int)profile.difficulty,
                Campaign = campaign,
                SyringeProgress = NightmareCampaignPolicy.ValidSyringeProgress(profile.int2),
                ShadowHint = NightmareCampaign.CaptureShadowHint(),
                CampaignId = CoopWorldCopyMeta.TryGetCampaignIdForCurrentProfile()
            };
        }

        internal void Apply(GameProfile profile)
        {
            profile.difficulty = (GameProfile.Difficulty)Difficulty;
            NightmareCampaign.ApplyProfile(profile, Campaign);
            NightmareCampaign.SetPreferences(profile, Campaign);
            profile.int2 = SyringeProgress ?? 0;
            NightmareCampaign.RestoreShadowHint(ShadowHint);
        }

        internal bool IsValid => Campaign.IsValid && IsDifficultyValid(Difficulty)
            && (!ShadowHint.HasValue || (ShadowHint >= 0 && ShadowHint <= 2))
            && (!SyringeProgress.HasValue || NightmareCampaignPolicy.ValidSyringeProgress(SyringeProgress).HasValue);

        internal static bool IsDifficultyValid(int difficulty)
            => difficulty == 0 || difficulty == NightmareCampaignPolicy.Hard || difficulty == NightmareCampaignPolicy.Nightmare;

        internal static NightmareCheckpoint Read(string directory)
        {
            string path = Path.Combine(directory, FileName);
            if (!File.Exists(path))
                return null;
            return Deserialize(File.ReadAllText(path));
        }

        internal static NightmareCheckpoint Deserialize(string json)
        {
            var checkpoint = JsonConvert.DeserializeObject<NightmareCheckpoint>(json);
            if (checkpoint == null || !checkpoint.IsValid)
                throw new InvalidDataException("Invalid Nightmare checkpoint");
            return checkpoint;
        }

        internal static NightmareCheckpoint TryRead(string directory)
        {
            try { return Read(directory); }
            catch (Exception ex)
            {
                ModLog.Error(LogCat.Save, "[Nightmare] Could not read the scoped checkpoint", ex);
                return null;
            }
        }

        internal byte[] Serialize() => Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(this));

        internal bool MatchesCampaign(string campaignId)
            => string.Equals(CampaignId ?? "", campaignId ?? "", StringComparison.OrdinalIgnoreCase);

        internal static void WriteCurrent()
        {
            GameProfile profile = Core.currentProfile;
            if (profile == null || !CoopWorldCopyMeta.SlotHasSaveFiles(profile.id)
                || (!AddOnApi.InSession && !NightmareCampaign.HasCampaignPreferences))
                return;
            var checkpoint = Capture(profile);
            if (!checkpoint.IsValid)
            {
                ModLog.Warn(LogCat.Save, "[Nightmare] Invalid campaign values; keeping the previous checkpoint");
                return;
            }
            CoopWorldCopyMeta.WriteAllTextAtomic(Path.Combine(CoopWorldCopyMeta.ProfileDir(profile.id), FileName),
                JsonConvert.SerializeObject(checkpoint));
            NightmareCampaign.SetPreferences(profile, checkpoint.Campaign);
            ModLog.Event(LogCat.Save, "[Nightmare] saved the scoped checkpoint for slot " + profile.id);
        }
    }

    [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.Save))]
    internal static class NightmareCheckpointSavePatch
    {
        private static bool Prepare() => InstalledGame.IsNightmare;

        private static void Prefix(out (GameProfile Profile, DateTime Written) __state)
        {
            GameProfile profile = Core.currentProfile;
            __state = (profile, ReadStamp(profile));
        }

        private static void Postfix(bool __runOriginal, (GameProfile Profile, DateTime Written) __state)
        {
            if (!__runOriginal || AddOnApi.IsClient || __state.Profile != Core.currentProfile
                || ReadStamp(__state.Profile) <= __state.Written)
                return;
            try { NightmareCheckpoint.WriteCurrent(); }
            catch (Exception ex) { ModLog.Error(LogCat.Save, "[Nightmare] Could not save the scoped checkpoint", ex); }
        }

        private static DateTime ReadStamp(GameProfile profile)
        {
            if (profile == null)
                return DateTime.MinValue;
            string path = Path.Combine(CoopWorldCopyMeta.ProfileDir(profile.id), "sav.dat");
            return File.GetLastWriteTimeUtc(path);
        }
    }
}
