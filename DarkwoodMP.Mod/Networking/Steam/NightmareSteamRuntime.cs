using System;
using System.Globalization;
using DWMPHorde.Logging;
using HarmonyLib;
using Steamworks;

namespace DWMPHorde.Networking.Steam
{
    /// <summary>The overhaul's SteamManager skips initialization on the stock Steam layout.</summary>
    internal static class NightmareSteamRuntime
    {
        private static bool _owned; // process-scoped: released on mod shutdown

        internal static bool IsSteamLaunch
        {
            get
            {
                string appId = SteamCoopTransport.DarkwoodAppId.ToString(CultureInfo.InvariantCulture);
                return Environment.GetEnvironmentVariable("SteamAppId") == appId
                    || Environment.GetEnvironmentVariable("SteamGameId") == appId;
            }
        }

        internal static bool TryInitialize()
        {
            if (_owned)
                return true;
            // Steam supplies an app ID at launch. GOG and standalone LAN sessions stay independent
            // of Steam, even if the Steam client happens to be running on the same machine.
            if (!InstalledGame.IsNightmare || !IsSteamLaunch)
                return false;
            if (!SteamAPI.Init())
                return false;
            try
            {
                _owned = SteamUtils.GetAppID().m_AppId == SteamCoopTransport.DarkwoodAppId;
                if (_owned)
                {
                    Core.useSteam = true;
                    ModLog.Event(LogCat.Network, "Reoccurring Nightmare: initialized Steamworks for YokWare.");
                }
                return _owned;
            }
            finally
            {
                if (!_owned)
                    SteamAPI.Shutdown();
            }
        }

        internal static bool OwnsSteam => _owned;

        internal static void PumpCallbacks()
        {
            if (_owned)
                SteamAPI.RunCallbacks();
        }

        internal static void Shutdown()
        {
            if (!_owned)
                return;
            _owned = false;
            SteamAPI.Shutdown();
        }
    }

    [HarmonyPatch(typeof(SteamManager), "get_Initialized")]
    internal static class NightmareSteamInitializedPatch
    {
        private static bool Prepare() => InstalledGame.NightmareCoopEnabled;

        private static void Postfix(ref bool __result)
        {
            if (!__result && NightmareSteamRuntime.OwnsSteam)
                __result = true;
        }
    }
}
