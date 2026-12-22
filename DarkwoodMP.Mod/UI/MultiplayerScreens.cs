using System;
using System.Collections.Generic;
using System.IO;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using UnityEngine;
using YokWare.VanillaMenu;

namespace DWMPHorde
{
    /// <summary>
    /// The screens behind MULTIPLAYER, in the look of the vanilla Profiles and Options menus:
    /// Multiplayer (what the player can do now), Host, Join, Settings, and the profile picker for
    /// the host's world. On the title screen they lead into a game; in the pause menu they run the
    /// session (invite, send the world again, restore the character, leave).
    /// </summary>
    internal static partial class MultiplayerScreens
    {
        private static VmScreen _root; // process-scoped: menu screens, rebuilt on show
        private static VmScreen _host; // process-scoped: menu screens
        private static VmScreen _join; // process-scoped: menu screens
        private static VmScreen _friends; // process-scoped: menu screens
        private static VmScreen _settings; // process-scoped: menu screens
        private static VmScreen _hostSettings; // process-scoped: menu screens
        private static VmScreen _picker; // process-scoped: menu screens
        private static VmScreen _restore; // process-scoped: character backup history screen
        private static int _restorePage; // process-scoped: paging for backup history screen
        private static VmScreen _nightmare; // process-scoped: Nightmare setup and settings screen
        private static bool _nightmareInvite; // process-scoped: invite context while the setup screen is open
        private static bool _nightmareSaveFailed; // process-scoped: visible until the next settings attempt or screen entry
        private static VmSettingsPage _settingsPage; // process-scoped: Apply / Revert to default of Settings
        private static VmSettingsPage _hostSettingsPage; // process-scoped: Apply / Revert to default of Host settings
        private static string _pickerStatus; // process-scoped: menu status line
        private static float _pickerStatusUntil; // process-scoped: menu status line timer

        private static LanNetworkManager Net => ModRuntime.Network;
        private static NetworkRole Role => Net != null ? Net.Role : NetworkRole.Offline;

        private static void Ensure()
        {
            if (_root != null)
                return;
            _root = new VmScreen("Multiplayer") { Build = BuildRoot, Signature = RootSignature, Tick = TickStatus };
            _host = new VmScreen("MultiplayerHost") { Build = BuildHost, Parent = _root, Tick = TickStatus };
            _join = new VmScreen("MultiplayerJoin") { Build = BuildJoin, Signature = JoinSignature, Parent = _root, Tick = TickStatus };
            _friends = new VmScreen("MultiplayerSteamFriends") { Build = BuildFriends, Signature = JoinSignature, Parent = _join, Tick = TickFriends };
            _settings = new VmScreen("MultiplayerSettings") { Build = BuildSettings, Parent = _root };
            _hostSettings = new VmScreen("MultiplayerHostSettings") { Build = BuildHostSettings, Signature = HostSettingsSignature, Parent = _root };
            _settingsPage = new VmSettingsPage(_settings, SettingsEntries);
            _hostSettingsPage = new VmSettingsPage(_hostSettings, HostSettingsEntries);
            EnsureVoice();
            EnsureExtra();
            _picker = new VmScreen("MultiplayerWorldCopy") { Build = BuildPicker, Parent = _join, Tick = TickStatus, OnBack = PickerBack };
            _restore = new VmScreen("MultiplayerRestoreBackup") { Build = BuildRestoreScreen, Parent = _root, Tick = TickStatus };
            _nightmare = new VmScreen("MultiplayerNightmare") { Build = BuildNightmare };
        }

        /// <summary>MULTIPLAYER in the title or pause stack.</summary>
        internal static void OpenRoot()
        {
            Ensure();
            ModLog.Event(LogCat.Session, "MULTIPLAYER menu opened (" + (GameScreen.AtTitle ? "title" : "pause") + ")");
            if (ShouldShowNightmareSetup)
                OpenNightmare(fromSettings: false);
            else
                Vm.Open(_root);
        }

        private static bool ShouldShowNightmareSetup =>
            InstalledGame.IsNightmare && !InstalledGame.NightmareCoopEnabled && ModRuntime.PatchingHealthy;

        private static void OpenNightmare(bool fromSettings, bool steamInvite = false)
        {
            _nightmare.Parent = fromSettings ? _settings : null;
            _nightmareInvite = steamInvite;
            _nightmareSaveFailed = false;
            Vm.Open(_nightmare);
        }

        private static void BuildNightmare(VmBuilder b)
        {
            b.Header("Reoccurring Nightmare co-op");
            b.Label(Loc.T("Reoccurring Nightmare v1.1g detected."), 0f, 150f, TextAnchor.MiddleCenter, Vm.Grey, 560);
            b.Label(Loc.T("Co-op is experimental. Everyone must use v1.1g and opt in."),
                0f, 100f, TextAnchor.MiddleCenter, Vm.Grey, 560);

            bool enabled = InstalledGame.NightmareCoopEnabled;
            bool requested = InstalledGame.NightmareCoopRequested;
            bool pending = enabled != requested;
            string state = pending
                ? (requested ? "Restart Darkwood to enable Nightmare co-op." : "Restart Darkwood to disable Nightmare co-op.")
                : (enabled ? "Nightmare co-op is on." : "Nightmare co-op is off.");
            b.Label(Loc.T(state), 0f, 30f, TextAnchor.MiddleCenter, Vm.Grey, 560);

            if (_nightmareSaveFailed)
                b.Label(Loc.T("Could not save the co-op setting. Check the log and try again."),
                    0f, -15f, TextAnchor.MiddleCenter, Vm.Grey, 560);
            else if (_nightmareInvite)
                b.Label(Loc.T("After enabling co-op and restarting, accept the Steam invite again."),
                    0f, -15f, TextAnchor.MiddleCenter, Vm.Grey, 560);

            string action = pending
                ? (enabled ? "Keep co-op on" : "Keep co-op off")
                : (enabled ? "Disable on next launch" : "Enable on next launch");
            b.Item(action, -85f, () => SetNightmareCoop(!requested), enabled: ModConfig.EnableNightmarePlaytest != null);
            b.Back();
        }

        private static void SetNightmareCoop(bool requested)
        {
            try
            {
                ModConfig.EnableNightmarePlaytest.Value = requested;
                _nightmareSaveFailed = false;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _nightmareSaveFailed = true;
                ModLog.Error(LogCat.Session, "Could not save the Nightmare co-op setting.", ex);
            }
            _nightmare.Rebuild();
        }

        /// <summary>A connect began outside the Join screen (Steam invite): show its progress.</summary>
        internal static void OpenJoinProgress()
        {
            Ensure();
            if (GameScreen.AtTitle && Vm.Menu != null && Vm.Menu.gameObject.activeInHierarchy)
                Vm.Open(_join);
        }

        internal static void OpenSlotPicker()
        {
            Ensure();
            Vm.Open(_picker);
        }

