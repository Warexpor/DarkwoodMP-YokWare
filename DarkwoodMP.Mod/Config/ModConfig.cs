using DWMPHorde.Logging;

namespace DWMPHorde.Config
{
    public enum LootShareMode
    {
        Off = 0,
        ScaleWithPlayers = 1
    }

    public static class ModConfig
    {
        public static ModSetting<string> ConnectAddress { get; private set; }
        public static ModSetting<int> ConnectPort { get; private set; }
        /// <summary>Host: the UDP port this computer listens on for LAN sessions.</summary>
        public static ModSetting<int> HostPort { get; private set; }
        /// <summary>Host: the address the others reach this computer at. Empty = found from the network cards.</summary>
        public static ModSetting<string> HostAddress { get; private set; }
        public static ModSetting<string> HostPassword { get; private set; }
        /// <summary>Client: optional password used when joining a host.</summary>
        public static ModSetting<string> JoinPassword { get; private set; }
        /// <summary>Last Steam lobby id (ulong) for Steam join field / host display.</summary>
        public static ModSetting<string> SteamLobbyId { get; private set; }
        /// <summary>Steam lobby visibility: friends | public | private.</summary>
        public static ModSetting<string> SteamLobbyType { get; private set; }
        public static ModSetting<bool> EnableNightmarePlaytest { get; private set; }
        /// <summary>
        /// Override Unity LocalLow save root. Empty = default, except a SecondDarkwood / ThirdDarkwood install
        /// auto-uses sibling folder Darkwood_Second / Darkwood_Third (multi-box isolation).
        /// </summary>
        public static ModSetting<string> SaveRootOverride { get; private set; }
        /// <summary>Last profile slot used for a permanent co-op world copy (1-5). 0 means none.</summary>
        public static ModSetting<int> PreferredCoopCopySlot { get; private set; }
        /// <summary>Display name in chat (Yokyy product port).</summary>
        public static ModSetting<string> PlayerName { get; private set; }
        /// <summary>Master switch for the Ctrl+C co-op chat HUD (see <see cref="ChatHud"/>).</summary>
        public static ModSetting<bool> ChatEnabled { get; private set; }
        /// <summary>Key that opens text chat (default "Ctrl+C"; accepts a Unity KeyCode name such as "T", "Y", "Return").</summary>
        public static ModSetting<string> ChatKey { get; private set; }
        /// <summary>Seconds a chat line stays visible before fading out (3..30, default 14).</summary>
        public static ModSetting<float> ChatLineLifetime { get; private set; }
        /// <summary>Seconds a chat line takes to fade out (0.2..5, default 2.5).</summary>
        public static ModSetting<float> ChatFadeSeconds { get; private set; }
        /// <summary>Maximum chat lines shown at once (4..16, default 8).</summary>
        public static ModSetting<int> ChatMaxLines { get; private set; }
        /// <summary>Chat HUD text scale multiplier (0.75..1.5, default 1).</summary>
        public static ModSetting<float> ChatTextScale { get; private set; }
        /// <summary>Chat HUD text opacity multiplier (0.3..1, default 1).</summary>
        public static ModSetting<float> ChatOpacity { get; private set; }
        /// <summary>Whether the pause menu's Multiplayer screen offers "Back to my hideout" (<see cref="Sync.StuckRecovery"/>).</summary>
        public static ModSetting<bool> StuckRecoveryButton { get; private set; }
        /// <summary>When other players' names show over them: always | pointed | off (see <see cref="Nameplates"/>).</summary>
        public static ModSetting<string> ShowPlayerNames { get; private set; }
        /// <summary>Hovering another player shows their health bar (see <see cref="Patches.PeerHealthBarHoverPatch"/>).</summary>
        public static ModSetting<bool> ShowPlayerHealth { get; private set; }
        public static ModSetting<bool> FriendlyFireEnabled { get; private set; }
        public static ModSetting<bool> DoubleItemsEnabled { get; private set; }
        public static ModSetting<string> LootShareModeSetting { get; private set; }
        /// <summary>Host: scale allowlisted dream NPC presence by party multiplier.</summary>
        public static ModSetting<bool> NamedNpcScaleEnabled { get; private set; }
        /// <summary>Comma-separated short names (e.g. ChomperBlack). Dream presence only.</summary>
        public static ModSetting<string> NamedNpcAllowlist { get; private set; }
        /// <summary>Host: every player plays the home dream alone (see <see cref="Sync.SeparateDream"/>).</summary>
        public static ModSetting<bool> SoloHomeDream { get; private set; }
        /// <summary>Host: share trader reputation across all traders and players (including morning survival/death).</summary>
        public static ModSetting<bool> SharedTraderReputation { get; private set; }
        /// <summary>Host: share one party life pool on Hard/Nightmare (off = per-player lives).</summary>
        public static ModSetting<bool> SharedLivesEnabled { get; private set; }
        public static ModSetting<bool> VerboseLogging { get; private set; }
        /// <summary>Transition-only light sync logs (flare/flash on/off, join bulk). Not 30 Hz spam.</summary>
        public static ModSetting<bool> VerboseLightSync { get; private set; }
        /// <summary>
        /// Deep entity path Trace/Event: host snapshot, client interp/anim/clip, hit reaction,
        /// damage/FF, spawn/despawn. Rate-limited on hot paths. Prefer this over full LogPreset=Trace.
        /// </summary>
        public static ModSetting<bool> VerboseEntitySync { get; private set; }
        /// <summary>
        /// Force free OS pointer (no Confined/ClipCursor). Off by default (vanilla confine);
        /// Linux dual-box testers (Wayland + Wine) set it true in their cfg.
        /// </summary>
        public static ModSetting<bool> FreeCursorForDualBox { get; private set; }
        /// <summary>Co-op frame-cost probe ([Perf] lines) outside Dev/Trace presets. Off by default.</summary>
        public static ModSetting<bool> PerfProbe { get; private set; }
        /// <summary>Host↔client world fingerprint compare; differences logged as DESYNC lines.</summary>
        public static ModSetting<bool> DesyncCheck { get; private set; }
        public static ModSetting<int> DesyncCheckIntervalSec { get; private set; }
        public static ModSetting<int> MaxPlayers { get; private set; }
        public static ModSetting<bool> AllowJoinDuringDream { get; private set; }
        public static ModSetting<int> MaxPeerDamage { get; private set; }
        /// <summary>Host: night monsters per hideout compared with vanilla (1..10).</summary>
        public static ModSetting<float> NightMonsterMultiplier { get; private set; }
        public static ModSetting<bool> NightMonstersPerPlayer { get; private set; }
        public static ModSetting<float> PeerMovementVolume { get; private set; }
        /// <summary>Experimental: a second player can take hold of a body another player drags (<c>Sync.SharedDrag</c>).</summary>
        public static ModSetting<bool> SharedDrag { get; private set; }
        /// <summary>Host: a map ping needs a navigation device carried (vanilla map item, or the Reoccurring Nightmare Military Navigation Device / GPS). The host's value decides.</summary>
        public static ModSetting<bool> MapPingRequiresNav { get; private set; }
        /// <summary>Host: players within this many game units of the pinger see the ping outright; farther players need a navigation device. The host's value decides.</summary>
        public static ModSetting<float> MapPingNearDistance { get; private set; }
        /// <summary>Workbench level that crafts the walkie-talkie. 1 keeps the old easy recipe, 3 moves it past the hotbar upgrades. Each player uses their own value.</summary>
        public static ModSetting<int> WalkieWorkbenchLevel { get; private set; }
        /// <summary>
        /// On host crash/timeout, survivors elect lowest player id as new host (LAN + Steam).
        /// Requires PeerRoster gossip; keep true for dual-box / friends crash recovery.
        /// </summary>
        public static ModSetting<bool> HostMigrationEnabled { get; private set; }
        /// <summary>Client: seconds to dial the same host again after a lost link, before migration / leaving.</summary>
        public static ModSetting<int> ReconnectSeconds { get; private set; }
        public static ModSetting<bool> VoiceEnabled { get; private set; }
        public static ModSetting<string> VoiceMode { get; private set; }
        public static ModSetting<string> VoiceDefaultLevel { get; private set; }
        public static ModSetting<string> VoicePttKey { get; private set; }
        public static ModSetting<string> VoicePadTalkButton { get; private set; }
        public static ModSetting<string> VoiceLevelKey { get; private set; }
        public static ModSetting<string> VoicePadLevelButton { get; private set; }
        public static ModSetting<string> VoiceMuteKey { get; private set; }
        public static ModSetting<string> VoicePadMuteButton { get; private set; }
        public static ModSetting<float> VoiceOpenMicSensitivity { get; private set; }
        public static ModSetting<string> VoiceHudMode { get; private set; }
        public static ModSetting<float> VoiceVolume { get; private set; }
        public static ModSetting<float> VoiceRadioVolume { get; private set; }
        public static ModSetting<float> VoiceGain { get; private set; }
        public static ModSetting<float> VoiceFullVolumeDistance { get; private set; }
        public static ModSetting<float> VoiceMaxDistance { get; private set; }
        public static ModSetting<string> WalkieItemName { get; private set; }
        public static ModSetting<bool> VoiceAlertsEnemies { get; private set; }
        /// <summary>Host: a walkie playing radio talk is heard by creatures where its carrier stands. Needs VoiceAlertsEnemies too; the host's value decides.</summary>
        public static ModSetting<bool> WalkieAlertsEnemies { get; private set; }
        public static ModSetting<string> VoiceMicDevice { get; private set; }
        public static ModSetting<string> VoiceRadioPowerKey { get; private set; }
        public static ModSetting<string> VoiceRadioTalkKey { get; private set; }
        public static ModSetting<float> VoiceMicVolume { get; private set; }
        public static ModSetting<bool> VoiceNoiseSuppression { get; private set; }
        public static ModSetting<float> VoiceNoiseSuppressionStrength { get; private set; }
        public const float DefaultNoiseSuppressionStrength = 1.0f;
        public static ModSetting<bool> VoiceRadioWorldSounds { get; private set; }
        public static ModSetting<string> VoicePlayerVolumes { get; private set; }

