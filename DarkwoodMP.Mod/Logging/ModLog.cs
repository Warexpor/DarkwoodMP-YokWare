using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using DWMPHorde.Config;
using UnityEngine;

namespace DWMPHorde.Logging
{
    /// <summary>
    /// Central logging facade. Default <see cref="LogPreset.Trace"/> = full logging
    /// (all categories + high-freq). Set Public in config for quiet play.
    /// </summary>
    public static class ModLog
    {
        private static IModLogger _log;
        private static LogLevel _minLevel = LogLevel.Trace;
        private static LogPreset _preset = LogPreset.Trace;
        private static readonly bool[] _catEvent = new bool[16];
        private static readonly bool[] _catTrace = new bool[16];
        private static bool _redactPaths = true;
        private static bool _redactIps = true;
        private static bool _includeStacks;
        private static float _defaultRateSec = 1f;

        private static readonly Dictionary<string, float> _rateLast = new Dictionary<string, float>(64);
        // Lines dropped per key since the last one that went out; reported on the next emitted line.
        private static readonly Dictionary<string, int> _rateSuppressed = new Dictionary<string, int>(64);
        private const int RateCap = 256;

        /// <summary>Must match <see cref="LogCat"/> order and count.</summary>
        private static readonly string[] CatTags =
        {
            "[YokWare]",
            "[YokWare/Net]",
            "[YokWare/Session]",
            "[YokWare/Combat]",
            "[YokWare/Entity]",
            "[YokWare/Phys]",
            "[YokWare/Loot]",
            "[YokWare/World]",
            "[YokWare/AI]",
            "[YokWare/Dream]",
            "[YokWare/Death]",
            "[YokWare/Audio]",
            "[YokWare/UI]",
            "[YokWare/Save]"
        };

        public static LogPreset CurrentPreset => _preset;
        public static LogLevel MinLevel => _minLevel;

#if MELONLOADER
        /// <summary>This loader's log file, relative to the game folder.</summary>
        public const string LoaderLogPath = "MelonLoader/Latest.log";
        /// <summary>This loader's config file, relative to the game folder.</summary>
        public const string ConfigPathHint = "UserData/YokWare/" + PluginInfo.Guid + ".cfg";
#else
        /// <summary>This loader's log file, relative to the game folder.</summary>
        public const string LoaderLogPath = "BepInEx/LogOutput.log";
        /// <summary>This loader's config file, relative to the game folder.</summary>
        public const string ConfigPathHint = "BepInEx/config/" + PluginInfo.Guid + ".cfg";
#endif

        public static void Init(IModLogger log)
        {
            _log = log;
            ApplyConfig();
        }

        /// <summary>The least detail any install logs (a lower configured preset is raised to it).</summary>
        public const LogPreset MinPreset = LogPreset.Dev;

