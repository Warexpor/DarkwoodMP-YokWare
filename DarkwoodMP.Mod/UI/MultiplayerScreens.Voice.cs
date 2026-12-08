using System;
using System.Collections.Generic;
using System.Text;
using DWMPHorde.Audio;
using DWMPHorde.Config;
using DWMPHorde.Networking;
using DWMPHorde.Players;
using UnityEngine;
using YokWare.VanillaMenu;

namespace DWMPHorde
{
    /// <summary>
    /// Multiplayer > Settings > Voice and its sub-screens:
    /// Voice (mode, default level, mic, live level meter + loopback test, volumes),
    /// Controls (keyboard & Rewired controller rebinding for talk, level cycle, mute, radio),
    /// Audio & HUD (noise suppression, strength, open-mic sensitivity, radio world pickup, HUD),
    /// and Players (per-player dB volume sliders).
    /// </summary>
    internal static partial class MultiplayerScreens
    {
        private static VmScreen _voice; // process-scoped: menu screens
        private static VmScreen _voiceControls; // process-scoped: menu screens
        private static VmScreen _voiceAdvanced; // process-scoped: menu screens
        private static VmScreen _voicePlayers; // process-scoped: menu screens
        private static VmSettingsPage _voicePage; // process-scoped: Apply / Revert to default of Voice
        private static VmSettingsPage _voiceControlsPage; // process-scoped: Apply / Revert of Voice Controls
        private static VmSettingsPage _voiceAdvancedPage; // process-scoped: Apply / Revert of Voice Audio & HUD
        private static VmSettingsPage _voicePlayersPage; // process-scoped: Apply / Revert of Players
        private static tk2dTextMesh _meter; // process-scoped: the live level row on the Voice screen
        private static string _meterShown; // process-scoped: last meter text
        private static tk2dTextMesh[] _meterBars; // process-scoped: one fixed bar per meter slot
        private static tk2dTextMesh _meterTalking; // process-scoped: status tag after the meter
        private static Color _meterLit = Color.white; // process-scoped: filled bar colour

        private const int MeterSlots = 18;
        private const int DeviceNameMax = 28;

        private static void EnsureVoice()
        {
            _voice = new VmScreen("MultiplayerVoice") { Build = BuildVoice, Signature = VoiceSignature, Parent = _root, Tick = TickVoice };
            _voiceControls = new VmScreen("MultiplayerVoiceControls") { Build = BuildVoiceControls, Signature = VoiceControlsSignature, Parent = _voice, Tick = TickStatus };
            _voiceAdvanced = new VmScreen("MultiplayerVoiceAdvanced") { Build = BuildVoiceAdvanced, Signature = VoiceAdvancedSignature, Parent = _voice };
            _voicePlayers = new VmScreen("MultiplayerVoicePlayers") { Build = BuildVoicePlayers, Signature = VoicePlayersSignature, Parent = _voice };
            _voicePage = new VmSettingsPage(_voice, VoiceEntries);
            _voiceControlsPage = new VmSettingsPage(_voiceControls, VoiceControlsEntries);
            _voiceAdvancedPage = new VmSettingsPage(_voiceAdvanced, VoiceAdvancedEntries);
            _voicePlayersPage = new VmSettingsPage(_voicePlayers, VoicePlayerEntries);
        }

        private static IEnumerable<VmSetting> VoiceEntries()
        {
            yield return Setting(ModConfig.VoiceEnabled, ask: true);
            yield return Setting(ModConfig.VoiceMode, ask: true);
            yield return Setting(ModConfig.VoiceDefaultLevel);
            yield return Setting(ModConfig.VoiceMicDevice);
            yield return Setting(ModConfig.VoiceMicVolume);
            yield return Setting(ModConfig.VoiceVolume);
            yield return Setting(ModConfig.VoiceRadioVolume);
        }

        private static IEnumerable<VmSetting> VoiceControlsEntries()
        {
            yield return Setting(ModConfig.VoicePttKey);
            yield return Setting(ModConfig.VoicePadTalkButton);
            yield return Setting(ModConfig.VoiceLevelKey);
            yield return Setting(ModConfig.VoicePadLevelButton);
            yield return Setting(ModConfig.VoiceMuteKey);
            yield return Setting(ModConfig.VoicePadMuteButton);
            yield return Setting(ModConfig.VoiceRadioTalkKey);
            yield return Setting(ModConfig.VoiceRadioPowerKey);
        }

