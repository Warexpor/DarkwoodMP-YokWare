using System;
using System.Collections.Generic;
using DWMPHorde.Audio;
using DWMPHorde.Config;
using DWMPHorde.Networking;
using UnityEngine;
using YokWare.VanillaMenu;

namespace DWMPHorde
{
    internal static partial class MultiplayerScreens
    {
        private static VmScreen _chatSettings; // process-scoped: menu screen
        private static VmSettingsPage _chatSettingsPage; // process-scoped: Apply / Revert for Chat settings
        private static VmScreen _hostSettingsMore; // process-scoped: Host settings page 2
        private static VmSettingsPage _hostSettingsMorePage; // process-scoped: Apply / Revert for Host settings page 2
        private static VmScreen _party; // process-scoped: Party panel (ping, mute, kick)
        private static int _partyPage; // process-scoped: paging for party panel
        private static float _partyRefreshAt; // process-scoped: periodic ping refresh timer
        private static int _friendsPage; // process-scoped: paging for Steam friends lobbies
        private static float _friendsRefreshAt; // process-scoped: auto-refresh timer for Steam friends
        private static readonly Dictionary<int, float> _unmuteVolumes = new Dictionary<int, float>(); // process-scoped: last non-zero volume per peer for Mute/Unmute toggle

        private static void EnsureExtra()
        {
            if (_chatSettings != null)
                return;
            _chatSettings = new VmScreen("MultiplayerChatSettings") { Build = BuildChatSettings, Parent = _root, Tick = TickStatus };
            _chatSettingsPage = new VmSettingsPage(_chatSettings, ChatSettingsEntries);
            _hostSettingsMore = new VmScreen("MultiplayerHostSettingsMore") { Build = BuildHostSettingsMore, Signature = HostSettingsSignature, Parent = _hostSettings };
            _hostSettingsMorePage = new VmSettingsPage(_hostSettingsMore, HostSettingsMoreEntries);
            _party = new VmScreen("MultiplayerParty") { Build = BuildParty, Signature = PartySignature, Parent = _root, Tick = TickParty };
        }

        // ------------------------------------------------------------------
        // Key rebind conflict warning & Reset all keys (B13 / Q29)
        // ------------------------------------------------------------------

        internal static void BindKeyChecked(ModSetting<string> setting, string actionLabel, string newKey)
        {
            if (setting == null)
                return;
            string cleaned = string.IsNullOrEmpty(newKey) ? "None" : newKey.Trim();
            setting.Value = cleaned;

            if (string.IsNullOrEmpty(cleaned) || string.Equals(cleaned, "None", StringComparison.OrdinalIgnoreCase))
                return;

            var bindings = new (ModSetting<string> Setting, string Label)[]
            {
                (ModConfig.VoicePttKey, "Push to talk key"),
                (ModConfig.VoiceLevelKey, "Voice level key"),
                (ModConfig.VoiceMuteKey, "Mute mic key"),
                (ModConfig.VoiceRadioTalkKey, "Radio talk key"),
                (ModConfig.VoiceRadioPowerKey, "Radio on/off key"),
                (ModConfig.ChatKey, "Chat key"),
            };

            for (int i = 0; i < bindings.Length; i++)
            {
                if (ReferenceEquals(bindings[i].Setting, setting) || bindings[i].Setting == null)
                    continue;
                string other = (bindings[i].Setting.Value ?? "").Trim();
                if (!string.IsNullOrEmpty(other) && string.Equals(other, cleaned, StringComparison.OrdinalIgnoreCase))
                {
                    MainMenuMultiplayerInject.Flash("Key conflict: " + VmKeyField.Label(cleaned) + " is also bound to " + Loc.T(bindings[i].Label));
                    return;
                }
            }
        }

        internal static void ResetAllModKeys()
        {
            if (ModConfig.VoicePttKey != null) ModConfig.VoicePttKey.Value = ModConfig.VoicePttKey.Default;
            if (ModConfig.VoicePadTalkButton != null) ModConfig.VoicePadTalkButton.Value = ModConfig.VoicePadTalkButton.Default;
            if (ModConfig.VoiceLevelKey != null) ModConfig.VoiceLevelKey.Value = ModConfig.VoiceLevelKey.Default;
            if (ModConfig.VoicePadLevelButton != null) ModConfig.VoicePadLevelButton.Value = ModConfig.VoicePadLevelButton.Default;
            if (ModConfig.VoiceMuteKey != null) ModConfig.VoiceMuteKey.Value = ModConfig.VoiceMuteKey.Default;
            if (ModConfig.VoicePadMuteButton != null) ModConfig.VoicePadMuteButton.Value = ModConfig.VoicePadMuteButton.Default;
            if (ModConfig.VoiceRadioTalkKey != null) ModConfig.VoiceRadioTalkKey.Value = ModConfig.VoiceRadioTalkKey.Default;
            if (ModConfig.VoiceRadioPowerKey != null) ModConfig.VoiceRadioPowerKey.Value = ModConfig.VoiceRadioPowerKey.Default;
            if (ModConfig.ChatKey != null) ModConfig.ChatKey.Value = ModConfig.ChatKey.Default;
            MainMenuMultiplayerInject.Flash("All mod keys reset to defaults");
            Vm.Current?.Rebuild();
        }