        /// <summary>Re-read config values into live filters.</summary>
        public static void ApplyConfig()
        {
            _preset = ModConfig.GetLogPreset();
            _minLevel = ModConfig.GetLogMinLevel();
            _redactPaths = ModConfig.LogRedactPaths == null || ModConfig.LogRedactPaths.Value;
            _redactIps = ModConfig.LogRedactIPs == null || ModConfig.LogRedactIPs.Value;
            _includeStacks = ModConfig.LogIncludeStacks != null && ModConfig.LogIncludeStacks.Value;
            _defaultRateSec = ModConfig.LogRateLimitSeconds != null
                ? Mathf.Max(0.1f, ModConfig.LogRateLimitSeconds.Value)
                : 1f;

            // Legacy VerboseLogging forces Trace when preset is still Public
            if (ModConfig.VerboseLogging != null && ModConfig.VerboseLogging.Value
                && _preset == LogPreset.Public)
            {
                _preset = LogPreset.Trace;
            }

            // Every install logs at Dev at least, whatever its config says: a player's bug report
            // arrives as the log they already have, and Public/Support left out the steps that
            // show what happened (a scripted spawn, a night scene's trigger). Trace stays opt-in
            // (high-frequency dumps that cost frame time).
            if (_preset < MinPreset)
                _preset = MinPreset;

            // Bridge old gates that still check ModRuntime.VerboseLogging.
            // Dev + LogMinLevel=Trace used to flip this on and flood Entity dumps on
            // the client only (host does not ApplySnapshot) → dual-box FPS crater.
            // High-freq dumps: Trace preset only. Dev still gets LegacyRateLimited Events.
            ModRuntime.VerboseLogging = _preset == LogPreset.Trace;

            Array.Clear(_catEvent, 0, _catEvent.Length);
            Array.Clear(_catTrace, 0, _catTrace.Length);

            switch (_preset)
            {
                case LogPreset.Public:
                    // Quiet playtest: session lifecycle only
                    EnableEvent(LogCat.Core, LogCat.Network, LogCat.Session, LogCat.Dream, LogCat.Death, LogCat.Save);
                    break;
                case LogPreset.Support:
                    // Bug reports: add world simulation categories without full Trace spam
                    EnableEvent(LogCat.Core, LogCat.Network, LogCat.Session, LogCat.Dream, LogCat.Death, LogCat.Save,
                        LogCat.Combat, LogCat.Entity, LogCat.World, LogCat.Container);
                    break;
                case LogPreset.Dev:
                    for (int i = 0; i < CatTags.Length; i++)
                        _catEvent[i] = true;
                    break;
                case LogPreset.Trace:
                    for (int i = 0; i < CatTags.Length; i++)
                    {
                        _catEvent[i] = true;
                        _catTrace[i] = true;
                    }
                    _minLevel = LogLevel.Trace;
                    break;
            }

            ParseExtraCategories(ModConfig.LogExtraCategories?.Value, eventLevel: true);
            ParseExtraCategories(ModConfig.LogTraceCategories?.Value, eventLevel: false);

            // Dual-box entity diagnosis: Entity/Combat/AI Trace without full Trace preset flood.
            if (ModConfig.IsVerboseEntitySync)
            {
                EnableEvent(LogCat.Entity, LogCat.Combat, LogCat.AI, LogCat.Death);
                int e = (int)LogCat.Entity;
                int c = (int)LogCat.Combat;
                int a = (int)LogCat.AI;
                int d = (int)LogCat.Death;
                if (e >= 0 && e < _catTrace.Length) _catTrace[e] = true;
                if (c >= 0 && c < _catTrace.Length) _catTrace[c] = true;
                if (a >= 0 && a < _catTrace.Length) _catTrace[a] = true;
                if (d >= 0 && d < _catTrace.Length) _catTrace[d] = true;
                if (_minLevel < LogLevel.Trace)
                    _minLevel = LogLevel.Trace;
            }
        }

        private static void EnableEvent(params LogCat[] cats)
        {
            foreach (var c in cats)
            {
                int i = (int)c;
                if (i >= 0 && i < _catEvent.Length)
                    _catEvent[i] = true;
            }
        }