        private static IEnumerable<VmSetting> VoiceAdvancedEntries()
        {
            yield return Setting(ModConfig.VoiceNoiseSuppression);
            yield return Setting(ModConfig.VoiceNoiseSuppressionStrength);
            yield return Setting(ModConfig.VoiceOpenMicSensitivity);
            yield return Setting(ModConfig.VoiceRadioWorldSounds);
            yield return Setting(ModConfig.VoiceHudMode);
        }

        private static IEnumerable<VmSetting> VoicePlayerEntries()
        {
            foreach (int id in OtherPlayerIds())
            {
                int pid = id;
                yield return new VmSetting
                {
                    Key = "player:" + Sync.PlayerNames.Shown(pid),
                    Get = () => VoicePlayerVolumes.Get(pid),
                    Set = v => VoicePlayerVolumes.Set(pid, (float)v),
                    Default = 1f,
                };
            }
        }

        private static string _voiceSig; // process-scoped: last Voice signature
        private static int _voiceSigIndex = -1; // process-scoped: voice mode it was built from
        private static string[] _voiceSigDevices; // process-scoped: device list it was built from
        private static int _voiceSigFrame = -1; // process-scoped: frame _voiceSigDevices was read

        private static string VoiceSignature()
        {
            int index = VoiceIndex();
            string[] devices = VoiceMic.Devices;
            _voiceSigFrame = Time.frameCount;
            if (_voiceSig == null || index != _voiceSigIndex || !SameStrings(devices, _voiceSigDevices))
                _voiceSig = index + "/" + string.Join("\n", devices);
            _voiceSigIndex = index;
            _voiceSigDevices = devices;
            return _voiceSig;
        }

        private static string VoiceControlsSignature() => VoiceIndex().ToString();
        private static string VoiceAdvancedSignature() => VoiceIndex().ToString();

        private static string[] DevicesThisFrame() =>
            _voiceSigFrame == Time.frameCount && _voiceSigDevices != null ? _voiceSigDevices : VoiceMic.Devices;

