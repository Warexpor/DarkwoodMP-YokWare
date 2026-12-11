using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using HarmonyLib;
using UnityEngine;

namespace DWMPHorde.Sync
{
    /// <summary>
    /// Unattended test driver, for automated dual-box runs. Off unless the game is started with
    /// the environment variable <c>DWMP_PILOT</c>: <c>host:N</c> hosts LAN and loads profile N,
    /// <c>join</c> joins 127.0.0.1 (the world copy goes to profile <c>DWMP_PILOT_SLOT</c>, default
    /// 1) and enters the world. In the world it runs commands appended to <c>pilot/cmd.txt</c>
    /// next to the game's data folder and writes what they did to <c>pilot/out.txt</c> and the log
    /// (<c>[Pilot]</c>). Commands go through the same game functions a player's action would.
    /// </summary>
    internal static class TestPilot
    {
        private static readonly string Mode = (Environment.GetEnvironmentVariable("DWMP_PILOT") ?? "").Trim(); // process-scoped: read once at start
        internal static bool Active => Mode.Length > 0;
        private static readonly bool Silent = Active && Environment.GetEnvironmentVariable("DWMP_PILOT_SILENT") == "1";
        private static float _nextHideAt; // process-scoped: Unity can recreate its window during a run
        internal static bool ForceNightmareDailyRoll { get; private set; }
        private static Queue<float> _darkDayRolls; // process-scoped: set only during rndark and cleared in finally
        internal static float? NextDarkDayRoll() => _darkDayRolls?.Count > 0 ? _darkDayRolls.Dequeue() : (float?)null;
        /// <summary>"solo..." runs the same menu sequence offline (no StartHost): a game of this machine's own.</summary>
        private static readonly bool Solo = Mode.StartsWith("solo", StringComparison.OrdinalIgnoreCase); // process-scoped: read once at start
        /// <summary>A solo run arms the perf probe offline (role tag Solo), the baseline for co-op frame times.</summary>
        internal static bool SoloProbe => Solo;
        private static readonly string MenuMode = Solo ? Mode.Substring(4) : Mode; // process-scoped: read once at start

        private enum Stage { Boot, Hosting, Loading, Joining, InWorld }

        private static Stage _stage = Stage.Boot;   // process-scoped: the pilot drives one process run
        private static float _stageAt;              // process-scoped: pilot run clock
        private static float _nextStepAt;           // process-scoped: pilot run clock
        private static int _menuStep;               // process-scoped: pilot host menu sequence
        private static long _cmdOffset;             // process-scoped: bytes of cmd.txt already run
        private static float _waitUntil;            // process-scoped: "wait" command
        private static string _dir;                 // process-scoped: pilot folder
        private static bool _hooked;                // process-scoped: log hook installed once
        private static readonly Dictionary<string, int> _errorCounts = new Dictionary<string, int>(); // process-scoped: pilot run error tally
        private static readonly List<GameEvents> _events = new List<GameEvents>(); // process-scoped: last "events" listing
        private static readonly List<NPC> _talkQueue = new List<NPC>(); // process-scoped: "talkall" queue
        private static NPC _talking;                // process-scoped: the NPC "talk" is walking through
        private static float _talkAt;               // process-scoped: when that talk began
        private static int _talkSteps;              // process-scoped: clicks in that talk
        private static int _talked;                 // process-scoped: talks run since the last "talkall"
        private static readonly HashSet<string> _visited = new HashSet<string>(); // process-scoped: dialogue options already picked
        private static readonly Dictionary<string, int> _decisionTurns = new Dictionary<string, int>(); // process-scoped: next branch per decision
        private static string _talkPick;            // process-scoped: "talkpick" option label part the talk takes when offered
        private static string[] _atCmd;             // process-scoped: "at" command waiting for its moment
        private static long _atMs;                  // process-scoped: when (Unix ms) it runs
        private static readonly List<KeyValuePair<string, Vector3>> _sounds = new List<KeyValuePair<string, Vector3>>(); // process-scoped: "audio" recording
        private static float _soundsUntil;          // process-scoped: "audio" recording end

        /// <summary>A sound started (PilotAudioTap), kept while "audio" records.</summary>
        internal static void NoteSound(string name, Vector3 at)
        {
            if (Time.realtimeSinceStartup < _soundsUntil && _sounds.Count < 20000)
                _sounds.Add(new KeyValuePair<string, Vector3>(name ?? "?", at));
        }

        /// <summary>Each distinct Unity error or exception: the first three with their stack, then a count.</summary>
        private static void OnUnityLog(string message, string stack, LogType type)
        {
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert)
                return;
            string key = message != null && message.Length > 160 ? message.Substring(0, 160) : message ?? "";
            _errorCounts.TryGetValue(key, out int n);
            _errorCounts[key] = ++n;
            if (n <= 3)
                Out("unity " + type + " #" + n + ": " + key + "\n    " + (stack ?? "").Replace("\n", "\n    "));
            else if (n == 100 || n == 1000 || n == 10000)
                Out("unity " + type + " x" + n + ": " + key);
        }