        private static void ParseExtraCategories(string raw, bool eventLevel)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Equals("none", StringComparison.OrdinalIgnoreCase))
                return;
            foreach (var part in raw.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (Enum.TryParse(part.Trim(), true, out LogCat cat))
                {
                    int i = (int)cat;
                    if (i < 0 || i >= _catEvent.Length) continue;
                    if (eventLevel) _catEvent[i] = true;
                    else _catTrace[i] = true;
                }
            }
        }

        public static void ResetRateLimits()
        {
            _rateLast.Clear();
            _rateSuppressed.Clear();
            lock (_swallowed)
                _swallowed.Clear();
        }

        /// <summary>Call site (file:line) → how often its catch has swallowed an exception this session.</summary>
        private static readonly Dictionary<string, int> _swallowed = new Dictionary<string, int>(16);

        /// <summary>
        /// An exception a catch block carries on past. The first one per call site is logged with
        /// its stack, later ones only as a count at 10, 100, 1000…, so a fault a catch hides
        /// still shows in the log without flooding it. Safe off the main thread.
        /// </summary>
        public static void Swallowed(Exception ex,
            [CallerFilePath] string file = "", [CallerLineNumber] int line = 0, [CallerMemberName] string member = "")
        {
            string site = Path.GetFileName(file) + ":" + line;
            int n;
            lock (_swallowed)
            {
                _swallowed.TryGetValue(site, out n);
                _swallowed[site] = ++n;
            }
            if (n == 1)
                Write(LogCat.Core, LogLevel.Warn, "[Swallowed] " + site + " " + member + ": " + ex);
            else if (n == 10 || n == 100 || n == 1000 || n == 10000)
                Write(LogCat.Core, LogLevel.Warn, "[Swallowed] " + site + " " + member + " x" + n
                    + ": " + ex?.GetType().Name + ": " + ex?.Message);
        }

        public static bool IsEnabled(LogCat cat, LogLevel level)
        {
            if (_log == null) return false;
            if (level > _minLevel) return false;
            if (level <= LogLevel.Warn) return true; // Error/Warn always on
            int i = (int)cat;
            if (i < 0 || i >= _catEvent.Length) return false;
            if (level == LogLevel.Trace)
                return _catTrace[i] || _preset == LogPreset.Trace;
            return _catEvent[i];
        }

        public static bool IsTrace(LogCat cat) => IsEnabled(cat, LogLevel.Trace);
        public static bool IsEvent(LogCat cat) => IsEnabled(cat, LogLevel.Event);

        public static void Event(LogCat cat, string message) => Write(cat, LogLevel.Event, message);
        public static void Info(LogCat cat, string message) => Write(cat, LogLevel.Info, message);
        public static void Warn(LogCat cat, string message) => Write(cat, LogLevel.Warn, message);
        public static void Error(LogCat cat, string message) => Write(cat, LogLevel.Error, message);

        public static void Error(LogCat cat, string message, Exception ex)
        {
            if (ex == null)
            {
                Error(cat, message);
                return;
            }
            string msg = message + " | " + ex.GetType().Name + ": " + ex.Message;
            if (_includeStacks || _preset == LogPreset.Trace || _preset == LogPreset.Dev)
                msg += "\n" + ex;
            Write(cat, LogLevel.Error, msg);
        }

        public static void Trace(LogCat cat, string message) => Write(cat, LogLevel.Trace, message);

        public static void Trace(LogCat cat, Func<string> messageFactory)
        {
            if (!IsEnabled(cat, LogLevel.Trace) || messageFactory == null) return;
            Write(cat, LogLevel.Trace, messageFactory());
        }

        public static void Event(LogCat cat, Func<string> messageFactory)
        {
            if (!IsEnabled(cat, LogLevel.Event) || messageFactory == null) return;
            Write(cat, LogLevel.Event, messageFactory());
        }

        public static void TraceRate(LogCat cat, string key, string message, float minIntervalSec = -1f)
        {
            if (!IsEnabled(cat, LogLevel.Trace)) return;
            if (!PassRate(key, minIntervalSec, out int suppressed)) return;
            Write(cat, LogLevel.Trace, message + SuppressedSuffix(suppressed));
        }

        public static void TraceRate(LogCat cat, string key, Func<string> messageFactory, float minIntervalSec = -1f)
        {
            if (!IsEnabled(cat, LogLevel.Trace) || messageFactory == null) return;
            if (!PassRate(key, minIntervalSec, out int suppressed)) return;
            Write(cat, LogLevel.Trace, messageFactory() + SuppressedSuffix(suppressed));
        }

        /// <summary>Trace line from an interpolated string, formatted only when Trace is on for <paramref name="cat"/>.</summary>
        public static void Trace(LogCat cat,
            [System.Runtime.CompilerServices.InterpolatedStringHandlerArgument("cat")] TraceLogHandler message)
        {
            if (!message.Enabled) return;
            Write(cat, LogLevel.Trace, message.ToStringAndClear());
        }

        /// <summary>Rate-limited trace from an interpolated string; nothing is formatted while Trace is off.</summary>
        public static void TraceRate(LogCat cat, string key,
            [System.Runtime.CompilerServices.InterpolatedStringHandlerArgument("cat")] TraceLogHandler message,
            float minIntervalSec = -1f)
        {
            if (!message.Enabled) return;
            if (!PassRate(key, minIntervalSec, out int suppressed)) return;
            Write(cat, LogLevel.Trace, message.ToStringAndClear() + SuppressedSuffix(suppressed));
        }

        /// <summary>
        /// Rate-limited trace keyed by <paramref name="keyPrefix"/> + <paramref name="keyId"/> (one key per
        /// entity); the key is only built while Trace is on.
        /// </summary>
        public static void TraceRate(LogCat cat, string keyPrefix, long keyId, string message, float minIntervalSec = -1f)
        {
            if (!IsEnabled(cat, LogLevel.Trace)) return;
            if (!PassRate(keyPrefix + keyId, minIntervalSec, out int suppressed)) return;
            Write(cat, LogLevel.Trace, message + SuppressedSuffix(suppressed));
        }

        /// <inheritdoc cref="TraceRate(LogCat, string, long, string, float)"/>
        public static void TraceRate(LogCat cat, string keyPrefix, long keyId, Func<string> messageFactory, float minIntervalSec = -1f)
        {
            if (!IsEnabled(cat, LogLevel.Trace) || messageFactory == null) return;
            if (!PassRate(keyPrefix + keyId, minIntervalSec, out int suppressed)) return;
            Write(cat, LogLevel.Trace, messageFactory() + SuppressedSuffix(suppressed));
        }

        /// <inheritdoc cref="TraceRate(LogCat, string, long, string, float)"/>
        public static void TraceRate(LogCat cat, string keyPrefix, long keyId,
            [System.Runtime.CompilerServices.InterpolatedStringHandlerArgument("cat")] TraceLogHandler message,
            float minIntervalSec = -1f)
        {
            if (!message.Enabled) return;
            if (!PassRate(keyPrefix + keyId, minIntervalSec, out int suppressed)) return;
            Write(cat, LogLevel.Trace, message.ToStringAndClear() + SuppressedSuffix(suppressed));
        }

        /// <summary>
        /// For a hot call site: true when a rate-limited trace under <paramref name="key"/> would be
        /// written now, so the line is only built then. <paramref name="suffix"/> carries the
        /// suppressed count to append (see <see cref="TraceRate(LogCat, string, string, float)"/>).
        /// </summary>
        public static bool TraceRateDue(LogCat cat, string key, float minIntervalSec, out string suffix)
        {
            suffix = null;
            if (!IsEnabled(cat, LogLevel.Trace)) return false;
            if (!PassRate(key, minIntervalSec, out int suppressed)) return false;
            suffix = SuppressedSuffix(suppressed);
            return true;
        }

        public static void WarnRate(LogCat cat, string key, string message, float minIntervalSec = 5f)
        {
            if (!IsEnabled(cat, LogLevel.Warn)) return;
            if (!PassRate(key, minIntervalSec, out int suppressed)) return;
            Write(cat, LogLevel.Warn, message + SuppressedSuffix(suppressed));
        }

        private static bool PassRate(string key, float minIntervalSec) => PassRate(key, minIntervalSec, out _);

        /// <summary>
        /// True when the line should go out. <paramref name="suppressed"/> is how many lines this key
        /// dropped since the previous emit, so a throttled warning still says how loud the fault is.
        /// </summary>
        private static bool PassRate(string key, float minIntervalSec, out int suppressed)
        {
            suppressed = 0;
            if (string.IsNullOrEmpty(key)) return true;
            float interval = minIntervalSec > 0f ? minIntervalSec : _defaultRateSec;
            float now = Time.unscaledTime;
            if (_rateLast.TryGetValue(key, out float last) && now - last < interval)
            {
                _rateSuppressed.TryGetValue(key, out int dropped);
                _rateSuppressed[key] = dropped + 1;
                return false;
            }
            if (_rateLast.Count >= RateCap)
            {
                _rateLast.Clear();
                _rateSuppressed.Clear();
            }
            else if (_rateSuppressed.TryGetValue(key, out suppressed))
            {
                _rateSuppressed.Remove(key);
            }
            _rateLast[key] = now;
            return true;
        }

        private static string SuppressedSuffix(int suppressed)
            => suppressed > 0 ? " (+" + suppressed + " suppressed)" : string.Empty;

        private static void Write(LogCat cat, LogLevel level, string message)
        {
            if (!IsEnabled(cat, level)) return;
            if (_log == null) return;

            string body = message ?? "";
            if (_redactPaths) body = RedactPaths(body);
            if (_redactIps) body = RedactIps(body);

            int tagIdx = (int)cat;
            string tag = tagIdx >= 0 && tagIdx < CatTags.Length ? CatTags[tagIdx] : "[YokWare]";
            // Level tag so Trace vs Event is filterable in BepInEx LogOutput.log
            string lvl =
                level == LogLevel.Error ? "ERROR" :
                level == LogLevel.Warn ? "WARN" :
                level == LogLevel.Trace ? "TRACE" :
                level == LogLevel.Info ? "INFO" : "EVENT";
            string line = tag + "[" + lvl + "] " + body;
            CoopPerfProbe.NoteLogLine();

            switch (level)
            {
                case LogLevel.Error:
                    _log.LogError(line);
                    break;
                case LogLevel.Warn:
                    _log.LogWarning(line);
                    break;
                case LogLevel.Trace:
                    // Single write — dual Debug+Info doubled file weight for no gain.
                    _log.LogInfo(line);
                    break;
                default:
                    _log.LogInfo(line);
                    break;
            }
        }

        /// <summary>Dev/Trace legacy dumps: max ~2 lines/sec per message prefix.</summary>
        public static void LegacyRateLimited(string message)
        {
            if (_log == null || message == null) return;
            if (_preset != LogPreset.Dev && _preset != LogPreset.Trace) return;
            string key = message.Length > 48 ? message.Substring(0, 48) : message;
            if (!PassRate("legacy:" + key, 0.5f)) return;
            CoopPerfProbe.NoteLogLine();
            _log.LogInfo("[YokWare][LEGACY] " + message);
        }

        /// <summary>Always prints identity + bug-report instructions (forces Core Event for these lines).</summary>
        public static void BannerSessionStart()
        {
            if (_log == null) return;

            bool wasCore = _catEvent[(int)LogCat.Core];
            _catEvent[(int)LogCat.Core] = true;
            try
            {
                Event(LogCat.Core, "================================================");
                Event(LogCat.Core, "  " + PluginInfo.DisplayVersion);
                Event(LogCat.Core, "  Protocol=" + PluginInfo.ProtocolVersion
                    + " | LogPreset=" + _preset
                    + " | MinLevel=" + _minLevel
                    + " | RedactIP=" + _redactIps
                    + " | RedactPath=" + _redactPaths);
                Event(LogCat.Core, "  Unity=" + Application.unityVersion
                    + " | " + SystemInfo.operatingSystem);
                Event(LogCat.Core, "  Config: " + ConfigPathHint);
                Event(LogCat.Core, "  Title/pause: MULTIPLAYER | F4=spectate | add-ons: F3=saves F5=spawner");
                Event(LogCat.Core, "  Log: " + LoaderLogPath + " in each player's game folder");
                Event(LogCat.Core, "  Bug report: quit cleanly, send every player's " + LoaderLogPath);
                Event(LogCat.Core, "  Max capture: set [Logging] LogPreset=Trace");
                Event(LogCat.Core, "  Path B: Horde host-authoritative sync | GPLv3 | " + PluginInfo.Authors);
                Event(LogCat.Core, "  Docs: docs/CONFIG.md + docs/LOGGING.md");
                Event(LogCat.Core, "================================================");
            }
            finally
            {
                // Restore prior Core Event enablement (do not force Core permanently on Public)
                _catEvent[(int)LogCat.Core] = wasCore;
            }
        }

        /// <summary>Session teardown line for testers (when network stops).</summary>
        public static void BannerSessionStop(string role, int localId, int peerCount)
        {
            Event(LogCat.Network, "Session stopped | wasRole=" + role
                + " localId=" + localId
                + " peers=" + peerCount
                + " preset=" + _preset);
        }

        private static string RedactPaths(string s)
        {
            if (string.IsNullOrEmpty(s))
                return s;
            int first = FirstDrivePath(s);
            if (first < 0)
                return s;
            var sb = new StringBuilder(s.Length);
            sb.Append(s, 0, first);
            int i = first;
            while (i < s.Length)
            {
                if (i + 2 < s.Length && char.IsLetter(s[i]) && s[i + 1] == ':' && (s[i + 2] == '\\' || s[i + 2] == '/'))
                {
                    int start = i;
                    i += 3;
                    while (i < s.Length && s[i] != ' ' && s[i] != '"' && s[i] != '\'' && s[i] != '\n' && s[i] != '\r')
                        i++;
                    string path = s.Substring(start, i - start);
                    int slash = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
                    sb.Append(slash >= 0 ? path.Substring(slash + 1) : path);
                    continue;
                }
                sb.Append(s[i]);
                i++;
            }
            return sb.ToString();
        }

        /// <summary>Index of the first <c>X:\</c> / <c>X:/</c> drive path in <paramref name="s"/>, or -1.</summary>
        private static int FirstDrivePath(string s)
        {
            for (int i = s.IndexOf(':'); i >= 0 && i + 1 < s.Length; i = s.IndexOf(':', i + 1))
            {
                if (i >= 1 && char.IsLetter(s[i - 1]) && (s[i + 1] == '\\' || s[i + 1] == '/'))
                    return i - 1;
            }
            return -1;
        }

        private static readonly System.Text.RegularExpressions.Regex IpPattern =
            new System.Text.RegularExpressions.Regex(@"\b(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})\b",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        private static string RedactIps(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            int dots = 0;
            for (int i = s.IndexOf('.'); i >= 0 && dots < 3; i = s.IndexOf('.', i + 1))
                dots++;
            if (dots < 3) return s;
            return IpPattern.Replace(s, "*.*.*.*");
        }
    }
}
