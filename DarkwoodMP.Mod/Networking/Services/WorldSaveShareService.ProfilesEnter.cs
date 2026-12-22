using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using DWMPHorde;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Sync;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DWMPHorde.Networking
{
    /// <summary>
    /// Profile slot pick, permanent commit, enter-world, and disk merge helpers.
    /// </summary>
    public sealed partial class WorldSaveShareService
    {
        public bool TryBeginEnterWorld()
        {
            return TryBeginEnterWorld(allowInGame: false);
        }

        public bool TryBeginEnterWorld(bool allowInGame)
        {
            if (!_awaitingEnterWorld)
                return false;
            if (_net == null)
                return false;
            if (HasTerminalShareFailure)
            {
                ModLog.Warn(LogCat.Save,
                    "TryBeginEnterWorld blocked — " + ProgressText);
                return false;
            }
            if (!allowInGame && !GameScreen.AtTitle)
            {
                ModLog.Warn(LogCat.Save, "TryBeginEnterWorld ignored — not on main menu");
                return false;
            }

            int profileId = _enterProfileId;
            int chapterId = _enterChapterId > 0 ? _enterChapterId : 1;
            _awaitingEnterWorld = false;
            _net.StartCoroutine(ClientOfflineEnterCoroutine(profileId, chapterId));
            return true;
        }

        /// <summary>
        /// Phase 2: drop transfer link, offline Load, ChapterSessionResume → phase 3 reconnect.
        /// </summary>
        private IEnumerator ClientOfflineEnterCoroutine(int profileId, int chapterId)
        {
            _clientApplying = true;
            ProgressText = "Loading host world (offline)…";
            if (_net != null)
                _net.StatusText = ProgressText;

            // Join pipeline (strict order):
            //   1) world share (done) → 2) enter shared world offline → 3) co-op reconnect
            // Stop the transfer link BEFORE LoadScene so the dual-box host is not frozen
            // by a peer that stops PollEvents mid-load. ChapterSessionResume reconnects
            // after chapterN is up (handshake AlreadyInWorld → host skips re-share).
            try
            {
                ChapterSessionResume.EnsureSceneHook();
                if (_net != null)
                {
                    // Capture even when the transfer link already dropped while the player sat on the
                    // slot picker: skipping it left no phase-3 reconnect and a silent solo load.
                    ChapterSessionResume.CaptureForResume(_net);
                    if (_net.IsConnected)
                    {
                        ModLog.Event(LogCat.Session,
                            "Join pipeline phase 2: ENTER WORLD (slot " + profileId
                            + ") — disconnect transfer link, load offline, then phase-3 reconnect");
                        // StopNetwork resets WorldSaveShare; locals already hold load state.
                        _net.StopNetwork();
                    }
                    else
                    {
                        ModLog.Warn(LogCat.Session,
                            "Join pipeline phase 2: transfer link already down at ENTER WORLD (slot "
                            + profileId + ") — loading offline");
                    }
                }
            }
            catch (Exception ex)
            {
                ModLog.Error(LogCat.Save, "Join pipeline disconnect-before-load failed", ex);
            }

            // About to load the host's sav.dat: the incoming Player belongs to the host until
            // this client's own character is restored (or created fresh by PersonalPrologue).
            // Must be set after StopNetwork above so a chapter transition still saves the
            // previous chapter's real character before tearing down.
            ClientStateBackup.MarkLoadedBodyUnowned();

            _clientApplying = false;
            yield return null;

            // The slot committed above is the world to load. Re-assert it: vanilla title
            // code can change Core.currentProfile after the picker (last played slot), and
            // loading that slot instead of the host copy is a silent WRONG SAVE.
            try
            {
                string wantCampaign = null;
                try { wantCampaign = CoopWorldCopyMeta.TryLoad(profileId)?.CampaignId; } catch (System.Exception ex) { ModLog.Swallowed(ex); }
                GameProfile want = null;
                if (Core.profiles != null)
                {
                    for (int i = 0; i < Core.profiles.Count; i++)
                    {
                        if (Core.profiles[i] != null && Core.profiles[i].id == profileId)
                        {
                            want = Core.profiles[i];
                            break;
                        }
                    }
                }
                if (want != null)
                    Core.currentProfile = want;
                string haveSav = System.IO.Path.Combine(
                    CoopWorldCopyMeta.ProfileDir(profileId), "sav.dat");
                if (!System.IO.File.Exists(haveSav))
                {
                    FailClientApply("host world files missing on slot " + profileId
                        + " — rejoin and download again");
                    yield break;
                }
                string haveCampaign = null;
                try { haveCampaign = CoopWorldCopyMeta.TryGetCampaignIdForCurrentProfile(); } catch (System.Exception ex) { ModLog.Swallowed(ex); }
                ModLog.Event(LogCat.Save,
                    "ENTER WORLD slot check: loading prof" + profileId
                    + " campaign=" + ShortId(haveCampaign)
                    + " (committed " + ShortId(wantCampaign) + ")");
                try
                {
                    var sm = Singleton<SaveManager>.Instance;
                    if (sm != null)
                        sm.updateFilePaths();
                }
                catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
            }
            catch (Exception ex) { ModLog.Warn(LogCat.Save, "ENTER WORLD slot check failed: " + ex.Message); }

            if (InstalledGame.IsNightmare)
            {
                ClientStateBackup.AdoptSelfBackupFromOtherProfile(
                    ClientStateBackup.GetLocalSelfBackupPath(), PersonalPrologue.KnownSuffix);
                ClientStateBackup.AdoptHostHeldSelf();
            }

            // Prefer vanilla Continue path (Yokyy): UI.initLoadGame with currentProfile set.
            UI ui = Singleton<UI>.Instance;
            if (ui != null && GameScreen.AtTitle)
            {
                try
                {
                    YokWare.VanillaMenu.Vm.CloseAll(restoreMenu: false);
                    MainMenu menu = Singleton<MainMenu>.Instance;
                    if (menu != null)
                        menu.creatingProfile = false;
                }
                catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }

                ModLog.Event(LogCat.Save,
                    "Join pipeline phase 2: native initLoadGame → slot " + profileId
                    + " ch" + chapterId + " (offline; profs.dat not rewritten)");
                ProgressText = "Loading host world (offline)…";
                // Something on the title (vanilla menu or the overhaul) moves
                // Core.currentProfile off the committed slot while initLoadGame yields,
                // and the save then loads that slot's world instead of the host copy.
                // Hold the pin for the whole load: whatever moves it gets moved back
                // within a frame, and the correction is logged with its timing.
                Coroutine pin = null;
                try { pin = _net.StartCoroutine(HoldJoinSlotDuringLoad(profileId)); }
                catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
                try
                {
                    yield return ui.StartCoroutine(ui.initLoadGame());
                }
                finally
                {
                    try { if (pin != null && _net != null) _net.StopCoroutine(pin); }
                    catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
                }
                yield break;
            }

            // Fallback: direct chapter scene load (same flags as ManualSaveGUI continue).
            NightmareCampaign.LoadProfile(profileId);
            Core.coreStarted = false;
            Core.mainMenu = false;
            Core.loadingGame = true;
            Core.loadedGame = true;
            Core.doLoadChapterSave = false;
            Time.timeScale = 1f;

            YokWare.VanillaMenu.Vm.CloseAll(restoreMenu: false);
            if (Singleton<MainMenu>.Instance != null)
                Singleton<MainMenu>.Instance.close();

            ModLog.Event(LogCat.Save,
                "Join pipeline phase 2: LoadScene chapter" + chapterId
                + " slot " + profileId + " (offline fallback)");

            ProgressText = "Loading host world (offline)…";
            yield return null;
            yield return null;
            SceneManager.LoadScene("chapter" + chapterId);
        }

        /// <summary>
        /// Find or create the GameProfile with the receive slot id (does not touch disk yet).
        /// </summary>
        private static GameProfile EnsureProfileSlot(int profileId, int day, int chapter, int difficulty)
        {
            if (Core.profiles != null)
            {
                for (int i = 0; i < Core.profiles.Count; i++)
                {
                    GameProfile p = Core.profiles[i];
                    if (p != null && p.id == profileId)
                    {
                        p.Active = true;
                        p.day = day;
                        p.chapter = chapter;
                        // The host's difficulty, not the slot's: hard lives and nightmare permadeath
                        // are judged on each player's own machine.
                        p.difficulty = (GameProfile.Difficulty)difficulty;
                        return p;
                    }
                }
            }

            var created = new GameProfile(profileId, _Active: true, day);
            created.chapter = chapter;
            created.difficulty = (GameProfile.Difficulty)difficulty;
            created.fullRelease = true;
            created.majorVersion = Core.majorVersion;
            created.minorVersion = Core.minorVersion;
            created.RCVersion = Core.RCVersion;
            if (Core.profiles == null)
                Core.profiles = new List<GameProfile>();
            Core.profiles.Add(created);
            return created;
        }

        private static string ShortId(string id)
        {
            if (string.IsNullOrEmpty(id)) return "?";
            return id.Length > 8 ? id.Substring(0, 8) : id;
        }

        /// <summary>
        /// Hold Core.currentProfile on the committed join slot while vanilla loads: every
        /// frame, if something moved it, move it back plus refresh save paths. Runs only
        /// through the offline load (title or loading), max ~90 s.
        /// </summary>
        private IEnumerator HoldJoinSlotDuringLoad(int profileId)
        {
            if (DWMPHorde.Config.ModConfig.VerboseLogging?.Value == true)
                ModLog.Event(LogCat.Save,
                    "Join slot hold armed for prof" + profileId + " (pending=" + Sync.ChapterSessionResume.IsPending + ")");
            float elapsed = 0f;
            int corrections = 0;
            while (elapsed < 120f && Sync.ChapterSessionResume.IsPending)
            {
                try
                {
                    if ((Core.currentProfile == null || Core.currentProfile.id != profileId)
                        && Core.profiles != null)
                    {
                        GameProfile want = null;
                        for (int i = 0; i < Core.profiles.Count; i++)
                        {
                            if (Core.profiles[i] != null && Core.profiles[i].id == profileId)
                            {
                                want = Core.profiles[i];
                                break;
                            }
                        }
                        if (want != null)
                        {
                            int was = Core.currentProfile != null ? Core.currentProfile.id : 0;
                            Core.currentProfile = want;
                            try
                            {
                                var sm = Singleton<SaveManager>.Instance;
                                if (sm != null)
                                    sm.updateFilePaths();
                            }
                            catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
                            corrections++;
                            ModLog.Event(LogCat.Save,
                                "Join slot hold: current profile moved to prof" + was
                                + " during load — pinned back to prof" + profileId
                                + " (t=" + elapsed.ToString("F1") + "s"
                                + " title=" + GameScreen.AtTitle
                                + " loading=" + Core.loadingGame
                                + " pending=" + Sync.ChapterSessionResume.IsPending + ")");
                        }
                    }
                }
                catch (Exception ex) { ModLog.Swallowed(ex); /* ignore */ }
                yield return null;
                try { elapsed += Time.unscaledDeltaTime; }
                catch (Exception ex) { ModLog.Swallowed(ex); elapsed += 0.016f; }
            }
            if (DWMPHorde.Config.ModConfig.VerboseLogging?.Value == true)
                ModLog.Event(LogCat.Save,
                    "Join slot hold released after " + corrections + " correction(s)"
                    + " (t=" + elapsed.ToString("F1") + "s pending=" + Sync.ChapterSessionResume.IsPending
                    + " profile=" + (Core.currentProfile != null ? "prof" + Core.currentProfile.id : "null") + ")");
        }

        /// <summary>
        /// Merge <paramref name="slot"/> into the real on-disk profile list, then save.
        /// Never call bare saveGameProfiles() with a partial Core.profiles; that wipes PLAY slots.
        /// Returns false when profs.dat could not be written.
        /// </summary>
        private static bool MergeProfileIntoDiskIndexAndSave(GameProfile slot)
        {
            if (slot == null) return false;

            List<GameProfile> profiles = LoadProfilesFromDisk();
            if (profiles == null)
                profiles = Core.profiles != null
                    ? new List<GameProfile>(Core.profiles)
                    : new List<GameProfile>();

            // Drop stale entry for this id, then add the updated slot.
            for (int i = profiles.Count - 1; i >= 0; i--)
            {
                if (profiles[i] != null && profiles[i].id == slot.id)
                    profiles.RemoveAt(i);
            }
            profiles.Add(slot);

            // Safety net: keep all 5 PLAY slots in the index.
            // Prior bug wrote profs.dat with only the receive slot (5) → UI showed only slot 5.
            for (int id = MinProfileId; id <= MaxProfileId; id++)
            {
                if (id == slot.id) continue;
                bool listed = false;
                for (int i = 0; i < profiles.Count; i++)
                {
                    if (profiles[i] != null && profiles[i].id == id)
                    {
                        listed = true;
                        break;
                    }
                }
                if (listed) continue;

                string sav = Path.Combine(GetProfileDir(id), "sav.dat");
                if (File.Exists(sav))
                {
                    var orphan = new GameProfile(id, _Active: true, 1);
                    orphan.chapter = 1;
                    orphan.fullRelease = true;
                    orphan.majorVersion = Core.majorVersion;
                    orphan.minorVersion = Core.minorVersion;
                    orphan.RCVersion = Core.RCVersion;
                    orphan.timeSaved = File.GetLastWriteTime(sav).ToString();
                    profiles.Add(orphan);
                    ModLog.Warn(LogCat.Save,
                        "Re-registered orphan profile slot " + id + " from disk sav.dat (was missing from profs.dat)");
                }
                else
                {
                    // Empty placeholder so PLAY grid still has 5 slots (NEW GAME on empty).
                    var empty = new GameProfile(id, _Active: false, 0);
                    empty.fullRelease = true;
                    empty.majorVersion = Core.majorVersion;
                    empty.minorVersion = Core.minorVersion;
                    empty.RCVersion = Core.RCVersion;
                    profiles.Add(empty);
                    ModLog.Event(LogCat.Save,
                        "Restored empty profile slot " + id + " in index (was missing after receive-slot merge)");
                }
            }

            profiles.Sort((a, b) =>
            {
                int aid = a != null ? a.id : 0;
                int bid = b != null ? b.id : 0;
                return aid.CompareTo(bid);
            });

            Core.profiles = profiles;
            Core.currentProfile = slot;

            var sm = Singleton<SaveManager>.Instance;
            if (sm == null)
            {
                ModLog.Warn(LogCat.Save, "SaveManager missing — could not persist merged profile index");
                return false;
            }

            try { sm.updateFilePaths(); }
            catch (Exception ex) { ModLog.Warn(LogCat.Save, "updateFilePaths: " + ex.Message); }

            try
            {
                sm.saveGameProfiles();
                InvalidateDiskProfilesCache();
                ModLog.Event(LogCat.Save,
                    "Saved profile index with " + profiles.Count + " slots (merged receive slot "
                    + slot.id + ")");
                return true;
            }
            catch (Exception ex)
            {
                ModLog.Error(LogCat.Save, "saveGameProfiles after merge failed", ex);
                return false;
            }
        }
    }

    /// <summary>
    /// Last-moment pin: vanilla save load and new-game capture run after the ENTER WORLD
    /// slot check and can move Core.currentProfile off the committed join slot (vanilla
    /// initNewGame captures/restores, SaveManager.Load falls back to slot 4 when null).
    /// When a join offline load is pending, force the committed slot before vanilla reads
    /// any file, so the host copy loads instead of another slot's world (silent WRONG SAVE).
    /// </summary>
    [HarmonyLib.HarmonyPatch(typeof(SaveManager), nameof(SaveManager.Load))]
    public static class JoinSlotSaveLoadPinPatch
    {
        private static void Prefix()
        {
            try
            {
                if (!Sync.ChapterSessionResume.IsPending || Sync.ChapterSessionResume.WasHost)
                    return;
                int want = Sync.ChapterSessionResume.JoinSlotId;
                if (want < 1 || want > 5)
                    return;
                if (Core.currentProfile != null && Core.currentProfile.id == want)
                    return;
                GameProfile pinned = null;
                if (Core.profiles != null)
                {
                    for (int i = 0; i < Core.profiles.Count; i++)
                    {
                        if (Core.profiles[i] != null && Core.profiles[i].id == want)
                        {
                            pinned = Core.profiles[i];
                            break;
                        }
                    }
                }
                if (pinned == null)
                    return;
                int was = Core.currentProfile != null ? Core.currentProfile.id : 0;
                Core.currentProfile = pinned;
                try
                {
                    var sm = Singleton<SaveManager>.Instance;
                    if (sm != null)
                        sm.updateFilePaths();
                }
                catch (Exception ex) { Logging.ModLog.Swallowed(ex); /* ignore */ }
                Logging.ModLog.Event(Logging.LogCat.Save,
                    "Join slot pin at SaveManager.Load: prof" + was + " → prof" + want);
            }
            catch (Exception ex) { Logging.ModLog.Swallowed(ex); /* ignore */ }
        }
    }

    /// <summary>
    /// Vanilla initNewGame captures Core.currentProfile at its start and restores it at the
    /// end; when a join load is pending, make sure the captured value is the committed slot.
    /// It also stamps skippedPrologue from the local skip toggle, which would clobber the
    /// host copy's flag with this box's menu setting — pin the toggle to the host value first.
    /// </summary>
    [HarmonyLib.HarmonyPatch(typeof(UI), nameof(UI.initNewGame))]
    public static class JoinSlotInitNewGamePinPatch
    {
        private static void Prefix()
        {
            try
            {
                if (!Sync.ChapterSessionResume.IsPending || Sync.ChapterSessionResume.WasHost)
                {
                    try
                    {
                        if (DWMPHorde.Config.ModConfig.VerboseLogging?.Value == true)
                        {
                            var ctrlAny = Singleton<Controller>.Instance;
                            Logging.ModLog.Event(Logging.LogCat.Save,
                                "New game start: prof" + (Core.currentProfile != null ? Core.currentProfile.id.ToString() : "?")
                                + " toggleSkip=" + (ctrlAny != null ? ctrlAny.skipTutorial.ToString() : "?")
                                + " profileSkipped=" + (Core.currentProfile != null ? Core.currentProfile.skippedPrologue.ToString() : "?"));
                        }
                    }
                    catch (Exception ex) { Logging.ModLog.Swallowed(ex); /* ignore */ }
                    // Own new game or load (no join in flight): hold the picked slot through
                    // the scene load, or vanilla re-pins it mid-load and the world generates
                    // into another slot's save.
                    NewGameSlotHold.Arm();
                    return;
                }
                int want = Sync.ChapterSessionResume.JoinSlotId;
                if (want < 1 || want > 5)
                    return;
                GameProfile pinned = null;
                if (Core.profiles != null)
                {
                    for (int i = 0; i < Core.profiles.Count; i++)
                    {
                        if (Core.profiles[i] != null && Core.profiles[i].id == want)
                        {
                            pinned = Core.profiles[i];
                            break;
                        }
                    }
                }
                if (pinned == null)
                    return;
                if (Core.currentProfile == null || Core.currentProfile.id != want)
                {
                    int was = Core.currentProfile != null ? Core.currentProfile.id : 0;
                    Core.currentProfile = pinned;
                    Logging.ModLog.Event(Logging.LogCat.Save,
                        "Join slot pin at initNewGame: prof" + was + " → prof" + want);
                }
                try
                {
                    var ctrl = Singleton<Controller>.Instance;
                    if (ctrl != null && ctrl.skipTutorial != pinned.skippedPrologue)
                    {
                        ctrl.skipTutorial = pinned.skippedPrologue;
                        Logging.ModLog.Event(Logging.LogCat.Save,
                            "Join skip pin at initNewGame: skipTutorial=" + ctrl.skipTutorial
                            + " to keep host prof" + want + " skipped=" + pinned.skippedPrologue);
                    }
                }
                catch (Exception ex) { Logging.ModLog.Swallowed(ex); /* ignore */ }
            }
            catch (Exception ex) { Logging.ModLog.Swallowed(ex); /* ignore */ }
        }

        private static void Postfix()
        {
            try
            {
                if (!Sync.ChapterSessionResume.IsPending || Sync.ChapterSessionResume.WasHost)
                {
                    try
                    {
                        if (DWMPHorde.Config.ModConfig.VerboseLogging?.Value == true)
                            Logging.ModLog.Event(Logging.LogCat.Save,
                                "New game end: prof" + (Core.currentProfile != null ? Core.currentProfile.id.ToString() : "?")
                                + " skipped=" + (Core.currentProfile != null ? Core.currentProfile.skippedPrologue.ToString() : "?"));
                    }
                    catch (System.Exception ex) { Logging.ModLog.Swallowed(ex); /* ignore */ }
                    return;
                }
                int want = Sync.ChapterSessionResume.JoinSlotId;
                if (want < 1 || want > 5)
                    return;
                GameProfile pinned = null;
                if (Core.profiles != null)
                {
                    for (int i = 0; i < Core.profiles.Count; i++)
                    {
                        if (Core.profiles[i] != null && Core.profiles[i].id == want)
                        {
                            pinned = Core.profiles[i];
                            break;
                        }
                    }
                }
                if (pinned == null)
                    return;
                try
                {
                    var ctrl = Singleton<Controller>.Instance;
                    if (ctrl != null && ctrl.skipTutorial != pinned.skippedPrologue)
                        ctrl.skipTutorial = pinned.skippedPrologue;
                }
                catch (Exception ex) { Logging.ModLog.Swallowed(ex); /* ignore */ }
                if (Core.currentProfile == null || Core.currentProfile.id != want)
                {
                    Core.currentProfile = pinned;
                    try
                    {
                        var sm = Singleton<SaveManager>.Instance;
                        if (sm != null)
                            sm.updateFilePaths();
                    }
                    catch (Exception ex) { Logging.ModLog.Swallowed(ex); /* ignore */ }
                }
            }
            catch (Exception ex) { Logging.ModLog.Swallowed(ex); /* ignore */ }
        }
    }

    /// <summary>
    /// Host-side twin of the join slot hold: a fresh new game (or a plain load, which runs
    /// the same vanilla init) must generate into the slot it was started from. The scene load
    /// re-pins Core.currentProfile mid-flight (slot 4 fallback), so the world lands in another
    /// slot's save with that slot's old skip flag. Holds the picked slot until worldgen starts.
    /// </summary>
    internal static class NewGameSlotHold
    {
        private static int _wantSlot; // reset-in: Reset
        private static bool _finished; // reset-in: Reset
        private static Coroutine _running; // reset-in: Reset

        internal static void Reset()
        {
            _wantSlot = 0;
            _finished = true;
            if (_running != null)
            {
                var net = ModRuntime.Network;
                if (net != null)
                {
                    try { net.StopCoroutine(_running); }
                    catch (Exception ex) { Logging.ModLog.Swallowed(ex); }
                }
                _running = null;
            }
        }

        internal static void Arm()
        {
            try
            {
                if (Sync.ChapterSessionResume.IsPending && !Sync.ChapterSessionResume.WasHost)
                    return;
                int want = Core.currentProfile != null ? Core.currentProfile.id : 0;
                if (want < 1 || want > 5)
                    return;
                var net = ModRuntime.Network;
                if (net == null)
                    return;
                if (_running != null)
                {
                    try { net.StopCoroutine(_running); }
                    catch (Exception ex) { Logging.ModLog.Swallowed(ex); /* ignore */ }
                    _running = null;
                }
                _wantSlot = want;
                _finished = false;
                _running = net.StartCoroutine(HoldRoutine());
            }
            catch (Exception ex) { Logging.ModLog.Swallowed(ex); /* ignore */ }
        }

        internal static void Finish()
        {
            _finished = true;
        }

        private static System.Collections.IEnumerator HoldRoutine()
        {
            if (DWMPHorde.Config.ModConfig.VerboseLogging?.Value == true)
                Logging.ModLog.Event(Logging.LogCat.Save,
                    "New game slot hold armed for prof" + _wantSlot);
            float elapsed = 0f;
            int corrections = 0;
            while (elapsed < 180f && !_finished)
            {
                try
                {
                    if ((Core.currentProfile == null || Core.currentProfile.id != _wantSlot)
                        && Core.profiles != null)
                    {
                        GameProfile want = null;
                        for (int i = 0; i < Core.profiles.Count; i++)
                        {
                            if (Core.profiles[i] != null && Core.profiles[i].id == _wantSlot)
                            {
                                want = Core.profiles[i];
                                break;
                            }
                        }
                        if (want != null)
                        {
                            int was = Core.currentProfile != null ? Core.currentProfile.id : 0;
                            Core.currentProfile = want;
                            try
                            {
                                var sm = Singleton<SaveManager>.Instance;
                                if (sm != null)
                                    sm.updateFilePaths();
                            }
                            catch (Exception ex) { Logging.ModLog.Swallowed(ex); /* ignore */ }
                            corrections++;
                            Logging.ModLog.Event(Logging.LogCat.Save,
                                "New game slot hold: current profile moved to prof" + was
                                + " during load — pinned back to prof" + _wantSlot
                                + " (t=" + elapsed.ToString("F1") + "s)");
                        }
                    }
                }
                catch (Exception ex) { Logging.ModLog.Swallowed(ex); /* ignore */ }
                yield return null;
                try { elapsed += Time.unscaledDeltaTime; }
                catch (Exception ex) { Logging.ModLog.Swallowed(ex); elapsed += 0.016f; }
            }
            if (DWMPHorde.Config.ModConfig.VerboseLogging?.Value == true)
                Logging.ModLog.Event(Logging.LogCat.Save,
                    "New game slot hold released after " + corrections + " correction(s)"
                    + " (t=" + elapsed.ToString("F1") + "s profile=" + (Core.currentProfile != null ? "prof" + Core.currentProfile.id : "null") + ")");
            _running = null;
        }
    }

    /// <summary>
    /// Vanilla slot pick (menu -> displayProfile): log which slot the player actually opened,
    /// so a hop between toggle and worldgen names itself instead of looking like a haunted save.
    /// </summary>
    [HarmonyLib.HarmonyPatch(typeof(MainMenu), nameof(MainMenu.displayProfile))]
    public static class DisplayProfileSlotLogPatch
    {
        private static void Prefix(int id)
        {
            try
            {
                if (DWMPHorde.Config.ModConfig.VerboseLogging?.Value == true)
                    Logging.ModLog.Event(Logging.LogCat.Save,
                        "Menu pick slot " + id + " (current before prof"
                        + (Core.currentProfile != null ? Core.currentProfile.id.ToString() : "?") + ")");
            }
            catch (System.Exception ex) { Logging.ModLog.Swallowed(ex); /* ignore */ }
        }

        private static void Postfix(int id)
        {
            try
            {
                if (DWMPHorde.Config.ModConfig.VerboseLogging?.Value == true)
                    Logging.ModLog.Event(Logging.LogCat.Save,
                        "Menu current after pick slot " + id + " is prof"
                        + (Core.currentProfile != null ? Core.currentProfile.id.ToString() : "?")
                        + " skipped=" + (Core.currentProfile != null ? Core.currentProfile.skippedPrologue.ToString() : "?"));
            }
            catch (System.Exception ex) { Logging.ModLog.Swallowed(ex); /* ignore */ }
        }
    }
}
