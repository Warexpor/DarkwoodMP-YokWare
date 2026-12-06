using System;
using System.Collections.Generic;
using DWMPHorde.Config;
using DWMPHorde.Networking;

namespace DWMPHorde
{
    /// <summary>
    /// Shared co-op balance helpers: party size multiplier and type/NPC allowlists.
    /// Loot share: hideout fuels from EN_Items (not wood/nail, not regular dog meat).
    /// </summary>
    public static class CoopBalance
    {
        /// <summary>
        /// Hideout furnace fuels — type keys from EN_Items.bytes (*_name).
        /// Also scaled: any vanilla prefab with isExpItem (ItemDoublePickupPatch).
        /// </summary>
        public static readonly HashSet<string> UpgradeItemTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) // process-scoped: static item table
        {
            "exp_mushroom",              // Odd-looking mushroom
            "exp_nightMushroom",         // Odd-looking, glowing mushroom
            "exp_meat_mutated",          // Odd meat
            "exp_bio2_meat_mutated",     // Odd meat (ch2)
            "exp_bio3_meat_mutated",     // Odd meat (ch3)
            "chicken_egg_red",          // Red egg
            "exp_piskle",               // ?
            "lifePotion",               // Embryo
            "dead_rat",                 // Dead rat
            "fish",                     // Fish
            "exp_cockroach_mutated",    // Insect
            // Large odd mushrooms (same fuel role, not on the short list UI)
            "exp_bio2_mushroom_01",
            "exp_bio2_nightMushroom_01",
            "exp_bio3_mushroom_meat_01",
            "exp_bio3_nightMushroom_01"
        };

        private static string _cachedAllowlistRaw; // process-scoped: config cache keyed by the raw value
        private static HashSet<string> _cachedNpcAllowlist; // process-scoped: config cache keyed by the raw value

        /// <summary>
        /// Party loot/NPC multiplier. Offline or Off → 1;
        /// ScaleWithPlayers → party size (host + every other peer). Party size comes from the
        /// peer roster the host gossips, so it is the same number on the host and on every
        /// client (a client's own transport only sees the host). A host-announced multiplier
        /// (<see cref="SessionSettings.PartyMultiplier"/>) wins when present.
        /// </summary>
        public static int GetPartyMultiplier()
        {
            if (SessionSettings.LootShareMode == LootShareMode.Off)
                return 1;

            if (!NetGuard.Connected(out var net))
                return 1;

            int announced = SessionSettings.PartyMultiplier;
            if (announced > 0)
                return announced;

            return GetPartySize(net);
        }

        /// <summary>Host plus all remote peers, identical on every side once the roster has been gossiped.</summary>
        public static int GetPartySize(LanNetworkManager net)
        {
            if (net == null)
                return 1;
            int roster = net.PeerRosterCount;
            if (roster > 0)
                return roster;
            return 1 + net.ConnectedPlayerCount;
        }

        /// <summary>Highest night monster multiplier the host may pick.</summary>
        public const float MaxNightMonsterMultiplier = 10f;

        /// <summary>
        /// Host: how many night monsters come to a hideout compared with vanilla (1 = vanilla).
        /// Only the host spawns them, so only the host's own setting counts; read live, so a change
        /// in Host settings applies mid-night.
        /// </summary>
        public static float NightMonsterMultiplier
        {
            get
            {
                float v = ModConfig.NightMonsterMultiplier != null ? ModConfig.NightMonsterMultiplier.Value : 1f;
                if (float.IsNaN(v) || v < 1f)
                    return 1f;
                return v > MaxNightMonsterMultiplier ? MaxNightMonsterMultiplier : v;
            }
        }

        /// <summary>
        /// Host: the night monster multiplier for one hideout with <paramref name="playersHome"/>
        /// living players home in it. With <c>NightMonstersPerPlayer</c> on, 1-2 players stay at
        /// 1x and each extra player beyond 2 adds +0.5x (3p = 1.5x, 4p = 2x, 5p = 2.5x), multiplied
        /// by <see cref="NightMonsterMultiplier"/> and capped at
        /// <see cref="MaxNightMonsterMultiplier"/>; off, the hideout gets one share however many are home.
        /// </summary>
        public static float NightMonsterMultiplierFor(int playersHome)
        {
            float v = NightMonsterMultiplier;
            if (playersHome <= 2 || ModConfig.NightMonstersPerPlayer?.Value == false)
                return v;
            v *= 0.5f * playersHome;
            return v > MaxNightMonsterMultiplier ? MaxNightMonsterMultiplier : v;
        }

        /// <summary>
        /// A night scenario's per-kind count under the multiplier (rounded down, never below vanilla,
        /// so 1.5x keeps single spawns at 1 and turns a spawn of 2 into 3).
        /// </summary>
        public static int ScaledNightAmount(int amount, float mult)
        {
            if (amount <= 0 || mult <= 1f)
                return amount;
            return Math.Max(amount, (int)Math.Floor(amount * mult + 0.0001f));
        }

        public static bool IsUpgradeItemType(string type)
        {
            if (string.IsNullOrEmpty(type))
                return false;
            // RN turns exp_bio2_nightMushroom_01 into the unique Sap Staff weapon.
            if (InstalledGame.IsNightmare && string.Equals(type, "exp_bio2_nightMushroom_01", StringComparison.OrdinalIgnoreCase))
                return false;
            return UpgradeItemTypes.Contains(type);
        }

        /// <summary>True if type is an allowlisted hideout fuel (loot-share by type name).</summary>
        public static bool IsScaledLootType(string type)
        {
            return IsUpgradeItemType(type);
        }

        public static bool IsNamedNpcAllowlisted(string nameOrPrefab)
        {
            if (string.IsNullOrEmpty(nameOrPrefab))
                return false;

            string key = NormalizeNpcName(nameOrPrefab);
            if (key.Length == 0)
                return false;

            EnsureNpcAllowlist();
            return _cachedNpcAllowlist.Contains(key);
        }

        /// <summary>Strip path, (Clone), whitespace → short name for allowlist match.</summary>
        public static string NormalizeNpcName(string nameOrPrefab)
        {
            if (string.IsNullOrEmpty(nameOrPrefab))
                return "";

            string s = nameOrPrefab.Trim();
            int slash = s.LastIndexOf('/');
            if (slash >= 0 && slash < s.Length - 1)
                s = s.Substring(slash + 1);
            int clone = s.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
            if (clone >= 0)
                s = s.Substring(0, clone).Trim();
            return s;
        }

        public static void InvalidateAllowlistCache()
        {
            _cachedAllowlistRaw = null;
            _cachedNpcAllowlist = null;
        }

        private static void EnsureNpcAllowlist()
        {
            string raw = ModConfig.NamedNpcAllowlist?.Value ?? "ChomperBlack";
            if (_cachedNpcAllowlist != null &&
                string.Equals(_cachedAllowlistRaw, raw, StringComparison.Ordinal))
                return;

            _cachedAllowlistRaw = raw;
            _cachedNpcAllowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw))
            {
                _cachedNpcAllowlist.Add("ChomperBlack");
                return;
            }

            foreach (string part in raw.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string n = NormalizeNpcName(part);
                if (n.Length > 0)
                    _cachedNpcAllowlist.Add(n);
            }

            if (_cachedNpcAllowlist.Count == 0)
                _cachedNpcAllowlist.Add("ChomperBlack");
        }
    }
}