        private static bool SameStrings(string[] a, string[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
                return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        private static readonly string[] OffOn = { "Off", "On" };
        private static readonly string[] VoiceLevelChoices = { "Whisper", "Normal", "Shout" };
        private static readonly string[] VoiceLevelValues = { "Whisper", "Normal", "Shout" };
        private static readonly string[] VoiceHudChoices = { "Auto", "Off" };
        private static readonly string[] VoiceHudValues = { "auto", "off" };

        private static int DefaultVoiceLevelIndex()
        {
            VoiceProjection p = VoiceCodec.ParseProjection(ModConfig.VoiceDefaultLevel?.Value);
            return p == VoiceProjection.Whisper ? 0 : p == VoiceProjection.Shout ? 2 : 1;
        }

        private static int VoiceHudIndex()
        {
            string v = ModConfig.VoiceHudMode?.Value ?? "auto";
            return string.Equals(v, "off", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        }

        private static void BuildVoice(VmBuilder b)
        {
            BuildSettingsTabs(b, 1, _voicePage);
            float z = 100f + 115f;
            const float step = Vm.RowStep;

            b.Choice("Voice chat", z, VoiceChoices, VoiceIndex, SetVoice);
            z -= step;
            b.Choice("Default voice level", z, VoiceLevelChoices, DefaultVoiceLevelIndex, i =>
            {
                string val = VoiceLevelValues[i];
                if (ModConfig.VoiceDefaultLevel != null)
                    ModConfig.VoiceDefaultLevel.Value = val;
                VoiceChatService.ApplyDefaultProjection(VoiceCodec.ParseProjection(val));
            }, enabled: VoiceIndex() != 0);
            z -= step;
            b.Name("Microphone", z);
            Button mic = null;
            mic = b.Value(MicText(), z, () =>
            {
                NextMic();
                Vm.SetText(mic.textMesh, MicText());
            }, enabled: VoiceIndex() != 0);
            z -= step;
            b.Slider("Microphone volume", z, () => VolumeScale.ToSlider(ModConfig.VoiceMicVolume?.Value ?? 1f),
                t => { if (ModConfig.VoiceMicVolume != null) ModConfig.VoiceMicVolume.Value = VolumeScale.FromSlider(t); });
            z -= step;
            b.Name("Microphone level", z);
            Button meter = b.Value("", z, null);
            _meter = meter != null ? meter.textMesh : null;
            _meterShown = null;
            BuildMeterBars(b, z);
            z -= step;
            b.Choice("Test microphone", z, OffOn,
                () => VoiceChatService.SelfTestEnabled ? 1 : 0,
                i => VoiceChatService.SelfTestEnabled = i == 1,
                enabled: VoiceIndex() != 0);
            z -= step;
            b.Slider("Voice volume", z, () => VolumeScale.ToSlider(ModConfig.VoiceVolume?.Value ?? 1f),
                t => { if (ModConfig.VoiceVolume != null) ModConfig.VoiceVolume.Value = VolumeScale.FromSlider(t); });
            z -= step;
            b.Slider("Radio volume", z, () => VolumeScale.ToSlider(ModConfig.VoiceRadioVolume?.Value ?? 1f),
                t => { if (ModConfig.VoiceRadioVolume != null) ModConfig.VoiceRadioVolume.Value = VolumeScale.FromSlider(t); });
            z -= step;
            b.Name("Voice controls", z);
            b.Value(Loc.T("Keys & controller") + " ...", z, () => Vm.Open(_voiceControls));
            z -= step;
            b.Name("Audio & HUD", z);
            b.Value(Loc.T("Noise, gate & text") + " ...", z, () => Vm.Open(_voiceAdvanced));
            z -= step;
            b.Name("Players", z);
            int others = OtherPlayerIds().Count;
            b.Value(others > 0 ? others + " ..." : Loc.T("Nobody yet"), z, () => Vm.Open(_voicePlayers), enabled: others > 0);
            b.Return();
            _voicePage.Buttons(b);
        }

        private static void BuildVoiceControls(VmBuilder b)
        {
            b.Header("Voice controls", 178f + 110f);
            StatusLabel(b, -235f, flashOnly: true);
            float z = 100f + 95f;
            const float step = 36f;
            bool pttOn = VoiceIndex() == 1;

            b.KeyField("Push to talk key", z, () => ModConfig.VoicePttKey?.Value ?? "V",
                v => BindKeyChecked(ModConfig.VoicePttKey, "Push to talk key", v), enabled: pttOn);
            z -= step;
            b.PadField("Controller talk button", z, () => ModConfig.VoicePadTalkButton?.Value ?? "DpadLeft",
                v => { if (ModConfig.VoicePadTalkButton != null) ModConfig.VoicePadTalkButton.Value = v; },
                VoicePadInput.Label, VoicePadInput.PollForBind, VoicePadInput.ResetBindCapture, enabled: pttOn);
            z -= step;
            b.KeyField("Voice level key", z, () => ModConfig.VoiceLevelKey?.Value ?? "Z",
                v => BindKeyChecked(ModConfig.VoiceLevelKey, "Voice level key", v));
            z -= step;
            b.PadField("Controller level button", z, () => ModConfig.VoicePadLevelButton?.Value ?? "DpadRight",
                v => { if (ModConfig.VoicePadLevelButton != null) ModConfig.VoicePadLevelButton.Value = v; },
                VoicePadInput.Label, VoicePadInput.PollForBind, VoicePadInput.ResetBindCapture);
            z -= step;
            b.KeyField("Mute mic key", z, () => ModConfig.VoiceMuteKey?.Value ?? "None",
                v => BindKeyChecked(ModConfig.VoiceMuteKey, "Mute mic key", v));
            z -= step;
            b.PadField("Controller mute button", z, () => ModConfig.VoicePadMuteButton?.Value ?? "None",
                v => { if (ModConfig.VoicePadMuteButton != null) ModConfig.VoicePadMuteButton.Value = v; },
                VoicePadInput.Label, VoicePadInput.PollForBind, VoicePadInput.ResetBindCapture);
            z -= step;
            b.KeyField("Radio talk key", z, () => ModConfig.VoiceRadioTalkKey?.Value ?? "Mouse1",
                v => BindKeyChecked(ModConfig.VoiceRadioTalkKey, "Radio talk key", v));
            z -= step;
            b.KeyField("Radio on/off key", z, () => ModConfig.VoiceRadioPowerKey?.Value ?? "B",
                v => BindKeyChecked(ModConfig.VoiceRadioPowerKey, "Radio on/off key", v));
            z -= step;
            b.Name("Reset all keys", z);
            b.Value(Loc.T("Reset"), z, ResetAllModKeys);

            b.Return();
            _voiceControlsPage.Buttons(b);
        }

        private static void BuildVoiceAdvanced(VmBuilder b)
        {
            b.Header("Audio & HUD", 178f + 100f);
            float z = 100f + 70f;
            const float step = Vm.RowStep;

            b.Choice("Noise suppression", z, OffOn,
                () => ModConfig.VoiceNoiseSuppression == null || ModConfig.VoiceNoiseSuppression.Value ? 1 : 0,
                i => { if (ModConfig.VoiceNoiseSuppression != null) ModConfig.VoiceNoiseSuppression.Value = i == 1; });
            z -= step;
            b.Slider("Suppression strength", z,
                () => ((ModConfig.VoiceNoiseSuppressionStrength?.Value ?? ModConfig.DefaultNoiseSuppressionStrength) - RnNoise.MinStrength)
                    / (RnNoise.MaxStrength - RnNoise.MinStrength),
                t =>
                {
                    if (ModConfig.VoiceNoiseSuppressionStrength != null)
                        ModConfig.VoiceNoiseSuppressionStrength.Value = Mathf.Round(
                            (RnNoise.MinStrength + t * (RnNoise.MaxStrength - RnNoise.MinStrength)) * 4f) / 4f;
                });
            z -= step;
            b.Slider("Open-mic sensitivity", z,
                () => Mathf.Clamp01(ModConfig.VoiceOpenMicSensitivity?.Value ?? 0.5f),
                t => { if (ModConfig.VoiceOpenMicSensitivity != null) ModConfig.VoiceOpenMicSensitivity.Value = Mathf.Round(t * 20f) / 20f; });
            z -= step;
            b.Choice("Radio picks up sounds", z, OffOn,
                () => ModConfig.VoiceRadioWorldSounds == null || ModConfig.VoiceRadioWorldSounds.Value ? 1 : 0,
                i => { if (ModConfig.VoiceRadioWorldSounds != null) ModConfig.VoiceRadioWorldSounds.Value = i == 1; });
            z -= step;
            b.Choice("Voice HUD", z, VoiceHudChoices, VoiceHudIndex,
                i => { if (ModConfig.VoiceHudMode != null) ModConfig.VoiceHudMode.Value = VoiceHudValues[i]; });

            b.Return();
            _voiceAdvancedPage.Buttons(b);
        }

        private static void BuildMeterBars(VmBuilder b, float z)
        {
            _meterBars = null;
            _meterTalking = null;
            if (_meter == null)
                return;
            _meterLit = _meter.color;
            MainMenu m = Vm.Menu;
            GameObject sliderSrc = m != null ? Vm.SliderSource(m) : null;
            OptionsSlider os = sliderSrc != null ? sliderSrc.GetComponent<OptionsSlider>() : null;
            float width = os != null ? os.xSize : 200f;
            float slot = width / MeterSlots;
            TextAnchor left = _meter.anchor;
            TextAnchor centre = (TextAnchor)((int)left / 3 * 3 + 1);
            var bars = new tk2dTextMesh[MeterSlots];
            for (int i = 0; i < MeterSlots; i++)
            {
                bars[i] = b.Label("|", Vm.ValueX + slot * (i + 0.5f), z, centre, Vm.Dim);
                if (bars[i] == null)
                    return;
            }
            _meterBars = bars;
            _meterTalking = b.Label("", Vm.ValueX + width + slot, z, left, _meterLit);
            ShowMeterBars(false, 0, false);
        }

        private static void ShowMeterBars(bool shown, int lit, bool talking)
        {
            if (_meterBars == null)
                return;
            for (int i = 0; i < _meterBars.Length; i++)
            {
                tk2dTextMesh bar = _meterBars[i];
                if (bar == null)
                    continue;
                if (bar.gameObject.activeSelf != shown)
                    bar.gameObject.SetActive(shown);
                Color c = i < lit ? _meterLit : Vm.Dim;
                if (bar.color != c)
                {
                    bar.color = c;
                    bar.Commit();
                }
            }
            if (_meterTalking != null)
                Vm.SetText(_meterTalking, shown && talking ? Loc.T("talking") : "");
        }

        private static int _meterState = -1; // process-scoped: meter cache
        private static int _meterLevel; // process-scoped: meter cache
        private static bool _meterOn; // process-scoped: meter cache
        private static string _meterLang; // process-scoped: meter cache
        private static readonly StringBuilder _meterSb = new StringBuilder(MeterSlots + 16); // process-scoped: scratch

        private static void TickVoice()
        {
            VoiceChatService.MeterWantedUntil = Time.unscaledTime + 0.5f;
            if (_meter == null)
                return;
            int mode = VoiceIndex();
            int state, n = 0;
            bool on = false;
            if (mode == 0)
                state = 0;
            else if (!VoiceMic.Running)
                state = DevicesThisFrame().Length == 0 ? 1 : 2;
            else
            {
                state = 3;
                n = Mathf.Clamp(Mathf.RoundToInt(VoiceMic.Level * MeterSlots), 0, MeterSlots);
                on = mode == 2 ? VoiceMic.GateOpen : (VoiceChatService.Transmitting || VoiceMic.Activity >= VoiceCodec.SpeechActivityThreshold);
            }
            if (_meterShown != null && state == _meterState && n == _meterLevel && on == _meterOn
                && ReferenceEquals(Loc.Language, _meterLang))
                return;
            _meterLang = Loc.Language;
            _meterState = state;
            _meterLevel = n;
            _meterOn = on;
            ShowMeterBars(state == 3 && _meterBars != null, n, on);
            string shown;
            if (state == 0)
                shown = Loc.T("Voice chat is off");
            else if (state == 1)
                shown = Loc.T("No microphone found");
            else if (state == 2)
                shown = Loc.T("Starting...");
            else if (_meterBars != null)
                shown = "";
            else
            {
                StringBuilder sb = _meterSb;
                sb.Length = 0;
                for (int i = 0; i < MeterSlots; i++)
                    sb.Append(i < n ? '|' : '.');
                if (on)
                    sb.Append("  ").Append(Loc.T("talking"));
                shown = sb.ToString();
            }
            if (shown == _meterShown)
                return;
            _meterShown = shown;
            Vm.SetText(_meter, shown);
        }

        private static string MicText()
        {
            string dev = ModConfig.VoiceMicDevice?.Value ?? "";
            if (string.IsNullOrEmpty(dev))
                return Loc.T("Default");
            if (Array.IndexOf(VoiceMic.Devices, dev) < 0)
                return Loc.T("Default") + " (" + Loc.T("not found") + ")";
            return dev.Length > DeviceNameMax ? dev.Substring(0, DeviceNameMax - 3) + "..." : dev;
        }

        private static void NextMic()
        {
            if (ModConfig.VoiceMicDevice == null)
                return;
            string[] devices = VoiceMic.Devices;
            int i = Array.IndexOf(devices, ModConfig.VoiceMicDevice.Value ?? "");
            int next = i + 1;
            ModConfig.VoiceMicDevice.Value = next < devices.Length ? devices[next] : "";
        }

        // ------------------------------------------------------------------
        // Players: one volume per other player
        // ------------------------------------------------------------------

        private static List<int> OtherPlayerIds()
        {
            var ids = new List<int>();
            FillOtherPlayerIds(ids);
            return ids;
        }

        private static void FillOtherPlayerIds(List<int> ids)
        {
            ids.Clear();
            LanNetworkManager net = Net;
            if (net == null || !net.IsConnected)
                return;
            foreach (RemotePlayerProxy p in net.EnumerateRemoteProxies())
            {
                if (p != null && p.PlayerId > 0 && p.PlayerId != net.LocalPlayerId && !ids.Contains(p.PlayerId))
                    ids.Add(p.PlayerId);
            }
            ids.Sort();
        }

        private const int VoicePlayersPerPage = 6;
        private static int _voicePlayersPageIndex; // process-scoped: current page of Voice > Players when > 7 peers
        private static int _sigBuiltPage = -1; // process-scoped: last built page for _voicePlayersSig
        private static readonly List<int> _sigIds = new List<int>(16); // process-scoped: reused per-frame id list
        private static readonly List<string> _sigNames = new List<string>(16); // process-scoped: names cache
        private static readonly List<int> _sigBuiltIds = new List<int>(16); // process-scoped: ids cache
        private static readonly StringBuilder _sigSb = new StringBuilder(128); // process-scoped: scratch
        private static string _voicePlayersSig; // process-scoped: last Players signature

        private static int ClampVoicePlayersPage(int count)
        {
            if (count <= 7)
            {
                _voicePlayersPageIndex = 0;
                return 0;
            }
            int pages = (count + VoicePlayersPerPage - 1) / VoicePlayersPerPage;
            if (_voicePlayersPageIndex < 0)
                _voicePlayersPageIndex = 0;
            else if (_voicePlayersPageIndex >= pages)
                _voicePlayersPageIndex = pages - 1;
            return _voicePlayersPageIndex;
        }

        private static string VoicePlayersSignature()
        {
            List<int> ids = _sigIds;
            FillOtherPlayerIds(ids);
            int page = ClampVoicePlayersPage(ids.Count);
            bool same = _voicePlayersSig != null && page == _sigBuiltPage && ids.Count == _sigBuiltIds.Count;
            for (int i = 0; same && i < ids.Count; i++)
                same = ids[i] == _sigBuiltIds[i]
                    && string.Equals(Sync.PlayerNames.Shown(ids[i]), _sigNames[i], StringComparison.Ordinal);
            if (same)
                return _voicePlayersSig;
            _sigBuiltPage = page;
            _sigBuiltIds.Clear();
            _sigNames.Clear();
            StringBuilder sb = _sigSb;
            sb.Length = 0;
            sb.Append('p').Append(page).Append('\n');
            foreach (int id in ids)
            {
                string name = Sync.PlayerNames.Shown(id);
                _sigBuiltIds.Add(id);
                _sigNames.Add(name);
                sb.Append(id).Append(':').Append(name).Append('\n');
            }
            _voicePlayersSig = sb.ToString();
            return _voicePlayersSig;
        }

        private static void BuildVoicePlayers(VmBuilder b)
        {
            b.Header("Players", 178f + 100f);
            float z = 100f + 80f;
            const float step = Vm.RowStep;
            List<int> ids = OtherPlayerIds();
            if (ids.Count == 0)
                b.Label(Loc.T("No other players in this game."), 0f, z, TextAnchor.MiddleCenter, Vm.Grey);
            else if (ids.Count <= 7)
            {
                for (int i = 0; i < ids.Count; i++)
                {
                    int id = ids[i];
                    b.Slider(Sync.PlayerNames.Shown(id), z, () => VolumeScale.ToSlider(VoicePlayerVolumes.Get(id)),
                        t => VoicePlayerVolumes.Set(id, VolumeScale.FromSlider(t)));
                    z -= step;
                }
            }
            else
            {
                int page = ClampVoicePlayersPage(ids.Count);
                int pages = (ids.Count + VoicePlayersPerPage - 1) / VoicePlayersPerPage;
                var labels = new string[pages];
                for (int p = 0; p < pages; p++)
                    labels[p] = (p + 1) + " / " + pages;
                b.Choice("Page", z, labels, () => ClampVoicePlayersPage(ids.Count),
                    i => { _voicePlayersPageIndex = i; });
                z -= step;
                int start = page * VoicePlayersPerPage;
                int end = Mathf.Min(ids.Count, start + VoicePlayersPerPage);
                for (int i = start; i < end; i++)
                {
                    int id = ids[i];
                    b.Slider(Sync.PlayerNames.Shown(id), z, () => VolumeScale.ToSlider(VoicePlayerVolumes.Get(id)),
                        t => VoicePlayerVolumes.Set(id, VolumeScale.FromSlider(t)));
                    z -= step;
                }
            }
            b.Return();
            _voicePlayersPage.Buttons(b);
        }
    }
}