        /// <summary>
        /// Show invite setup and open the profile picker when the host's world arrives.
        /// </summary>
        internal static void AutoOpen()
        {
            if (Core.loadingGame && Vm.Current != null)
            {
                Vm.CloseAll(restoreMenu: false);
                return;
            }
            if (Net?.HasSteamInviteBlockedByCompatibility == true && Role == NetworkRole.Offline
                && Core.mainMenu && !Core.loadingGame
                && Vm.Current?.ConfirmUp != true && VmTextField.Editing == null
                && Vm.Menu != null && Vm.Menu.gameObject.activeInHierarchy
                && Net.ConsumeSteamInviteBlockedByCompatibility())
            {
                Ensure();
                if (ShouldShowNightmareSetup)
                    OpenNightmare(fromSettings: false, steamInvite: true);
                else
                    Vm.Open(_root);
                return;
            }

            if (!GameScreen.AtTitle || Net == null)
                return;
            var share = Net.WorldSaveShare;
            if (share == null || !share.IsAwaitingSlotPick || share.HasTerminalShareFailure || Role == NetworkRole.Offline)
                return;
            if (Vm.Current?.ConfirmUp == true)
                return;
            MainMenu menu = Vm.Menu;
            if (menu == null || !menu.gameObject.activeInHierarchy)
                return;
            Ensure();
            if (Vm.Current == _picker)
                return;
            ModLog.Event(LogCat.Session, "Host world downloaded — profile picker opened");
            Vm.Open(_picker);
        }

        // ------------------------------------------------------------------
        // Status line (under the heading of every screen)
        // ------------------------------------------------------------------

        private static tk2dTextMesh _status; // process-scoped: the shown screen's status label
        private static string _statusShown; // process-scoped: menu status line
        private static string _statusLine; // process-scoped: untranslated line _statusShown was made from
        private static string _statusLang; // process-scoped: Loc.Language _statusShown was made in
        private static bool _statusFlashOnly; // process-scoped: true on settings/sub-screens that only show flash notices
        private static string _hostLine; // process-scoped: last host status line
        private static string _hostLineWhere; // process-scoped: its session kind
        private static int _hostLineOthers = -1; // process-scoped: its player count

        /// <summary>The status line for the active screen; <paramref name="flashOnly"/> suppresses persistent session banners on settings sub-screens.</summary>
        private static void StatusLabel(VmBuilder b, float z = -125f, bool flashOnly = false)
        {
            _statusShown = null;
            _statusFlashOnly = flashOnly;
            _status = b.Label("", 0f, z, TextAnchor.MiddleCenter, Vm.Grey, 560);
            TickStatus();
        }

        private static void TickStatus()
        {
            if (_status == null)
                return;
            string line = StatusText();
            if (_statusShown != null && string.Equals(line, _statusLine, StringComparison.Ordinal)
                && ReferenceEquals(Loc.Language, _statusLang))
                return;
            _statusLine = line;
            _statusLang = Loc.Language;
            string shown = string.IsNullOrEmpty(line) ? "" : Loc.T(line);
            if (shown == _statusShown)
                return;
            _statusShown = shown;
            Vm.SetText(_status, shown);
        }

        private static string StatusText()
        {
            if (Vm.Current == _picker && !string.IsNullOrEmpty(_pickerStatus) && Time.realtimeSinceStartup < _pickerStatusUntil)
                return _pickerStatus;
            string flash = MainMenuMultiplayerInject.FlashLine;
            if (flash != null)
                return flash;
            if (_statusFlashOnly)
                return null;
            var net = Net;
            if (net == null)
                return null;
            if (net.Role == NetworkRole.Host)
            {
                int others = net.ConnectedPlayerCount;
                string where = net.IsSteamSession ? "Hosting a Steam game" : "Hosting on the local network";
                if (MainMenuMultiplayerInject.HostWaitingForSave)
                    return where + " — choose a profile to play";
                string share = net.WorldSaveShare != null ? net.WorldSaveShare.ProgressText : null;
                if (!string.IsNullOrEmpty(share) && net.WorldSaveShare.IsBusy)
                    return share;
                if (_hostLine == null || others != _hostLineOthers || !ReferenceEquals(where, _hostLineWhere))
                {
                    _hostLineOthers = others;
                    _hostLineWhere = where;
                    _hostLine = others == 1 ? where + " — 1 player joined" : where + " — " + others + " players joined";
                }
                return _hostLine;
            }
            string joinLine = MainMenuMultiplayerInject.JoinStatusLine();
            if (joinLine == "Connected" && net.Role == NetworkRole.Client)
            {
                int ping = net.GetHostPingMs();
                if (ping >= 0)
                    return "Connected (" + ping + " ms)";
            }
            return joinLine;
        }

        // ------------------------------------------------------------------
        // Multiplayer
        // ------------------------------------------------------------------

        private static string RootSignature()
        {
            var net = Net;
            var share = net?.WorldSaveShare;
            return GameScreen.AtTitle + "|" + Role + "|" + (net != null && net.IsSteamSession)
                + "|" + MainMenuMultiplayerInject.HostWaitingForSave + "|" + (share != null && share.IsAwaitingEnterWorld)
                + "|" + CanRestoreSelf(out _);
        }

        private static void BuildRoot(VmBuilder b)
        {
            b.Header("Multiplayer");
            if (Role == NetworkRole.Offline && ModRuntime.SessionStartBlockReason is string reason)
            {
                b.Label(Loc.T(reason), 0f, 115f, TextAnchor.MiddleCenter, Vm.Grey, 560);
                b.Back();
                return;
            }
            StatusLabel(b, 192f);
            var items = new List<KeyValuePair<string, Action>>(6);
            var net = Net;
            NetworkRole role = Role;
            if (GameScreen.AtTitle)
            {
                if (role == NetworkRole.Offline)
                {
                    items.Add(Entry("Host", () => Vm.Open(_host)));
                    items.Add(Entry("Join", () => Vm.Open(_join)));
                }
                else if (role == NetworkRole.Host)
                {
                    items.Add(Entry("Choose a profile", ChooseHostProfile));
                    if (net != null && net.IsSteamSession)
                    {
                        items.Add(Entry("Invite friends", InviteFriends));
                        items.Add(Entry("Copy lobby id", CopyLobbyId));
                    }
                    else if (net != null)
                    {
                        items.Add(Entry("Copy address", CopyLanAddress));
                    }
                }
                else
                {
                    var share = net?.WorldSaveShare;
                    if (share != null && share.IsAwaitingEnterWorld && !share.HasTerminalShareFailure)
                        items.Add(Entry("Enter world", MainMenuMultiplayerInject.EnterWorld));
                    else
                        items.Add(Entry("Join", () => Vm.Open(_join)));
                }
            }
            else
            {
                if (role == NetworkRole.Offline)
                    items.Add(Entry("Host this game", () => Vm.Open(_host)));
                if (role == NetworkRole.Host && net != null && net.IsSteamSession)
                {
                    items.Add(Entry("Invite friends", InviteFriends));
                    items.Add(Entry("Copy lobby id", CopyLobbyId));
                }
                else if (role == NetworkRole.Host && net != null)
                {
                    items.Add(Entry("Copy address", CopyLanAddress));
                }
                if (role == NetworkRole.Host)
                    items.Add(Entry("Send the world again", ResendWorld));
                if (role != NetworkRole.Offline)
                    items.Add(Entry("Party", () => { _partyPage = 0; Vm.Open(_party); }));
                if (role == NetworkRole.Client && CanRestoreSelf(out _))
                    items.Add(Entry("Restore my character", OpenRestoreScreen));
                if (ModConfig.StuckRecoveryButton != null && ModConfig.StuckRecoveryButton.Value && Sync.StuckRecovery.CanUse())
                    items.Add(Entry("Back to my hideout", ConfirmGoHome));
            }
            items.Add(Entry("Settings", () => Vm.Open(_settings)));
            // What a host decides for everyone: a client in a game plays by the host's choice.
            if (role != NetworkRole.Client)
                items.Add(Entry("Host settings", () => Vm.Open(_hostSettings)));
            if (role != NetworkRole.Offline)
                items.Add(Entry("Disconnect", ConfirmDisconnect));

            float topZ = items.Count >= 7 ? 142f : Vm.ItemTopZ;
            float step = items.Count >= 9 ? 34f : items.Count >= 7 ? 38f : items.Count >= 6 ? 44f : Vm.ItemStep;
            for (int i = 0; i < items.Count; i++)
                b.Item(items[i].Key, topZ - step * i, items[i].Value);
            b.Back();
            // A LAN host has nothing to hand out but this: the address the others type in.
            if (role == NetworkRole.Host && net != null && !net.IsSteamSession)
                b.Label(Loc.T("Your address") + ": " + LanAddressText(), 0f, -215f, TextAnchor.MiddleCenter, Vm.Grey, 760);
            b.Label(PluginInfo.Name + " " + PluginInfo.Version, 0f, -265f, TextAnchor.MiddleCenter, Vm.Dim);
        }