        // ------------------------------------------------------------------
        // Chat settings (Q5 / Q6)
        // ------------------------------------------------------------------

        private static readonly string[] ChatLifetimeChoices = { "5s", "10s", "14s", "20s", "30s" };
        private static readonly float[] ChatLifetimeValues = { 5f, 10f, 14f, 20f, 30f };
        private static readonly string[] ChatFadeChoices = { "0.5s", "1.5s", "2.5s", "4s" };
        private static readonly float[] ChatFadeValues = { 0.5f, 1.5f, 2.5f, 4f };
        private static readonly string[] ChatLinesChoices = { "5", "8", "12", "16" };
        private static readonly int[] ChatLinesValues = { 5, 8, 12, 16 };
        private static readonly string[] ChatScaleChoices = { "75%", "100%", "125%", "150%" };
        private static readonly float[] ChatScaleValues = { 0.75f, 1f, 1.25f, 1.5f };

        private static IEnumerable<VmSetting> ChatSettingsEntries()
        {
            yield return Setting(ModConfig.ChatEnabled);
            yield return Setting(ModConfig.ChatKey);
            yield return Setting(ModConfig.ChatLineLifetime);
            yield return Setting(ModConfig.ChatFadeSeconds);
            yield return Setting(ModConfig.ChatMaxLines);
            yield return Setting(ModConfig.ChatTextScale);
            yield return Setting(ModConfig.ChatOpacity);
        }

        private static void BuildChatSettings(VmBuilder b)
        {
            BuildSettingsTabs(b, 2, _chatSettingsPage);
            StatusLabel(b, -230f, flashOnly: true);
            float z = 100f + 80f;
            const float step = Vm.RowStep;

            b.Choice("Text chat", z, YesNo, () => ModConfig.ChatEnabled != null && ModConfig.ChatEnabled.Value ? 1 : 0,
                i => { if (ModConfig.ChatEnabled != null) ModConfig.ChatEnabled.Value = i == 1; });
            z -= step;
            b.KeyField("Chat key", z, () => ModConfig.ChatKey?.Value ?? "Ctrl+C",
                v => BindKeyChecked(ModConfig.ChatKey, "Chat key", v));
            z -= step;
            b.Choice("Line lifetime", z, ChatLifetimeChoices,
                () => NearestIndex(ChatLifetimeValues, ModConfig.ChatLineLifetime?.Value ?? 14f),
                i => { if (ModConfig.ChatLineLifetime != null) ModConfig.ChatLineLifetime.Value = ChatLifetimeValues[i]; });
            z -= step;
            b.Choice("Fade time", z, ChatFadeChoices,
                () => NearestIndex(ChatFadeValues, ModConfig.ChatFadeSeconds?.Value ?? 2.5f),
                i => { if (ModConfig.ChatFadeSeconds != null) ModConfig.ChatFadeSeconds.Value = ChatFadeValues[i]; });
            z -= step;
            b.Choice("Max visible lines", z, ChatLinesChoices,
                () => NearestIntIndex(ChatLinesValues, ModConfig.ChatMaxLines?.Value ?? 8),
                i => { if (ModConfig.ChatMaxLines != null) ModConfig.ChatMaxLines.Value = ChatLinesValues[i]; });
            z -= step;
            b.Choice("Text size", z, ChatScaleChoices,
                () => NearestIndex(ChatScaleValues, ModConfig.ChatTextScale?.Value ?? 1f),
                i => { if (ModConfig.ChatTextScale != null) ModConfig.ChatTextScale.Value = ChatScaleValues[i]; });
            z -= step;
            b.Slider("Opacity", z,
                () => Mathf.InverseLerp(0.3f, 1f, Mathf.Clamp(ModConfig.ChatOpacity?.Value ?? 1f, 0.3f, 1f)),
                t => { if (ModConfig.ChatOpacity != null) ModConfig.ChatOpacity.Value = Mathf.Round(Mathf.Lerp(0.3f, 1f, t) * 20f) / 20f; });

            b.Return();
            _chatSettingsPage.Buttons(b);
        }

        // ------------------------------------------------------------------
        // Host settings page 2 (B11 / Q27)
        // ------------------------------------------------------------------