        /// <summary>
        /// LiteNetLib / Steam connection key for hosting.
        /// Empty password → open LAN (key = plugin name only). Non-empty → name:password.
        /// </summary>
        public static string GetConnectionKey() => GetHostConnectionKey();

        public static string GetHostConnectionKey() => FormatConnectionKey(HostPassword?.Value);

        public static string GetJoinConnectionKey() => FormatConnectionKey(JoinPassword?.Value);

        private static string FormatConnectionKey(string rawPassword)
        {
            string pw = rawPassword?.Trim() ?? "";
            if (string.IsNullOrEmpty(pw))
                return PluginInfo.Name;
            return PluginInfo.Name + ":" + pw;
        }

        // --- Logging (public testing) ---
        public static ModSetting<string> LogPresetSetting { get; private set; }
        public static ModSetting<string> LogMinLevelSetting { get; private set; }
        public static ModSetting<string> LogExtraCategories { get; private set; }
        public static ModSetting<string> LogTraceCategories { get; private set; }
        public static ModSetting<float> LogRateLimitSeconds { get; private set; }
        public static ModSetting<bool> LogRedactPaths { get; private set; }
        public static ModSetting<bool> LogRedactIPs { get; private set; }
        public static ModSetting<bool> LogIncludeStacks { get; private set; }