        private static string Dir
        {
            get
            {
                if (_dir == null)
                {
                    _dir = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "pilot");
                    Directory.CreateDirectory(_dir);
                }
                return _dir;
            }
        }

        private static readonly HashSet<string> TraceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // process-scoped: pilot debugging
        private static float _nextTraceScan; // process-scoped: pilot debugging

        private static void AttachTracers()
        {
            if (TraceNames.Count == 0 || Time.realtimeSinceStartup < _nextTraceScan)
                return;
            // Characters only, once a second: a scan of every transform held each frame ~90 ms.
            _nextTraceScan = Time.realtimeSinceStartup + 1f;
            foreach (Character t in Resources.FindObjectsOfTypeAll<Character>())
            {
                if (t == null || !t.gameObject.scene.IsValid() || !TraceNames.Contains(t.name)
                    || t.GetComponent<PilotDisableTracer>() != null)
                    continue;
                t.gameObject.AddComponent<PilotDisableTracer>();
            }
        }

        internal static void Tick(LanNetworkManager net)
        {
            if (!Active || net == null)
                return;
            try
            {
                ApplySilentMode();
                AttachTracers();
                Step(net);
            }
            catch (Exception ex)
            {
                Out("pilot error: " + ex.GetType().Name + ": " + ex.Message);
                _nextStepAt = Time.realtimeSinceStartup + 2f;
            }
        }

        internal static void ApplySilentMode()
        {
            if (!Silent)
                return;

            AudioListener.volume = 0f;
            Application.runInBackground = true;
            if (Application.platform != RuntimePlatform.WindowsPlayer || Time.realtimeSinceStartup < _nextHideAt)
                return;

            _nextHideAt = Time.realtimeSinceStartup + 0.25f;
            PilotWindows.HideProcessWindows();
        }

        private static class PilotWindows
        {
            private static readonly uint ProcessId = GetCurrentProcessId();
            private static readonly EnumWindowsCallback HideWindow = HideIfOwned;

            internal static void HideProcessWindows() => EnumWindows(HideWindow, IntPtr.Zero);

            private static bool HideIfOwned(IntPtr window, IntPtr unused)
            {
                GetWindowThreadProcessId(window, out uint owner);
                if (owner == ProcessId && IsWindowVisible(window))
                    ShowWindowAsync(window, 0);
                return true;
            }

            private delegate bool EnumWindowsCallback(IntPtr window, IntPtr data);

            [DllImport("kernel32.dll")]
            private static extern uint GetCurrentProcessId();

            [DllImport("user32.dll")]
            private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr data);

            [DllImport("user32.dll")]
            private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

            [DllImport("user32.dll")]
            private static extern bool IsWindowVisible(IntPtr window);

            [DllImport("user32.dll")]
            private static extern bool ShowWindowAsync(IntPtr window, int command);
        }

        private static Character _watch; // process-scoped: test pilot, ends on its own timer
        private static float _watchUntil; // process-scoped: test pilot
        private static string _watchLast; // process-scoped: test pilot

        // "cwatch": one line each frame the watched creature's hit / clip state changes.
        private static void WatchStep(float now)
        {
            if (_watch == null)
                return;
            if (now > _watchUntil)
            {
                Out("  cwatch end");
                _watch = null;
                return;
            }
            Character c = _watch;
            tk2dSpriteAnimator an = c.animator;
            string st = "gettingHit=" + c.gettingHit + " clipToPlay=" + c.clipToPlay
                + " playing=" + (an != null && an.CurrentClip != null ? an.CurrentClip.name : "-")
                + " recHit=" + c.recoveringFromHit + " attacking=" + c.attacking + " beh=" + c.behaviour
                + " hp=" + Mathf.RoundToInt(c.health);
            if (st == _watchLast)
                return;
            _watchLast = st;
            Out("  [" + Time.frameCount + "] " + st);
        }

        private static void Enter(Stage s)
        {
            _stage = s;
            _stageAt = Time.realtimeSinceStartup;
            Out("stage " + s);
        }

        private static void Step(LanNetworkManager net)
        {
            float now = Time.realtimeSinceStartup;
            // "at": checked every frame, so two games told the same moment act within a frame.
            if (_atCmd != null && _stage == Stage.InWorld && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= _atMs)
            {
                string[] cmd = _atCmd;
                _atCmd = null;
                Out("  at " + _atMs + ": " + string.Join(" ", cmd));
                Run(net, cmd);
            }
            WatchStep(now);
            if (now < _nextStepAt)
                return;
            _nextStepAt = now + 0.25f;

            switch (_stage)
            {
                case Stage.Boot:
                    if (!_hooked)
                    {
                        _hooked = true;
                        Application.runInBackground = true;
                        Application.SetStackTraceLogType(LogType.Error, StackTraceLogType.ScriptOnly);
                        Application.SetStackTraceLogType(LogType.Exception, StackTraceLogType.ScriptOnly);
                        Application.logMessageReceived += OnUnityLog;
                    }
                    // The title menu is up and has settled.
                    if (!Core.mainMenu || Singleton<MainMenu>.Instance == null || now < 8f)
                        return;
                    if (MenuMode.StartsWith("host", StringComparison.OrdinalIgnoreCase)
                        || MenuMode.StartsWith("newgame", StringComparison.OrdinalIgnoreCase))
                    {
                        if (Solo)
                            Out("solo: offline, not hosting");
                        else
                        {
                            net.StartHost(ModConfig.GetHostPort());
                            Out("StartHost → " + net.Role + " (" + net.StatusText + ")");
                        }
                        _menuStep = 0;
                        Enter(Stage.Hosting);
                    }
                    else if (Mode.Equals("join", StringComparison.OrdinalIgnoreCase))
                    {
                        Enter(Stage.Joining);
                    }
                    else
                    {
                        Out("unknown DWMP_PILOT '" + Mode + "'");
                        _nextStepAt = float.MaxValue;
                    }
                    return;

                case Stage.Hosting:
                    HostMenu(net, now);
                    return;

                case Stage.Joining:
                    JoinStep(net);
                    return;

                case Stage.Loading:
                    if (!Core.mainMenu && !Core.loadingGame && Core.coreStarted && Core.worldGenFinished()
                        && Player.Instance != null && now - _stageAt > 5f)
                        Enter(Stage.InWorld);
                    return;

                case Stage.InWorld:
                    _nextStepAt = now + 0.5f;
                    if (_talking != null || _talkQueue.Count > 0)
                    {
                        _nextStepAt = now + 0.35f;
                        TalkTick(now);
                        return;
                    }
                    if (now >= _waitUntil)
                        RunCommands(net);
                    return;
            }
        }

        private static void HostMenu(LanNetworkManager net, float now)
        {
            int profile = 1;
            int colon = MenuMode.IndexOf(':');
            if (colon > 0)
                int.TryParse(MenuMode.Substring(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out profile);
            MainMenu menu = Singleton<MainMenu>.Instance;
            switch (_menuStep)
            {
                case 0:
                    // DWMP_PILOT_HOSTDELAY=<sec>: stay on the title that long first (a host still at the title).
                    if (float.TryParse(Environment.GetEnvironmentVariable("DWMP_PILOT_HOSTDELAY") ?? "", NumberStyles.Float,
                            CultureInfo.InvariantCulture, out float delay) && now - _stageAt < delay)
                    {
                        _nextStepAt = now + 1f;
                        return;
                    }
                    menu.displayProfilesMenu();
                    _menuStep = 1;
                    _nextStepAt = now + 2f;
                    return;
                case 1:
                    if (MenuMode.StartsWith("newgame", StringComparison.OrdinalIgnoreCase))
                    {
                        // A new game with the prologue in an EMPTY slot (displayProfile on an inactive
                        // slot clears it, as the menu does).
                        if (Core.profiles.Count < profile || Core.profiles[profile - 1].Active)
                        {
                            Out("newgame needs an empty profile slot; " + profile + " is in use");
                            _nextStepAt = float.MaxValue;
                            return;
                        }
                        menu.displayProfile(profile);
                        // "newgameskip:N" starts with the prologue skipped (the menu's toggle).
                        Singleton<Controller>.Instance.skipTutorial = MenuMode.StartsWith("newgameskip", StringComparison.OrdinalIgnoreCase);
                        ConfigureNightmareFixture();
                        _menuStep = 3;
                        Out("new game " + (Singleton<Controller>.Instance.skipTutorial ? "skipping" : "with") + " the prologue in profile " + profile);
                        Singleton<UI>.Instance.StartCoroutine(Singleton<UI>.Instance.initNewGame());
                        Enter(Stage.Loading);
                        return;
                    }
                    if (Core.profiles.Count < profile || !Core.profiles[profile - 1].Active)
                    {
                        Out("profile " + profile + " missing or empty (" + Core.profiles.Count + " profiles)");
                        _nextStepAt = now + 5f;
                        return;
                    }
                    menu.displayProfile(profile);
                    _menuStep = 2;
                    _nextStepAt = now + 1.5f;
                    return;
                case 2:
                    Out("loading profile " + profile + " (day " + Core.currentProfile.day + ")");
                    Singleton<UI>.Instance.StartCoroutine(Singleton<UI>.Instance.initLoadGame());
                    _menuStep = 3;
                    Enter(Stage.Loading);
                    return;
            }
        }

        private static void JoinStep(LanNetworkManager net)
        {
            WorldSaveShareService share = net.WorldSaveShare;
            if (!Core.mainMenu)
            {
                // Entering the world: the load has started.
                Enter(Stage.Loading);
                return;
            }
            _nextStepAt = Time.realtimeSinceStartup + 2f;
            if (share != null && share.IsAwaitingSlotPick)
            {
                int slot = 1;
                int.TryParse(Environment.GetEnvironmentVariable("DWMP_PILOT_SLOT") ?? "1", NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out slot);
                bool ok = share.TryCommitPermanentSlot(slot, true, out string err);
                Out("slot " + slot + " commit: " + (ok ? "ok" : err));
                return;
            }
            MainMenuMultiplayerInject.PilotJoinLan();
            Out("join step: role=" + net.Role + " " + net.StatusText);
        }

        // Fixture only. These are the same profile fields the overhaul's menu sets.
        private static void ConfigureNightmareFixture()
        {
            string mode = Environment.GetEnvironmentVariable("DWMP_PILOT_RN_MODE");
            if (!InstalledGame.IsNightmare || string.IsNullOrEmpty(mode))
                return;
            GameProfile profile = Core.currentProfile;
            profile.difficulty = (GameProfile.Difficulty)(mode == "hardcore" ? 10 : 20);
            if (mode == "combined" || mode == "trueironman")
            {
                PlayerPrefs.SetInt("Ironman", 1);
                PlayerPrefs.SetInt("DenseWoods", 1);
                PlayerPrefs.SetInt("TrueIronman", 1);
                PlayerPrefs.SetInt("BeatBoth", 1);
                PlayerPrefs.SetInt("BeatMutator", 1);
                profile.backerOnlyContent = true;
                profile.int3 = 1;
                profile.bool1 = true;
                profile.bool2 = mode == "trueironman";
                profile.bool3 = true;
            }
            if (int.TryParse(Environment.GetEnvironmentVariable("DWMP_PILOT_RN_MUTATOR"), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int mutator))
                profile.int4 = mutator;
            Out("  RN fixture " + mode);
        }

        // ------------------------------------------------------------ commands

        private static void RunCommands(LanNetworkManager net)
        {
            string path = Path.Combine(Dir, "cmd.txt");
            if (!File.Exists(path))
                return;
            byte[] buf;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (fs.Length < _cmdOffset)
                    _cmdOffset = 0; // file was replaced
                if (fs.Length == _cmdOffset)
                    return;
                fs.Seek(_cmdOffset, SeekOrigin.Begin);
                buf = new byte[fs.Length - _cmdOffset];
                int read = fs.Read(buf, 0, buf.Length);
                if (read < buf.Length)
                    Array.Resize(ref buf, read);
            }
            // Whole lines only (a partial last line waits for its newline); a "wait" stops the
            // batch and the lines after it run once it is over.
            long baseOffset = _cmdOffset;
            int start = 0;
            for (int i = 0; i < buf.Length; i++)
            {
                if (buf[i] != (byte)'\n')
                    continue;
                string line = Encoding.UTF8.GetString(buf, start, i - start).Trim();
                start = i + 1;
                _cmdOffset = baseOffset + start;
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
                    continue;
                Out("> " + line);
                try
                {
                    Run(net, line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
                }
                catch (Exception ex)
                {
                    Out("  failed: " + ex.GetType().Name + ": " + ex.Message);
                }
                if (Time.realtimeSinceStartup < _waitUntil)
                    return;
            }
        }

        /// <summary>Clickable entries of the pause/title menu and its screens that are on screen now.</summary>
        private static List<Button> MenuButtons()
        {
            var list = new List<Button>();
            MainMenu menu = Singleton<MainMenu>.Instance;
            if (menu == null || !menu.gameObject.activeInHierarchy)
                return list;
            foreach (Button b in menu.GetComponentsInChildren<Button>(false))
            {
                if (b != null && b.gameObject.activeInHierarchy && b.GetComponent<Collider>() != null && b.GetComponent<Collider>().enabled)
                    list.Add(b);
            }
            return list;
        }

        private static string MenuLabel(Button b)
        {
            if (b.textMesh != null && !string.IsNullOrEmpty(b.textMesh.text))
                return b.textMesh.text;
            return b.gameObject.name.Replace("YokWare_", "").Replace("Btn", "");
        }

        private static float F(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

        private static void Run(LanNetworkManager net, string[] a)
        {
            Player p = Player.Instance;
            switch (a[0].ToLowerInvariant())
            {
                case "status":
                    Status(net);
                    return;
                case "profile":
                {
                    GameProfile profile = Core.currentProfile;
                    var fields = new StringBuilder($"  difficulty={(int)profile.difficulty} lives={p.lifes} "
                        + $"backer={profile.backerOnlyContent} bools={profile.bool1}/{profile.bool2}/{profile.bool3}/{profile.bool4} "
                        + $"ints={profile.int1}/{profile.int2}/{profile.int3}/{profile.int4}");
                    foreach (string key in new[] { "Ironman", "DenseWoods", "TrueIronman", "BeatBoth", "bench0", "bench1", "bench2", "bench3" })
                        fields.Append(' ').Append(key).Append('=').Append(PlayerPrefs.GetInt(key, -1));
                    Out(fields.ToString());
                    return;
                }
                case "rnpref":
                {
                    if (!InstalledGame.IsNightmare) return;
                    string key = a[1];
                    if (a.Length > 2 && a[2] == "clear")
                        PlayerPrefs.DeleteKey(key);
                    else if (a.Length > 2)
                        PlayerPrefs.SetInt(key, int.Parse(a[2], CultureInfo.InvariantCulture));
                    Out($"  {key}={PlayerPrefs.GetInt(key, -1)} personal={NightmareCampaign.HasPersonalPreference(key)}");
                    return;
                }
                case "rnlives":
                    if (!InstalledGame.IsNightmare) return;
                    int lives = int.Parse(a[1], CultureInfo.InvariantCulture);
                    if (SharedLives.Active && net.Role == NetworkRole.Host)
                    {
                        SharedLives.SetPool(lives);
                        Out("  shared lives=" + SharedLives.Pool);
                        return;
                    }
                    p.lifes = lives;
                    Singleton<UI>.Instance.refreshLives();
                    Out("  lives=" + p.lifes);
                    return;
                case "rndark":
                {
                    if (!InstalledGame.IsNightmare) return;
                    Controller controller = Singleton<Controller>.Instance;
                    if (a.Length > 1 && net.Role == NetworkRole.Host)
                    {
                        int minute = int.Parse(a[1], CultureInfo.InvariantCulture);
                        controller.day = 6;
                        controller.isAfterNight = false;
                        controller.skipTutorial = a.Length > 3;
                        _darkDayRolls = new Queue<float>();
                        for (int i = 2; i < a.Length; i++)
                            _darkDayRolls.Enqueue(F(a[i]));
                        try { controller.CurrentTime = minute; }
                        finally { _darkDayRolls = null; }
                        net.SendTimeSyncTo(-1);
                    }
                    Color color = Shader.GetGlobalColor("_AmbientColor");
                    Out($"  Dark Day day={controller.day} time={controller.CurrentTime} "
                        + $"outside={!Patches.PadWeather.LocalInPad()} ambient={color} shadows={Singleton<CharacterSpawner>.Instance.spawnedShadowsAmount}");
                    return;
                }
                case "rnarmor":
                {
                    // "rnarmor <entity id|self> [equip|light|hit <raw damage>]".
                    if (!InstalledGame.IsNightmare) return;
                    string target = a[1];
                    CharBase wearer = target == "self" ? p : CharacterTracker.FindByStableId(
                        short.Parse(target, CultureInfo.InvariantCulture));
                    if (wearer == null) { Out($"  armor target={target} missing"); return; }
                    if (a.Length > 2 && a[2] == "equip" && wearer.shadowArmor == null
                        && (wearer == p || net.Role == NetworkRole.Host))
                    {
                        ShadowArmor created = wearer.gameObject.AddComponent<ShadowArmor>();
                        if (wearer == p)
                            wearer.shadowArmor = created;
                        Out($"  equipped armor target={target}");
                        return;
                    }
                    ShadowArmor armor = wearer.shadowArmor;
                    if (armor == null) { Out($"  armor target={target} missing"); return; }
                    if (a.Length > 2 && a[2] == "light")
                    {
                        var graph = AstarPath.active;
                        if (graph == null) { Out("  no world light graph"); return; }
                        var node = graph.GetNearest(armor.transform.position,
                            Singleton<Controller>.Instance.pathNoneConstraint).node;
                        if (node == null) { Out($"  armor target={target} has no light node"); return; }
                        bool oldLight = node.inLight;
                        node.inLight = true;
                        try { AccessTools.Method(typeof(ShadowArmor), "checkIfInLight").Invoke(armor, null); }
                        finally { node.inLight = oldLight; }
                    }
                    else if (a.Length > 2 && a[2] == "hit")
                        armor.damageMe(F(a[3]), true);
                    Out($"  armor target={target} hp={armor.health:F1}/{armor.maxHealth:F1} "
                        + $"target={ShadowArmorSyncHelpers.ReadDestHealth(armor):F1} at {Pos(armor.transform.position)}");
                    return;
                }
                case "rnnight":
                {
                    if (!InstalledGame.IsNightmare || net.Role != NetworkRole.Host) return;
                    var spawner = Singleton<CharacterSpawner>.Instance;
                    var method = AccessTools.Method(typeof(CharacterSpawner), "spawnNightChar");
                    int rolls = a.Length > 1 ? Mathf.Clamp(int.Parse(a[1], CultureInfo.InvariantCulture), 1, 64) : 1;
                    for (int i = 0; i < rolls; i++)
                        method.Invoke(spawner, null);
                    Out($"  {rolls} night rolls, nocturnal bodies={spawner.nocturnalCharacters.Count}");
                    return;
                }
                case "nightcount":
                {
                    // Host: who counts as home for the night monster multiplier, and why not.
                    if (net.Role != NetworkRole.Host) { Out("  host only"); return; }
                    var homes = new Dictionary<Location, List<GameObject>>();
                    Patches.NightBaseBodies.FillByHideout(net, homes);
                    foreach (var kv in homes)
                        Out($"  home {(kv.Key != null ? kv.Key.name : "-")} base={kv.Key != null && kv.Key.playerBase} bodies={kv.Value.Count}");
                    Player hp = Player.Instance;
                    Out($"  host alive={hp != null && hp.alive} nightdead={DeathStateTracker.LocalNightDeath} home={Patches.NightBaseBodies.HostHome()} firstPlay={hp != null && hp.firstPlay}");
                    foreach (Players.RemotePlayerProxy proxy in net.GetAllProxies())
                    {
                        if (proxy == null) continue;
                        int pid = proxy.PlayerId;
                        CharBase pcb = proxy.CachedCharBase;
                        bool ready = net.IsPeerReadyForGameplay(pid);
                        bool nightdead = DeathStateTracker.IsRemoteNightDead(pid);
                        bool hasSt = net.RemotePlayers.TryGetValue(pid, out Networking.RemotePlayerState rst);
                        Location ploc = Location.getAtPos(proxy.transform.position);
                        if (ploc != null && ploc.bigLocation != null) ploc = ploc.bigLocation;
                        Out($"  p{pid} ready={ready} alive={(pcb == null || pcb.alive)} nightdead={nightdead} openworld={(hasSt && rst.InOpenWorld)} loc={(ploc != null ? ploc.name : "-")} base={ploc != null && ploc.playerBase}");
                    }
                    return;
                }
                case "ovenstate":
                {
                    // Nearby ovens: lit or not, and whose home.
                    var ovens = new List<ExperienceMachine>(Sync.WorldQueryHelper.GetCachedSceneComponents<ExperienceMachine>());
                    ovens.Sort((x, y) => Flat(p.transform.position, x.transform.position).CompareTo(Flat(p.transform.position, y.transform.position)));
                    int shown = 0;
                    foreach (ExperienceMachine em in ovens)
                    {
                        if (em == null || shown >= 10) continue;
                        bool ownHome = p.experienceMachine == em;
                        Out($"  {em.name}@{Pos(em.transform.position)} on={em.isOn} home={ownHome}");
                        shown++;
                    }
                    Out($"  {ovens.Count} oven(s) cached");
                    return;
                }
                case "supernature":
                {
                    // Dump Supernature scenery poses, Y, scale, sprite tint, and parent for host/client diffing.
                    string[] prefixes =
                    {
                        "roots_mutated_", "roots_forest_", "expObj_mushrooms_area_01",
                        "hole_medium_forest_01", "hole_inv_dynamic", "mushroomHuge_"
                    };
                    var matches = new List<Transform>();
                    foreach (Transform t in UnityEngine.Object.FindObjectsOfType<Transform>(includeInactive: true))
                    {
                        if (t == null) continue;
                        string n = t.gameObject.name;
                        for (int i = 0; i < prefixes.Length; i++)
                        {
                            if (n.StartsWith(prefixes[i], System.StringComparison.Ordinal))
                            {
                                matches.Add(t);
                                break;
                            }
                        }
                    }
                    matches.Sort((x, y) => Flat(p.transform.position, x.position).CompareTo(Flat(p.transform.position, y.position)));
                    int shown = 0;
                    foreach (Transform t in matches)
                    {
                        if (shown >= 30) break;
                        tk2dSprite sp = t.GetComponentInChildren<tk2dSprite>(includeInactive: true);
                        string tint = sp != null
                            ? $"({sp.color.r:F2},{sp.color.g:F2},{sp.color.b:F2},{sp.color.a:F2})"
                            : "-";
                        string par = t.parent != null ? t.parent.name : "null";
                        Out($"  {t.name} pos=({t.position.x:F1},{t.position.y:F2},{t.position.z:F1}) scale=({t.localScale.x:F2},{t.localScale.y:F2},{t.localScale.z:F2}) tint={tint} parent={par}");
                        shown++;
                    }
                    Out($"  {matches.Count} supernature object(s) found");
                    return;
                }
                case "nightroster":
                {
                    // Host: the live night roster, original and per-hideout copy, plus quota state.
                    var nss = Singleton<NightScenarios>.Instance;
                    var scen = nss != null ? nss.currentScenario : null;
                    Out($"  scenario={(scen != null ? scen.name : "-")}");
                    if (scen != null)
                        foreach (NightScenario.CharacterToSpawn slot in scen.characters)
                            Out($"  orig {slot.characterName} amount={slot.amount} spawned={slot.spawned}");
                    try
                    {
                        var rosters = HarmonyLib.AccessTools.Field(typeof(Patches.NightmareNightPopulation), "Rosters").GetValue(null) as System.Collections.IDictionary;
                        if (rosters != null)
                            foreach (System.Collections.DictionaryEntry kv in rosters)
                            {
                                var list = kv.Value as System.Collections.IList;
                                Out($"  copy {kv.Key} kinds={(list != null ? list.Count : -1)}");
                                if (list != null)
                                    foreach (object o in list)
                                    {
                                        var s = o as NightScenario.CharacterToSpawn;
                                        if (s != null) Out($"    {s.characterName} amount={s.amount} spawned={s.spawned}");
                                    }
                            }
                        var spawned = HarmonyLib.AccessTools.Field(typeof(Patches.NightHideoutQuota), "_spawned").GetValue(null) as System.Collections.IDictionary;
                        if (spawned != null)
                            foreach (System.Collections.DictionaryEntry kv in spawned)
                            {
                                var inner = kv.Value as System.Collections.IDictionary;
                                var sb = new System.Text.StringBuilder($"  quota {kv.Key} ");
                                if (inner != null)
                                    foreach (System.Collections.DictionaryEntry e in inner)
                                        sb.Append($"[{e.Key}]={e.Value} ");
                                Out(sb.ToString());
                            }
                        var credit = HarmonyLib.AccessTools.Field(typeof(Patches.NightHideoutQuota), "_credit").GetValue(null) as System.Collections.IDictionary;
                        if (credit != null)
                            foreach (System.Collections.DictionaryEntry kv in credit)
                                Out($"  credit {kv.Key} ={kv.Value}");
                    }
                    catch (System.Exception ex) { Out("  roster reflect failed: " + ex.Message); }
                    return;
                }
                case "rnroll":
                {
                    if (!InstalledGame.IsNightmare) return;
                    // Exercise the native spawn and placement rules without waiting for the
                    // low-probability world encounter roll.
                    const string key = Patches.NightmareDailySpawnPatch.NativeSpawnTicket;
                    if (a.Length > 1)
                        Patches.NightmareDailySpawnPatch.WriteSpawnTicket(key, int.Parse(a[1], CultureInfo.InvariantCulture));
                    ForceNightmareDailyRoll = true;
                    try
                    {
                        int attempts = net.Role == NetworkRole.Host ? 64 : 1;
                        for (int attempt = 0; attempt < attempts && Patches.NightmareDailySpawnPatch.PendingTicket(key) == 1; attempt++)
                            p.whereAmI.checkWhereAmI();
                    }
                    finally { ForceNightmareDailyRoll = false; }
                    Out("  remaining daily spawn ticket=" + Patches.NightmareDailySpawnPatch.PendingTicket(key));
                    return;
                }
                case "items":
                {
                    foreach (var row in Singleton<ItemsDatabase>.Instance.itemsDict)
                        if (row.Key.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) >= 0
                            || row.Value.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) >= 0)
                            Out("  " + row.Key + " " + row.Value);
                    return;
                }
                case "aimitem":
                {
                    if (InvItemClass.isNull(p.currentItem) || p.currentItem.type != a[1])
                    { Out("  hold " + a[1] + " before aiming"); return; }
                    p.aim();
                    Out("  aiming=" + p.aiming + " held=" + p.heldItem?.name);
                    return;
                }
                case "equip":
                {
                    InvSlot slot = FindSlot(p, a[1]);
                    if (slot == null) { Out("  no " + a[1] + " carried"); return; }
                    p.switchToItem(slot.invItem);
                    return;
                }
                case "consume":
                {
                    InvSlot slot = FindSlot(p, a[1]);
                    if (slot == null) { Out("  no " + a[1] + " carried"); return; }
                    int before = p.lifes;
                    slot.invItem.use();
                    Out($"  consumed {a[1]}, lives {before} to {p.lifes}");
                    return;
                }
                case "shoot":
                {
                    // Fire the held weapon through the native attack, including its
                    // projectile, ammunition use and selected fire mode.
                    InvItemClass weapon = p.currentItem;
                    if (InvItemClass.isNull(weapon) || !weapon.baseClass.isFirearm)
                    { Out("  no firearm in hand"); return; }
                    int count = CharacterTracker.CopyAll(out Character[] creatures);
                    var targets = new List<Character>(count);
                    for (int i = 0; i < count; i++)
                    {
                        Character creature = creatures[i];
                        if (creature != null && creature.alive && creature.gameObject.activeInHierarchy
                            && creature.GetComponent<RemotePlayerProxy>() == null
                            && creature.name.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) >= 0)
                            targets.Add(creature);
                    }
                    Character target = Nearest(targets, 1500f);
                    if (target == null) { Out("  no " + a[1] + " within 1500"); return; }
                    Vector3 direction = target.transform.position - p.transform.position;
                    p.transform.rotation = Quaternion.Euler(90f, Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg, 0f);
                    p.aim();
                    int ammo = weapon.ammo;
                    AccessTools.Method(typeof(Player), "attack").Invoke(p, new object[] { 1f });
                    Out($"  fired {weapon.type} at {target.name}, ammo {ammo} to {weapon.ammo}, mode {weapon.baseClass.fireMode}");
                    return;
                }
                case "secondary":
                    p.initiateSpecialAttack();
                    return;
                case "padstage":
                {
                    OutsideLocations outs = Singleton<OutsideLocations>.Instance;
                    Dreams dreams = Dreams.Instance;
                    bool hasPad = outs != null && outs.spawnedLocations.TryGetValue("dream_tutorial_00", out Location pad) && pad != null;
                    Out("  scenes=" + UnityEngine.SceneManagement.SceneManager.sceneCount
                        + " spawnInFlight=" + OutsidePadSlots.IsSpawning(outs, "dream_tutorial_00") + " hasPad=" + hasPad
                        + " loading=" + outs?.loading + " dreamPrepared=" + dreams?.dreamPrepared + " dreaming=" + dreams?.dreaming);
                    return;
                }
                case "throwheld":
                    if (p.heldItem == null) { Out("  nothing held to throw"); return; }
                    Out("  throwing " + p.heldItem.name);
                    AccessTools.Method(typeof(Player), "throwItem").Invoke(p, null);
                    return;
                case "upgradeitem":
                {
                    InvItemClass item = FindSlot(p, a[1])?.invItem;
                    if (InvItemClass.isNull(item)) { Out("  no " + a[1] + " carried"); return; }
                    var upgrades = item.baseClass.upgrades;
                    foreach (ItemUpgrade upgrade in upgrades)
                    {
                        if (upgrade == null) continue;
                        Out("  upgrade " + upgrade.name);
                        if (a.Length > 2 && string.Equals(upgrade.name, a[2], StringComparison.OrdinalIgnoreCase))
                            item.addUpgrade(upgrade);
                    }
                    if (a.Length > 3)
                        item.timeDeactivated = F(a[3]);
                    Out("  mounted charge=" + InvItemTransferApply.MountedLightCharge(item));
                    return;
                }
                case "wait":
                    _waitUntil = Time.realtimeSinceStartup + F(a[1]);
                    return;
                case "at":
                    // "at <unix ms> <command...>": run the command at that moment (races between games).
                    _atMs = long.Parse(a[1], CultureInfo.InvariantCulture);
                    _atCmd = new string[a.Length - 2];
                    Array.Copy(a, 2, _atCmd, 0, a.Length - 2);
                    Out("  queued for " + _atMs);
                    return;
                case "tp":
                    p.teleportTo(new Vector3(F(a[1]), p.transform.position.y, F(a[2])), p.transform.rotation);
                    Out("  at " + Pos(p.transform.position));
                    return;
                case "tpp":
                {
                    RemotePlayerProxy proxy = net.GetProxy(int.Parse(a[1], CultureInfo.InvariantCulture));
                    if (proxy == null) { Out("  no player " + a[1]); return; }
                    Vector3 to = proxy.transform.position + new Vector3(1.5f, 0f, 0f);
                    p.teleportTo(to, p.transform.rotation);
                    Out("  at " + Pos(p.transform.position));
                    return;
                }
                case "god":
                    p.invulnerable = a.Length < 2 || a[1] != "0";
                    Out("  invulnerable=" + p.invulnerable);
                    return;
                case "die":
                    // A killing hit, as a creature's would be (die() alone skips the damage path).
                    p.invulnerable = false;
                    p.getHit(p.maxHealth * 2f);
                    Out("  hp=" + Mathf.RoundToInt(p.health) + " alive=" + p.alive);
                    return;
                case "hitp":
                {
                    // "hitp <player id> <damage>": this player's melee hit on that player's stand-in
                    // (what MeleeSensor does on a swing that lands: friendly fire).
                    RemotePlayerProxy proxy = net.GetProxy(int.Parse(a[1], CultureInfo.InvariantCulture));
                    CharBase cb = proxy != null ? proxy.CachedCharBase : null;
                    if (cb == null) { Out("  no player " + a[1]); return; }
                    cb.getHit(F(a[2]), p.transform, false, true, true);
                    Out("  hit p" + a[1] + " for " + a[2] + " from " + Pos(p.transform.position));
                    return;
                }
                case "hurt":
                    p.getHit(F(a[1]));
                    Out("  hp=" + Mathf.RoundToInt(p.health));
                    return;
                case "time":
                    if (net.Role != NetworkRole.Host && !Solo) { Out("  host or solo only"); return; }
                    // A jump inside the day only: the per-minute edges in between (dawn, nightfall)
                    // are skipped, as they would be for any clock set by hand.
                    Singleton<Controller>.Instance.CurrentTime = int.Parse(a[1], CultureInfo.InvariantCulture);
                    Singleton<Controller>.Instance.refreshTimeNoLogic();
                    if (net.Role == NetworkRole.Host)
                        net.SendTimeSyncTo(-1);
                    Out("  time=" + Singleton<Controller>.Instance.CurrentTime);
                    return;
                case "rain":
                {
                    // rain [on|off]: the host starts or stops rain the way a vanilla event does
                    // (ignoreDay); every machine prints its own state.
                    Rain r = Singleton<Rain>.Instance;
                    if (r == null) { Out("  no Rain"); return; }
                    if (a.Length > 1)
                    {
                        if (net.Role != NetworkRole.Host) { Out("  host only"); return; }
                        if (a[1] == "on") r.startRain(true, true);
                        else r.Raining = false;
                    }
                    Out("  raining=" + (r.Raining ? 1 : 0) + " fog=" + (r.fogIsActive ? 1 : 0)
                        + " stormWind=" + (r.Raining && r.preRainLightning && Core.currentProfile?.int3 == 1 ? 1 : 0)
                        + " scenario=" + (Singleton<NightScenarios>.Instance != null ? Singleton<NightScenarios>.Instance.scenarioId : -1)
                        + " day=" + Singleton<Controller>.Instance.day);
                    return;
                }
                case "rnweather":
                {
                    // Place a Supernature storm at its native start or wind-ending clock tick.
                    if (!InstalledGame.IsNightmare || Core.currentProfile == null) return;
                    Core.currentProfile.int3 = 1;
                    if (a.Length < 2 || net.Role != NetworkRole.Host) return;
                    Rain r = Singleton<Rain>.Instance;
                    var tick = AccessTools.Method(typeof(Rain), "onUpdateTime");
                    if (a[1] == "start")
                    {
                        r.rainToday = true;
                        r.preRainLightning = true;
                        r.preRainLightningTime = -1f;
                        r.timeToStart = Core.time;
                        r.duration = 100f;
                        tick.Invoke(r, null);
                    }
                    else if (a[1] == "windend")
                    {
                        r.timeToStart = Core.time - r.duration * 0.8f;
                        for (int i = 0; i < 32 && r.Raining && r.preRainLightning; i++)
                        {
                            r.lightningTime = Core.time;
                            tick.Invoke(r, null);
                        }
                    }
                    Out($"  storm raining={r.Raining} wind={r.preRainLightning} lightning={r.lightningTime} time={Core.time}");
                    return;
                }
                case "rnshops":
                {
                    if (!InstalledGame.IsNightmare) return;
                    float radius = a.Length > 1 ? F(a[1]) : 2000f;
                    var workbenches = new List<Workbench>(UnityEngine.Object.FindObjectsOfType<Workbench>());
                    Workbench bench = Nearest(workbenches, radius);
                    if (bench != null && bench.workbenchInventory != null)
                    {
                        Inventory inventory = bench.workbenchInventory;
                        if (!inventory.isWorkbench)
                        {
                            inventory.isWorkbench = true;
                            inventory.workbench = bench;
                            AccessTools.Method(typeof(Workbench), "setRecipes").Invoke(bench, null);
                        }
                        var recipes = new List<string>();
                        foreach (InvSlot slot in inventory.slots)
                            if (slot != null && !InvItemClass.isNull(slot.invItem))
                                recipes.Add($"{slot.invItem.type}={slot.invItem.usedRecipe}");
                        recipes.Sort(StringComparer.Ordinal);
                        Out($"  bench {bench.name} lvl={bench.currentLevel} recipes={string.Join(",", recipes)}");
                    }
                    else
                        Out("  no active workbench nearby");

                    foreach (NPC npc in UnityEngine.Object.FindObjectsOfType<NPC>())
                    {
                        if (!npc.trader || npc.inventory == null || Flat(npc.transform.position, p.transform.position) > radius)
                            continue;
                        TradeInventorySyncMessage stock = Patches.TradeInventorySync.BuildMessage(npc);
                        var items = new List<string>(stock.ItemCount);
                        for (int i = 0; i < stock.ItemCount; i++)
                            items.Add($"{stock.ItemTypes[i]}={stock.Amounts[i].ToString(CultureInfo.InvariantCulture)}"
                                + (stock.IsRecipe[i] ? " recipe" : ""));
                        items.Sort(StringComparer.Ordinal);
                        Out($"  trader {npc.name} stock={string.Join(",", items)}");
                    }
                    return;
                }
                case "prologue":
                {
                    Dreams d = Dreams.Instance;
                    WorldGenerator wg = Singleton<WorldGenerator>.Instance;
                    Out("  local=" + PersonalPrologue.LocalInPrologue + " firstPlay=" + p.firstPlay
                        + " intro=" + (wg != null && wg.playingIntro)
                        + " dreaming=" + (d != null && d.dreaming) + " preset=" + (d != null && d.preset != null ? d.preset.name : "-")
                        + " fresh=" + PersonalPrologue.FreshCharacter + " joiner=" + PersonalPrologue.JoinerActive
                        + " hold=" + PersonalPrologue.HoldCount + " forbid=" + Core.forbidInputs
                        + " cantChange=" + Core.cantChangeForbidInputs + " cutscene=" + Singleton<Controller>.Instance.playingCutscene);
                    return;
                }
                case "padcycle":
                {
                    // Debug: switch a spawned location off and on (re-runs its OnEnable / trigger enters).
                    string name = a.Length > 1 ? a[1] : "dream_tutorial_00";
                    OutsideLocations outs = Singleton<OutsideLocations>.Instance;
                    if (outs == null || !outs.spawnedLocations.TryGetValue(name, out Location loc) || loc == null)
                    { Out("  no location " + name); return; }
                    loc.gameObject.SetActive(false);
                    loc.gameObject.SetActive(true);
                    Out("  cycled " + name);
                    return;
                }
                case "connect":
                    // "connect [address]": what the Connect button does (a join by hand), LAN.
                    net.ConnectToHost(a.Length > 1 ? a[1] : "127.0.0.1", ModConfig.GetConnectPort());
                    Out("  connect → role=" + net.Role + " " + net.StatusText);
                    return;
                case "pause":
                    Core.showHidePauseMenu();
                    Out("  menu " + (Core.mainMenu ? "open" : "closed"));
                    return;
                case "menu":
                    foreach (Button b in MenuButtons())
                        Out("  [" + MenuLabel(b) + "]" + (b.disabled ? " (off)" : ""));
                    return;
                case "press":
                {
                    // "press <label>": click the shown menu entry with that text (or button name).
                    string want = string.Join(" ", a, 1, a.Length - 1);
                    foreach (Button b in MenuButtons())
                    {
                        string label = MenuLabel(b);
                        if (!string.Equals(label, want, StringComparison.OrdinalIgnoreCase))
                            continue;
                        Out("  pressing " + label);
                        b.getClicked(force: true);
                        return;
                    }
                    Out("  no shown entry '" + want + "'");
                    return;
                }
                case "ui":
                {
                    UI ui = Singleton<UI>.Instance;
                    tk2dSprite top = ui.blackScreenTop != null ? ui.blackScreenTop.GetComponent<tk2dSprite>() : null;
                    tk2dSprite bs = ui.blackScreen != null ? ui.blackScreen.GetComponent<tk2dSprite>() : null;
                    Out("  top=" + (ui.blackScreenTop != null && ui.blackScreenTop.activeInHierarchy) + " a=" + (top != null ? top.color.a : -1f)
                        + " black=" + (ui.blackScreen != null && ui.blackScreen.activeInHierarchy) + " a=" + (bs != null ? bs.color.a : -1f)
                        + " video=" + (ui.videoOverlay != null && ui.videoOverlay.activeInHierarchy)
                        + " endingSleep=" + p.endingSleep + " performing=" + p.performingAction);
                    return;
                }
                case "cam":
                {
                    CamMain cam = Singleton<CamMain>.Instance;
                    if (cam == null) { Out("  no camera"); return; }
                    Vector3 d = cam.transform.position - p.transform.position;
                    Out("  seeDistance=" + cam.seeDistance.ToString(CultureInfo.InvariantCulture)
                        + " screen=" + Screen.width + "x" + Screen.height
                        + " camOffset=" + Pos(new Vector3(d.x, 0f, d.z))
                        + " cursor=" + Pos(new Vector3(Core.cursorPos().x, 0f, Core.cursorPos().y)));
                    return;
                }
                case "skipmovie":
                    Out("  skipped=" + Singleton<Controller>.Instance.skipCurrentMovie());
                    return;
                case "dreamend":
                {
                    // End the current dream with an outcome, as its GameEvent would (prologue:
                    // dream_tutorial_00 "default" moves on to _01; _01 "chomper_attack" wakes home).
                    Dreams d = Dreams.Instance;
                    if (d == null || !d.dreaming) { Out("  not dreaming"); return; }
                    // Mid-cutscene the dream's own scripts never end it; ending it there leaves the
                    // cutscene running on a pad that is gone.
                    if (Singleton<Controller>.Instance.playingCutscene) { Out("  a cutscene is playing — try again after it"); return; }
                    d.outcome = a.Length > 1 ? a[1] : "default";
                    d.initiateEndDreaming();
                    Out("  ending " + (d.preset != null ? d.preset.name : "-") + " with " + d.outcome);
                    return;
                }
                case "epilogue":
                case "dream":
                {
                    // A story step's GameEvent startDream (no entry movie): "epilogue" is the road
                    // home's step into the ending, "dream <preset>" any other.
                    string preset = a[0] == "epilogue" ? "epilog_part1a_dream" : a[1];
                    Dreams d = Dreams.Instance;
                    if (d == null || d.dreaming) { Out("  already dreaming"); return; }
                    Core.forbidInputs = true;
                    p.halt();
                    d.wantToDream = true;
                    d.StartCoroutine(d.prepareDream(preset));
                    Out("  " + preset + " started");
                    return;
                }
                case "use":
                {
                    // "use <name>": walk up to the nearest active object of that name and press E on it
                    // (Item.activate: its onActivate triggers, a bed, a switch, a note).
                    Item best = null;
                    float bestD = float.MaxValue;
                    foreach (Item it in Resources.FindObjectsOfTypeAll<Item>())
                    {
                        if (it == null || !it.gameObject.activeInHierarchy || !it.gameObject.scene.IsValid()
                            || it.name.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        float dd = Flat(p.transform.position, it.transform.position);
                        if (dd < bestD) { bestD = dd; best = it; }
                    }
                    if (best == null)
                    {
                        // A scene action without an Item (a bed to lie in, a hole to climb into):
                        // CustomCursorAction, named by itself or its parent.
                        CustomCursorAction cca = null;
                        foreach (CustomCursorAction c in Resources.FindObjectsOfTypeAll<CustomCursorAction>())
                        {
                            if (c == null || !c.gameObject.activeInHierarchy || !c.gameObject.scene.IsValid())
                                continue;
                            string nm = c.name + "/" + (c.transform.parent != null ? c.transform.parent.name : "");
                            if (nm.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) < 0)
                                continue;
                            float dd = Flat(p.transform.position, c.transform.position);
                            if (dd < bestD) { bestD = dd; cca = c; }
                        }
                        if (cca == null) { Out("  nothing to use named like " + a[1]); return; }
                        p.teleportTo(cca.transform.position + new Vector3(30f, 0f, 0f), p.transform.rotation);
                        p.selectedObject = cca.transform;
                        cca.activate();
                        Out("  used action " + cca.transform.parent?.name + "/" + cca.name + "@" + Pos(cca.transform.position));
                        return;
                    }
                    p.teleportTo(best.transform.position + new Vector3(30f, 0f, 0f), p.transform.rotation);
                    p.selectedObject = best.transform;
                    bool r = best.activate();
                    Out("  used " + best.name + "@" + Pos(best.transform.position) + " -> " + r);
                    return;
                }
                case "open":
                {
                    // "open <name>": stand two units beside the nearest active container and open it (reach tests).
                    Item best = null;
                    float bestD = float.MaxValue;
                    foreach (Item it in Resources.FindObjectsOfTypeAll<Item>())
                    {
                        if (it == null || !it.gameObject.activeInHierarchy || !it.gameObject.scene.IsValid()
                            || it.name.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        float dd = Flat(p.transform.position, it.transform.position);
                        if (dd < bestD) { bestD = dd; best = it; }
                    }
                    if (best == null) { Out("  nothing to open named like " + a[1]); return; }
                    p.teleportTo(best.transform.position + new Vector3(2f, 0f, 0f), p.transform.rotation);
                    p.selectedObject = best.transform;
                    bool r = best.activate();
                    Out("  opened " + best.name + "@" + Pos(best.transform.position) + " -> " + r);
                    return;
                }
                case "hit":
                {
                    // "hit <name> [damage] [here]": hit the nearest named creature.
                    // "here" keeps the attacker in place for the host's range check.
                    CharBase best = null;
                    float bestD = float.MaxValue;
                    foreach (CharBase cb in Resources.FindObjectsOfTypeAll<CharBase>())
                    {
                        if (cb == null || cb.gameObject == p.gameObject || !cb.gameObject.scene.IsValid()
                            || cb.GetComponent<RemotePlayerProxy>() != null
                            || cb.name.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        float dd = Flat(p.transform.position, cb.transform.position);
                        if (dd < bestD) { bestD = dd; best = cb; }
                    }
                    if (best == null)
                    {
                        // An object struck instead (a barricade, a crate): Item.getHit, as a swing does.
                        Item hitItem = null;
                        foreach (Item it in Resources.FindObjectsOfTypeAll<Item>())
                        {
                            if (it == null || !it.gameObject.activeInHierarchy || !it.gameObject.scene.IsValid()
                                || it.name.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) < 0)
                                continue;
                            float dd = Flat(p.transform.position, it.transform.position);
                            if (dd < bestD) { bestD = dd; hitItem = it; }
                        }
                        if (hitItem == null) { Out("  nothing named like " + a[1]); return; }
                        p.teleportTo(hitItem.transform.position + new Vector3(40f, 0f, 0f), p.transform.rotation);
                        hitItem.getHit(a.Length > 2 ? (int)F(a[2]) : 30, p.transform);
                        Out("  hit object " + hitItem.name + "@" + Pos(hitItem.transform.position));
                        return;
                    }
                    if (a.Length < 4 || a[3] != "here")
                        p.teleportTo(best.transform.position + new Vector3(40f, 0f, 0f), p.transform.rotation);
                    best.getHit(a.Length > 2 ? F(a[2]) : 30f, p.transform, false, true, true);
                    Out("  hit " + best.name + "@" + Pos(best.transform.position) + " hp=" + Mathf.RoundToInt(best.health)
                        + " alive=" + best.alive + " active=" + best.gameObject.activeInHierarchy);
                    return;
                }
                case "swing":
                {
                    // "swing <name> [item|-] [phys]": a real melee swing at the nearest living creature
                    // of that name, from beside it: switch to the item (from the pack), then vanilla
                    // initiateAttack2 (charge state) and attack (the sensor), as the attack clip's
                    // frame does. "phys": from where this player stands, physics reports the contact.
                    bool phys = a.Length > 3 && a[3] == "phys";
                    if (a.Length > 2 && a[2] != "-")
                    {
                        InvSlot slot = FindSlot(p, a[2]);
                        if (slot == null) { Out("  no " + a[2] + " carried"); return; }
                        p.switchToItem(slot.invItem);
                    }
                    if (InvItemClass.isNull(p.currentItem) || !p.currentItem.baseClass.isMelee)
                    { Out("  no melee item in hand"); return; }
                    int n = CharacterTracker.CopyAll(out Character[] buf);
                    var list = new List<Character>(n);
                    for (int i = 0; i < n; i++)
                        if (buf[i] != null && buf[i].gameObject != p.gameObject && buf[i].GetComponent<RemotePlayerProxy>() == null
                            && buf[i].alive && buf[i].name.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) >= 0)
                            list.Add(buf[i]);
                    Character c = Nearest(list, 100000f);
                    if (c == null) { Out("  no " + a[1]); return; }
                    if (!phys)
                    {
                        p.teleportTo(c.transform.position + new Vector3(50f, 0f, 0f), p.transform.rotation);
                        p.transform.rotation = Quaternion.Euler(90f, -90f, 0f);
                    }
                    AccessTools.Method(typeof(Player), "initiateAttack2").Invoke(p, null);
                    bool loaded = p.fullyLoadedAttack;
                    AccessTools.Method(typeof(Player), "attack").Invoke(p, new object[] { 1f });
                    // The sensor's contact with the creature, as physics would report it (the whole
                    // patched OnTriggerEnter path, vanilla's included).
                    MeleeSensor sensor = null;
                    foreach (MeleeSensor ms in UnityEngine.Object.FindObjectsOfType<MeleeSensor>())
                        if (ms != null && ms.type == MeleeSensor.MeleeSensorType.player && ms.attackerTransform == p.transform)
                            sensor = ms;
                    Collider col = c.GetComponent<Collider>();
                    string touched = "no sensor";
                    if (phys)
                        touched = sensor != null ? "sensor canInterrupt=" + sensor.canInterrupt + " (physics)" : "no sensor";
                    else if (sensor != null && col != null)
                    {
                        AccessTools.Method(typeof(MeleeSensor), "OnTriggerEnter").Invoke(sensor, new object[] { col });
                        touched = "sensor canInterrupt=" + sensor.canInterrupt;
                    }
                    Out("  swing " + p.currentItem.type + " at " + c.name + " fullyLoaded=" + loaded
                        + " noInterruptItem=" + p.currentItem.baseClass.attackDoesNotInterrupt + " " + touched
                        + " hp=" + Mathf.RoundToInt(c.health) + " gettingHit=" + c.gettingHit);
                    return;
                }
                case "cwatch":
                case "cstate":
                {
                    // "cstate <name>": the nearest creature of that name's hit / attack state and clip.
                    int n = CharacterTracker.CopyAll(out Character[] buf);
                    var list = new List<Character>(n);
                    for (int i = 0; i < n; i++)
                        if (buf[i] != null && buf[i].gameObject != p.gameObject && buf[i].GetComponent<RemotePlayerProxy>() == null
                            && buf[i].name.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) >= 0)
                            list.Add(buf[i]);
                    Character c = Nearest(list, 100000f);
                    if (c == null) { Out("  no " + a[1]); return; }
                    if (a[0] == "cwatch")
                    {
                        _watch = c;
                        _watchLast = null;
                        _watchUntil = Time.realtimeSinceStartup + (a.Length > 2 ? F(a[2]) : 3f);
                        Out("  watching " + c.name);
                        return;
                    }
                    tk2dSpriteAnimator an = c.animator;
                    Out("  " + c.name + " gettingHit=" + c.gettingHit + " hitAnim=" + c.currentHitAnim
                        + " clipToPlay=" + c.clipToPlay + " playing=" + (an != null && an.CurrentClip != null ? an.CurrentClip.name : "-")
                        + " recHit=" + c.recoveringFromHit + " attacking=" + c.attacking + " recAtk=" + c.recoveringFromAttack
                        + " jumping=" + c.jumping + " immob=" + c.immobilised + " sleep=" + c.sleeping
                        + " waking=" + c.wakingUp + " spawning=" + c.spawning + " customAni=" + c.playingCustomAni
                        + " beh=" + c.behaviour + " hp=" + Mathf.RoundToInt(c.health));
                    return;
                }
                case "flare":
                {
                    // "flare [radius]": nearby creatures' host flare slowdown and movement cap.
                    int count = CharacterTracker.CopyAll(out Character[] creatures);
                    float radius = a.Length > 1 ? F(a[1]) : 300f;
                    int shown = 0;
                    for (int i = 0; i < count && shown < 20; i++)
                    {
                        Character creature = creatures[i];
                        if (creature == null || !creature.alive || creature.gameObject == p.gameObject
                            || creature.GetComponent<RemotePlayerProxy>() != null)
                            continue;
                        float d = Flat(p.transform.position, creature.transform.position);
                        if (d > radius)
                            continue;
                        Out("  " + creature.name + " d=" + d.ToString("0.0", CultureInfo.InvariantCulture)
                            + " slowed=" + Patches.NightmareFlareEffects.AnimationSlowed(creature, creature.animator)
                            + " move=" + Patches.NightmareFlareEffects.MovementModifier(creature).ToString("0.00", CultureInfo.InvariantCulture));
                        shown++;
                    }
                    Out("  " + shown + " creature(s) within " + radius.ToString("0", CultureInfo.InvariantCulture));
                    return;
                }
                case "skill":
                {
                    // "skill <PlayerSkills field> [0|1]": read or set a perk/trait flag (NightShadows...).
                    var f = AccessTools.Field(typeof(PlayerSkills), a[1]);
                    if (f == null) { Out("  no skill " + a[1]); return; }
                    if (a.Length > 2)
                        f.SetValue(p.skills, a[2] == "1");
                    Out("  " + a[1] + "=" + f.GetValue(p.skills));
                    return;
                }
                case "perk":
                case "useskill":
                {
                    // "perk <name> [0]": take (or drop) a level-up skill as the skills menu's confirm
                    // does (PlayerSkill.initialize). "useskill <name>": press its skill key (activate).
                    PlayerSkill sk = null;
                    foreach (PlayerSkill s in p.skills.progressionSkills)
                        if (s != null && string.Equals(s.gameObject.name, a[1], StringComparison.OrdinalIgnoreCase))
                            sk = s;
                    if (sk == null) { Out("  no skill " + a[1]); return; }
                    if (a[0] == "perk")
                        sk.initialize(destBool: a.Length < 3 || a[2] != "0");
                    else
                        sk.activate();
                    Out("  " + sk.gameObject.name + " chosen=" + sk.chosen + " used=" + sk.timesUsed + "/" + sk.maxUses
                        + " skills=" + p.skills.skills.Count + " invisible=" + p.invisible + " handling=" + p.handlingModifier
                        + " maxHp=" + Mathf.RoundToInt(p.maxHealth));
                    return;
                }
                case "effect":
                {
                    // "effect <CharacterEffectType> <seconds> [magnitude]": put an effect on this
                    // player, as a sensor's effects list does (bleeding, poison...).
                    // "effect <type> off" takes it off (what the Wolf trap's exit step does).
                    var type = (CharacterEffectType)Enum.Parse(typeof(CharacterEffectType), a[1], ignoreCase: true);
                    if (a[2] == "off")
                        p.effects.deleteThisTypeOfEffect(type);
                    else
                        p.effects.activate(type, F(a[2]), a.Length > 3 ? F(a[3]) : 0f);
                    Out("  " + type + (a[2] == "off" ? " off" : " on") + ", bleeding=" + p.bleeding + " hp=" + Mathf.RoundToInt(p.health));
                    return;
                }
                case "shadows":
                    // The Shadows perk's night step (a night scene's tryToSpawnShadow on this player).
                    p.tryToSpawnShadow();
                    Out("  shadow wave asked for");
                    return;
                case "shadowlist":
                {
                    // Every shadow here: id, owner, where, how close to its owner, alive, lit spot.
                    int n = 0;
                    foreach (ShadowCreature sc in UnityEngine.Object.FindObjectsOfType<ShadowCreature>())
                    {
                        if (sc == null)
                            continue;
                        n++;
                        Patches.ShadowSyncInfo info = sc.GetComponent<Patches.ShadowSyncInfo>();
                        int owner = info != null ? info.OwnerPlayerId : 0;
                        Transform ot = owner == 0 || owner == net.LocalPlayerId ? p.transform
                            : net.GetProxy(owner) != null ? net.GetProxy(owner).transform : null;
                        Out("  #" + (info != null ? info.ShadowId : -1) + " owner=p" + owner
                            + (sc.GetComponent<Patches.ProxyShadowController>() != null ? "(proxy)" : "")
                            + " @" + Pos(sc.transform.position) + " d=" + (ot != null ? Flat(ot.position, sc.transform.position).ToString("0", CultureInfo.InvariantCulture) : "?")
                            + " dist=" + sc.distanceToPlayer.ToString("0", CultureInfo.InvariantCulture)
                            + " dead=" + sc.dead + " lit=" + Core.isInLight(sc.transform.position, mustBeWalkable: false));
                    }
                    var cs = Singleton<CharacterSpawner>.Instance;
                    Out("  " + n + " shadow(s) spawned=" + (cs != null && cs.spawnedShadows) + " remove=" + (cs != null && cs.shadowsRemove)
                        + " amount=" + (cs != null ? cs.spawnedShadowsAmount : -1));
                    return;
                }
                case "hold":
                {
                    // "hold <type> [0]": take that item from the hotbar in hand and switch it on (a
                    // torch, flashlight, lantern), or off with 0.
                    int idx = -1;
                    for (int i = 0; i < p.Hotbar.slots.Count; i++)
                        if (p.Hotbar.slots[i] != null && !InvItemClass.isNull(p.Hotbar.slots[i].invItem)
                            && string.Equals(p.Hotbar.slots[i].invItem.type, a[1], StringComparison.OrdinalIgnoreCase))
                        { idx = i; break; }
                    if (idx < 0 && p.Inventory.haveItemAmountInPlayer(a[1]) > 0f)
                    {
                        // In the pack: onto the hotbar, as dragging it there would.
                        p.Inventory.removeItemAmount(a[1], 1);
                        p.Hotbar.addItemType(a[1], 1);
                        for (int i = 0; i < p.Hotbar.slots.Count; i++)
                            if (p.Hotbar.slots[i] != null && !InvItemClass.isNull(p.Hotbar.slots[i].invItem)
                                && string.Equals(p.Hotbar.slots[i].invItem.type, a[1], StringComparison.OrdinalIgnoreCase))
                            { idx = i; break; }
                    }
                    if (idx < 0) { Out("  no " + a[1] + " carried"); return; }
                    p.Hotbar.selectSlot(idx, noiseless: true, force: true);
                    InvItemClass held = p.Hotbar.slots[idx].invItem;
                    // An already selected slot (the item was put into it) is not selected again.
                    if (p.currentItem != held)
                    {
                        held.shouldBeActive = true;
                        p.switchToItem(held);
                    }
                    held.switchActive(a.Length < 3 || a[2] != "0");
                    Out("  holding " + held.type + " on=" + held.activated + " current=" + (InvItemClass.isNull(p.currentItem) ? "-" : p.currentItem.type));
                    return;
                }
                case "face":
                {
                    // "face <name> [away]": turn toward (or away from) the nearest object of that name, as the cursor would.
                    Transform best = null;
                    float bestD = float.MaxValue;
                    foreach (Transform t in UnityEngine.Object.FindObjectsOfType<Transform>())
                    {
                        if (t == null || t.name.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        float dd = Flat(p.transform.position, t.position);
                        if (dd < bestD) { bestD = dd; best = t; }
                    }
                    if (best == null) { Out("  nothing named like " + a[1]); return; }
                    Vector3 dir = best.position - p.transform.position;
                    if (a.Length > 2 && a[2] == "away")
                        dir = -dir;
                    p.transform.rotation = Quaternion.Euler(90f, Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg, 0f);
                    Out("  facing " + best.name + " d=" + bestD.ToString("0", CultureInfo.InvariantCulture));
                    return;
                }
                case "lit":
                    // Is this player protected from shadows: in a light area / holding a protecting
                    // item (isInLight), and is the path node under it lit (Core.isInLight)?
                    Out("  isInLight=" + p.isInLight + " node=" + Core.isInLight(p.transform.position, mustBeWalkable: true)
                        + " hp=" + Mathf.RoundToInt(p.health) + " pos=" + Pos(p.transform.position));
                    return;
                case "sight":
                {
                    // "sight <name>": sight-triggered EventTriggers named like that, and whether each
                    // body (this player, then every stand-in) sees it the way the host's check does.
                    var fov = AccessTools.FieldRefAccess<Player, float>("currentFOV");
                    Out("  fov=" + fov(p).ToString("0", CultureInfo.InvariantCulture)
                        + " dot=" + (p.FOVDot != null ? p.FOVDot.LightRadius.ToString("0", CultureInfo.InvariantCulture) : "-"));
                    foreach (EventTriggers et in UnityEngine.Object.FindObjectsOfType<EventTriggers>(true))
                    {
                        if (et == null || et.name.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        int r = (int)et.inSightOfPlayerRadius;
                        var line = new StringBuilder("  " + et.name + " active=" + et.gameObject.activeInHierarchy
                            + " seen=" + et.inSightOfPlayer + " r=" + r + " |");
                        var bodies = new List<KeyValuePair<string, Transform>> { new KeyValuePair<string, Transform>("me", p.transform) };
                        if (ModRuntime.Network != null)
                            foreach (var proxy in ModRuntime.Network.GetAllProxies())
                                if (proxy != null)
                                    bodies.Add(new KeyValuePair<string, Transform>("p" + proxy.PlayerId, proxy.transform));
                        foreach (var b in bodies)
                        {
                            Vector3 to = et.transform.position - b.Value.position;
                            line.Append(' ').Append(b.Key)
                                .Append(" sees=").Append(DWMPHorde.Patches.HostPlayerIdentity.BodySees(b.Value, b.Key == "me", et.transform, false, r))
                                .Append(" d=").Append(Flat(b.Value.position, et.transform.position).ToString("0", CultureInfo.InvariantCulture))
                                .Append(" ang=").Append(Vector3.Angle(to, b.Value.up).ToString("0", CultureInfo.InvariantCulture));
                        }
                        Out(line.ToString());
                    }
                    return;
                }
                case "pending":
                    Out("  pending:" + ClientEntityInterpolationService.DebugPending()
                        + " | loadingGame=" + Core.loadingGame + " genDone=" + Core.worldGenFinished()
                        + " olLoading=" + (Singleton<OutsideLocations>.Instance != null && Singleton<OutsideLocations>.Instance.loading));
                    return;
                case "dstate":
                {
                    // Dream progress: session, completed presets, this player's dream flags.
                    Dreams d = Dreams.Instance;
                    Out("  session=" + DreamSession.Current + " preset=" + (DreamSession.PresetName ?? "-")
                        + " dreaming=" + (d != null && d.dreaming) + " local=" + (d != null && d.preset != null ? d.preset.name : "-")
                        + " outcome=" + (d != null ? d.outcome : "-")
                        + " completed=[" + string.Join(",", DreamSession.GetCompletedPresets() ?? new string[0]) + "]"
                        + " dead=" + FinalDreamsceneManager.IsLocalDead + " spectating=" + (DWMPHorde.Spectator.SpectatorModeController.Instance != null && DWMPHorde.Spectator.SpectatorModeController.Instance.IsSpectating)
                        + " hp=" + Mathf.RoundToInt(p.health) + " pos=" + Pos(p.transform.position)
                        + " forbid=" + Core.forbidInputs);
                    return;
                }
                case "credits":
                {
                    // The last ending page done (EpilogueOutcomes.goToCredits, on a holder that never Starts).
                    var holder = new GameObject("pilot_epilogue_outcomes");
                    holder.SetActive(false);
                    EpilogueOutcomes eo = holder.AddComponent<EpilogueOutcomes>();
                    AccessTools.Method(typeof(EpilogueOutcomes), "goToCredits").Invoke(eo, null);
                    Out("  pages done inEpilogue=" + p.inEpilogue + " ending=" + EpilogueNetHandlers.IsLocalInEpilogue());
                    return;
                }
                case "cevent":
                {
                    // "cevent [text]": fire the current night's event whose name contains the text, as
                    // its time had come (host: every occupied hideout gets its scene, clients replay
                    // it); no text lists the night's events.
                    NightScenario sc = Singleton<NightScenarios>.Instance != null ? Singleton<NightScenarios>.Instance.currentScenario : null;
                    if (sc == null) { Out("  no night scenario"); return; }
                    CustomEvent pick = null;
                    foreach (var cei in sc.customEventAndInts)
                    {
                        if (cei == null || cei.customEvent == null) continue;
                        if (a.Length < 2) { Out("  " + cei.customEvent.name); continue; }
                        if (pick == null && cei.customEvent.name.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) >= 0)
                            pick = cei.customEvent;
                    }
                    if (a.Length < 2) return;
                    if (pick == null) { Out("  no event like " + a[1] + " in " + sc.name); return; }
                    // The night already started it on its own: a second fire doubles its pieces
                    // (two deadly lights on one spot), which no real night does.
                    if (pick.started) { Out("  already started " + pick.name + " in " + sc.name); return; }
                    pick.fire(force: true);
                    // Sent now: the next check would see only the last of several forced at once.
                    Patches.HostCheckFrequenciesPostfix.SendCurrent(sc);
                    Out("  fired " + pick.name + " in " + sc.name);
                    return;
                }
                case "endnight":
                    // What walking out of the hideout does in the morning (Location.OnTriggerExit);
                    // a teleport fires no trigger exit. On a client it asks the host, as a walk-out would.
                    Singleton<Controller>.Instance.endAfterNight();
                    Out("  afterNight=" + Singleton<Controller>.Instance.isAfterNight
                        + " clockOn=" + Singleton<Controller>.Instance.DoUpdateTime);
                    return;
                case "objon":
                {
                    // "objon <name> [radius]": switch on the nearest switched-off scene object of that
                    // name, on this machine only (a piece of furniture this world's variant left off).
                    float radius = a.Length > 2 ? F(a[2]) : 3000f;
                    Transform best = null;
                    float bestD = radius;
                    foreach (Transform t in Resources.FindObjectsOfTypeAll<Transform>())
                    {
                        if (t == null || t.gameObject.activeSelf || !t.gameObject.scene.IsValid()
                            || !string.Equals(t.name, a[1], StringComparison.OrdinalIgnoreCase))
                            continue;
                        float dd = Flat(p.transform.position, t.position);
                        if (dd < bestD) { bestD = dd; best = t; }
                    }
                    if (best == null) { Out("  nothing switched off named " + a[1]); return; }
                    best.gameObject.SetActive(true);
                    Out("  on " + best.name + "@" + Pos(best.position) + " shown=" + best.gameObject.activeInHierarchy);
                    return;
                }
                case "nudge":
                {
                    // "nudge <name> <dx> <dz>": move this machine's copy of the nearest item of that
                    // name (a copy that drifted apart from the others').
                    Item best = null;
                    float bestD = 3000f;
                    foreach (Item it in Resources.FindObjectsOfTypeAll<Item>())
                    {
                        if (it == null || !it.gameObject.activeInHierarchy || !it.gameObject.scene.IsValid()
                            || !string.Equals(it.name, a[1], StringComparison.OrdinalIgnoreCase))
                            continue;
                        float dd = Flat(p.transform.position, it.transform.position);
                        if (dd < bestD) { bestD = dd; best = it; }
                    }
                    if (best == null) { Out("  no item named " + a[1]); return; }
                    Vector3 to = best.transform.position + new Vector3(F(a[2]), 0f, F(a[3]));
                    WorldPhysicsSyncService.RemoveObjectFromInterpolation(best.gameObject);
                    best.transform.position = to;
                    Rigidbody rb = best.GetComponent<Rigidbody>();
                    if (rb != null) rb.position = to;
                    Out("  moved " + best.name + " to " + Pos(to) + " destroyed=" + best.destroyed);
                    return;
                }
                case "padlock":
                {
                    // "padlock [radius]": open the nearest code lock's screen and close it unsolved,
                    // as a player who looks at the code and walks off (Padlock.deactivate's onActivate).
                    Door d = Nearest(ListTracker<Door>.GetAll(), a.Length > 1 ? F(a[1]) : 150f);
                    Padlock pl = d != null ? d.GetComponent<Padlock>() : null;
                    if (pl == null) { Out("  no code lock near"); return; }
                    pl.activate();
                    pl.deactivate();
                    Out("  " + d.name + "@" + Pos(d.transform.position) + " code screen opened and closed, locked=" + pl.locked);
                    return;
                }
                case "doors":
                    ListNear(ListTracker<Door>.GetAll(), a.Length > 1 ? F(a[1]) : 20f,
                        d => "open=" + d.opened + " locked=" + (d.GetComponent<Padlock>() != null && d.GetComponent<Padlock>().locked)
                            + " type=" + (int)d.type + " hp=" + d.health + "/" + d.baseHealth);
                    return;
                case "reinforce":
                {
                    Door door = Nearest(ListTracker<Door>.GetAll(), a.Length > 1 ? F(a[1]) : 80f);
                    if (door == null) { Out("  no door near"); return; }
                    ConstructionMenu menu = Singleton<ConstructionMenu>.Instance;
                    menu.initialize(door.transform);
                    ConstructionIcon option = menu.icons.Find(icon => icon != null && icon.requirements.Count > 2);
                    if (option == null) { menu.close(); Out("  no reinforcement option at " + door.name); return; }
                    foreach (ConstructionRequirement requirement in option.requirements)
                        p.Inventory.addItemTypeToPlayer(requirement.type, requirement.amount, dropIfNoRoom: true);
                    menu.currentConstruction.GetCopyOf(option);
                    for (int frame = 0; frame < 6 && door.type != Patches.NightmareDoorReinforcementPatch.ReinforcedDoor; frame++)
                        p.checkFrameTrigger("HammerWork", 0, 0f, default, Vector3.zero, Vector3.zero, null, "", false);
                    menu.close();
                    Out("  reinforced " + door.name + "@" + Pos(door.transform.position)
                        + " type=" + (int)door.type + " hp=" + door.health + "/" + door.baseHealth);
                    return;
                }
                case "door":
                {
                    Door d = Nearest(ListTracker<Door>.GetAll(), a.Length > 2 ? F(a[2]) : 6f);
                    if (d == null) { Out("  no door near"); return; }
                    if (a.Length > 1 && a[1] == "close")
                        d.close(p.transform);
                    else
                        d.open(p.transform.position, p.transform);
                    Out("  " + d.name + "@" + Pos(d.transform.position) + " open=" + d.opened);
                    return;
                }
                case "chars":
                {
                    int n = CharacterTracker.CopyAll(out Character[] buf);
                    var list = new List<Character>(n);
                    for (int i = 0; i < n; i++)
                        if (buf[i] != null && buf[i].gameObject != p.gameObject)
                            list.Add(buf[i]);
                    ListNear(list, a.Length > 1 ? F(a[1]) : 30f, c =>
                    {
                        CharacterTracker.TryGetStableId(c, out short id);
                        CharBase cb = c.GetComponent<CharBase>();
                        string tgt = c.target == null ? "-" : c.target == p.transform ? "me"
                            : c.target.GetComponent<RemotePlayerProxy>() is RemotePlayerProxy tp ? "p" + tp.PlayerId : c.target.name;
                        SaveableObject so = c.saveableObject;
                        return "id=" + id + " sid=" + (so != null ? so.uniqueId : -1) + " alive=" + (cb == null || cb.alive) + " active=" + c.gameObject.activeInHierarchy
                            + " fac=" + c.faction + (NightVillage.IsHidden(c.gameObject) ? " away" : "")
                            + " hp=" + (cb != null ? Mathf.RoundToInt(cb.health) : -1) + " target=" + tgt
                            + " beh=" + c.behaviour + " sleep=" + c.sleeping + " isActive=" + c.isActive
                            + " seen=" + c.canSeeEnemyFar + " enabled=" + c.enabled
                            + (CreatureSightState.Of(c) is InSightOfPlayer isp ? " sight=" + (isp.firedInSight ? "in" : "out") : "")
                            + (c.AIpath != null ? " path(move=" + c.AIpath.canMove + " search=" + c.AIpath.canSearch
                                + " on=" + c.AIpath.enabled + " to=" + (c.AIpath.target != null ? c.AIpath.target.name : Pos(c.AIpath.targetPos))
                                + " reached=" + c.AIpath.TargetReached + " v=" + Mathf.RoundToInt(c.GetComponent<Rigidbody>() != null ? c.GetComponent<Rigidbody>().velocity.magnitude : -1) + ")" : " nopath");
                    });
                    return;
                }
                case "attached":
                {
                    // Characters (switched off ones too) holding objects in their attachedGameObjects, and what.
                    int shown = 0, total = 0;
                    foreach (CharBase cb in Resources.FindObjectsOfTypeAll<CharBase>())
                    {
                        if (cb == null || !cb.gameObject.scene.IsValid() || cb.attachedGameObjects == null
                            || cb.attachedGameObjects.Count == 0)
                            continue;
                        total++;
                        if (shown++ >= 30)
                            continue;
                        var sb = new StringBuilder();
                        foreach (GameObject go in cb.attachedGameObjects)
                            sb.Append(' ').Append(go == null ? "<dead>" : go.name + (go.activeSelf ? "" : "(off)"));
                        Out("  " + cb.name + "@" + Pos(cb.transform.position) + (cb.gameObject.activeInHierarchy ? "" : "(off)") + " :" + sb);
                    }
                    Out("  " + total + " character(s) with attached objects");
                    return;
                }
                case "kill":
                {
                    if (net.Role == NetworkRole.Client) { Out("  host or offline only"); return; }
                    int n = CharacterTracker.CopyAll(out Character[] buf);
                    var list = new List<Character>(n);
                    for (int i = 0; i < n; i++)
                    {
                        Character c = buf[i];
                        CharBase cb = c != null ? c.GetComponent<CharBase>() : null;
                        if (c != null && cb != null && cb.alive && c.gameObject.activeInHierarchy
                            && c.GetComponent<RemotePlayerProxy>() == null && c.gameObject != p.gameObject)
                            list.Add(c);
                    }
                    if (a.Length > 2 && a[2] == "all")
                    {
                        // "kill <radius> all": every creature within it (a sweep's clean slate).
                        float r = F(a[1]);
                        int killed = 0;
                        foreach (Character c in list)
                            if (Flat(p.transform.position, c.transform.position) <= r)
                            {
                                c.die();
                                killed++;
                            }
                        Out("  killed " + killed);
                        return;
                    }
                    Character target = Nearest(list, a.Length > 1 ? F(a[1]) : 15f);
                    if (target == null) { Out("  nothing alive near"); return; }
                    target.die();
                    Out("  killed " + target.name + "@" + Pos(target.transform.position));
                    return;
                }
                case "spawn":
                {
                    // "spawn <type> [dist] [count] [attack]": creatures from Characters/ beside this
                    // player, as a night event's CharacterSpawner.spawnCharacterAround does (attack 1:
                    // attackPlayer, the host).
                    if (net.Role == NetworkRole.Client) { Out("  host or offline only"); return; }
                    float dist = a.Length > 2 ? F(a[2]) : 150f;
                    int count = a.Length > 3 ? int.Parse(a[3], CultureInfo.InvariantCulture) : 1;
                    bool attack = a.Length > 4 && a[4] == "1";
                    CharacterSpawner spawner = Singleton<CharacterSpawner>.Instance;
                    for (int i = 0; i < count; i++)
                    {
                        Vector3 at = p.transform.position + new Vector3(dist, 0f, 40f * i);
                        Character c = spawner.spawnCharacterAround(p.gameObject, at, 1f, a[1], nocturnal: false, attackPlayer: attack);
                        if (c == null) { Out("  spawn " + a[1] + " failed"); return; }
                        CharacterTracker.TryGetStableId(c, out short sid);
                        Out("  spawned " + c.name + " id=" + sid + "@" + Pos(c.transform.position));
                    }
                    return;
                }
                case "aggro":
                {
                    // "aggro <name> <me|player id> [radius]": the nearest creature of that name attacks
                    // that player (Character.attackCharacter, what seeing them does).
                    float radius = a.Length > 3 ? F(a[3]) : 2000f;
                    Transform target = a[2] == "me" ? p.transform
                        : net.GetProxy(int.Parse(a[2], CultureInfo.InvariantCulture)) is RemotePlayerProxy tp ? tp.transform : null;
                    if (target == null) { Out("  no player " + a[2]); return; }
                    int n = CharacterTracker.CopyAll(out Character[] buf);
                    var list = new List<Character>(n);
                    for (int i = 0; i < n; i++)
                        if (buf[i] != null && buf[i].gameObject != p.gameObject && buf[i].GetComponent<RemotePlayerProxy>() == null
                            && buf[i].name.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) >= 0)
                            list.Add(buf[i]);
                    Character who = Nearest(list, radius);
                    if (who == null) { Out("  no " + a[1] + " near"); return; }
                    who.attackCharacter(target);
                    Out("  " + who.name + "@" + Pos(who.transform.position) + " attacks " + target.name + " beh=" + who.behaviour);
                    return;
                }
                case "match":
                    Out("  " + ClientEntityInterpolationService.DebugMatch(a[1]));
                    return;
                case "comps":
                {
                    // "comps <Type> [radius]": every live component of that game type near (gore,
                    // projectiles, decals...), switched off ones excluded.
                    Type t = AccessTools.TypeByName(a[1]);
                    if (t == null || !typeof(Component).IsAssignableFrom(t)) { Out("  no component type " + a[1]); return; }
                    var list = new List<Component>();
                    foreach (UnityEngine.Object o in UnityEngine.Object.FindObjectsOfType(t))
                        if (o is Component c && c != null)
                            list.Add(c);
                    ListNear(list, a.Length > 2 ? F(a[2]) : 400f, c => (c.transform.parent != null ? "in " + c.transform.parent.name : "root"));
                    Out("  " + list.Count + " " + t.Name + " in the scene");
                    return;
                }
                case "audio":
                    // "audio <seconds>": record every sound started (AudioController.PlayAudioItem).
                    _sounds.Clear();
                    _soundsUntil = Time.realtimeSinceStartup + F(a[1]);
                    Out("  recording sounds for " + a[1] + "s");
                    return;
                case "audiodump":
                {
                    // "audiodump [radius] [filter]": the recorded sounds near this player, by name.
                    float radius = a.Length > 1 ? F(a[1]) : float.MaxValue;
                    string filter = a.Length > 2 ? a[2] : null;
                    var byName = new SortedDictionary<string, int>(StringComparer.Ordinal);
                    var where = new Dictionary<string, Vector3>();
                    foreach (KeyValuePair<string, Vector3> s in _sounds)
                    {
                        if (Flat(p.transform.position, s.Value) > radius
                            || (filter != null && s.Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0))
                            continue;
                        byName.TryGetValue(s.Key, out int c);
                        byName[s.Key] = c + 1;
                        if (!where.ContainsKey(s.Key))
                            where[s.Key] = s.Value;
                    }
                    foreach (KeyValuePair<string, int> kv in byName)
                        Out("  " + kv.Key + " x" + kv.Value + " first@" + Pos(where[kv.Key]));
                    Out("  " + byName.Count + " sound(s) of " + _sounds.Count + " recorded");
                    return;
                }
                case "flag":
                {
                    Flags flags = Singleton<Flags>.Instance;
                    if (a.Length > 2)
                        flags.setFlag(a[1], a[2] == "1");
                    Out("  " + a[1] + "=" + flags.isFlagTrue(a[1]));
                    return;
                }
                case "desync":
                    DesyncCheck.RunSoon();
                    Out("  desync check queued");
                    return;
                case "shot":
                {
                    string file = Path.Combine(Dir, (a.Length > 1 ? a[1] : "shot") + ".png");
                    ScreenCapture.CaptureScreenshot(file);
                    Out("  screenshot " + file);
                    return;
                }
                case "find":
                case "goto":
                {
                    // Scene objects whose name contains the text (on demand only: a full scan).
                    string needle = a[1].ToLowerInvariant();
                    float radius = a.Length > 2 ? F(a[2]) : float.MaxValue;
                    Vector3 at = p.transform.position;
                    var hits = new List<KeyValuePair<float, Transform>>();
                    foreach (Transform t in UnityEngine.Object.FindObjectsOfType<Transform>())
                    {
                        if (t == null || t.name.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        float d = Flat(at, t.position);
                        if (d <= radius)
                            hits.Add(new KeyValuePair<float, Transform>(d, t));
                    }
                    hits.Sort((x, y) => x.Key.CompareTo(y.Key));
                    if (a[0] == "goto")
                    {
                        if (hits.Count == 0) { Out("  nothing named like " + needle); return; }
                        Transform t = hits[0].Value;
                        p.teleportTo(t.position + new Vector3(1.5f, 0f, 1.5f), p.transform.rotation);
                        Out("  went to " + t.name + "@" + Pos(t.position));
                        return;
                    }
                    for (int i = 0; i < hits.Count && i < 30; i++)
                        Out("  " + hits[i].Value.name + "@" + Pos(hits[i].Value.position) + " d="
                            + hits[i].Key.ToString("0", CultureInfo.InvariantCulture));
                    Out("  " + hits.Count + " match(es)");
                    return;
                }
                case "obj":
                {
                    // Scene objects named exactly so, switched off ones too: path, own and effective active.
                    int shown = 0;
                    foreach (Transform t in Resources.FindObjectsOfTypeAll<Transform>())
                    {
                        if (t == null || !t.gameObject.scene.IsValid()
                            || !string.Equals(t.name, a[1], StringComparison.OrdinalIgnoreCase))
                            continue;
                        var path = new StringBuilder(t.name);
                        for (Transform q = t.parent; q != null; q = q.parent)
                            path.Insert(0, q.name + (q.gameObject.activeSelf ? "" : "(off)") + "/");
                        Out("  " + path + "@" + Pos(t.position) + " self=" + t.gameObject.activeSelf
                            + " inHierarchy=" + t.gameObject.activeInHierarchy);
                        shown++;
                    }
                    Out("  " + shown + " object(s)");
                    return;
                }
                case "gas":
                {
                    // "gas [n]": pour n puddles of gasoline in a row from the player (a can's trail).
                    int count = a.Length > 1 ? int.Parse(a[1], CultureInfo.InvariantCulture) : 1;
                    Vector3 at = p.transform.position;
                    for (int i = 0; i < count; i++)
                        Core.AddPrefab("Items/GasolineTrail", at + new Vector3(20f * i, 0f, 0f), Quaternion.Euler(90f, 0f, 0f), Core.ItemContainer);
                    Out("  poured " + count + " at " + Pos(at));
                    return;
                }
                case "ignite":
                case "liquids":
                {
                    // "ignite [radius]": light the nearest flammable puddle (a torch's touch).
                    // "liquids [radius]": the flammable puddles near, culled ones too.
                    var liquids = new List<Liquid>();
                    foreach (Liquid l in Resources.FindObjectsOfTypeAll<Liquid>())
                        if (l != null && l.flammable && l.gameObject.scene.IsValid())
                            liquids.Add(l);
                    float radius = a.Length > 1 ? F(a[1]) : 60f;
                    if (a[0] == "liquids")
                    {
                        ListNear(liquids, radius, l => "burning=" + l.burning + " active=" + l.gameObject.activeInHierarchy);
                        return;
                    }
                    Liquid liq = Nearest(liquids, radius);
                    if (liq == null) { Out("  no puddle near"); return; }
                    liq.startBurning();
                    Out("  lit " + liq.name + "@" + Pos(liq.transform.position) + " burning=" + liq.burning);
                    return;
                }
                case "lightshare":
                {
                    // Light2D components drawing into the same Mesh (each should own one).
                    var byMesh = new Dictionary<Mesh, List<Light2D>>();
                    foreach (Light2D l in UnityEngine.Object.FindObjectsOfType<Light2D>(true))
                    {
                        if (l == null || l._mesh == null)
                            continue;
                        if (!byMesh.TryGetValue(l._mesh, out List<Light2D> owners))
                            byMesh[l._mesh] = owners = new List<Light2D>(2);
                        owners.Add(l);
                    }
                    int shared = 0;
                    foreach (KeyValuePair<Mesh, List<Light2D>> kv in byMesh)
                    {
                        if (kv.Value.Count < 2)
                            continue;
                        shared++;
                        var names = new List<string>();
                        foreach (Light2D l in kv.Value)
                            names.Add((l.transform.root != null ? l.transform.root.name + "/" : "") + l.name);
                        Out("  shared " + kv.Key.name + ": " + string.Join(", ", names.ToArray()));
                    }
                    Out("  " + byMesh.Count + " light meshes, " + shared + " shared");
                    return;
                }
                case "padsnap":
                {
                    // "padsnap": the running dream's state, one line per thing, positions relative to
                    // the pad so the games' lines diff: doors, lights, fired GameEvents, active
                    // creatures, sounds playing on the pad, the music.
                    Dreams d = Dreams.Instance;
                    Transform pad = d != null && d.dreamLocation != null ? d.dreamLocation.transform : null;
                    if (pad == null) { Out("  no dream pad"); return; }
                    Func<Transform, string> rel = t => t.name + "@" + Pos(t.position - pad.position);
                    foreach (Door dr in pad.GetComponentsInChildren<Door>(true))
                        if (dr != null) Out("  door " + rel(dr.transform) + " open=" + dr.opened + " on=" + dr.gameObject.activeInHierarchy);
                    foreach (Item it in pad.GetComponentsInChildren<Item>(true))
                        if (it != null && it.isLight) Out("  light " + rel(it.transform) + " isOn=" + it.isOn + " on=" + it.gameObject.activeInHierarchy);
                    foreach (GameEvents ge in pad.GetComponentsInChildren<GameEvents>(true))
                        if (ge != null && ge.fired) Out("  fired " + rel(ge.transform));
                    // Creatures near every player only: a client puts a body far from itself away
                    // (off screen) and shows it again when it comes near; the host keeps the scene's own.
                    var near = new List<Vector3>();
                    if (Player.Instance != null) near.Add(Player.Instance.transform.position);
                    foreach (RemotePlayerProxy rp in UnityEngine.Object.FindObjectsOfType<RemotePlayerProxy>())
                        if (rp != null) near.Add(rp.transform.position);
                    foreach (Character c in pad.GetComponentsInChildren<Character>(true))
                    {
                        if (c == null || !c.gameObject.activeInHierarchy) continue;
                        if (!near.TrueForAll(q => Flat(q, c.transform.position) <= ClientEntityInterpolationService.ClientInterestDistance - 100f)) continue;
                        CharBase cb = c.GetComponent<CharBase>();
                        Out("  char " + c.name + " alive=" + (cb == null || cb.alive));
                    }
                    var playing = new SortedDictionary<string, int>(StringComparer.Ordinal);
                    foreach (AudioSource src in pad.GetComponentsInChildren<AudioSource>(true))
                    {
                        if (src == null || !src.isPlaying || src.clip == null) continue;
                        playing.TryGetValue(src.clip.name, out int k);
                        playing[src.clip.name] = k + 1;
                    }
                    foreach (KeyValuePair<string, int> kv in playing)
                        Out("  sound " + kv.Key + " x" + kv.Value);
                    Controller ctl = Singleton<Controller>.Instance;
                    Out("  music " + (ctl != null ? ctl.musicTrack : "-") + " playing=" + (ctl != null && ctl.isPlayingMusic()));
                    Out("  padsnap done " + pad.name);
                    return;
                }
                case "events":
                {
                    // GameEvents under the current dream pad (or within a radius), numbered for "fire".
                    Dreams d = Dreams.Instance;
                    Transform pad = d != null && d.dreaming && d.dreamLocation != null ? d.dreamLocation.transform : null;
                    float radius = a.Length > 1 ? F(a[1]) : float.MaxValue;
                    _events.Clear();
                    foreach (GameEvents ge in UnityEngine.Object.FindObjectsOfType<GameEvents>(true))
                    {
                        if (ge == null)
                            continue;
                        if (pad != null ? !ge.transform.IsChildOf(pad) : Flat(p.transform.position, ge.transform.position) > radius)
                            continue;
                        _events.Add(ge);
                    }
                    for (int i = 0; i < _events.Count; i++)
                    {
                        GameEvents ge = _events[i];
                        var sb = new StringBuilder();
                        foreach (GameEvent e in ge.events)
                        {
                            if (e == null)
                                continue;
                            sb.Append(' ').Append(e.type);
                            if (!string.IsNullOrEmpty(e.Value))
                                sb.Append('=').Append(e.Value);
                            if (e.type == GameEvent.Type.gameObject)
                                sb.Append('/').Append(e.gameObjectModifyType);
                            else if (e.type == GameEvent.Type.modifyMainScript)
                                sb.Append('/').Append(e.mainScriptModify).Append(e.activeModifier ? "+" : "-");
                            else if (e.type == GameEvent.Type.tweenTime || e.type == GameEvent.Type.timeScale)
                                sb.Append('/').Append(e.magnitude.ToString("0.##", CultureInfo.InvariantCulture));
                            else if (e.type == GameEvent.Type.worldFlag)
                                sb.Append(e.activeModifier ? "+" : "-");
                        }
                        Out("  #" + i + " " + ge.name + "@" + Pos(ge.transform.position) + " fired=" + ge.fired
                            + " active=" + ge.gameObject.activeInHierarchy + " :" + sb);
                    }
                    Out("  " + _events.Count + " GameEvents" + (pad != null ? " on " + pad.name : ""));
                    return;
                }
                case "padtrig":
                {
                    // "padtrig": the dream pad's player-driven triggers, as a player sets them off:
                    // "area" volumes to walk into (world position), "use" objects to press E on
                    // (onActivate / onExamine / onTurnOn / onTurnOff), each with its first target.
                    Dreams d = Dreams.Instance;
                    Transform pad = d != null && d.dreamLocation != null ? d.dreamLocation.transform : null;
                    if (pad == null) { Out("  no dream pad"); return; }
                    int areas = 0, uses = 0;
                    foreach (EventTriggers ets in pad.GetComponentsInChildren<EventTriggers>(true))
                    {
                        if (ets == null || ets.eventTriggers == null) continue;
                        bool area = false, use = false;
                        foreach (EventTrigger et in ets.eventTriggers)
                        {
                            if (et == null || et.disabled) continue;
                            if (et.type == EventTrigger.Type.area) area = true;
                            if (et.type == EventTrigger.Type.onActivate || et.type == EventTrigger.Type.onExamine
                                || et.type == EventTrigger.Type.onTurnOn || et.type == EventTrigger.Type.onTurnOff)
                                use = true;
                        }
                        Vector3 w = ets.transform.position;
                        if (area && ets.reactsToPlayer && ets.GetComponent<Collider>() != null)
                        {
                            areas++;
                            Out("  area " + ets.name + " " + w.x.ToString("0.0", CultureInfo.InvariantCulture)
                                + " " + w.z.ToString("0.0", CultureInfo.InvariantCulture) + " active=" + ets.gameObject.activeInHierarchy);
                        }
                        if (use && ets.GetComponent<Item>() != null)
                        {
                            uses++;
                            Out("  use " + ets.name + " " + w.x.ToString("0.0", CultureInfo.InvariantCulture)
                                + " " + w.z.ToString("0.0", CultureInfo.InvariantCulture) + " active=" + ets.gameObject.activeInHierarchy);
                        }
                    }
                    Out("  " + areas + " areas, " + uses + " uses on " + pad.name);
                    return;
                }
                case "useat":
                {
                    // "useat <x> <z>": press E on the nearest Item to that point (a padtrig "use").
                    Vector3 at = new Vector3(F(a[1]), p.transform.position.y, F(a[2]));
                    Item best = null;
                    float bestD = 60f;
                    foreach (Item it in UnityEngine.Object.FindObjectsOfType<Item>())
                    {
                        if (it == null) continue;
                        float dd = Flat(at, it.transform.position);
                        if (dd < bestD) { bestD = dd; best = it; }
                    }
                    if (best == null) { Out("  nothing to use at " + Pos(at)); return; }
                    p.teleportTo(best.transform.position + new Vector3(30f, 0f, 0f), p.transform.rotation);
                    p.selectedObject = best.transform;
                    Out("  used " + best.name + "@" + Pos(best.transform.position) + " -> " + best.activate());
                    return;
                }
                case "traceoff":
                    // "traceoff <name>...": log who switches off scene objects of these names
                    // (a stack trace in the log at each disable), attached as they appear.
                    for (int i = 1; i < a.Length; i++)
                        TraceNames.Add(a[i]);
                    Out("  tracing " + string.Join(",", TraceNames));
                    return;
                case "firen":
                {
                    // "firen <name>": fire the dream pad's GameEvents of that object name (its own
                    // game's copy, so every game can be told to fire the same one).
                    Dreams d = Dreams.Instance;
                    Transform pad = d != null && d.dreamLocation != null ? d.dreamLocation.transform : null;
                    if (pad == null) { Out("  no dream pad"); return; }
                    string want = string.Join(" ", a, 1, a.Length - 1);
                    GameEvents hit = null;
                    foreach (GameEvents ge in pad.GetComponentsInChildren<GameEvents>(true))
                    {
                        if (ge == null || ge.name != want) continue;
                        if (hit == null || (hit.fired && !ge.fired)) hit = ge;
                    }
                    if (hit == null) { Out("  no GameEvents named " + want); return; }
                    hit.fire();
                    Out("  fired " + want + "@" + Pos(hit.transform.position - pad.position));
                    return;
                }
                case "fire":
                {
                    // Fire a listed GameEvents as its trigger, dialogue or cutscene would.
                    int i = int.Parse(a[1], CultureInfo.InvariantCulture);
                    if (i < 0 || i >= _events.Count || _events[i] == null) { Out("  no event #" + i + " (run events first)"); return; }
                    _events[i].fire();
                    Out("  fired #" + i + " " + _events[i].name);
                    return;
                }
                case "dlg":
                {
                    // The open dialogue: list its options, pick one ("dlg 0"), or click on ("dlg next").
                    DialogueWindow w = Singleton<UI>.Instance.dialogueWindow;
                    if (w == null || !w.opened) { Out("  no dialogue open"); return; }
                    if (a.Length > 1 && a[1] == "next")
                        AccessTools.Method(typeof(DialogueWindow), "onInstantClick").Invoke(w, null);
                    else if (a.Length > 1)
                    {
                        int i = int.Parse(a[1], CultureInfo.InvariantCulture);
                        if (i < 0 || i >= w.menuOptions.Count) { Out("  no option " + i); return; }
                        w.menuOptions[i].getClicked(force: true);
                    }
                    var sb = new StringBuilder();
                    for (int i = 0; i < w.menuOptions.Count; i++)
                        if (w.menuOptions[i] != null)
                            sb.Append(" [").Append(i).Append("] ").Append(w.menuOptions[i].textMesh != null ? w.menuOptions[i].textMesh.text : w.menuOptions[i].name);
                    Out("  dialogue " + (w.currentDialogue != null ? w.currentDialogue.name : "-") + " opened=" + w.opened
                        + " decision=" + w.needsDecision + " finished=" + w.boardFinished + " :" + sb);
                    return;
                }
                case "inv":
                {
                    // The pack and hotbar, the level and the recipes known.
                    var sb = new StringBuilder();
                    foreach (Inventory inv in new[] { p.Hotbar, p.Inventory })
                    {
                        sb.Append(inv == p.Hotbar ? " hotbar:" : " | pack:");
                        for (int i = 0; i < inv.slots.Count; i++)
                        {
                            InvItemClass it = inv.slots[i] != null ? inv.slots[i].invItem : null;
                            if (!InvItemClass.isNull(it))
                                sb.Append(' ').Append(it.type).Append('x').Append(it.amount);
                        }
                    }
                    Out("  xp=" + p.experience + " recipes=" + (p.recipes != null ? p.recipes.Count : 0) + sb);
                    return;
                }
                case "oven":
                {
                    // Make the nearest oven this player's home, as picking Cook in its first talk
                    // does (DialogueWindow.close: setExperienceMachine, which lights it).
                    var ovens = new List<ExperienceMachine>(UnityEngine.Object.FindObjectsOfType<ExperienceMachine>());
                    ExperienceMachine em = Nearest(ovens, a.Length > 1 ? F(a[1]) : 15f);
                    if (em == null) { Out("  no oven near"); return; }
                    p.setExperienceMachine(em);
                    Out("  home " + em.name + "@" + Pos(em.transform.position) + " lit=" + em.isOn);
                    return;
                }
                case "locs":
                {
                    // Every location of the world, loaded or not ("locs" for the crawl's route).
                    WorldGenerator wg = Singleton<WorldGenerator>.Instance;
                    int n = 0;
                    if (wg != null && wg.locations != null)
                        foreach (Location l in wg.locations)
                        {
                            if (l == null)
                                continue;
                            Out("  loc " + Core.getTrueLocationName(l.name) + "@" + Pos(l.transform.position)
                                + " base=" + l.playerBase + " outside=" + l.isOutsideLocation);
                            n++;
                        }
                    Out("  " + n + " locations chapter=" + (wg != null ? wg.chapterID : -1));
                    return;
                }
                case "npcs":
                    ListNear(Talkable(), a.Length > 1 ? F(a[1]) : 300f,
                        n => "dialogues=" + n.characterDialogue.dialogues.Count);
                    return;
                case "talk":
                case "talkall":
                {
                    // Walk through NPC dialogues as a player would: every option once (show each
                    // asked-for item, gossip, special options), a different branch at each decision on
                    // each talk. "talk <name> [radius]" one NPC, "talkall [radius]" every one near.
                    bool all = a[0] == "talkall";
                    float radius = a.Length > (all ? 1 : 2) ? F(a[all ? 1 : 2]) : 300f;
                    List<NPC> near = Talkable();
                    Vector3 at = p.transform.position;
                    _talkQueue.Clear();
                    _talked = 0;
                    foreach (NPC n in near)
                        if (Flat(at, n.transform.position) <= radius
                            && (all || string.Equals(n.name, a[1], StringComparison.OrdinalIgnoreCase)))
                            _talkQueue.Add(n);
                    _talkQueue.Sort((x, y) => Flat(at, x.transform.position).CompareTo(Flat(at, y.transform.position)));
                    if (!all && _talkQueue.Count > 1)
                        _talkQueue.RemoveRange(1, _talkQueue.Count - 1);
                    Out("  talk queue " + _talkQueue.Count + (_talkQueue.Count == 0 ? " (talkall done n=0)" : ""));
                    return;
                }
                case "pads":
                case "padexits":
                {
                    // "pads [radius]": the doors into location pads near (GameEvents with a
                    // transportToOutsideLocation step), numbered for "fire". "padexits": the ways
                    // out of the pad the player is in (returnToWorld steps).
                    bool exits = a[0] == "padexits";
                    OutsideLocations outs = Singleton<OutsideLocations>.Instance;
                    Transform pad = null;
                    if (exits && outs != null && outs.playerInOutsideLocation
                        && outs.spawnedLocations.TryGetValue(outs.currentLocationName, out Location cur) && cur != null)
                        pad = cur.transform;
                    if (exits && pad == null) { Out("  not in a pad"); return; }
                    float radius = a.Length > 1 ? F(a[1]) : 700f;
                    GameEvent.Type want = exits ? GameEvent.Type.returnToWorld : GameEvent.Type.transportToOutsideLocation;
                    _events.Clear();
                    foreach (GameEvents ge in UnityEngine.Object.FindObjectsOfType<GameEvents>(true))
                    {
                        if (ge == null || ge.events == null)
                            continue;
                        if (exits ? !ge.transform.IsChildOf(pad) : Flat(p.transform.position, ge.transform.position) > radius)
                            continue;
                        string to = null;
                        foreach (GameEvent e in ge.events)
                            if (e != null && e.type == want)
                                to = e.Value ?? "";
                        if (to == null)
                            continue;
                        Out("  #" + _events.Count + " " + ge.name + "@" + Pos(ge.transform.position) + " → " + to);
                        _events.Add(ge);
                    }
                    Out("  " + _events.Count + (exits ? " pad exits" : " pad doors"));
                    return;
                }
                case "leavepad":
                {
                    // Back to the world from the pad the player is in (GameEvent returnToWorld).
                    OutsideLocations outs = Singleton<OutsideLocations>.Instance;
                    if (outs == null || !outs.playerInOutsideLocation) { Out("  not in a pad"); return; }
                    string from = outs.currentLocationName;
                    outs.returnToWorld();
                    Out("  left pad " + from);
                    return;
                }
                case "talkreset":
                    _visited.Clear();
                    Out("  dialogue options forgotten");
                    return;
                case "talkpick":
                    // "talkpick <label part>": at each decision the talk takes an option whose label
                    // holds it when one is offered (the bunker key's insertKey); "talkpick" alone clears.
                    _talkPick = a.Length > 1 ? a[1] : null;
                    Out("  talk picks " + (_talkPick ?? "in turn"));
                    return;
                case "give":
                {
                    InvItemClass it = p.Inventory.addItemTypeToPlayer(a[1], a.Length > 2 ? int.Parse(a[2], CultureInfo.InvariantCulture) : 1, dropIfNoRoom: true);
                    Out("  give " + a[1] + " → " + (InvItemClass.isNull(it) ? "none" : it.type + "x" + it.amount));
                    return;
                }
                case "drop":
                {
                    // "drop <type>": throw the first stack of that item from the pack or hotbar on
                    // the ground, as the slot menu's Drop does (InvSlot.dropItem).
                    InvSlot slot = FindSlot(p, a[1]);
                    if (slot == null) { Out("  no " + a[1] + " carried"); return; }
                    string what = slot.invItem.type + "x" + slot.invItem.amount;
                    slot.dropItem();
                    Out("  dropped " + what + " at " + Pos(p.transform.position));
                    return;
                }
                case "stash":
                {
                    InvSlot slot = FindSlot(p, a[1]);
                    if (slot == null) { Out("  no " + a[1] + " carried"); return; }
                    var containers = new List<Item>();
                    foreach (Item item in UnityEngine.Object.FindObjectsOfType<Item>())
                        if (item.hasInventory && !item.isDroppedItem
                            && item.GetComponent<Inventory>()?.invType == Inventory.InvType.itemInv)
                            containers.Add(item);
                    Item target = Nearest(containers, a.Length > 2 ? F(a[2]) : 100f);
                    if (target == null) { Out("  no container near"); return; }
                    Inventory inventory = target.GetComponent<Inventory>();
                    Inventory previous = p.openedItemInventory;
                    try
                    {
                        p.openedItemInventory = inventory;
                        slot.transferItemAllToOpenedInv();
                    }
                    finally { p.openedItemInventory = previous; }
                    Out("  stash at " + target.name + "@" + Pos(target.transform.position) + " [" + Contents(inventory) + "]");
                    return;
                }
                case "pickup":
                {
                    // Pick up the nearest item lying on the ground (Item.getDroppedItem, a click on it).
                    var dropped = new List<Item>();
                    foreach (Item it in UnityEngine.Object.FindObjectsOfType<Item>())
                        if (it != null && it.isDroppedItem && it.GetComponent<Inventory>() != null
                            && it.GetComponent<Inventory>().slots.Count > 0 && !InvItemClass.isNull(it.GetComponent<Inventory>().slots[0].invItem))
                            dropped.Add(it);
                    Item item = Nearest(dropped, a.Length > 1 ? F(a[1]) : 30f);
                    if (item == null) { Out("  nothing on the ground near"); return; }
                    string what = item.GetComponent<Inventory>().slots[0].invItem.type + "x" + item.GetComponent<Inventory>().slots[0].invItem.amount;
                    Vector3 at = item.transform.position;
                    item.getDroppedItem();
                    Out("  picked up " + what + "@" + Pos(at));
                    return;
                }
                case "ground":
                {
                    // Items lying on the ground near.
                    var dropped = new List<Item>();
                    foreach (Item it in UnityEngine.Object.FindObjectsOfType<Item>())
                        if (it != null && it.isDroppedItem)
                            dropped.Add(it);
                    ListNear(dropped, a.Length > 1 ? F(a[1]) : 60f, it => Contents(it.GetComponent<Inventory>()));
                    return;
                }
                case "cont":
                case "loot":
                {
                    // "cont [radius]": the containers near and what is in them. "loot [radius]": take
                    // everything from the nearest one that has something (InvSlot.transferItemAllToPlayer).
                    bool take = a[0] == "loot";
                    var conts = new List<Item>();
                    foreach (Item it in UnityEngine.Object.FindObjectsOfType<Item>())
                        if (it != null && it.hasInventory && it.GetComponent<Inventory>() != null && (it.GetComponent<Inventory>().invType == Inventory.InvType.itemInv
                                || it.GetComponent<Inventory>().invType == Inventory.InvType.deathDrop)
                            && !it.isDroppedItem
                            && (!take || Contents(it.GetComponent<Inventory>()).Length > 0))
                            conts.Add(it);
                    float radius = a.Length > 1 ? F(a[1]) : 60f;
                    if (!take)
                    {
                        ListNear(conts, radius, it => "[" + Contents(it.GetComponent<Inventory>()) + "]");
                        return;
                    }
                    Item c = Nearest(conts, radius);
                    if (c == null) { Out("  no container with items near"); return; }
                    string before = Contents(c.GetComponent<Inventory>());
                    foreach (InvSlot s in c.GetComponent<Inventory>().slots)
                        if (s != null && !InvItemClass.isNull(s.invItem))
                            s.transferItemAllToPlayer();
                    Out("  looted " + c.name + "@" + Pos(c.transform.position) + " [" + before + "] → [" + Contents(c.GetComponent<Inventory>()) + "]");
                    return;
                }
                case "spectate":
                    // Same as pressing F4.
                    Spectator.SpectatorModeController.EnsureExists();
                    Spectator.SpectatorModeController.Instance.PressSpectateKey();
                    Out("  spectating=" + Spectator.SpectatorModeController.Instance.IsSpectating);
                    return;
                case "vision":
                {
                    // The vision lights (cone, circle, dot, flashlight) on this player and on the
                    // body the spectator follows: active, drawn, mesh, shape.
                    var spec = Spectator.SpectatorModeController.Instance;
                    Transform target = spec != null && spec.IsSpectating ? spec.FollowTarget : null;
                    Out("  spectating=" + (target != null ? target.name : "no"));
                    if (ModRuntime.Network != null)
                        foreach (var proxy in ModRuntime.Network.GetAllProxies())
                            if (proxy != null)
                            {
                                tk2dBaseSprite sp = proxy.GetComponent<tk2dBaseSprite>();
                                Out("  p" + proxy.PlayerId + " invisible=" + (proxy.CachedCharBase != null && proxy.CachedCharBase.invisible)
                                    + " alpha=" + (sp != null ? sp.color.a.ToString("0.##", CultureInfo.InvariantCulture) : "-")
                                    + " at " + Pos(proxy.transform.position));
                            }
                    foreach (var root in new[] { p.transform, target })
                    {
                        if (root == null) continue;
                        foreach (string n in new[] { "PlayerFOVLogic", "PlayerFOVLight", "PlayerFOVLightDot", "PlayerLightDot", "Flashlight" })
                        {
                            Transform t = null;
                            for (int i = 0; i < root.childCount && t == null; i++)
                                if (root.GetChild(i).name == n) t = root.GetChild(i);
                            Light2D l = t != null ? t.GetComponent<Light2D>() : null;
                            MeshRenderer mr = t != null ? t.GetComponent<MeshRenderer>() : null;
                            MeshFilter mf = t != null ? t.GetComponent<MeshFilter>() : null;
                            Out("  " + root.name + "/" + n + (t == null ? " missing" :
                                " active=" + t.gameObject.activeInHierarchy
                                + " light=" + (l != null && l.enabled)
                                + " drawn=" + (mr != null && mr.enabled)
                                + " visible=" + (mr != null && mr.isVisible)
                                + " verts=" + (mf != null && mf.sharedMesh != null ? mf.sharedMesh.vertexCount : -1)
                                + " r=" + (l != null ? l.LightRadius.ToString("0.#", CultureInfo.InvariantCulture) : "-")
                                + " ang=" + (l != null ? l.LightConeAngle.ToString("0", CultureInfo.InvariantCulture) : "-")
                                + " layer=" + t.gameObject.layer
                                + " rot=" + t.eulerAngles.ToString("0")
                                + " pos=" + Pos(t.position) + " y=" + t.position.y.ToString("0", CultureInfo.InvariantCulture)
                                + " lightsPlayer=" + (l != null && l.lightsPlayer)));
                        }
                    }
                    return;
                }
                case "feeder":
                {
                    // "feeder [click|repair]": nearest hideout well, its daily water state, a
                    // click through Feeder.onClick or repair through vanilla construction.
                    Feeder best = null;
                    float bestD = float.MaxValue;
                    foreach (Feeder f in WorldQueryHelper.GetCachedSceneComponents<Feeder>())
                    {
                        if (f == null) continue;
                        float d = Flat(p.transform.position, f.transform.position);
                        if (d < bestD) { bestD = d; best = f; }
                    }
                    if (best == null) { Out("  no feeder near"); return; }
                    if (a.Length > 1 && a[1] == "click") best.onClick();
                    if (a.Length > 1 && a[1] == "repair" && !best.isEnabled)
                        best.GetComponent<Constructible>()?.construct(manual: false, forceOption: 0);
                    Out($"  feeder at {Pos(best.transform.position)} active={best.Active} enabled={best.isEnabled} d={bestD:F0}");
                    return;
                }
                case "bags":
                {
                    // "bags [radius]": death bags near, their network id and contents.
                    float radius = a.Length > 1 ? F(a[1]) : 400f;
                    int n = 0;
                    foreach (DeathDrop dd in UnityEngine.Object.FindObjectsOfType<DeathDrop>(true))
                    {
                        if (dd == null) continue;
                        float d = Flat(p.transform.position, dd.transform.position);
                        if (d > radius) continue;
                        Out($"  bag at {Pos(dd.transform.position)} id={DeathBagNetworkId.GetBagId(dd.gameObject)} active={dd.gameObject.activeInHierarchy} [{Contents(dd.GetComponent<Inventory>())}]");
                        n++;
                    }
                    Out($"  {n} bag(s) within {radius:F0}");
                    return;
                }
                case "gen":
                {
                    // "gen [radius]": generators near, their on/fuel state.
                    float radius = a.Length > 1 ? F(a[1]) : 200f;
                    int n = 0;
                    IList<Generator> gens = ListTracker<Generator>.GetAll();
                    for (int i = 0; i < gens.Count; i++)
                    {
                        Generator g = gens[i];
                        if (g == null) continue;
                        float d = Flat(p.transform.position, g.transform.position);
                        if (d > radius) continue;
                        Out($"  gen at {Pos(g.transform.position)} on={g.isOn} fuel={g.fuel:F1} low={g.lowPower} d={d:F0}");
                        n++;
                    }
                    Out($"  {n} generator(s) within {radius:F0}");
                    return;
                }
                case "porter":
                {
                    if (a.Length > 2 && a[1] == "deliver")
                    {
                        if (net.Role != NetworkRole.Host) { Out("  host only"); return; }
                        foreach (Location source in WorldQueryHelper.GetCachedSceneComponents<Location>())
                        {
                            if (source == null || source.porterDeliveryPosition == null
                                || source.name.IndexOf(a[2], StringComparison.OrdinalIgnoreCase) < 0)
                                continue;
                            source.transportAllItemsToCurrentHideout();
                            Out("  requested delivery from " + source.name);
                            return;
                        }
                        Out("  no source hideout");
                        return;
                    }

                    int n = 0;
                    foreach (Inventory inv in WorldQueryHelper.GetCachedSceneComponents<Inventory>())
                    {
                        if (inv == null || inv.name.IndexOf("porterPackage", StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        Out($"  package at {Pos(inv.transform.position)} active={inv.gameObject.activeInHierarchy} slots={inv.slots.Count} [{Contents(inv)}]");
                        n++;
                    }
                    Out($"  {n} porter package(s)");
                    return;
                }
                case "corpses":
                    // Bodies left by players down until morning or the dream's end, and their bags.
                    foreach (string line in Players.PlayerCorpses.Describe())
                        Out("  " + line);
                    Out("  bags: " + UnityEngine.Object.FindObjectsOfType<DeathDrop>().Length);
                    return;
                case "save":
                    Singleton<SaveManager>.Instance.Save(doJson: true, doSaveProfile: true, force: true, forceSaveStatic: false,
                        showSavingIndicator: true, closeAndOpenStadiaSave: false);
                    Out("  saved day " + Singleton<Controller>.Instance.day);
                    return;
                case "chapter":
                {
                    // The bunker's leave event: save, then the next chapter (GameEvent transportPlayerToObject).
                    int ch = int.Parse(a[1], CultureInfo.InvariantCulture);
                    Singleton<SaveManager>.Instance.Save(doJson: true, doSaveProfile: true, force: true, forceSaveStatic: false,
                        showSavingIndicator: true, closeAndOpenStadiaSave: false);
                    Singleton<Controller>.Instance.generateChapter(ch, generateSave: true, loadChapterSave: true);
                    Out("  generateChapter " + ch);
                    return;
                }
                case "vsync":
                {
                    // A window parked on a hidden workspace gets no frame callbacks: with vsync on, a
                    // Wine client presents once a second. "vsync 0" frees it, capped at 60.
                    int v = int.Parse(a[1], CultureInfo.InvariantCulture);
                    QualitySettings.vSyncCount = v;
                    Application.targetFrameRate = v == 0 ? 60 : -1;
                    Out("  vSyncCount=" + QualitySettings.vSyncCount + " targetFrameRate=" + Application.targetFrameRate);
                    return;
                }
                case "say":
                    Out("  " + string.Join(" ", a, 1, a.Length - 1));
                    return;
                case "setname":
                    if (ModConfig.PlayerName != null)
                        ModConfig.PlayerName.Value = string.Join(" ", a, 1, a.Length - 1);
                    Out("  name=" + PlayerNames.LocalName());
                    return;
                case "namestyle":
                    if (a.Length > 1)
                        Nameplates.StyleIndex = int.Parse(a[1], CultureInfo.InvariantCulture);
                    Out("  style " + Nameplates.StyleIndex + " = " + Nameplates.Styles[Mathf.Clamp(Nameplates.StyleIndex, 0, Nameplates.Styles.Length - 1)].Label);
                    return;
                case "voicetone":
                {
                    // "voicetone [sec] [walkie]": send a 440 Hz tone as if talking (no mic needed).
                    float sec = a.Length > 1 ? float.Parse(a[1], CultureInfo.InvariantCulture) : 2f;
                    Audio.VoiceChatService.SendTestTone(sec, a.Length > 2 && a[2] == "walkie");
                    Out("  sending a tone for " + sec.ToString(CultureInfo.InvariantCulture) + " s");
                    return;
                }
                case "voice":
                    Out("  " + Audio.VoiceChatService.Describe());
                    return;
                case "radio":
                    // "radio on|off": the walkie's knob.
                    Audio.VoiceChatService.SetRadioPower(a.Length < 2 || a[1] != "off");
                    Out("  " + Audio.VoiceChatService.Describe());
                    return;
                case "battery":
                {
                    // "battery <percent>": set the carried walkie's charge.
                    InvItemClass w = p.Inventory.getItemInPlayer(Config.ModConfig.WalkieItemName?.Value ?? "walkie_talkie");
                    if (InvItemClass.isNull(w)) { Out("  no walkie carried"); return; }
                    w.durability = w.baseClass.maxDurability * float.Parse(a[1], CultureInfo.InvariantCulture) / 100f;
                    w.refresh();
                    Out("  walkie charge " + w.durability.ToString("0.0", CultureInfo.InvariantCulture) + "/" + w.baseClass.maxDurability.ToString("0", CultureInfo.InvariantCulture));
                    return;
                }
                case "names":
                {
                    var sb = new StringBuilder("  me=p" + net.LocalPlayerId + " '" + PlayerNames.Shown(net.LocalPlayerId) + "'");
                    foreach (RemotePlayerProxy proxy in net.EnumerateRemoteProxies())
                    {
                        if (proxy == null)
                            continue;
                        GameObject plate = GameObject.Find("YokWare_Name_p" + proxy.PlayerId);
                        sb.Append(" | p" + proxy.PlayerId + " '" + PlayerNames.Shown(proxy.PlayerId) + "' insight="
                            + (Player.Instance != null && Player.Instance.isInSight(proxy.transform))
                            + " plate=" + (plate != null ? plate.GetComponent<tk2dTextMesh>().text + "@" + plate.GetComponent<tk2dTextMesh>().color.a.ToString("F2") : "none"));
                    }
                    Out(sb.ToString());
                    return;
                }
                case "quit":
                    Out("  quitting");
                    Application.Quit();
                    return;
                default:
                    Out("  unknown command");
                    return;
            }
        }

        /// <summary>The first pack or hotbar slot holding an item of that type.</summary>
        private static InvSlot FindSlot(Player p, string type)
        {
            foreach (Inventory inv in new[] { p.Inventory, p.Hotbar })
                foreach (InvSlot s in inv.slots)
                    if (s != null && !InvItemClass.isNull(s.invItem)
                        && string.Equals(s.invItem.type, type, StringComparison.OrdinalIgnoreCase))
                        return s;
            return null;
        }

        private static string Contents(Inventory inv)
        {
            if (inv == null)
                return "";
            var sb = new StringBuilder();
            foreach (InvSlot s in inv.slots)
                if (s != null && !InvItemClass.isNull(s.invItem))
                    sb.Append(sb.Length > 0 ? " " : "").Append(s.invItem.type).Append('x').Append(s.invItem.amount);
            return sb.ToString();
        }

        /// <summary>Living NPCs in the loaded world that have something to say.</summary>
        private static List<NPC> Talkable()
        {
            var list = new List<NPC>();
            foreach (NPC n in UnityEngine.Object.FindObjectsOfType<NPC>())
            {
                if (n == null || n.characterDialogue == null || !n.wantsToTalk || !n.gameObject.activeInHierarchy)
                    continue;
                CharBase cb = n.GetComponent<CharBase>();
                if (cb != null && !cb.alive)
                    continue;
                list.Add(n);
            }
            return list;
        }

        /// <summary>One click of the running talk ("talk" / "talkall"), every 0.35 s.</summary>
        private static void TalkTick(float now)
        {
            Player p = Player.Instance;
            DialogueWindow w = Singleton<UI>.Instance.dialogueWindow;
            if (_talking == null)
            {
                if (w.opened)
                    return; // someone else's dialogue (a cutscene's) still up
                while (_talkQueue.Count > 0 && _talking == null)
                {
                    NPC next = _talkQueue[0];
                    _talkQueue.RemoveAt(0);
                    if (next != null && next.wantsToTalk && next.gameObject.activeInHierarchy)
                        _talking = next;
                }
                if (_talking == null)
                {
                    TalkDone();
                    return;
                }
                // A player already standing at it talks from there: the teleport's spot can be on
                // the far side of a talking door (the bunker's), inside its walk-through trigger.
                if (Flat(p.transform.position, _talking.transform.position) > 120f)
                    p.teleportTo(_talking.transform.position + new Vector3(12f, 0f, 0f), p.transform.rotation);
                GiveAsked(p, _talking);
                _talkAt = now;
                _talkSteps = 0;
                _talked++;
                Out("  talk " + _talking.name + "@" + Pos(_talking.transform.position));
                _talking.talkTo();
                return;
            }
            if (!w.opened)
            {
                if (_talkSteps == 0 && now - _talkAt < 4f)
                    return; // the window tweens open
                Out("  talk " + (_talking != null ? _talking.name : "?") + " ended after " + _talkSteps + " clicks");
                _talking = null;
                if (_talkQueue.Count == 0)
                    TalkDone();
                return;
            }
            _talkSteps++;
            if (_talkSteps > 200 || now - _talkAt > 150f)
            {
                Out("  talk " + _talking.name + " stuck in " + (w.currentDialogue != null ? w.currentDialogue.name : "menu") + ", closing");
                w.close();
                _talking = null;
                if (_talkQueue.Count == 0)
                    TalkDone();
                return;
            }
            if (p.inShop)
            {
                w.closeTrade();
                return;
            }
            if (w.displayingDialogue)
            {
                if (w.needsDecision && w.boardFinished && w.menuOptions.Count > 0)
                {
                    string key = _talking.name + "|" + (w.currentDialogue != null ? w.currentDialogue.name : "?");
                    _decisionTurns.TryGetValue(key, out int turn);
                    _decisionTurns[key] = turn + 1;
                    int pick = turn % w.menuOptions.Count;
                    if (_talkPick != null)
                        for (int oi = 0; oi < w.menuOptions.Count; oi++)
                            if (Label(w.menuOptions[oi]).IndexOf(_talkPick, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                pick = oi;
                                break;
                            }
                    Out("  decision " + key + " → " + pick + "/" + w.menuOptions.Count + " " + Label(w.menuOptions[pick]));
                    w.menuOptions[pick].getClicked(force: true);
                    return;
                }
                AccessTools.Method(typeof(DialogueWindow), "onInstantClick").Invoke(w, null);
                return;
            }
            // The options menu, or the "show item" list.
            Button exit = null;
            foreach (Button b in w.menuOptions)
            {
                if (b == null)
                    continue;
                string fn = b.function ?? "";
                if (fn == "exitDialogue" || fn == "exitItemsDialogue")
                {
                    exit = b;
                    continue;
                }
                if (fn == "showTrading")
                    continue;
                string key = _talking.name + "|" + fn + "|" + Label(b);
                if (!_visited.Add(key))
                    continue;
                Out("  option " + key);
                b.getClicked(force: true);
                return;
            }
            if (exit != null)
                exit.getClicked(force: true);
            else
                w.close();
        }

        private static void TalkDone() => Out("  talkall done n=" + _talked);

        private static string Label(Button b)
        {
            DialogueButton db = b.GetComponent<DialogueButton>();
            if (db != null && !string.IsNullOrEmpty(db.destDialogueName))
                return db.destDialogueName;
            return b.textMesh != null ? b.textMesh.text : b.name;
        }

        /// <summary>Hand the speaker one of every item the NPC's "show item" dialogues ask for.</summary>
        private static void GiveAsked(Player p, NPC n)
        {
            foreach (CharacterDialogue.Dialogue d in n.characterDialogue.dialogues)
            {
                if (d == null || d.type != CharacterDialogue.Dialogue.Type.item || d.disabled || string.IsNullOrEmpty(d.itemType))
                    continue;
                if (p.Inventory.getItemInPlayer(d.itemType) != null)
                    continue;
                if (Singleton<ItemsDatabase>.Instance.getItem(d.itemType, instantiate: false) == null)
                    continue;
                try
                {
                    p.Inventory.addItemTypeToPlayer(d.itemType, 1, dropIfNoRoom: true);
                    Out("  gave " + d.itemType + " for " + n.name);
                }
                catch (Exception ex)
                {
                    Out("  give " + d.itemType + " failed: " + ex.Message);
                }
            }
        }

        private static void Status(LanNetworkManager net)
        {
            Player p = Player.Instance;
            Controller c = Singleton<Controller>.Instance;
            string loc = p.whereAmI != null && p.whereAmI.bigLocation != null ? p.whereAmI.bigLocation.name : "-";
            var sb = new StringBuilder();
            sb.Append("  role=").Append(net.Role).Append(" id=").Append(net.LocalPlayerId)
                .Append(" pos=").Append(Pos(p.transform.position)).Append(" loc=").Append(loc)
                .Append(" hp=").Append(Mathf.RoundToInt(p.health)).Append('/').Append(Mathf.RoundToInt(p.maxHealth))
                .Append(" alive=").Append(p.alive).Append(DeathStateTracker.LocalNightDeath ? " nightDead" : "")
                .Append(" day=").Append(c != null ? c.day : -1).Append(" time=").Append(c != null ? c.CurrentTime : -1)
                .Append(" dream=").Append(DreamSyncManager.IsDreamActive)
                .Append(" clockOn=").Append(c != null && c.DoUpdateTime)
                .Append(" timeScale=").Append(Time.timeScale.ToString("0.##", CultureInfo.InvariantCulture))
                .Append(" inOutsideLoc=").Append(Singleton<OutsideLocations>.Instance != null && Singleton<OutsideLocations>.Instance.playerInOutsideLocation)
                .Append(" afterNight=").Append(c != null && c.isAfterNight)
                .Append(" ward=").Append(p.effects != null && p.effects.hasEffectType(CharacterEffectType.shadowWard))
                .Append(" villagersAway=").Append(NightVillage.Away)
                .Append(" scene=").Append(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name)
                .Append(" ending=").Append(EpilogueNetHandlers.IsLocalInEpilogue())
                .Append(" grid=").Append(Singleton<WorldGrid>.Instance != null && Singleton<WorldGrid>.Instance.currentGrid != null ? Singleton<WorldGrid>.Instance.currentGrid.name : "-");
            NightScenarios ns = Singleton<NightScenarios>.Instance;
            NightScenario sc = ns != null ? ns.currentScenario : null;
            sb.Append(" scenario=").Append(sc != null ? sc.name : "-")
                .Append(" event=").Append(sc != null && sc.currentEvent != null ? sc.currentEvent.name : "-")
                .Append(" home=").Append(p.experienceMachine != null ? Pos(p.experienceMachine.transform.position) + (p.experienceMachine.isOn ? " lit" : " unlit") : "-");
            foreach (RemotePlayerProxy proxy in net.GetAllProxies())
                if (proxy != null)
                    sb.Append(" | p").Append(proxy.PlayerId).Append('@').Append(Pos(proxy.transform.position))
                        .Append(" hp%=").Append(proxy.RemoteHealthPct)
                        .Append(proxy.CachedCharBase != null && !proxy.CachedCharBase.alive ? " dead" : "")
                        .Append(proxy.RemoteInEpilogue ? " ending" : "");
            Out(sb.ToString());
        }

        /// <summary>Distance on the ground plane (Darkwood's height axis is not the walking plane).</summary>
        private static float Flat(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private static T Nearest<T>(IList<T> items, float radius) where T : Component
        {
            Vector3 at = Player.Instance.transform.position;
            T best = null;
            float bestD = radius;
            for (int i = 0; i < items.Count; i++)
            {
                T it = items[i];
                if (it == null)
                    continue;
                float d = Flat(at, it.transform.position);
                if (d < bestD)
                {
                    bestD = d;
                    best = it;
                }
            }
            return best;
        }

        private static void ListNear<T>(IList<T> items, float radius, Func<T, string> describe) where T : Component
        {
            Vector3 at = Player.Instance.transform.position;
            int shown = 0;
            for (int i = 0; i < items.Count && shown < 40; i++)
            {
                T it = items[i];
                if (it == null)
                    continue;
                float d = Flat(at, it.transform.position);
                if (d > radius)
                    continue;
                Out("  " + it.name + "@" + Pos(it.transform.position) + " d=" + d.ToString("0.0", CultureInfo.InvariantCulture)
                    + " " + describe(it));
                shown++;
            }
            if (shown == 0)
                Out("  none within " + radius);
        }

        private static string Pos(Vector3 v)
            => v.x.ToString("0.0", CultureInfo.InvariantCulture) + "," + v.z.ToString("0.0", CultureInfo.InvariantCulture);

        private static void Out(string line)
        {
            ModLog.Event(LogCat.Core, "[Pilot] " + line);
            try
            {
                File.AppendAllText(Path.Combine(Dir, "out.txt"),
                    DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + line + "\n");
            }
            catch (IOException) { }
        }
    }

    /// <summary>Pilot runs only: notes each sound started, for "audio" / "audiodump".</summary>
    [HarmonyPatch(typeof(AudioController), nameof(AudioController.PlayAudioItem))]
    internal static class PilotAudioTap
    {
        private static bool Prepare() => TestPilot.Active;

        private static void Postfix(AudioItem sndItem, Vector3 worldPosition, AudioObject __result)
        {
            if (sndItem == null)
                return;
            TestPilot.NoteSound(sndItem.Name, __result != null ? __result.transform.position : worldPosition);
        }
    }

    /// <summary>Pilot "traceoff": logs who switched this object off.</summary>
    internal sealed class PilotDisableTracer : MonoBehaviour
    {
        private void OnDisable()
        {
            if (!gameObject.activeSelf)
                ModLog.Event(LogCat.Session, "[Pilot] traceoff " + name + "@" + transform.position
                    + " switched off:\n" + Environment.StackTrace);
        }
    }
}