        private static readonly string[] MaxDamageChoices = { "100", "200", "400", "1000" };
        private static readonly int[] MaxDamageValues = { 100, 200, 400, 1000 };
        private static readonly string[] ReconnectChoices = { "Off", "10s", "20s", "45s", "90s" };
        private static readonly int[] ReconnectValues = { 0, 10, 20, 45, 90 };

        private static IEnumerable<VmSetting> HostSettingsMoreEntries()
        {
            bool offline = Role == NetworkRole.Offline;
            yield return Setting(ModConfig.AllowJoinDuringDream, ask: !offline);
            yield return Setting(ModConfig.SoloHomeDream, ask: !offline);
            yield return Setting(ModConfig.SharedDrag, ask: !offline);
            yield return Setting(ModConfig.MaxPeerDamage, ask: !offline);
            yield return Setting(ModConfig.HostMigrationEnabled, ask: !offline);
            yield return Setting(ModConfig.ReconnectSeconds);
            yield return Setting(ModConfig.NamedNpcScaleEnabled, ask: !offline);
            yield return Setting(ModConfig.NamedNpcAllowlist, ask: !offline);
        }

        private static void BuildHostSettingsMore(VmBuilder b)
        {
            b.Header("More host rules", 178f + 100f);
            float z = 100f + 80f;
            const float step = Vm.RowStep;

            b.Choice("Join during dream", z, YesNo,
                () => ModConfig.AllowJoinDuringDream == null || ModConfig.AllowJoinDuringDream.Value ? 1 : 0,
                i => { if (ModConfig.AllowJoinDuringDream != null) ModConfig.AllowJoinDuringDream.Value = i == 1; });
            z -= step;
            b.Choice("Solo home dream", z, YesNo,
                () => ModConfig.SoloHomeDream == null || ModConfig.SoloHomeDream.Value ? 1 : 0,
                i => { if (ModConfig.SoloHomeDream != null) ModConfig.SoloHomeDream.Value = i == 1; });
            z -= step;
            b.Choice("Shared dragging", z, YesNo,
                () => ModConfig.SharedDrag == null || ModConfig.SharedDrag.Value ? 1 : 0,
                i => { if (ModConfig.SharedDrag != null) ModConfig.SharedDrag.Value = i == 1; });
            z -= step;
            b.Choice("Max peer damage", z, MaxDamageChoices,
                () => NearestIntIndex(MaxDamageValues, ModConfig.MaxPeerDamage?.Value ?? 200),
                i => { if (ModConfig.MaxPeerDamage != null) ModConfig.MaxPeerDamage.Value = MaxDamageValues[i]; });
            z -= step;
            b.Choice("Host migration", z, YesNo,
                () => ModConfig.HostMigrationEnabled == null || ModConfig.HostMigrationEnabled.Value ? 1 : 0,
                i => { if (ModConfig.HostMigrationEnabled != null) ModConfig.HostMigrationEnabled.Value = i == 1; });
            z -= step;
            b.Choice("Reconnect window", z, ReconnectChoices,
                () => NearestIntIndex(ReconnectValues, ModConfig.ReconnectSeconds?.Value ?? 20),
                i => { if (ModConfig.ReconnectSeconds != null) ModConfig.ReconnectSeconds.Value = ReconnectValues[i]; });
            z -= step;
            b.Choice("Scale dream bosses", z, YesNo,
                () => ModConfig.NamedNpcScaleEnabled == null || ModConfig.NamedNpcScaleEnabled.Value ? 1 : 0,
                i => { if (ModConfig.NamedNpcScaleEnabled != null) ModConfig.NamedNpcScaleEnabled.Value = i == 1; });
            z -= step;
            b.TextField("Dream scale list", z, () => ModConfig.NamedNpcAllowlist?.Value ?? "ChomperBlack",
                v => { if (ModConfig.NamedNpcAllowlist != null) ModConfig.NamedNpcAllowlist.Value = v; }, 64);

            b.Return();
            _hostSettingsMorePage.Buttons(b);
        }

        // ------------------------------------------------------------------
        // Party panel (Q25 / Q26 / Q30)
        // ------------------------------------------------------------------

        private const int PartyRowsPerPage = 5;

        private static string PartySignature()
        {
            var net = Net;
            if (net == null || net.Role == NetworkRole.Offline)
                return "offline";
            var ids = OtherPlayerIds();
            return Role + "|" + ids.Count + "|" + _partyPage + "|" + string.Join(",", ids.ToArray());
        }

        private static void TickParty()
        {
            TickStatus();
            if (Time.realtimeSinceStartup >= _partyRefreshAt)
            {
                _partyRefreshAt = Time.realtimeSinceStartup + 2f;
                if (Vm.Current == _party && Vm.Current.ConfirmUp != true)
                    _party.Rebuild();
            }
        }