        public const int MinPort = 1;
        public const int MaxPort = 65535;

        private static int _lastWarnedPort = int.MinValue;
        private static int _lastWarnedHostPort = int.MinValue; // process-scoped: one-shot config warning

        /// <summary>The host address the player typed in, when it is a usable IPv4 address.</summary>
        public static bool TryGetHostAddress(out System.Net.IPAddress address)
        {
            address = null;
            string raw = HostAddress?.Value?.Trim();
            if (string.IsNullOrEmpty(raw))
                return false;
            return System.Net.IPAddress.TryParse(raw, out address)
                && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                && !address.Equals(System.Net.IPAddress.Any) && !System.Net.IPAddress.IsLoopback(address);
        }

        /// <summary>
        /// Configured join port, clamped to a bindable UDP range. A hand-edited cfg with
        /// 0 / 99999 would otherwise reach LiteNetLib as-is; warn once per bad value.
        /// </summary>
        public static int GetConnectPort()
        {
            int raw = ConnectPort != null ? ConnectPort.Value : PluginInfo.DefaultPort;
            if (raw >= MinPort && raw <= MaxPort)
                return raw;

            int clamped = raw < MinPort ? MinPort : MaxPort;
            if (raw != _lastWarnedPort)
            {
                _lastWarnedPort = raw;
                ModLog.Warn(LogCat.Core,
                    "ConnectPort " + raw + " is outside " + MinPort + "-" + MaxPort + " — using " + clamped
                    + ". Fix [Network] ConnectPort in the config file.");
            }
            return clamped;
        }

        /// <summary>
        /// Configured host listen port, clamped to a bindable UDP range.
        /// </summary>
        public static int GetHostPort()
        {
            int raw = HostPort != null ? HostPort.Value : PluginInfo.DefaultPort;
            if (raw >= MinPort && raw <= MaxPort)
                return raw;

            int clamped = raw < MinPort ? MinPort : MaxPort;
            if (raw != _lastWarnedHostPort)
            {
                _lastWarnedHostPort = raw;
                ModLog.Warn(LogCat.Core,
                    "HostPort " + raw + " is outside " + MinPort + "-" + MaxPort + " — using " + clamped
                    + ". Fix [Network] HostPort in the config file.");
            }
            return clamped;
        }

        public static LootShareMode GetLootShareMode()
        {
            if (DoubleItemsEnabled != null && !DoubleItemsEnabled.Value)
                return LootShareMode.Off;
            if (LootShareModeSetting == null)
                return LootShareMode.ScaleWithPlayers;
            switch ((LootShareModeSetting.Value ?? "ScaleWithPlayers").Trim().ToLowerInvariant())
            {
                case "off":
                case "0":
                case "none":
                    return LootShareMode.Off;
                // "double" was removed; old configs fall through to ScaleWithPlayers.
                default:
                    return LootShareMode.ScaleWithPlayers;
            }
        }

        public static LogPreset GetLogPreset()
        {
            string raw = (LogPresetSetting?.Value ?? "Trace").Trim();
            if (System.Enum.TryParse(raw, true, out LogPreset p))
                return p;
            return LogPreset.Trace;
        }

