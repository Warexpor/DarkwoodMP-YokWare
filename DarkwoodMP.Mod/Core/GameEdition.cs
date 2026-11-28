using System;

namespace DWMPHorde
{
    internal enum GameEdition : byte
    {
        Unknown = 0,
        Vanilla = 1,
        ReoccurringNightmare11g = 2,
    }

    internal static class GameEditionPolicy
    {
        internal const string NightmareAssemblySha256 = "96D50FFA00378F37CC8CDDBABA879404F9D9AB98C0B621CB44027A56F4D0B099";
        internal const string NightmareResourcesSha256 = "C791450C855F0D0F33FE31EB52BD40028EA59652A37EED0CB9F07F15860A112F";

        internal static bool EnablesNightmareCoop(GameEdition edition, bool optedIn)
            => edition == GameEdition.ReoccurringNightmare11g && optedIn;

        internal static GameEdition Identify(string assembly, string resources, bool hasNightmareCode)
        {
            if (string.IsNullOrEmpty(assembly) || string.IsNullOrEmpty(resources))
                return GameEdition.Unknown;

            bool nightmareAssembly = string.Equals(assembly, NightmareAssemblySha256, StringComparison.OrdinalIgnoreCase);
            bool nightmareResources = string.Equals(resources, NightmareResourcesSha256, StringComparison.OrdinalIgnoreCase);
            if (nightmareAssembly && nightmareResources)
                return GameEdition.ReoccurringNightmare11g;
            return nightmareAssembly || nightmareResources || hasNightmareCode
                ? GameEdition.Unknown
                : GameEdition.Vanilla;
        }

        internal static string DisplayName(GameEdition edition) => edition switch
        {
            GameEdition.Vanilla => "vanilla Darkwood",
            GameEdition.ReoccurringNightmare11g => "Reoccurring Nightmare v1.1g",
            _ => "an unrecognized Darkwood install",
        };
    }
}