        private static string _lanAddress; // process-scoped: menu text, refreshed every few seconds
        private static string _lanCopyAddress; // process-scoped: clipboard text paired with _lanAddress
        private static float _lanAddressAt = -100f; // process-scoped: menu text timer
        private static int _lanAddressPort = -1; // process-scoped: host port _lanAddress was built for

        private static void RefreshLanAddressCache()
        {
            int port = ModConfig.GetHostPort();
            if (_lanAddress != null && _lanAddressPort == port && Time.realtimeSinceStartup - _lanAddressAt < 5f)
                return;
            _lanAddressAt = Time.realtimeSinceStartup;
            _lanAddressPort = port;
            var display = new List<string>(4);
            var rawIps = new List<string>(4);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up
                        || nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                        continue;
                    foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                    {
                        System.Net.IPAddress ip = ua.Address;
                        if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || System.Net.IPAddress.IsLoopback(ip))
                            continue;
                        string text = ip.ToString();
                        // 169.254.x.x: a card with no network behind it.
                        if (text.StartsWith("169.254.", StringComparison.Ordinal) || !seen.Add(text))
                            continue;
                        string nicName = (nic.Name ?? "").Trim();
                        display.Add(string.IsNullOrEmpty(nicName)
                            ? text + ":" + port
                            : nicName + ": " + text + ":" + port);
                        rawIps.Add(text + ":" + port);
                    }
                }
            }
            catch (Exception ex)
            {
                ModLog.Warn(LogCat.Session, "LAN address lookup failed: " + ex.Message);
            }
            if (display.Count == 0)
            {
                _lanAddress = "?:" + port;
                _lanCopyAddress = "";
            }
            else
            {
                _lanAddress = string.Join(" / ", display.ToArray());
                _lanCopyAddress = rawIps.Count == 1 ? rawIps[0] : _lanAddress;
            }
        }

        /// <summary>This computer's local network addresses and the host port.</summary>
        private static string LanAddressText()
        {
            if (ModConfig.TryGetHostAddress(out System.Net.IPAddress typed))
                return typed + ":" + ModConfig.GetHostPort();
            RefreshLanAddressCache();
            return _lanAddress;
        }

        private static string LanCopyAddressText()
        {
            if (ModConfig.TryGetHostAddress(out System.Net.IPAddress typed))
                return typed + ":" + ModConfig.GetHostPort();
            RefreshLanAddressCache();
            return _lanCopyAddress;
        }

        private static void CopyToClipboard(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;
            try { GUIUtility.systemCopyBuffer = text; }
            catch (Exception ex) { ModLog.Swallowed(ex); }
        }

        private static void CopyLanAddress()
        {
            string addr = LanCopyAddressText();
            if (string.IsNullOrEmpty(addr))
            {
                MainMenuMultiplayerInject.Flash("No local network address found");
                return;
            }
            CopyToClipboard(addr);
            MainMenuMultiplayerInject.Flash("Address copied");
        }

        private static void CopyLobbyId()
        {
            var net = Net;
            if (net == null || !net.IsSteamSession || string.IsNullOrEmpty(net.SteamLobbyIdText))
            {
                MainMenuMultiplayerInject.Flash("Steam lobby is not ready yet");
                return;
            }
            CopyToClipboard(net.SteamLobbyIdText);
            MainMenuMultiplayerInject.Flash("Lobby id copied");
        }

        private static KeyValuePair<string, Action> Entry(string english, Action a) => new KeyValuePair<string, Action>(english, a);

        private static void ChooseHostProfile()
        {
            MainMenu menu = Vm.Menu;
            Vm.CloseAll(restoreMenu: false);
            if (menu != null)
                menu.displayProfilesMenu();
        }

        private static void InviteFriends()
        {
            var net = Net;
            if (net == null || !net.IsSteamSession || string.IsNullOrEmpty(net.SteamLobbyIdText))
                return;
            CopyToClipboard(net.SteamLobbyIdText);
            net.InviteSteamFriends();
            MainMenuMultiplayerInject.Flash(Networking.Steam.SteamBackend.OverlayEnabled()
                ? "Lobby id copied — invite friends in the Steam overlay"
                : "The Steam overlay is off — lobby id copied, friends can also join from this game's Steam friends list");
        }

        private static void ResendWorld()
        {
            var net = Net;
            if (net == null || net.Role != NetworkRole.Host)
                return;
            if (!net.IsConnected || !net.IsHandshakeComplete)
            {
                MainMenuMultiplayerInject.Flash("Nobody has joined yet");
                return;
            }
            if (net.WorldSaveShare == null || net.WorldSaveShare.IsBusy)
            {
                MainMenuMultiplayerInject.Flash("The world is already being sent");
                return;
            }
            net.WorldSaveShare.ScheduleHostResend();
            MainMenuMultiplayerInject.Flash("Sending the world to the other players…");
        }

        private static void ConfirmDisconnect()
        {
            VmScreen s = Vm.Current;
            string q = Role == NetworkRole.Host
                ? "Stop hosting? The other players are moved to a new host when one can take over."
                : "Leave the game?";
            s?.Confirm(q, yes =>
            {
                if (!yes)
                    return;
                MainMenuMultiplayerInject.Disconnect();
                // Alone again in the pause menu: it pauses the game, as in single player. (A host
                // handing over stays online until the hand-off is done and keeps the co-op rule.)
                if (Role == NetworkRole.Offline)
                    Sync.PauseMenuSync.PauseAlone();
                Vm.Current?.Rebuild();
            });
        }

        // ------------------------------------------------------------------
        // Host
        // ------------------------------------------------------------------

        private static void BuildHost(VmBuilder b)
        {
            ModLog.Event(LogCat.UI, "Host screen built (title=" + GameScreen.AtTitle + ")");
            b.Header("Host");
            StatusLabel(b, -145f);
            bool steam = Networking.Steam.SteamBackend.IsSteamReady(out _);
            b.Label(Loc.T(GameScreen.AtTitle
                    ? "Choose a profile next. Other players join once you are in the game."
                    : "Other players get a copy of this world when they join."),
                0f, 160f, TextAnchor.MiddleCenter, Vm.Grey, 560);
            b.Item("Steam", Vm.ItemTopZ - Vm.ItemStep * 1, () => StartHost(steam: true), enabled: steam);
            b.Item("Local network", Vm.ItemTopZ - Vm.ItemStep * 2, () => StartHost(steam: false));
            // Local network only: the address the others type in. Empty = this computer's own,
            // found from its network cards; a VPN or forwarded address has to be typed.
            b.TextField("Address", Vm.ItemTopZ - Vm.ItemStep * 2 - 45f, () => ModConfig.HostAddress?.Value ?? "", SetHostAddress, 15,
                accept: c => char.IsDigit(c) || c == '.');
            b.TextField("Port", Vm.ItemTopZ - Vm.ItemStep * 2 - 85f, () => ModConfig.GetHostPort().ToString(), SetHostPort, 5, accept: char.IsDigit);
            b.Item("Copy address", Vm.ItemTopZ - Vm.ItemStep * 2 - 135f, CopyLanAddress);
            b.Back();
            b.Label(Loc.T("Your address") + ": " + LanAddressText(), 0f, -218f, TextAnchor.MiddleCenter, Vm.Grey, 760);
        }

        private static void SetHostAddress(string v)
        {
            if (ModConfig.HostAddress == null)
                return;
            ModConfig.HostAddress.Value = (v ?? "").Trim();
            Networking.LanNetworkManager.InvalidateLanIPv4Cache();
            Vm.Current?.Rebuild();
        }

        private static void StartHost(bool steam)
        {
            bool ok = steam ? MainMenuMultiplayerInject.HostSteam() : MainMenuMultiplayerInject.HostLan();
            if (!ok)
                return;
            // A Steam host has one thing to do next: call the others in.
            if (steam)
                Net?.InviteSteamFriendsWhenReady();
            if (GameScreen.AtTitle)
                ChooseHostProfile();
            else
                Vm.Open(_root);
        }

        // ------------------------------------------------------------------
        // Join (title screen)
        // ------------------------------------------------------------------

        private static string JoinSignature()
        {
            var share = Net?.WorldSaveShare;
            return Role + "|" + MainMenuMultiplayerInject.JoinPending
                + "|" + (share != null && share.IsAwaitingEnterWorld) + "|" + (share != null && share.HasTerminalShareFailure);
        }

        private static void BuildJoin(VmBuilder b)
        {
            ModLog.Event(LogCat.UI, "Join screen built (role=" + Role + " pending=" + MainMenuMultiplayerInject.JoinPending + ")");
            b.Header("Join");
            StatusLabel(b);
            NetworkRole role = Role;
            bool busy = role != NetworkRole.Offline || MainMenuMultiplayerInject.JoinPending;
            if (!busy)
            {
                // Options-style rows; the Options menu sits 100 units above the centre.
                b.TextField("Address", 100f + 60f, () => ModConfig.ConnectAddress?.Value ?? "",
                    v => { if (ModConfig.ConnectAddress != null) ModConfig.ConnectAddress.Value = v; }, 64);
                b.TextField("Port", 100f + 20f, () => ModConfig.GetConnectPort().ToString(), SetConnectPort, 5, accept: char.IsDigit);
                b.TextField("Password", 100f - 20f, () => ModConfig.JoinPassword?.Value ?? "",
                    v => { if (ModConfig.JoinPassword != null) ModConfig.JoinPassword.Value = v; }, 64, masked: true);
                b.Item("Connect", 100f - 70f, MainMenuMultiplayerInject.JoinLan);

                bool steam = Networking.Steam.SteamBackend.IsSteamReady(out _);
                b.Item("Steam friends", 100f - 130f, () => Vm.Open(_friends), enabled: steam);
                b.Back();
                return;
            }

            var share = Net?.WorldSaveShare;
            if (role == NetworkRole.Client && share != null && share.IsAwaitingEnterWorld && !share.HasTerminalShareFailure)
            {
                b.Item("Enter world", Vm.ItemTopZ - Vm.ItemStep, MainMenuMultiplayerInject.EnterWorld);
                b.Item("Disconnect", Vm.ItemTopZ - Vm.ItemStep * 2, ConfirmDisconnect);
            }
            else if (role == NetworkRole.Host)
            {
                b.Item("Choose a profile", Vm.ItemTopZ - Vm.ItemStep, ChooseHostProfile);
                b.Item("Disconnect", Vm.ItemTopZ - Vm.ItemStep * 2, ConfirmDisconnect);
            }
            else
            {
                if (role == NetworkRole.Offline || !Net.IsHandshakeComplete)
                    b.Item("Cancel", Vm.ItemTopZ - Vm.ItemStep, () => MainMenuMultiplayerInject.Disconnect());
                else
                    b.Item("Disconnect", Vm.ItemTopZ - Vm.ItemStep, ConfirmDisconnect);
            }
            b.Back();
        }

        // ------------------------------------------------------------------
        // Join > Steam friends
        // ------------------------------------------------------------------

        private const int MaxFriendRowsPerPage = 3;
        private const int MaxFriendLobbiesFetched = 64;

        private static void TickFriends()
        {
            TickStatus();
            if (Role == NetworkRole.Offline && !MainMenuMultiplayerInject.JoinPending
                && Vm.Current == _friends && VmTextField.Editing == null
                && Time.realtimeSinceStartup >= _friendsRefreshAt)
            {
                _friendsRefreshAt = Time.realtimeSinceStartup + 5f;
                _friends.Rebuild();
            }
        }

        /// <summary>
        /// Friends who are in a lobby of this game right now, each one click to join, with paging
        /// and 5-second auto-refresh.
        /// </summary>
        private static void BuildFriends(VmBuilder b)
        {
            _friendsRefreshAt = Time.realtimeSinceStartup + 5f;
            b.Header("Steam friends");
            StatusLabel(b, 196f);
            if (Role != NetworkRole.Offline || MainMenuMultiplayerInject.JoinPending)
            {
                // The join is under way: its progress and buttons are the Join screen's.
                b.Item("Cancel", Vm.ItemTopZ - Vm.ItemStep, () => MainMenuMultiplayerInject.Disconnect());
                b.Back();
                return;
            }

            List<Networking.Steam.SteamBackend.SteamFriendLobby> lobbies =
                Networking.Steam.SteamBackend.FindFriendLobbies(MaxFriendLobbiesFetched);
            float z = Vm.ItemTopZ + 12f;
            const float step = 36f;
            if (lobbies.Count == 0)
            {
                b.Label(Loc.T("No friend is hosting right now. Ask the host for an invite, or type in the lobby id."),
                    0f, z, TextAnchor.MiddleCenter, Vm.Grey, 560);
                z -= step;
            }
            else
            {
                int totalPages = (lobbies.Count + MaxFriendRowsPerPage - 1) / MaxFriendRowsPerPage;
                _friendsPage = Mathf.Clamp(_friendsPage, 0, Math.Max(0, totalPages - 1));
                int start = _friendsPage * MaxFriendRowsPerPage;
                int end = Math.Min(lobbies.Count, start + MaxFriendRowsPerPage);
                for (int i = start; i < end; i++)
                {
                    var f = lobbies[i];
                    ulong id = f.LobbyId;
                    string label = f.Name;
                    if (f.Members > 0 && f.MaxMembers > 0)
                        label += " (" + f.Members + "/" + f.MaxMembers + ")";
                    if (!string.IsNullOrEmpty(f.Version) && !string.Equals(f.Version, PluginInfo.Version, StringComparison.Ordinal))
                        label += " [" + f.Version + "]";
                    b.Item(label, z, () => JoinFriendLobby(id));
                    z -= step;
                }
                if (totalPages > 1)
                {
                    b.Item(Loc.T("Next page") + " (" + (_friendsPage + 1) + "/" + totalPages + ")", z, () =>
                    {
                        _friendsPage = (_friendsPage + 1) % totalPages;
                        _friends.Rebuild();
                    });
                    z -= step;
                }
            }
            // Steam's own friends list: "Join Game" on a friend there, or an invite in the chat,
            // lands in the same join as a row above.
            b.Item("Open Steam friends list", z, OpenSteamFriends);
            z -= step;
            b.Item("Refresh", z, () => Vm.Current?.Rebuild());

            b.TextField("Steam lobby", -72f, () => ModConfig.SteamLobbyId?.Value ?? "",
                v => { if (ModConfig.SteamLobbyId != null) ModConfig.SteamLobbyId.Value = v; }, 24, accept: char.IsDigit,
                enabled: true);
            b.Item("Join the lobby", -114f, JoinTypedLobby);
            b.Back();
        }

        private static void OpenSteamFriends()
        {
            if (!Networking.Steam.SteamBackend.OpenFriendsOverlay())
                MainMenuMultiplayerInject.Flash("The Steam overlay is off — turn it on in Steam, or pick a friend here");
        }

        private static void JoinFriendLobby(ulong lobbyId)
        {
            if (ModConfig.SteamLobbyId != null)
                ModConfig.SteamLobbyId.Value = lobbyId.ToString();
            JoinTypedLobby();
        }

        private static void JoinTypedLobby()
        {
            MainMenuMultiplayerInject.JoinSteam();
            // The Join screen shows the progress, the cancel button and the world download.
            if (Role != NetworkRole.Offline || MainMenuMultiplayerInject.JoinPending)
                Vm.Open(_join);
        }

        private static void SetConnectPort(string v)
        {
            if (ModConfig.ConnectPort == null)
                return;
            if (int.TryParse(v, out int p))
                ModConfig.ConnectPort.Value = Mathf.Clamp(p, ModConfig.MinPort, ModConfig.MaxPort);
        }

        private static void SetHostPort(string v)
        {
            if (ModConfig.HostPort == null)
                return;
            if (int.TryParse(v, out int p))
                ModConfig.HostPort.Value = Mathf.Clamp(p, ModConfig.MinPort, ModConfig.MaxPort);
            _lanAddress = null;
            Vm.Current?.Rebuild();
        }

        // ------------------------------------------------------------------
        // Settings
        // ------------------------------------------------------------------

        private const float SettingsTabsZ = 178f + 115f;

        private static void BuildSettingsTabs(VmBuilder b, int activeTab, VmSettingsPage page)
        {
            b.Tabs(SettingsTabsZ, activeTab,
                ("General", () => page.LeaveTo(_settings)),
                ("Voice", () => page.LeaveTo(_voice)),
                ("Text chat", () => page.LeaveTo(_chatSettings)));
        }

        private static string HostSettingsSignature() => Role.ToString();

        private static readonly string[] YesNo = { "No", "Yes" };
        private static readonly string[] VoiceChoices = { "Off", "Push to talk", "Always on" };
        private static readonly string[] NameChoices = { "Off", "When pointed at", "Always" };
        private static readonly string[] NameValues = { "off", "pointed", "always" };
        private static readonly string[] LobbyChoices = { "Friends only", "Public", "Invite only" };
        private static readonly string[] LobbyValues = { "friends", "public", "private" };
        private static readonly string[] LootChoices = { "Off", "Scales with party" };
        private static readonly string[] BenchChoices = { "1", "2", "3" };
        private static readonly int[] BenchValues = { 1, 2, 3 };
        private static readonly string[] PingDistanceChoices = { "650", "1300", "2600" };
        private static readonly float[] PingDistanceValues = { 650f, 1300f, 2600f };
        private static readonly string[] NightMonsterChoices = { "x1", "x1.5", "x2", "x3", "x4", "x5", "x7", "x10" };
        private static readonly float[] NightMonsterValues = { 1f, 1.5f, 2f, 3f, 4f, 5f, 7f, 10f };

        /// <summary>This player's own settings; General / Voice / Text chat share a vanilla Options-style tab bar.</summary>
        private static void BuildSettings(VmBuilder b)
        {
            BuildSettingsTabs(b, 0, _settingsPage);
            float z = 100f + 80f;
            const float step = Vm.RowStep;

            b.TextField("Name", z, () => ModConfig.PlayerName?.Value ?? "Player",
                v => { if (ModConfig.PlayerName != null) ModConfig.PlayerName.Value = string.IsNullOrEmpty(v) ? "Player" : v; },
                Sync.PlayerNames.MaxLength);
            z -= step;
            b.Choice("Player names", z, NameChoices, NameIndex,
                i => { if (ModConfig.ShowPlayerNames != null) ModConfig.ShowPlayerNames.Value = NameValues[i]; });
            z -= step;
            b.Choice("Players' health", z, YesNo, () => ModConfig.ShowPlayerHealth == null || ModConfig.ShowPlayerHealth.Value ? 1 : 0,
                i => { if (ModConfig.ShowPlayerHealth != null) ModConfig.ShowPlayerHealth.Value = i == 1; });
            z -= step;
            b.Slider("Other players' steps", z, () => ModConfig.PeerMovementVolume?.Value ?? 0.85f,
                t => { if (ModConfig.PeerMovementVolume != null) ModConfig.PeerMovementVolume.Value = Mathf.Round(t * 20f) / 20f; });
            z -= step;
            // Hidden unless wanted: a teleport home is a way out when stuck, not a shortcut.
            b.Choice("Stuck button", z, YesNo, () => ModConfig.StuckRecoveryButton != null && ModConfig.StuckRecoveryButton.Value ? 1 : 0,
                i => { if (ModConfig.StuckRecoveryButton != null) ModConfig.StuckRecoveryButton.Value = i == 1; });
            z -= step;
            b.Choice("Walkie bench level", z, BenchChoices, BenchIndex,
                i => { if (ModConfig.WalkieWorkbenchLevel != null) ModConfig.WalkieWorkbenchLevel.Value = BenchValues[i]; });
            if (InstalledGame.IsNightmare)
            {
                z -= step;
                b.Name("Nightmare co-op", z);
                string state = InstalledGame.NightmareCoopRequested == InstalledGame.NightmareCoopEnabled
                    ? (InstalledGame.NightmareCoopEnabled ? "On" : "Off")
                    : (InstalledGame.NightmareCoopRequested ? "On after restart" : "Off after restart");
                b.Value(Loc.T(state) + " ...", z, () => OpenNightmare(fromSettings: true));
            }
            b.Return();
            _settingsPage.Buttons(b);
        }

        /// <summary>A config setting for a <see cref="VmSettingsPage"/> (null when not bound).</summary>
        /// <summary><paramref name="ask"/>: a change with consequences, confirmed when leaving unapplied.</summary>
        private static VmSetting Setting<T>(ModSetting<T> m, bool enabled = true, bool ask = false)
        {
            if (m == null)
                return null;
            return new VmSetting { Key = m.Id, Get = () => m.Value, Set = v => m.Value = (T)v, Default = m.Default, Enabled = enabled, Ask = ask };
        }

        private static IEnumerable<VmSetting> SettingsEntries()
        {
            // The name everyone sees; the rest only changes this player's own screen and ears.
            yield return Setting(ModConfig.PlayerName, ask: true);
            yield return Setting(ModConfig.ShowPlayerNames);
            yield return Setting(ModConfig.ShowPlayerHealth);
            yield return Setting(ModConfig.WalkieWorkbenchLevel);
            yield return Setting(ModConfig.PeerMovementVolume);
            yield return Setting(ModConfig.StuckRecoveryButton);
        }

        /// <summary>
        /// The rules, plus how the game is opened while not hosting yet (locked once online). A
        /// rule changed mid-game changes it for everyone at once, so leaving unapplied asks; before
        /// hosting nothing is live yet.
        /// </summary>
        private static IEnumerable<VmSetting> HostSettingsEntries()
        {
            bool offline = Role == NetworkRole.Offline;
            yield return Setting(ModConfig.FriendlyFireEnabled, ask: !offline);
            yield return Setting(ModConfig.LootShareModeSetting, ask: !offline);
            yield return Setting(ModConfig.DoubleItemsEnabled, ask: !offline);
            yield return Setting(ModConfig.SharedTraderReputation, ask: !offline);
            yield return Setting(ModConfig.SharedLivesEnabled, ask: !offline);
            yield return Setting(ModConfig.NightMonsterMultiplier, ask: !offline);
            yield return Setting(ModConfig.NightMonstersPerPlayer, ask: !offline);
            yield return Setting(ModConfig.VoiceAlertsEnemies, ask: !offline);
            yield return Setting(ModConfig.WalkieAlertsEnemies, ask: !offline);
            yield return Setting(ModConfig.MapPingRequiresNav, ask: !offline);
            yield return Setting(ModConfig.MapPingNearDistance, ask: !offline);
            yield return Setting(ModConfig.MaxPlayers, offline);
            yield return Setting(ModConfig.SteamLobbyType, offline);
            yield return Setting(ModConfig.HostPort, offline);
            yield return Setting(ModConfig.HostPassword, offline);
        }

        /// <summary>
        /// What the host decides for everyone. The rules apply at once, also mid-game; the way the
        /// game is opened (players, lobby, port, password) only before hosting.
        /// </summary>
        private static void BuildHostSettings(VmBuilder b)
        {
            b.Header("Host settings", 178f + 100f);
            float z = 204f;
            const float step = 27f;
            bool offline = Role == NetworkRole.Offline;

            b.Choice("Friendly fire", z, YesNo, () => ModConfig.FriendlyFireEnabled == null || ModConfig.FriendlyFireEnabled.Value ? 1 : 0,
                i => { if (ModConfig.FriendlyFireEnabled != null) ModConfig.FriendlyFireEnabled.Value = i == 1; });
            z -= step;
            b.Choice("Oven essence", z, LootChoices, () => ModConfig.GetLootShareMode() == LootShareMode.Off ? 0 : 1, SetLoot);
            z -= step;
            b.Choice("Shared trader reputation", z, YesNo, () => ModConfig.SharedTraderReputation == null || ModConfig.SharedTraderReputation.Value ? 1 : 0,
                i => { if (ModConfig.SharedTraderReputation != null) ModConfig.SharedTraderReputation.Value = i == 1; });
            z -= step;
            b.Choice("Shared lives", z, YesNo, () => ModConfig.SharedLivesEnabled == null || ModConfig.SharedLivesEnabled.Value ? 1 : 0,
                i => { if (ModConfig.SharedLivesEnabled != null) ModConfig.SharedLivesEnabled.Value = i == 1; });
            z -= step;
            b.Choice("Night monsters", z, NightMonsterChoices, NightMonsterIndex,
                i => { if (ModConfig.NightMonsterMultiplier != null) ModConfig.NightMonsterMultiplier.Value = NightMonsterValues[i]; });
            z -= step;
            b.Choice("Scale night by party", z, YesNo, () => ModConfig.NightMonstersPerPlayer != null && ModConfig.NightMonstersPerPlayer.Value ? 1 : 0,
                i => { if (ModConfig.NightMonstersPerPlayer != null) ModConfig.NightMonstersPerPlayer.Value = i == 1; });
            z -= step;
            b.Choice("Creatures hear voices", z, YesNo, () => ModConfig.VoiceAlertsEnemies == null || ModConfig.VoiceAlertsEnemies.Value ? 1 : 0,
                i => { if (ModConfig.VoiceAlertsEnemies != null) ModConfig.VoiceAlertsEnemies.Value = i == 1; });
            z -= step;
            b.Choice("Walkie alerts creatures", z, YesNo, () => ModConfig.WalkieAlertsEnemies == null || ModConfig.WalkieAlertsEnemies.Value ? 1 : 0,
                i => { if (ModConfig.WalkieAlertsEnemies != null) ModConfig.WalkieAlertsEnemies.Value = i == 1; });
            z -= step;
            b.Choice("Map pings need nav", z, YesNo, () => ModConfig.MapPingRequiresNav == null || ModConfig.MapPingRequiresNav.Value ? 1 : 0,
                i => { if (ModConfig.MapPingRequiresNav != null) ModConfig.MapPingRequiresNav.Value = i == 1; });
            z -= step;
            b.Choice("Ping near distance", z, PingDistanceChoices, PingDistanceIndex,
                i => { if (ModConfig.MapPingNearDistance != null) ModConfig.MapPingNearDistance.Value = PingDistanceValues[i]; });
            z -= step;
            b.Choice("Players", z, PlayerChoices, () => Mathf.Clamp((ModConfig.MaxPlayers?.Value ?? 8) - 2, 0, PlayerChoices.Length - 1),
                i => { if (ModConfig.MaxPlayers != null) ModConfig.MaxPlayers.Value = i + 2; },
                enabled: offline);
            z -= step;
            b.Choice("Steam lobby", z, LobbyChoices, LobbyIndex,
                i => { if (ModConfig.SteamLobbyType != null) ModConfig.SteamLobbyType.Value = LobbyValues[i]; },
                enabled: offline);
            z -= step;
            b.TextField("Port", z, () => ModConfig.GetHostPort().ToString(), SetHostPort, 5, accept: char.IsDigit,
                enabled: offline);
            z -= step;
            b.TextField("Password", z, () => ModConfig.HostPassword?.Value ?? "",
                v => { if (ModConfig.HostPassword != null) ModConfig.HostPassword.Value = v; }, 64, masked: true,
                enabled: offline);
            z -= step;
            b.Name("More host rules", z);
            b.Value(Loc.T("Open") + " ...", z, () => Vm.Open(_hostSettingsMore));
            b.Return();
            _hostSettingsPage.Buttons(b);
        }

        private static int NameIndex()
        {
            string v = ModConfig.ShowPlayerNames?.Value ?? "pointed";
            for (int i = 0; i < NameValues.Length; i++)
            {
                if (string.Equals(v, NameValues[i], StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return 1;
        }

        private static readonly string[] PlayerChoices =
            { "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "13", "14", "15", "16" };

        private static int VoiceIndex()
        {
            if (ModConfig.VoiceEnabled == null || !ModConfig.VoiceEnabled.Value)
                return 0;
            return string.Equals(ModConfig.VoiceMode?.Value ?? "ptt", "ptt", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
        }

        private static void SetVoice(int i)
        {
            if (ModConfig.VoiceEnabled != null)
                ModConfig.VoiceEnabled.Value = i != 0;
            if (i != 0 && ModConfig.VoiceMode != null)
                ModConfig.VoiceMode.Value = i == 1 ? "ptt" : "open";
        }

        private static int BenchIndex()
    {
        int v = ModConfig.WalkieWorkbenchLevel != null ? ModConfig.WalkieWorkbenchLevel.Value : 3;
        if (v <= 1) return 0;
        if (v <= 2) return 1;
        return 2;
    }

    private static int PingDistanceIndex()
    {
        float v = ModConfig.MapPingNearDistance != null ? ModConfig.MapPingNearDistance.Value : 1300f;
        if (v <= 650f) return 0;
        if (v <= 1300f) return 1;
        return 2;
    }

    /// <summary>The listed step at or just below the current multiplier (a hand-edited 2.5 shows as x2).</summary>
        private static int NightMonsterIndex()
        {
            float v = CoopBalance.NightMonsterMultiplier;
            int best = 0;
            for (int i = 0; i < NightMonsterValues.Length; i++)
            {
                if (NightMonsterValues[i] <= v + 0.001f)
                    best = i;
            }
            return best;
        }

        private static int LobbyIndex()
        {
            string v = (ModConfig.SteamLobbyType?.Value ?? "friends").Trim().ToLowerInvariant();
            int i = Array.IndexOf(LobbyValues, v);
            return i < 0 ? 0 : i;
        }

        private static void SetLoot(int i)
        {
            if (ModConfig.LootShareModeSetting != null)
                ModConfig.LootShareModeSetting.Value = i == 0 ? "Off" : "ScaleWithPlayers";
            if (i == 1 && ModConfig.DoubleItemsEnabled != null)
                ModConfig.DoubleItemsEnabled.Value = true;
        }

        // ------------------------------------------------------------------
        // The profile that keeps the host's world (title screen, after the download)
        // ------------------------------------------------------------------

        private static void PickerFlash(string english)
        {
            _pickerStatus = english;
            _pickerStatusUntil = Time.realtimeSinceStartup + 6f;
        }

        private static void BuildPicker(VmBuilder b)
        {
            b.Header("The host's world");
            StatusLabel(b);
            b.Label(Loc.T("Choose the profile that keeps a copy of the host's world. It stays on this computer until you delete the profile."),
                0f, 150f, TextAnchor.MiddleCenter, Vm.Grey, 560);

            var share = Net?.WorldSaveShare;
            if (share == null)
            {
                b.Back();
                return;
            }
            ProfileSlotInfo[] slots = share.GetProfileSlotInfos();
            int preferred = ModConfig.PreferredCoopCopySlot != null ? ModConfig.PreferredCoopCopySlot.Value : 0;
            float z = 90f;
            for (int i = 0; i < slots.Length; i++)
            {
                ProfileSlotInfo s = slots[i];
                b.Name(Vm.Vanilla("Profile") + " " + s.Id, z, -40f);
                Button v = b.Value(SlotText(s, preferred), z, () => PickSlot(s), -10f);
                if (v != null && s.CampaignMismatchWithHost && v.textMesh != null)
                {
                    v.textMesh.color = Vm.Warn;
                    v.textMesh.Commit();
                }
                z -= Vm.RowStep;
            }
            b.Back();
        }

        private static string SlotText(ProfileSlotInfo s, int preferred)
        {
            string chDay = Vm.Vanilla("chapter") + " " + Mathf.Clamp(s.Chapter, 1, 10) + ", " + Vm.Vanilla("Day") + " " + s.Day;
            string text;
            if (s.IsEmpty)
                text = Loc.T("Empty");
            else if (s.IsCoopCopy)
                text = Loc.T("Co-op copy") + " · " + chDay
                    + (s.MatchesIncomingPackage ? " · " + Loc.T("same world") : "");
            else
                text = Loc.T("Your game") + " · " + chDay;
            if (s.CampaignMismatchWithHost)
                text += " · " + Loc.T("another campaign");
            if (s.Id == preferred && preferred >= 1)
                text += " · " + Loc.T("last used");
            return text;
        }

        private static void PickSlot(ProfileSlotInfo s)
        {
            if (s.IsEmpty)
            {
                Commit(s.Id);
                return;
            }
            string q = s.CampaignMismatchWithHost
                ? "Profile " + s.Id + " belongs to a different co-op campaign than this host.\nOverwrite will replace that save with the host world."
                : "Profile " + s.Id + " already has a save.\nOverwrite with the host world? This cannot be undone.";
            _picker.Confirm(q, yes => { if (yes) Commit(s.Id); }, "Overwrite", "Cancel");
        }

        private static void Commit(int slotId)
        {
            var share = Net?.WorldSaveShare;
            if (share == null)
                return;
            if (!share.TryCommitPermanentSlot(slotId, true, out string err))
            {
                PickerFlash(err ?? "Failed to save world copy");
                ModLog.Warn(LogCat.Save, "Join slot commit failed: " + (err ?? "?"));
                _picker.Rebuild();
                return;
            }
            if (ModConfig.PreferredCoopCopySlot != null)
                ModConfig.PreferredCoopCopySlot.Value = slotId;
            ModLog.Event(LogCat.Save, "Permanent co-op world committed to profile slot " + slotId);
            Vm.Open(_join);
        }

        private static void PickerBack()
        {
            _picker.Confirm("Leave the game?", yes =>
            {
                if (!yes)
                    return;
                MainMenuMultiplayerInject.Disconnect();
                Vm.Open(_root);
            });
        }

        // ------------------------------------------------------------------
        // Restore my character (client, in the world)
        // ------------------------------------------------------------------

        private static ClientStateBackupData _peekBackup; // process-scoped: 1 s read cache
        private static float _peekBackupAt; // process-scoped: read cache clock

        /// <summary>
        /// A client's own inventory, skills and position live in a local backup (the host's world
        /// share loads the host's body). The join restores it on its own; this is the way back when
        /// that missed.
        /// </summary>
        private static bool CanRestoreSelf(out ClientStateBackupData data)
        {
            data = null;
            if (GameScreen.AtTitle || Core.loadingGame || Player.Instance == null || Role != NetworkRole.Client)
                return false;
            if (Time.realtimeSinceStartup - _peekBackupAt >= 1f)
            {
                _peekBackupAt = Time.realtimeSinceStartup;
                _peekBackup = ClientStateBackup.PeekLocalSelfBackupFile();
            }
            data = _peekBackup;
            return data != null;
        }

        /// <summary>Stuck in a place with no way out (an empty location copy): back to the hideout's bed.</summary>
        private static void ConfirmGoHome()
        {
            _root.Confirm(Loc.T("Stuck? Go back to your hideout's bed?"), yes =>
            {
                if (!yes)
                    return;
                if (Sync.StuckRecovery.GoHome())
                    Vm.CloseAll(restoreMenu: true);
                else
                    MainMenuMultiplayerInject.Flash("Cannot go home right now");
            });
        }

        private const int RestoreRowsPerPage = 5;

        private static void OpenRestoreScreen()
        {
            _peekBackupAt = 0f;
            _restorePage = 0;
            Vm.Open(_restore);
        }

        private static void BuildRestoreScreen(VmBuilder b)
        {
            b.Header("Restore my character", 178f + 100f);
            StatusLabel(b, -150f, flashOnly: true);

            List<ClientStateBackup.CharacterBackupEntry> history = ClientStateBackup.ListLocalSelfBackupHistory();
            if (history.Count == 0)
            {
                b.Label(Loc.T("No backup of your character yet"), 0f, 80f, TextAnchor.MiddleCenter, Vm.Grey, 560);
                b.Back();
                return;
            }

            int totalPages = (history.Count + RestoreRowsPerPage - 1) / RestoreRowsPerPage;
            _restorePage = Mathf.Clamp(_restorePage, 0, Math.Max(0, totalPages - 1));
            int start = _restorePage * RestoreRowsPerPage;
            int end = Math.Min(history.Count, start + RestoreRowsPerPage);

            float z = totalPages > 1 ? 110f : 100f;
            float step = totalPages > 1 ? 38f : 42f;
            for (int i = start; i < end; i++)
            {
                ClientStateBackup.CharacterBackupEntry entry = history[i];
                ClientStateBackupData d = entry.Data;
                int items = (d.InventoryItems?.Count ?? 0) + (d.HotbarItems?.Count ?? 0);
                string tag = FormatBackupTag(entry.KindTag);
                string ch = d.Chapter > 0 ? " · " + Loc.T("Ch") + d.Chapter : "";
                string label = tag + ch + " · " + Vm.Vanilla("Day") + " " + d.Day
                    + " · " + Loc.T("level") + " " + d.CurrentLevel
                    + " · " + Loc.T("items") + " " + items;
                b.Name(label, z);
                b.Value(Loc.T("Restore"), z, () => ConfirmRestoreEntry(entry), Vm.ValueX + 95f);
                z -= step;
            }

            if (totalPages > 1)
            {
                b.Name(Loc.T("Page") + " " + (_restorePage + 1) + "/" + totalPages, -118f);
                b.Value(Loc.T("Next page"), -118f, () =>
                {
                    _restorePage = (_restorePage + 1) % totalPages;
                    _restore.Rebuild();
                });
            }

            b.Back();
        }

        private static string FormatBackupTag(string kindTag)
        {
            if (string.IsNullOrEmpty(kindTag))
                return Loc.T("Backup");
            if (kindTag == "Latest")
                return Loc.T("Latest");
            if (kindTag == "Backup")
                return Loc.T("Backup");
            if (kindTag.StartsWith("Pre-Ch", StringComparison.Ordinal))
                return Loc.T("Pre-Ch") + kindTag.Substring("Pre-Ch".Length);
            if (kindTag.StartsWith("Ch", StringComparison.Ordinal))
                return Loc.T("Ch") + kindTag.Substring(2);
            if (kindTag.StartsWith("Day ", StringComparison.Ordinal))
                return Vm.Vanilla("Day") + kindTag.Substring(3);
            return kindTag;
        }

        private static void ConfirmRestoreEntry(ClientStateBackup.CharacterBackupEntry entry)
        {
            if (entry?.Data == null)
                return;
            ClientStateBackupData peek = entry.Data;
            int items = (peek.InventoryItems?.Count ?? 0) + (peek.HotbarItems?.Count ?? 0);
            int skills = peek.Skills?.Count ?? 0;
            string q = Loc.T("Put back your character from this backup?") + "\n"
                + FormatBackupTag(entry.KindTag)
                + (peek.Chapter > 0 ? " · " + Loc.T("Ch") + peek.Chapter : "")
                + " · " + Vm.Vanilla("Day") + " " + peek.Day
                + " · " + Loc.T("level") + " " + peek.CurrentLevel
                + " · " + Loc.T("skills") + " " + skills
                + " · " + Loc.T("items") + " " + items
                + (string.IsNullOrEmpty(peek.Timestamp) ? "" : "\n" + peek.Timestamp);
            VmScreen host = Vm.Current ?? _root;
            host.Confirm(q, yes => { if (yes) RestoreSelfEntry(entry); });
        }

        private static void RestoreSelfEntry(ClientStateBackup.CharacterBackupEntry entry)
        {
            _peekBackupAt = 0f;
            ClientStateBackupData data = entry?.Data ?? ClientStateBackup.LoadLocalSelfBackupFile();
            if (data == null || Player.Instance == null)
            {
                MainMenuMultiplayerInject.Flash("No backup of your character yet");
                ModLog.Event(LogCat.Save, "No local self-backup found.");
                return;
            }
            float beforeHp = Player.Instance.health;
            int beforeLvl = Player.Instance.currentLevel;
            if (!ClientStateBackup.RestoreFromBackup(data))
            {
                MainMenuMultiplayerInject.Flash(WrongSaveWarning.Format("campaign mismatch, empty, or stale backup — restore refused"));
                return;
            }
            // Promote the restored character as the active backup with a fresh timestamp and sync
            // it to the host so the previous broken state cannot win on the next rejoin.
            var net = Net;
            if (net != null && net.IsConnected && net.Role == NetworkRole.Client)
                net.SendClientStateBackup();
            else
                ClientStateBackup.SaveLocalSelfBackupFile(ClientStateBackup.SerializeToJson(ClientStateBackup.CollectBackupData()));

            MainMenuMultiplayerInject.Flash("Character restored");
            ModLog.Event(LogCat.Save,
                "Applied character backup [" + (entry?.KindTag ?? "Latest") + "] (before lvl=" + beforeLvl
                + " hp=" + beforeHp.ToString("F0") + ").");
            _restore?.Rebuild();
        }
    }
}