        public static LogLevel GetLogMinLevel()
        {
            string raw = (LogMinLevelSetting?.Value ?? "Trace").Trim();
            if (System.Enum.TryParse(raw, true, out LogLevel l))
                return l;
            return LogLevel.Trace;
        }

        private static ModConfigStore _store; // process-scoped: the one cfg file, bound once
        private static bool _quitHooked; // process-scoped: one-time Application.quitting hook

        /// <summary>
        /// Holds (true) or releases (false) the cfg file write while a menu slider is dragged, so
        /// the file is written once on release instead of every frame. Values update in memory
        /// either way.
        /// </summary>
        public static void DeferSaves(bool held)
        {
            if (_store == null)
                return;
            try
            {
                if (held)
                    _store.BeginDeferredSave();
                else
                    _store.EndDeferredSave();
            }
            catch (System.Exception ex)
            {
                ModRuntime.Log?.LogWarning("Config save failed (" + _store.ConfigFilePath + "): " + ex.Message);
            }
        }

        /// <summary>Writes a held change (quit, mod stop). Safe when nothing is held.</summary>
        public static void FlushPendingSave()
        {
            if (_store == null)
                return;
            try
            {
                _store.FlushPending();
            }
            catch (System.Exception ex)
            {
                ModRuntime.Log?.LogWarning("Config save failed (" + _store.ConfigFilePath + "): " + ex.Message);
            }
        }

        public static void Bind(ModConfigStore config)
        {
            _store = config;
            if (!_quitHooked)
            {
                _quitHooked = true;
                UnityEngine.Application.quitting += FlushPendingSave;
            }
            config.BeginDeferredSave();
            try
            {
                BindSettings(config);
            }
            finally
            {
                // A read-only or locked cfg must not abort startup: every setting is already bound
                // with its in-memory value, the file is only a convenience.
                try
                {
                    config.EndDeferredSave();
                    config.Save();
                }
                catch (System.Exception ex)
                {
                    ModRuntime.Log?.LogWarning("Config save failed (" + config.ConfigFilePath + "): " + ex.Message);
                }
            }
        }

