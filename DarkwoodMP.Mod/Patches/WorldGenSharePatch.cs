using DWMPHorde.Logging;
using DWMPHorde.Networking;
using HarmonyLib;

namespace DWMPHorde.Patches
{
    /// <summary>
    /// Host: after brand-new worldgen, push save share to connected clients.
    /// Client: block finishing a brand-new gen while connected (divergent forests);
    /// load / chapter-load paths still run.
    /// </summary>
    [HarmonyPatch(typeof(WorldGenerator), "generateWorld")]
    public static class WorldGenStartLogPatch
    {
        private static void Prefix()
        {
            try
            {
                // Worldgen reads the slot now: release the new-game hold (it did its job).
                NewGameSlotHold.Finish();
                if (DWMPHorde.Config.ModConfig.VerboseLogging?.Value == true)
                    ModLog.Event(LogCat.Save,
                        "Worldgen start: prof" + (Core.currentProfile != null ? Core.currentProfile.id.ToString() : "?")
                        + " Core.skip=" + Core.skipTutorial
                        + " ctrlSkip=" + (Singleton<Controller>.Instance != null ? Singleton<Controller>.Instance.skipTutorial.ToString() : "?"));
            }
            catch (System.Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
        }
    }

    [HarmonyPatch(typeof(WorldGenerator), "onFinished")]
    public static class WorldGenSharePatch
    {
        private static bool Prefix()
        {
            var net = ModRuntime.Network;
            if (net != null && net.Role == NetworkRole.Client && net.IsConnected)
            {
                if (Core.loadingGame || Core.loadedGame || Core.doLoadChapterSave)
                    return true;

                if (net.WorldSaveShare != null
                    && WorldSharePolicy.IsShareFailureMessage(net.WorldSaveShare.ProgressText))
                {
                    ModLog.Warn(LogCat.World,
                        "Client blocked worldgen — terminal world share failure: "
                        + net.WorldSaveShare.ProgressText);
                    return false;
                }

                ModLog.Warn(LogCat.World,
                    "Client blocked new worldgen finish while connected — use host share / join pipeline "
                    + "(prevents divergent landmark forests)");
                return false;
            }
            return true;
        }

        private static void Postfix(bool __runOriginal)
        {
            // The prefix blocked the generation (connected client): no new world exists, so no
            // campaign id may be minted for it.
            if (!__runOriginal)
                return;
            // Load path / chapter reload: world came from disk — not a fresh generation.
            if (Core.loadingGame || Core.loadedGame || Core.doLoadChapterSave)
                return;
            // Join pipeline: this machine just wrote the host world into a slot and is
            // loading it offline. That load is not a new world even when vanilla flags
            // have settled, so it must never rotate the campaign id it just received —
            // a rotation here is a guaranteed WRONG SAVE on the phase-3 reconnect.
            if (Sync.ChapterSessionResume.IsPending && !Sync.ChapterSessionResume.WasHost)
                return;
            if (Sync.PersonalPrologue.FreshCharacterLoad)
                return;

            // Brand-new forest → new campaign id. A profile that never had a co-op id has nothing
            // stale to leak (host start mints one via GetOrCreateCampaignId), so a pure singleplayer
            // world gen writes no co-op meta. A profile that already carries an id (previous co-op
            // campaign) must rotate it even when this gen happens offline / before hosting — old
            // bug: "new world then host MP" reused the previous CampaignId and pushed stale
            // ClientBackup inv/skills onto day-1.
            var net = ModRuntime.Network;
            bool coopSession = net != null && (net.IsConnected || net.Role == NetworkRole.Host);
            // A new forest has played no dream yet (the played set is kept per profile slot).
            Sync.DreamSession.ResetIncludingCompletions();
            if (Core.currentProfile != null)
            {
                try
                {
                    bool skip = Core.skipTutorial;
                    if (Core.currentProfile.skippedPrologue != skip)
                    {
                        Core.currentProfile.skippedPrologue = skip;
                        ModLog.Event(LogCat.Save,
                            "New world skip sync: prof" + Core.currentProfile.id
                            + " skipped=" + skip + " from Core.skipTutorial");
                    }
                }
                catch (System.Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
            }
            if (Core.currentProfile != null
                && (coopSession || CoopWorldCopyMeta.TryGetCampaignIdForCurrentProfile() != null))
                CoopWorldCopyMeta.MintNewCampaignId(Core.currentProfile.id, newWorld: true);

            if (net == null || net.Role != NetworkRole.Host)
                return;

            if (!net.IsConnected || !net.IsHandshakeComplete)
            {
                ModLog.Event(LogCat.Save,
                    "New world ready but no connected clients — skip world share");
                return;
            }

            net.WorldSaveShare?.ScheduleHostShareAfterNewWorld();
        }
    }
}