        private static void BuildParty(VmBuilder b)
        {
            _partyRefreshAt = Time.realtimeSinceStartup + 2f;
            b.Header("Party", 178f + 100f);
            StatusLabel(b, -150f, flashOnly: true);

            var net = Net;
            if (net == null || net.Role == NetworkRole.Offline)
            {
                b.Label(Loc.T("Not in a session."), 0f, 80f, TextAnchor.MiddleCenter, Vm.Grey, 560);
                b.Back();
                return;
            }

            bool isHost = net.Role == NetworkRole.Host;
            var ids = OtherPlayerIds();
            if (!isHost)
            {
                int hostPing = net.GetHostPingMs();
                string pingLine = hostPing >= 0
                    ? Loc.T("Host ping") + ": " + hostPing + " ms"
                    : Loc.T("Host ping") + ": --";
                b.Label(pingLine + "  ·  " + PluginInfo.Version, 0f, 145f, TextAnchor.MiddleCenter, Vm.Grey, 560);
            }
            else
            {
                b.Label(Loc.T("Players") + ": " + (ids.Count + 1) + "  ·  " + PluginInfo.Version,
                    0f, 145f, TextAnchor.MiddleCenter, Vm.Grey, 560);
            }

            if (ids.Count == 0)
            {
                b.Label(Loc.T("No other players connected."), 0f, 70f, TextAnchor.MiddleCenter, Vm.Grey, 560);
                b.Back();
                return;
            }

            int totalPages = (ids.Count + PartyRowsPerPage - 1) / PartyRowsPerPage;
            _partyPage = Mathf.Clamp(_partyPage, 0, Math.Max(0, totalPages - 1));
            int start = _partyPage * PartyRowsPerPage;
            int end = Math.Min(ids.Count, start + PartyRowsPerPage);

            float z = totalPages > 1 ? 100f : 95f;
            float step = totalPages > 1 ? 36f : 42f;
            for (int i = start; i < end; i++)
            {
                int pid = ids[i];
                string name = Sync.PlayerNames.Shown(pid);
                int ping = isHost ? net.GetPeerPingMs(pid) : -1;
                string label = ping >= 0 ? name + " (" + ping + " ms)" : name;
                bool muted = VoicePlayerVolumes.Get(pid) <= 0.001f;

                b.Name(label, z);
                b.Value(muted ? Loc.T("Unmute") : Loc.T("Mute"), z, () => ToggleMutePeer(pid), Vm.ValueX);
                if (isHost)
                    b.Value(Loc.T("Kick"), z, () => ConfirmKickPeer(pid, name), Vm.ValueX + 165f);
                z -= step;
            }

            if (totalPages > 1)
            {
                b.Name(Loc.T("Page") + " " + (_partyPage + 1) + "/" + totalPages, -118f);
                b.Value(Loc.T("Next page"), -118f, () =>
                {
                    _partyPage = (_partyPage + 1) % totalPages;
                    _party.Rebuild();
                });
            }

            b.Back();
        }

        private static void ToggleMutePeer(int playerId)
        {
            float current = VoicePlayerVolumes.Get(playerId);
            if (current > 0.001f)
            {
                _unmuteVolumes[playerId] = current;
                VoicePlayerVolumes.Set(playerId, 0f);
                MainMenuMultiplayerInject.Flash(Sync.PlayerNames.Shown(playerId) + ": " + Loc.T("Muted"));
            }
            else
            {
                float restore = _unmuteVolumes.TryGetValue(playerId, out float prev) && prev > 0.001f ? prev : 1f;
                VoicePlayerVolumes.Set(playerId, restore);
                MainMenuMultiplayerInject.Flash(Sync.PlayerNames.Shown(playerId) + ": " + Loc.T("Unmuted"));
            }
            _party?.Rebuild();
        }

        private static void ConfirmKickPeer(int playerId, string name)
        {
            VmScreen s = Vm.Current;
            if (s == null)
                return;
            s.Confirm(Loc.T("Kick") + " " + name + "?", yes =>
            {
                if (!yes)
                    return;
                Net?.KickPeer(playerId);
                MainMenuMultiplayerInject.Flash(Loc.T("Kicked") + " " + name);
                _party?.Rebuild();
            });
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private static int NearestIndex(float[] values, float target)
        {
            int best = 0;
            float bestDiff = Math.Abs(values[0] - target);
            for (int i = 1; i < values.Length; i++)
            {
                float d = Math.Abs(values[i] - target);
                if (d < bestDiff)
                {
                    bestDiff = d;
                    best = i;
                }
            }
            return best;
        }

        private static int NearestIntIndex(int[] values, int target)
        {
            int best = 0;
            int bestDiff = Math.Abs(values[0] - target);
            for (int i = 1; i < values.Length; i++)
            {
                int d = Math.Abs(values[i] - target);
                if (d < bestDiff)
                {
                    bestDiff = d;
                    best = i;
                }
            }
            return best;
        }
    }
}