        private static void BindSettings(ModConfigStore config)
        {
            ConnectAddress = config.Bind("Network", "ConnectAddress", "127.0.0.1", "Default IP address or hostname shown in the Join address field (optional :port overrides ConnectPort).");
            ConnectPort = config.Bind("Network", "ConnectPort", PluginInfo.DefaultPort,
                "Default UDP port for joining LAN games (1-65535; out-of-range values are clamped with a warning).");
            HostPort = config.Bind("Network", "HostPort", PluginInfo.DefaultPort,
                "Default UDP port this computer listens on when hosting a LAN game (1-65535; out-of-range values are clamped with a warning).");
            HostAddress = config.Bind("Network", "HostAddress", "",
                "LAN host: the IPv4 address the other players reach this computer at (a VPN adapter, a forwarded public address). Shown in the menu and handed to the players for reconnects. Empty = found from the network cards. The host listens on every address either way.");
            HostPassword = config.Bind("Network", "HostPassword", "",
                "Host: optional password required from joining players. Empty = open LAN (trusted subnet). Also gates Steam lobby joins.");
            JoinPassword = config.Bind("Network", "JoinPassword", "",
                "Client: optional password sent when joining a passworded host (separate from HostPassword so joining a friend does not overwrite your own host password).");
            SteamLobbyId = config.Bind("Network", "SteamLobbyId", "",
                "Steam lobby id (ulong) for Steam join. Host auto-fills when creating a Steam lobby. Friends can also use the Steam invite overlay.");
            SteamLobbyType = config.Bind("Network", "SteamLobbyType", "friends",
                "Steam host lobby visibility: friends | public | private.");
            EnableNightmarePlaytest = config.Bind("Compatibility", "EnableNightmarePlaytest", false,
                "Enable experimental co-op hooks, hosting and joining on verified Reoccurring Nightmare v1.1g. Restart after changing this.");
            SaveRootOverride = config.Bind("Saves", "SaveRootOverride", "",
                "Optional absolute path for save data (1_4Save/profs). Empty = Unity default. "
                + "SecondDarkwood install auto-isolates to LocalLow/.../Darkwood_Second when empty (ThirdDarkwood to Darkwood_Third). "
                + "Set manually if dual-box still shares a tree.");
            PreferredCoopCopySlot = config.Bind("Saves", "PreferredCoopCopySlot", 0,
                "Last local profile slot (1-5) used for a permanent co-op world copy. 0 = none. "
                + "Join picker highlights this; empty slots are still preferred when free.");
            PlayerName = config.Bind("Network", "PlayerName", "Player",
                "Name the other players see: under your character, in chat (Ctrl+C) and on map pins. Left at Player, a Steam player goes by their Steam name.");
            ChatEnabled = config.Bind("Network", "ChatEnabled", true,
                "Co-op text chat: opens the input with ChatKey (default Ctrl+C), Enter sends, Esc closes. "
                + "Gameplay input is locked while typing.");
            ChatKey = config.Bind("Network", "ChatKey", "Ctrl+C",
                "Key to open co-op text chat (default Ctrl+C, or any Unity KeyCode name like T or Y).");
            ChatLineLifetime = config.Bind("Network", "ChatLineLifetime", 14f,
                "Seconds each chat line stays visible before fading out (3..30).");
            ChatFadeSeconds = config.Bind("Network", "ChatFadeSeconds", 2.5f,
                "Seconds each chat line takes to fade out (0.2..5).");
            ChatMaxLines = config.Bind("Network", "ChatMaxLines", 8,
                "Maximum chat lines visible on screen at once (4..16).");
            ChatTextScale = config.Bind("Network", "ChatTextScale", 1f,
                "Chat HUD text size multiplier (0.75..1.5).");
            ChatOpacity = config.Bind("Network", "ChatOpacity", 1f,
                "Chat HUD text opacity (0.3..1).");
            StuckRecoveryButton = config.Bind("Network", "StuckRecoveryButton", false,
                "Shows \"Back to my hideout\" in the pause menu's Multiplayer screen: a way out for a player stuck "
                + "where they cannot walk out (an empty location copy). Off by default so nobody uses it as a free trip home.");
            ShowPlayerNames = config.Bind("Network", "ShowPlayerNames", "pointed",
                "When other players' names show over them: pointed (cursor on them, default) | always (while you can see them) | off.");
            ShowPlayerHealth = config.Bind("Network", "ShowPlayerHealth", true,
                "Pointing the cursor at another player shows their health in the bar a hovered creature or door gets.");
            MaxPlayers = config.Bind("Network", "MaxPlayers", 8, "Maximum players including host.");
            AllowJoinDuringDream = config.Bind("Network", "AllowJoinDuringDream", true,
                "A player joining (or rejoining after a drop) while a dream runs is pulled into it. If false, joins wait until the dream ends. Joins during a dream's entry are always refused.");
            FriendlyFireEnabled = config.Bind("Gameplay", "FriendlyFireEnabled", true, "Players can damage each other.");
            DoubleItemsEnabled = config.Bind("Gameplay", "DoubleItemsEnabled", true,
                "Master switch for loot sharing (hideout furnace fuels / isExpItem).");
            LootShareModeSetting = config.Bind("Gameplay", "LootShareMode", "ScaleWithPlayers",
                "Off | ScaleWithPlayers (1+remote peers). Scales hideout fuels (mushrooms, odd meat, eggs, etc.). Not wood/nail or regular dog meat.");
            NamedNpcScaleEnabled = config.Bind("Gameplay", "NamedNpcScaleEnabled", true,
                "Host: multiply allowlisted dream NPC presence by LootShareMode party multiplier (default ChomperBlack).");
            NamedNpcAllowlist = config.Bind("Gameplay", "NamedNpcAllowlist", "ChomperBlack",
                "Comma-separated character short names scaled in dreams only (not night hideout trash).");
            SoloHomeDream = config.Bind("Gameplay", "SoloHomeDream", true,
                "Host: the home dream (the flat, dream_home) is played alone. Everyone goes in together and wakes by their own way out, but each player has their own copy of the flat and does not see the others there. Off: the party plays it together like the other dreams.");
            SharedTraderReputation = config.Bind("Gameplay", "SharedTraderReputation", true,
                "Host: trader reputation is shared across all traders and all players. Surviving the night adds each surviving player's morning batch to the shared pool (in any hideout), and night deaths deduct from it too. Off: morning traders keep per-player standing. Also in Host settings.");
            SharedLivesEnabled = config.Bind("Gameplay", "SharedLivesEnabled", true,
                "Host: Hard and Nightmare runs use one shared party life pool scaled by party size. Off: each player keeps their own personal batch of lives. Also in Host settings.");
            MaxPeerDamage = config.Bind("Gameplay", "MaxPeerDamage", 200,
                "Host clamps peer-reported attack/FF damage to this max per hit (anti-grief). A per-peer budget (250 hits/s, burst 500; 4500 damage/s, burst 9000) caps sustained spam while a flamethrower on a pack or shotgun pellets still apply in full.");
            NightMonsterMultiplier = config.Bind("Gameplay", "NightMonsterMultiplier", 1f,
                "Host: how many night monsters come to each hideout compared with vanilla (1 = vanilla, up to 10). Raises how many of each kind may be out at once and how fast they come. Also in Host settings, mid-game too.");
            NightMonstersPerPlayer = config.Bind("Gameplay", "NightMonstersPerPlayer", true,
                "Host: a hideout's night monsters grow gently past two living players home in it: 1-2 players stay at 1x, 3 players get 1.5x (a spawn of 2 gives 3), 4 get 2x (+0.5x per extra player), on top of NightMonsterMultiplier (together up to 10). Off: one player's share per hideout. Also in Host settings, mid-game too.");
            PeerMovementVolume = config.Bind("Gameplay", "PeerMovementVolume", 0.85f,
                "Volume of other players' movement here (footsteps, clothes, dodge and landing steps), 0..1. Their other sounds (shots, hits, tools) stay at full volume.");
            SharedDrag = config.Bind("Gameplay", "SharedDrag", true,
                "Experimental: other players can take hold of a body another player is dragging (E on it), up to four in all, and move it together: walking the same way 1.75x a lone player's speed for two, about 2.33x for three, 2.8x for four; held still pulling apart. Everyone holding needs it on.");
            HostMigrationEnabled = config.Bind("Network", "HostMigrationEnabled", true,
                "If true, host crash/timeout elects lowest remaining player id as new host (LAN n+). Peers reconnect to elected listen port.");
            ReconnectSeconds = config.Bind("Network", "ReconnectSeconds", 20,
                "Client: when the connection to the host is lost (not closed), keep trying to reconnect to the same host for this many seconds (0..900) before host migration or leaving. 0 = no reconnect.");
            VoiceEnabled = config.Bind("Voice", "VoiceEnabled", true,
                "Proximity and walkie voice chat (the game's own microphone input; no Steam needed).");
            VoiceMode = config.Bind("Voice", "VoiceMode", "ptt",
                "ptt = push-to-talk (VoicePttKey). open = always transmit while connected.");
            VoiceDefaultLevel = config.Bind("Voice", "VoiceDefaultLevel", "Normal",
                "Starting voice projection level: Whisper | Normal | Shout.");
            VoicePttKey = config.Bind("Voice", "VoicePttKey", "V",
                "Unity KeyCode name for push-to-talk (default V).");
            VoicePadTalkButton = config.Bind("Voice", "VoicePadTalkButton", "DpadLeft",
                "Controller button or chord for push-to-talk (rebindable in Settings > Voice > Controls; Off disables).");
            VoiceLevelKey = config.Bind("Voice", "VoiceLevelKey", "Z",
                "Unity KeyCode name to cycle voice level: Whisper, Normal, Shout (default Z; None disables).");
            VoicePadLevelButton = config.Bind("Voice", "VoicePadLevelButton", "DpadRight",
                "Controller button or chord to cycle voice level: Whisper, Normal, Shout (rebindable in Settings > Voice > Controls; Off disables).");
            VoiceMuteKey = config.Bind("Voice", "VoiceMuteKey", "None",
                "Optional Unity KeyCode name to toggle microphone self-mute (None disables).");
            VoicePadMuteButton = config.Bind("Voice", "VoicePadMuteButton", "None",
                "Optional controller button or chord to toggle microphone self-mute (Off/None disables).");
            VoiceOpenMicSensitivity = config.Bind("Voice", "VoiceOpenMicSensitivity", 0.5f,
                "Open-mic voice gate sensitivity (0 = strict, 1 = sensitive for quiet speech).");
            VoiceHudMode = config.Bind("Voice", "VoiceHudMode", "auto",
                "Subtle center-bottom text when switching voice level or mute: auto | off.");
            VoiceVolume = config.Bind("Voice", "VoiceVolume", 1f,
                "How loud other players' voices are heard, as a multiplier: 0 muted, 1 as recorded, up to about 16 (+24 dB). The Voice screen sets it in dB steps.");
            VoiceRadioVolume = config.Bind("Voice", "VoiceRadioVolume", 1f,
                "How loud walkies are, on top of VoiceVolume: the talk heard on them, their static, beeps, squelch and knob clicks. 0 muted, 1 as recorded, up to about 16 (+24 dB).");
            VoiceGain = config.Bind("Voice", "VoiceGain", 1.4f,
                "Gain applied to received voice.");
            // Game units, like every other range here (a body is about 40 across).
            VoiceFullVolumeDistance = config.Bind("Voice", "VoiceFullVolumeDistance", 450f,
                "Scale reference for full-volume voice distance (default 450 = 1x of Whisper 110 / Normal 380 / Shout 700).");
            VoiceMaxDistance = config.Bind("Voice", "VoiceMaxDistance", 2000f,
                "Scale reference for max voice carry distance (default 2000 = 1x of Whisper 420 / Normal 1550 / Shout 3500).");
            // The voice range was doubled: a file still holding the old defaults takes the new
            // ones, once (an exact 650 set by hand afterwards stays).
            var voiceRangeDoubled = config.Bind("Voice", "VoiceRangeDoubled", false,
                "Set by the mod once old voice range defaults (150 / 650) were moved to the doubled ones. Leave as is.");
            if (!voiceRangeDoubled.Value)
            {
                if (VoiceFullVolumeDistance.Value == 150f)
                    VoiceFullVolumeDistance.Value = 450f;
                if (VoiceMaxDistance.Value == 650f)
                    VoiceMaxDistance.Value = 2000f;
                voiceRangeDoubled.Value = true;
            }
            var voiceRangeExtended = config.Bind("Voice", "VoiceRangeExtended", false,
                "Set by the mod once old voice range defaults (300 / 1300) were moved to the extended ones (450 / 2000). Leave as is.");
            if (!voiceRangeExtended.Value)
            {
                if (VoiceFullVolumeDistance.Value == 150f || VoiceFullVolumeDistance.Value == 300f)
                    VoiceFullVolumeDistance.Value = 450f;
                if (VoiceMaxDistance.Value == 650f || VoiceMaxDistance.Value == 1300f)
                    VoiceMaxDistance.Value = 2000f;
                voiceRangeExtended.Value = true;
            }
            WalkieItemName = config.Bind("Voice", "WalkieItemName", "walkie_talkie",
                "InvItem type for walkie radio (hold + VoiceRadioTalkKey to TX; switched on and charged, it receives anywhere it is carried).");
            VoiceRadioTalkKey = config.Bind("Voice", "VoiceRadioTalkKey", "Mouse1",
                "Unity KeyCode name for talking on the walkie, held with the walkie in hand (Mouse1 = right mouse; Mouse3/Mouse4 are the side buttons).");
            VoiceRadioPowerKey = config.Bind("Voice", "VoiceRadioPowerKey", "B",
                "Unity KeyCode name for the walkie's on/off knob (works with the walkie in hand).");
            VoiceMicDevice = config.Bind("Voice", "VoiceMicDevice", "",
                "Microphone to talk into, by the name the game lists it under (Multiplayer > Settings > Voice). Empty: the system default.");
            VoiceMicVolume = config.Bind("Voice", "VoiceMicVolume", 1f,
                "Microphone volume, as a multiplier: 0 muted, 1 as recorded, up to about 16 (+24 dB). Also how loud you count for how far your voice carries.");
            VoiceNoiseSuppression = config.Bind("Voice", "VoiceNoiseSuppression", true,
                "Take noise (fans, hiss, hum, the room, keys and clicks) out of your microphone before it is sent.");
            VoiceNoiseSuppressionStrength = config.Bind("Voice", "VoiceNoiseSuppressionStrength", DefaultNoiseSuppressionStrength,
                "How hard the noise suppression cuts, 0.25..3. 1 is the model as trained; higher takes out more noise (keys, clicks, what leaks through while you talk) and makes quiet speech thinner; lower is gentler.");
            var voiceNoiseTuned = config.Bind("Voice", "VoiceNoiseStrengthTuned", false,
                "Internal: lowers the old default suppression strength (1.5) to the trained default (1.0) once so whispers stay clear.");
            if (!voiceNoiseTuned.Value)
            {
                if (UnityEngine.Mathf.Abs(VoiceNoiseSuppressionStrength.Value - 1.5f) < 0.01f)
                    VoiceNoiseSuppressionStrength.Value = DefaultNoiseSuppressionStrength;
                voiceNoiseTuned.Value = true;
            }
            VoiceRadioWorldSounds = config.Bind("Voice", "VoiceRadioWorldSounds", true,
                "Your keyed walkie also sends the sounds around you, as loud as they reach you (not music or menu sounds). Off: your voice only.");
            VoicePlayerVolumes = config.Bind("Voice", "VoicePlayerVolumes", "",
                "How loud each other player is heard, by name: name=volume entries (0 muted, 1 as recorded, up to about 16 = +24 dB) separated by |. Set in Multiplayer > Settings > Voice > Players.");
            VoiceAlertsEnemies = config.Bind("Voice", "VoiceAlertsEnemies", true,
                "Host: creatures hear players talk. Normal speech carries about as far as a walking step, a shout farther than running; a whisper is not heard.");
            WalkieAlertsEnemies = config.Bind("Voice", "WalkieAlertsEnemies", true,
                "Host: a walkie playing radio talk is a sound where its carrier stands (about 160 units in hand, 100 in a pocket). Needs VoiceAlertsEnemies too. Off: walkies are silent to creatures.");
            MapPingRequiresNav = config.Bind("Gameplay", "MapPingRequiresNav", true,
                "Host: a map ping only reaches far players carrying a navigation device (a vanilla map item, or the Reoccurring Nightmare Military Navigation Device / GPS). Players within MapPingNearDistance of the pinger see it outright. Off: anyone sees every ping as before. The host's value decides.");
            MapPingNearDistance = config.Bind("Gameplay", "MapPingNearDistance", 1300f,
                "Host: players within this many game units of the pinger see the ping outright (1300 is about a shout's carry); farther players need a navigation device. The host's value decides.");
            WalkieWorkbenchLevel = config.Bind("Gameplay", "WalkieWorkbenchLevel", 3,
                "Workbench level that crafts the walkie-talkie (1-5, uses the highest bench level when higher than any bench). 1 keeps the old easy recipe, 3 moves it past the hotbar upgrades. Each player uses their own value. Also in Multiplayer > Settings.");
            // Entity spawner moved to standalone plugin YokWare.EntitySpawner.

            // Dev = every category + LegacyInfo dumps + [Perf], and the least any install logs
            // (ModLog.MinPreset: Public/Support are raised to it). Trace = max capture.
            LogPresetSetting = config.Bind("Logging", "LogPreset", "Dev",
                "Dev (default and minimum: Public or Support log as Dev)=every category + LegacyInfo dumps + [Perf]. Trace=max capture (Legacy + high-freq Verbose; costs frame time). Restart after change.");
            LogMinLevelSetting = config.Bind("Logging", "LogMinLevel", "Event",
                "Error | Warn | Event | Info | Trace. LegacyInfo runs on LogPreset=Dev or Trace.");
            LogExtraCategories = config.Bind("Logging", "LogExtraCategories", "",
                "Optional Event categories on top of preset (comma): Core,Network,Session,Combat,Entity,Physics,Container,World,AI,Dream,Death,Audio,UI,Save.");
            LogTraceCategories = config.Bind("Logging", "LogTraceCategories", "none",
                "Categories allowed for Trace when not full Trace preset, or 'none'.");
            LogRateLimitSeconds = config.Bind("Logging", "LogRateLimitSeconds", 1f,
                "Minimum seconds between identical TraceRate keys (spam guard).");
            // Local dual-box default: full lines in BepInEx/LogOutput.log (set true for public pastebins).
            LogRedactPaths = config.Bind("Logging", "LogRedactPaths", false,
                "Strip absolute paths to filenames in log lines (safer pastebins).");
            LogRedactIPs = config.Bind("Logging", "LogRedactIPs", true,
                "Mask IPv4 in log lines. On by default so shared logs do not leak addresses; "
                + "set false to see full IPs while debugging your own LAN.");
            LogIncludeStacks = config.Bind("Logging", "LogIncludeStacks", true,
                "Include full exception stacks on Error (also on for Dev/Trace).");

            VerboseLogging = config.Bind("Debug", "VerboseLogging", false,
                "If true and LogPreset=Public, forces Trace.");
            VerboseLightSync = config.Bind("Debug", "VerboseLightSync", false,
                "Transition light sync logs. Leave false unless debugging lights.");
            VerboseEntitySync = config.Bind("Debug", "VerboseEntitySync", false,
                "Deep entity sync logs (anim/interp/reaction/damage/spawn). Rate-limited Trace + "
                + "lifecycle Events. Off by default; set true for dual-box diagnosis. "
                + "Also enables Entity/Combat/AI Trace under Support without full Trace preset.");
            FreeCursorForDualBox = config.Bind("Debug", "FreeCursorForDualBox", false,
                "Force Cursor.lockState=None (skip vanilla Confined). Off by default (vanilla confine). "
                + "Linux dual-box testers (Hyprland/Wayland, Wine/Proton SecondDarkwood) set this true: "
                + "Confined ClipCursor traps the mouse and blur-release can freeze the Wine window.");
            PerfProbe = config.Bind("Debug", "PerfProbe", false,
                "Co-op frame-cost probe: per-frame timing + [Perf] line every 2 s while connected. "
                + "Always on under LogPreset=Dev/Trace; set true to capture it under Support/Public.");
            DesyncCheck = config.Bind("Debug", "DesyncCheck", true,
                "Host sends each client a fingerprint of the world state they should share; the client "
                + "compares it with its own and logs any difference that lasts two checks as a DESYNC "
                + "line (both logs). Needs the host's setting on; a client with it off ignores digests.");
            DesyncCheckIntervalSec = config.Bind("Debug", "DesyncCheckIntervalSec", 15,
                "Seconds between desync checks (clamped 5..300).");

            // AllowJoinDuringDream became true by default. A cfg written before keeps the old
            // false; turn it on once, then leave the player's choice alone.
            var dreamJoinDefaulted = config.Bind("Network", "AllowJoinDuringDreamDefaultApplied", false,
                "Internal: AllowJoinDuringDream was switched to its new default (true) once.");
            if (!dreamJoinDefaulted.Value)
            {
                AllowJoinDuringDream.Value = true;
                dreamJoinDefaulted.Value = true;
            }
        }

        /// <summary>True when VerboseLightSync is enabled (safe if unbound).</summary>
        public static bool IsVerboseLightSync =>
            VerboseLightSync != null && VerboseLightSync.Value;

        /// <summary>True when the PerfProbe flag is enabled (safe if unbound — defaults off).</summary>
        public static bool IsPerfProbe => PerfProbe != null && PerfProbe.Value;

        /// <summary>True when VerboseEntitySync is enabled (safe if unbound — defaults off).</summary>
        public static bool IsVerboseEntitySync =>
            VerboseEntitySync != null && VerboseEntitySync.Value;
    }
}
