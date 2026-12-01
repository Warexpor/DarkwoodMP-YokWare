using System;
using System.Collections.Generic;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Sync
{
    internal static class NightmareCampaign
    {
        // Keep the legacy positions readable and append new campaign keys at the end.
        private static readonly string[] PreferenceKeys =
        {
            "bench0", "bench1", "bench2", "bench3", "BeatBoth", "BeatExpanded", "BeatGungHo",
            "BeatMutator", "DenseWoods", "Ironman", "TrueIronman", "GungHo", "jumbledWorld",
            "heartbeat2", "bottlePerk",
        }; // process-scoped: fixed wire order
        private const int BenchVariantCount = 4;
        private const int HeartbeatIndex = 13;
        private static int[] _preferences; // reset-in: ClearPreferences
        private static ushort? _preferencePresence; // reset-in: ClearPreferences
        private static int _profileId; // reset-in: ClearPreferences
        private static int? _shadowHint; // reset-in: ClearPreferences
        private static bool _readingPersonalPreferences; // process-scoped: restored after HasPersonalPreference

        internal static NightmareProfileOptions CaptureProfile(GameProfile profile)
        {
            if (profile == null)
                return default;
            return new NightmareProfileOptions
            {
                Version = NightmareProfileOptions.CurrentVersion,
                Flags = (byte)((profile.bool1 ? 1 : 0) | (profile.bool2 ? 2 : 0) | (profile.bool3 ? 4 : 0)
                    | (profile.bool4 ? 8 : 0) | (profile.backerOnlyContent ? 16 : 0) | (profile.skippedPrologue ? 32 : 0)),
                Supernature = profile.int3,
                Mutator = profile.int4,
                SkillSeed = profile.float4,
            };
        }

        internal static void ApplyProfile(GameProfile profile, NightmareProfileOptions options)
        {
            if (!options.Present)
                return;
            profile.bool1 = (options.Flags & 1) != 0;
            profile.bool2 = (options.Flags & 2) != 0;
            profile.bool3 = (options.Flags & 4) != 0;
            profile.bool4 = (options.Flags & 8) != 0;
            profile.backerOnlyContent = (options.Flags & 16) != 0;
            profile.skippedPrologue = (options.Flags & 32) != 0;
            profile.int3 = options.Supernature;
            profile.int4 = options.Mutator;
            profile.float4 = options.SkillSeed;
        }

        internal static void CapturePreferences(ref NightmareProfileOptions options)
        {
            if (HasCampaignPreferences)
            {
                options.Preferences = (int[])_preferences.Clone();
                options.PreferencePresence = 0;
                for (int i = 0; i < PreferenceKeys.Length; i++)
                    if (HasPreference(i))
                        options.PreferencePresence |= (ushort)(1 << i);
                return;
            }

            options.Preferences = new int[PreferenceKeys.Length];
            options.PreferencePresence = 0;
            for (int i = 0; i < PreferenceKeys.Length; i++)
            {
                string key = PreferenceKeys[i];
                if (!PlayerPrefs.HasKey(key))
                    continue;
                int value = PlayerPrefs.GetInt(key);
                if (!ValidPreference(i, value))
                    continue;
                options.Preferences[i] = value;
                options.PreferencePresence |= (ushort)(1 << i);
            }
        }

        internal static NightmareProfileOptions CaptureForHost(GameProfile profile, string campaignId)
        {
            if (profile.int4 == 3 && profile.float4 == 0f && Guid.TryParseExact(campaignId, "N", out Guid campaign))
                profile.float4 = NightmareCampaignPolicy.SkillSeed(campaign);
            NightmareProfileOptions options = CaptureProfile(profile);
            CapturePreferences(ref options);
            if (options.IsValid)
                SetPreferences(profile, options);
            return options;
        }

        internal static void LoadProfile(int profileId)
        {
            if (!InstalledGame.IsNightmare)
                return;
            ClearPreferences();
            GameProfile profile = Core.currentProfile;
            if (profile == null || profile.id != profileId)
                return;
            CoopWorldCopyMeta meta = profileId > 0 ? CoopWorldCopyMeta.TryLoad(profileId) : null;
            NightmareCheckpoint checkpoint = NightmareCheckpoint.TryRead(CoopWorldCopyMeta.ProfileDir(profileId));
            if (checkpoint != null && checkpoint.MatchesCampaign(meta?.CampaignId))
            {
                checkpoint.Apply(profile);
                if (meta?.IsReceivedCoopCopy == true && !checkpoint.SyringeProgress.HasValue)
                    LoadReceivedPersonalProgress(checkpoint.SyringeProgress);
                return;
            }
            int[] values = meta?.NightmarePreferences;
            if (values?.Length == NightmareProfileOptions.LegacyPreferenceCount)
            {
                var options = CaptureProfile(profile);
                options.Preferences = new int[PreferenceKeys.Length];
                for (int i = 0; i < values.Length; i++)
                {
                    bool present = meta.NightmarePreferencePresence.HasValue
                        ? (meta.NightmarePreferencePresence.Value & (1 << i)) != 0 : values[i] != 0;
                    if (!present || !ValidPreference(i, values[i]))
                        continue;
                    options.Preferences[i] = values[i];
                    options.PreferencePresence |= (ushort)(1 << i);
                }
                SetPreferences(profile, options);
                ModLog.Event(LogCat.Save, "[Nightmare] loaded legacy campaign preferences for slot " + profileId);
            }
            if (meta?.IsReceivedCoopCopy == true)
            {
                _shadowHint = 1;
                LoadReceivedPersonalProgress(null);
            }
        }

        internal static void LoadReceivedPersonalProgress(int? checkpointProgress)
        {
            ClientStateBackupData backup = ClientStateBackup.LoadLocalSelfBackupFile();
            Core.currentProfile.int2 = NightmareCampaignPolicy.SyringeProgressForLoad(
                backup?.NightmareSyringeProgress, checkpointProgress);
            RestoreShadowHint(backup?.NightmareShadowHint);
        }

        internal static void InitFreshCharacter(Player player)
        {
            GameProfile profile = Core.currentProfile;
            if (profile == null || player == null)
                return;
            profile.int2 = 0;
            _shadowHint = 1;
            player.lifes = NightmareCampaignPolicy.StartingLives((int)profile.difficulty, profile.backerOnlyContent,
                profile.bool2, profile.int3 == 1, profile.bool3, profile.bool1, profile.int4, player.lifes);
            if (profile.difficulty >= GameProfile.Difficulty.hard && player.skills != null)
                player.skills.NightShadows = true;
        }

        internal static void SetPreferences(GameProfile profile, NightmareProfileOptions options)
        {
            _preferences = (int[])options.Preferences.Clone();
            _preferencePresence = options.PreferencePresence;
            _profileId = profile.id;
            _shadowHint ??= PlayerPrefs.GetInt("shadowDisable");
        }

        internal static int? CaptureShadowHint()
            => HasCampaignPreferences ? _shadowHint : PlayerPrefs.GetInt("shadowDisable");

        internal static void RestoreShadowHint(int? value)
        {
            if (value >= 0 && value <= 2)
                _shadowHint = value;
        }

        private static bool ValidPreference(int index, int value)
            => index < BenchVariantCount ? value >= 0 && value <= 2
                : index < HeartbeatIndex || value == 0 || value == 1;

        internal static void ClearPreferences()
        {
            _preferences = null;
            _preferencePresence = null;
            _profileId = 0;
            _shadowHint = null;
        }

        internal static bool TryGetPreference(string key, int fallback, out int value)
        {
            if (key == "shadowDisable" && PreferencesActive && _shadowHint.HasValue)
            {
                value = _shadowHint.Value;
                return true;
            }
            value = 0;
            if (_preferences == null)
                return false;
            int index = PreferenceIndex(key);
            if (index < 0 || index >= _preferences.Length)
                return false;
            value = _preferencePresence.HasValue && !HasPreference(index) ? fallback : _preferences[index];
            return true;
        }

        internal static bool TryHasPreference(string key, out bool present)
        {
            present = false;
            if (_preferences == null)
                return false;
            int index = PreferenceIndex(key);
            present = index >= 0 && index < _preferences.Length && HasPreference(index);
            return index >= 0;
        }

        private static bool HasPreference(int index)
            => _preferencePresence.HasValue ? (_preferencePresence.Value & (1 << index)) != 0 : _preferences[index] != 0;

        internal static bool TryWritePreference(string key, int value)
        {
            if (key == "shadowDisable" && PreferencesActive)
            {
                RestoreShadowHint(value);
                return true;
            }
            if (_preferences == null)
                return false;
            int index = PreferenceIndex(key);
            if (index < 0 || index >= _preferences.Length)
                return false;
            if (index < BenchVariantCount)
                return true;
            if (index < HeartbeatIndex)
                return false;
            if (!AddOnApi.IsClient && !(ChapterSessionResume.IsPending && !ChapterSessionResume.WasHost)
                && ValidPreference(index, value))
            {
                bool changed = !HasPreference(index) || _preferences[index] != value;
                _preferences[index] = value;
                _preferencePresence = (ushort)(_preferencePresence.GetValueOrDefault() | (1 << index));
                if (changed)
                    ModRuntime.Network?.BroadcastSessionSettings();
            }
            return true;
        }

        internal static bool HasCampaignPreferences => _preferences != null && Core.currentProfile?.id == _profileId;
        private static bool PreferencesActive => HasCampaignPreferences && (!GameScreen.AtTitle || Core.loadingGame);

        private static int PreferenceIndex(string key)
            => !_readingPersonalPreferences && PreferencesActive
                ? Array.IndexOf(PreferenceKeys, key)
                : -1;

        internal static bool HasPersonalPreference(string key)
        {
            bool previous = _readingPersonalPreferences;
            _readingPersonalPreferences = true;
            try { return PlayerPrefs.HasKey(key); }
            finally { _readingPersonalPreferences = previous; }
        }

        internal static void AwardEpilogueUnlocks()
        {
            GameProfile profile = Core.currentProfile;
            if (!InstalledGame.IsNightmare || profile == null || (int)profile.difficulty != 20)
                return;

            Unlock("Ironman");
            if (profile.int3 == 1)
                Unlock("DenseWoods");
            if (profile.backerOnlyContent)
            {
                Unlock("TrueIronman");
                if (profile.int3 == 1)
                    Unlock("BeatBoth");
            }
            if (profile.bool3)
                Unlock("BeatExpanded");
            if (profile.int4 > 0)
                Unlock("BeatMutator");
            if (profile.bool1)
                Unlock("BeatGungHo");
            PlayerPrefs.Save();
        }

        private static void Unlock(string key)
        {
            if (!HasPersonalPreference(key))
                ModRuntime.LegacyInfo($"[Nightmare] Epilogue unlocked {key} locally");
            PlayerPrefs.SetInt(key, 1);
        }
    }

    [HarmonyPatch(typeof(PlayerPrefs), nameof(PlayerPrefs.GetInt), typeof(string), typeof(int))]
    internal static class NightmareCampaignPreferenceReadPatch
    {
        private static bool Prepare() => InstalledGame.IsNightmare;

        private static bool Prefix(string __0, int __1, ref int __result)
        {
            if (!NightmareCampaign.TryGetPreference(__0, __1, out int value))
                return true;
            __result = value;
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerPrefs), nameof(PlayerPrefs.HasKey))]
    internal static class NightmareCampaignPreferencePresencePatch
    {
        private static bool Prepare() => InstalledGame.IsNightmare;

        private static bool Prefix(string __0, ref bool __result)
        {
            if (!NightmareCampaign.TryHasPreference(__0, out bool present))
                return true;
            __result = present;
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerPrefs), nameof(PlayerPrefs.SetInt), typeof(string), typeof(int))]
    internal static class NightmareCampaignBenchWritePatch
    {
        private static bool Prepare() => InstalledGame.IsNightmare;

        private static bool Prefix(string __0, int __1) => !NightmareCampaign.TryWritePreference(__0, __1);
    }

    [HarmonyPatch(typeof(UI), nameof(UI.initLoadGame))]
    internal static class NightmareCampaignContinuePatch
    {
        private static bool Prepare() => InstalledGame.IsNightmare;

        private static void Prefix() => NightmareCampaign.LoadProfile(Core.currentProfile?.id ?? 0);
    }

    [HarmonyPatch(typeof(Dreams), "onLocationSpawned")]
    internal static class NightmareEpiloguePersonalUnlockPatch
    {
        private static bool Prepare() => InstalledGame.IsNightmare;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var hasKey = AccessTools.Method(typeof(PlayerPrefs), nameof(PlayerPrefs.HasKey));
            var personalHasKey = AccessTools.Method(typeof(NightmareCampaign), nameof(NightmareCampaign.HasPersonalPreference));
            var code = new List<CodeInstruction>(instructions);
            int matches = 0;
            foreach (CodeInstruction instruction in code)
            {
                if (instruction.Calls(hasKey))
                {
                    instruction.operand = personalHasKey;
                    matches++;
                }
            }
            if (matches != 3)
                throw new InvalidOperationException("Nightmare epilogue unlock checks changed. Expected 3, found " + matches);
            return code;
        }
    }
}
