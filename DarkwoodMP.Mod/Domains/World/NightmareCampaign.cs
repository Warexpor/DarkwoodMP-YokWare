using System;
using DWMPHorde.Networking;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Sync
{
    internal static class NightmareCampaign
    {
        // Bench variants are rolled when a campaign starts. The other keys feed the
        // overhaul's campaign rules and Survival Pittances. Keep this order on the wire.
        private static readonly string[] PreferenceKeys =
        {
            "bench0", "bench1", "bench2", "bench3", "BeatBoth", "BeatExpanded", "BeatGungHo",
            "BeatMutator", "DenseWoods", "Ironman", "TrueIronman", "GungHo", "jumbledWorld",
        }; // process-scoped: fixed wire order
        private const int BenchVariantCount = 4;
        private static int[] _preferences; // reset-in: ClearPreferences
        private static ushort? _preferencePresence; // reset-in: ClearPreferences
        private static int _profileId; // reset-in: ClearPreferences

        internal static NightmareProfileOptions CaptureProfile(GameProfile profile)
        {
            if (profile == null)
                return default;
            return new NightmareProfileOptions
            {
                Present = true,
                Flags = (byte)((profile.bool1 ? 1 : 0) | (profile.bool2 ? 2 : 0) | (profile.bool3 ? 4 : 0)
                    | (profile.bool4 ? 8 : 0) | (profile.backerOnlyContent ? 16 : 0) | (profile.skippedPrologue ? 32 : 0)),
                Int1 = profile.int1,
                Int2 = profile.int2,
                Int3 = profile.int3,
                Int4 = profile.int4,
                Float1 = profile.float1,
                Float2 = profile.float2,
                Float3 = profile.float3,
                Float4 = profile.float4,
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
            profile.int1 = options.Int1;
            profile.int2 = options.Int2;
            profile.int3 = options.Int3;
            profile.int4 = options.Int4;
            profile.float1 = options.Float1;
            profile.float2 = options.Float2;
            profile.float3 = options.Float3;
            profile.float4 = options.Float4;
        }

        internal static void CapturePreferences(ref NightmareProfileOptions options)
        {
            options.Preferences = new int[PreferenceKeys.Length];
            options.PreferencePresence = 0;
            for (int i = 0; i < PreferenceKeys.Length; i++)
            {
                string key = PreferenceKeys[i];
                if (!PlayerPrefs.HasKey(key))
                    continue;
                options.Preferences[i] = PlayerPrefs.GetInt(key);
                options.PreferencePresence |= (ushort)(1 << i);
            }
        }

        internal static void LoadPreferences(int profileId)
        {
            if (!InstalledGame.IsNightmare)
                return;
            CoopWorldCopyMeta meta = profileId > 0 ? CoopWorldCopyMeta.TryLoad(profileId) : null;
            int[] values = meta?.NightmarePreferences;
            _preferences = values?.Length == PreferenceKeys.Length ? values : null;
            _preferencePresence = meta?.NightmarePreferencePresence;
            _profileId = profileId;
        }

        internal static void ClearPreferences()
        {
            _preferences = null;
            _preferencePresence = null;
            _profileId = 0;
        }

        internal static bool TryGetPreference(string key, int fallback, out int value)
        {
            value = 0;
            int index = PreferenceIndex(key);
            if (index < 0)
                return false;
            value = _preferencePresence.HasValue && !HasPreference(index) ? fallback : _preferences[index];
            return true;
        }

        internal static bool TryHasPreference(string key, out bool present)
        {
            int index = PreferenceIndex(key);
            present = index >= 0 && HasPreference(index);
            return index >= 0;
        }

        private static bool HasPreference(int index)
            => _preferencePresence.HasValue ? (_preferencePresence.Value & (1 << index)) != 0 : _preferences[index] != 0;

        internal static bool OwnsBenchPreference(string key)
        {
            int index = PreferenceIndex(key);
            return index >= 0 && index < BenchVariantCount;
        }

        private static int PreferenceIndex(string key)
            => _preferences != null && Core.currentProfile?.id == _profileId
                ? Array.IndexOf(PreferenceKeys, key)
                : -1;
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

        private static bool Prefix(string __0) => !NightmareCampaign.OwnsBenchPreference(__0);
    }

    [HarmonyPatch(typeof(UI), nameof(UI.initLoadGame))]
    internal static class NightmareCampaignContinuePatch
    {
        private static bool Prepare() => InstalledGame.IsNightmare;

        private static void Prefix() => NightmareCampaign.LoadPreferences(Core.currentProfile?.id ?? 0);
    }
}
