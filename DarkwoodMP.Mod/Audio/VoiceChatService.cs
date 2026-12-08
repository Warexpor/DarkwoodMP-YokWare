using System;
using System.Collections.Generic;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using LiteNetLib;
using UnityEngine;

namespace DWMPHorde.Audio
{
    /// <summary>
    /// Voice chat over the Horde wire (LAN or Steam session alike): this player's microphone
    /// (<see cref="VoiceMic"/>) encoded as 24 kHz / 20 ms Opus (<see cref="VoiceCodec"/>).
    /// Voices travel according to the talker's explicit projection mode (Whisper / Normal / Shout)
    /// rather than raw microphone loudness, with close-range shout limiting, multi-wall occlusion,
    /// adaptive jitter buffering, lock-free playback, live mic loopback testing, and full
    /// walkie-talkie simulation.
    /// </summary>
    public static partial class VoiceChatService
    {
        private enum HearMode { Direct, OwnRadio, NearRadio }

        private sealed class Speaker
        {
            public int Id;
            /// <summary>A talker's second speaker: their transmissions as a radio plays them.</summary>
            public Speaker Radio;
            public GameObject Go;
            public AudioSource Src;
            public AudioLowPassFilter Muffle;
            public VoiceSpeakerBehaviour Beh;
            public float Boost = 1f;
            /// <summary>Lock-free SPSC sample buffer read by the sound card's thread.</summary>
            public readonly VoiceRingBuffer RingBuf = new VoiceRingBuffer(32768);
            /// <summary>8-slot sequence reorder queue and adaptive jitter estimator.</summary>
            public readonly VoiceJitterBuffer Jitter = new VoiceJitterBuffer();
            public float LastData;
            public bool Walkie;
            public bool WalkieActive;
            public AudioSource Click;
            public AudioLowPassFilter ClickMuffle;
            public AudioReverbFilter ClickReverb;
            public int StaticNearPos;
            public int StaticFarPos;
            public float FarStatic;
            public AudioReverbFilter Reverb;
            public float NextInsideCheck;
            public bool ReverbInside;
            public float NextTalkerInsideCheck;
            public bool TalkerInside;
            public float RadioQuality;
            public float Doubling;
            public int BeepPos = -1;
            public bool RadioMode;
            public bool RadioWasActive;
            public float VoiceShare = 1f;
            public float RadioHoldUntil;
            public float HeldVol;
            public float HeldCutoff = 22000f;
            public Biquad RadioHp;
            public Biquad RadioLp;
            public VoiceToneEq ToneEq = VoiceToneEq.Neutral();
            public VoiceProjection ToneEqFor = VoiceProjection.Normal;
            public readonly VoiceLimiter Limiter = new VoiceLimiter(VoiceCodec.SampleRate);
            /// <summary>Seconds of audio to prime before playback begins (adaptive or low-latency local).</summary>
            public float MinPrimeSec = VoiceJitterBuffer.MinTargetSec;
            public bool FixedPrime;
            public int PacketsIn;
            public int Recovered;
            public VoiceDecoder VoiceDec;
            public VoiceDecoder WorldDec;
            public VoiceProjection Projection = VoiceProjection.Normal;
            public float Activity;
            public float ActivityEnv;
            // Smoothly interpolated projection acoustic parameters (avoids sudden jumps on mid-sentence switch).
            public float EffFullDist = 380f;
            public float EffMaxDist = 1550f;
            public float EffFalloffExp = 0.80f;
            public float EffDirectGain = 1.0f;
            public float EffRadioGain = 1.0f;
            public float EffAirCutoffFar = 3800f;
            public bool EffInitialized;
            // Multi-wall occlusion state (0 = clear, 0.5 = 1 wall, 1.0 = 2+ walls).
            public float Occlusion;
            public float TargetOcclusion;
            public float NextOcclusionCheck;
            public float SmoothCutoff = 22000f;
            public float Blend;
            public HearMode Mode;
            public int NearRadioId;
            public float RadioOcclusion;
            public float TargetRadioOcclusion;
            public float NextRadioOcclusionCheck;
            public bool Paused;
        }

        private sealed class VoiceSpeakerBehaviour : MonoBehaviour
        {
            internal Speaker S;
            public int SrcRate;
            public volatile float Volume;
            public volatile bool Resumed;
            /// <summary>Adaptive prime threshold in samples (updated from game thread).</summary>
            public volatile int PrimeSamples = (int)(VoiceCodec.SampleRate * VoiceJitterBuffer.MinTargetSec);
            /// <summary>Target steady-state buffer depth in samples for gentle clock-drift regulation.</summary>
            public volatile int TargetSamples = (int)(VoiceCodec.SampleRate * VoiceJitterBuffer.MinTargetSec);
            /// <summary>Signals playback to start immediately even below PrimeSamples (end-of-spurt / short word).</summary>
            public volatile bool PrimeRelease;
            /// <summary>True while waiting for the playout buffer to reach PrimeSamples.</summary>
            public volatile bool Priming = true;
            public volatile int AudioUnderruns;

            private double _baseStep;
            private double _frac;
            private readonly VoiceInterpolator _interp = new VoiceInterpolator();
            private float _vol;
            private float _rise;
            private int _softDryCount;

            /// <summary>6 ms edge fade at 24 kHz: eliminates start/stop clicks completely.</summary>
            private const int EdgeSamples = 144;
            /// <summary>Emergency trim cap (380 ms at 24 kHz) if a game freeze causes huge backlog.</summary>
            private const int MaxBacklogSamples = (int)(VoiceCodec.SampleRate * 0.38f);

            private void OnAudioFilterRead(float[] data, int channels)
            {
                Speaker s = S;
                if (s == null || SrcRate <= 0)
                {
                    Array.Clear(data, 0, data.Length);
                    return;
                }
                if (_baseStep <= 0.0)
                    _baseStep = (double)SrcRate / OutputRate;

                int frames = data.Length / channels;
                if (Resumed)
                {
                    Resumed = false;
                    _vol = Volume;
                }

                float from = _vol;
                float to = Volume;
                _vol = to;

                VoiceRingBuffer ring = s.RingBuf;
                int buffered = ring.Buffered;

                if (Priming)
                {
                    bool release = PrimeRelease;
                    if (buffered < PrimeSamples && !release)
                    {
                        Array.Clear(data, 0, data.Length);
                        return;
                    }
                    if (buffered <= 0)
                    {
                        // Re-check after reading PrimeRelease so a main-thread Write + PrimeRelease
                        // between the earlier Buffered read and here is not dropped as an empty wakeup.
                        buffered = ring.Buffered;
                        if (buffered <= 0)
                        {
                            PrimeRelease = false;
                            Array.Clear(data, 0, data.Length);
                            return;
                        }
                    }
                    Priming = false;
                    PrimeRelease = false;
                    _rise = 0f;
                    _softDryCount = 0;
                }

                // Emergency backlog clamp only on extreme freeze spikes.
                if (buffered > MaxBacklogSamples)
                {
                    int keep = Math.Max(TargetSamples, (int)(SrcRate * 0.09f));
                    ring.Skip(buffered - keep);
                    buffered = ring.Buffered;
                }

                // Pitch-imperceptible drift regulation (+/-1.5%) keeps buffer depth centered at TargetSamples.
                double rateScale = 1.0;
                int target = TargetSamples;
                int delta = buffered - target;
                int band = (int)(SrcRate * 0.035f); // +/-35 ms deadband -> exact 2:1 fast kernel
                if (delta > band)
                    rateScale = 1.0 + Math.Min(0.015, (delta - band) / (double)(SrcRate * 0.4));
                else if (delta < -band && buffered > EdgeSamples)
                    rateScale = 1.0 - Math.Min(0.010, (-delta - band) / (double)(SrcRate * 0.4));
                double step = _baseStep * rateScale;

                for (int i = 0; i < frames; i++)
                {
                    _frac += step;
                    while (_frac >= 1.0)
                    {
                        _frac -= 1.0;
                        if (ring.TryRead(out float raw))
                        {
                            _softDryCount = 0;
                            if (_rise < 1f)
                                _rise = Mathf.Min(1f, _rise + 1f / EdgeSamples);
                            int left = ring.Buffered;
                            float edge = left >= EdgeSamples ? _rise : _rise * left / EdgeSamples;
                            _interp.Push(raw * edge);
                        }
                        else
                        {
                            // Soft fade to zero across ~4 ms instead of a hard click cut.
                            _softDryCount++;
                            if (_softDryCount <= 96)
                            {
                                _interp.Push(0f);
                            }
                            else
                            {
                                Priming = true;
                                AudioUnderruns++;
                                _interp.Clear();
                                for (int j = i * channels; j < data.Length; j++)
                                    data[j] = 0f;
                                return;
                            }
                        }
                    }

                    float sample = _interp.At((float)_frac) * (from + (to - from) * i / frames);
                    for (int c = 0; c < channels; c++)
                        data[i * channels + c] *= sample;
                }
            }
        }

        private const float PrimeFlushSec = 0.07f;
        private static int OutputRate = 48000; // process-scoped: AudioSettings.outputSampleRate

        /// <summary>
        /// True once the mod has attached an <c>OnAudioFilterRead</c> callback on Unity's audio
        /// mixing thread (used by SaveSyncPatches to avoid manual GC pauses).
        /// </summary>
        internal static volatile bool MixerRunsScripts; // process-scoped: the mixing thread never leaves the runtime

        private static readonly uint _sampleRate = VoiceCodec.SampleRate;

        private static float _stopLinger;
        private static ushort _seq; // process-scoped: wrapping packet counter
        private static KeyCode _pttKey = KeyCode.V; // process-scoped: config cache
        private static string _pttKeyText; // process-scoped: config cache
        private static KeyCode _levelKey = KeyCode.Z; // process-scoped: config cache
        private static string _levelKeyText; // process-scoped: config cache
        private static KeyCode _muteKey = KeyCode.None; // process-scoped: config cache
        private static string _muteKeyText; // process-scoped: config cache
        private static AudioClip _carrier; // process-scoped: asset
        private static readonly Dictionary<int, Speaker> _speakers = new Dictionary<int, Speaker>();
        private static readonly List<int> _reap = new List<int>(); // process-scoped: scratch
        private static GameObject _root; // process-scoped: DontDestroyOnLoad speaker parent
        private const int MaxFilledPackets = 3;
        private const float SameTalkSec = 0.30f;
        private const int WorldPrefixBytes = 2;
        private static readonly float[] _decodeBuf = new float[VoiceCodec.PacketSamples * (MaxFilledPackets + 1)]; // process-scoped: decode scratch
        private static long _encodeTicks; // process-scoped: stats
        private static readonly float[] _worldTx = new float[VoiceCodec.PacketSamples]; // process-scoped: scratch
        private static readonly float[] _worldRx = new float[VoiceCodec.PacketSamples]; // process-scoped: scratch
        private static readonly float[] _echoMix = new float[VoiceCodec.PacketSamples]; // process-scoped: scratch
        private const float WorldRxGain = 0.5f;
        private static readonly List<VoiceCapturedFrame> _frames = new List<VoiceCapturedFrame>(8); // process-scoped: frames this tick
        /// <summary>Two-packet (40 ms) pre-roll ring so the first syllable of PTT / open-mic speech is never clipped.</summary>
        private static readonly VoiceCapturedFrame[] _preroll = new VoiceCapturedFrame[2]; // reset-in: ClearPreroll
        private static int _prerollCount; // reset-in: ClearPreroll
        private static bool _localWalkie; // process-scoped: polled every 0.5 s
        private static float _nextWalkieCheck; // process-scoped: polled every 0.5 s
        private static bool _walkieTx;
        private static float _walkieSendUntil;
        /// <summary>Aligned with _stopLinger so releasing the radio key never drops the last syllable onto proximity-only.</summary>
        private const float LingerSec = 0.18f;
        private static bool _walkieTxWas;
        private static bool _transmitting;
        private static bool _lastSentWalkie;
        private static int _txPackets; // process-scoped: stats
        private static float _nextStatsLog; // process-scoped: stats

        /// <summary>Current local explicit projection level (Whisper / Normal / Shout).</summary>
        internal static VoiceProjection LocalProjection { get; private set; } = VoiceProjection.Normal;
        private static bool _projectionInit; // reset-in: Reset
        /// <summary>Quick self-mute toggle state (blocks transmitting without disabling incoming voice).</summary>
        internal static bool LocalMuted { get; private set; }

        /// <summary>The Voice settings screen is showing: keep the mic on for its meter and optional loopback test.</summary>
        internal static float MeterWantedUntil; // process-scoped: menu flag
        /// <summary>Live processed microphone loopback test (Settings > Voice > Test microphone).</summary>
        internal static bool SelfTestEnabled; // process-scoped: auto-disables when leaving Voice screen
        private static Speaker _selfTestSpeaker; // process-scoped: 2D loopback speaker
        private static readonly float[] _selfTestBuf = new float[VoiceCodec.PacketSamples]; // process-scoped: scratch

        /// <summary>This player is sending voice right now (PTT held, walkie keyed, or open-mic gate open).</summary>
        internal static bool Transmitting => _transmitting;

        /// <summary>Currently active remote walkie-talkie caller name on this player's own radio, or null.</summary>
        internal static string ActiveRadioCallerName
        {
            get
            {
                int bestId = 0;
                float newest = -1f;
                foreach (Speaker s in _speakers.Values)
                {
                    if (s.Radio != null && s.Radio.Mode == HearMode.OwnRadio
                        && (s.WalkieActive || Time.unscaledTime < s.Radio.RadioHoldUntil)
                        && Time.unscaledTime - s.LastData < 0.6f
                        && s.LastData > newest)
                    {
                        newest = s.LastData;
                        bestId = s.Id;
                    }
                }
                return bestId > 0 ? Sync.PlayerNames.Shown(bestId) : null;
            }
        }

        internal static void ApplyDefaultProjection(VoiceProjection mode)
        {
            LocalProjection = mode;
            _projectionInit = true;
        }

        public static void Reset()
        {
            foreach (Speaker s in _speakers.Values)
                DestroySpeaker(s);
            _speakers.Clear();
            ResetSelfEcho();
            ResetSelfTest();
            _knobStates.Clear();
            _stopLinger = 0f;
            _walkieTx = false;
            _walkieTxWas = false;
            _walkieSendUntil = 0f;
            _transmitting = false;
            _lastSentWalkie = false;
            LocalMuted = false;
            _projectionInit = false;
            ClearPreroll();
            ResetEncoder();
            _radioHolder = 0;
            _radioHolderAt = 0f;
            WorldSoundPickup.Reset();
            VoiceHearing.Reset();
            VoiceHud.Reset();
        }

        private static void ClearPreroll()
        {
            for (int i = 0; i < _prerollCount; i++)
            {
                VoiceFramePool.Return(_preroll[i].Samples);
                _preroll[i] = default;
            }
            _prerollCount = 0;
        }

        private static void PushPreroll(VoiceCapturedFrame frame)
        {
            if (_prerollCount == _preroll.Length)
            {
                VoiceFramePool.Return(_preroll[0].Samples);
                _preroll[0] = _preroll[1];
                _preroll[1] = frame;
            }
            else
            {
                _preroll[_prerollCount++] = frame;
            }
        }

        public static void RemoveSpeaker(int playerId)
        {
            VoiceHearing.Forget(playerId);
            _knobStates.Remove(playerId);
            LocalAudioService.ForgetPeer(playerId);
            if (!_speakers.TryGetValue(playerId, out Speaker s))
                return;
            DestroySpeaker(s);
            _speakers.Remove(playerId);
        }

        public static void Tick()
        {
            VoiceHearing.Tick(ModRuntime.Network);
            if (AudioSettings.outputSampleRate > 0)
                OutputRate = AudioSettings.outputSampleRate;

            if (!_projectionInit)
            {
                LocalProjection = VoiceCodec.ParseProjection(ModConfig.VoiceDefaultLevel?.Value);
                _projectionInit = true;
            }

            var net = ModRuntime.Network;
            bool enabled = ModConfig.VoiceEnabled != null && ModConfig.VoiceEnabled.Value;
            bool connected = net != null && net.IsConnected;
            bool sessionActive = net != null && net.Role != NetworkRole.Offline;
            bool inWorld = Player.Instance != null && !Core.loadingGame;
            bool inGame = connected && inWorld;
            bool meter = Time.unscaledTime < MeterWantedUntil;

            // Automatically stop loopback test as soon as the player leaves the Voice menu.
            if (!meter && SelfTestEnabled)
            {
                SelfTestEnabled = false;
                ResetSelfTest();
            }

            SendEncoded(net);
            _frames.Clear();
            // Keep the mic warm across loading screens while connected so Windows never stalls restarting WASAPI.
            VoiceMic.Tick(enabled && (connected || meter), _frames);

            if (!enabled)
            {
                _transmitting = false;
                SelfTestEnabled = false;
                ResetSelfTest();
                WorldSoundPickup.SetActive(false);
                if (inGame)
                {
                    UpdateLocalWalkie();
                    TickWalkie(talking: false, receiving: false);
                }
                return;
            }

            if (SelfTestEnabled && meter)
                PumpSelfTest(_frames);

            UpdateLocalWalkie();
            UpdateSpeakers();
            UpdateSelfEcho(net, Time.unscaledDeltaTime);
            TickRemoteKnobs(net);

            // Refresh keyboard binds and handle local voice-level cycling / mute whenever in a live
            // co-op session (including a host waiting for the first peer to join).
            if (sessionActive && inWorld)
            {
                RefreshKey(ModConfig.VoicePttKey?.Value ?? "V", KeyCode.V, "VoicePttKey", ref _pttKeyText, ref _pttKey);
                RefreshKey(ModConfig.VoiceLevelKey?.Value ?? "Z", KeyCode.Z, "VoiceLevelKey", ref _levelKeyText, ref _levelKey);
                RefreshKey(ModConfig.VoiceMuteKey?.Value ?? "None", KeyCode.None, "VoiceMuteKey", ref _muteKeyText, ref _muteKey);

                bool downLocal = DeathStateTracker.LocalNightDeath;
                bool inputFree = !UiInputLock.IsHeld && WalkieTxAllowed();
                if (!downLocal && inputFree)
                {
                    bool cycleKb = _levelKey != KeyCode.None && Input.GetKeyDown(_levelKey);
                    bool cyclePad = VoicePadInput.Check(ModConfig.VoicePadLevelButton?.Value ?? "DpadRight", down: true);
                    if (cycleKb || cyclePad)
                    {
                        LocalProjection = VoiceCodec.Cycle(LocalProjection);
                        VoiceHud.ShowProjection(LocalProjection);
                    }

                    bool muteKb = _muteKey != KeyCode.None && Input.GetKeyDown(_muteKey);
                    bool mutePad = VoicePadInput.Check(ModConfig.VoicePadMuteButton?.Value ?? "None", down: true);
                    if (muteKb || mutePad)
                    {
                        LocalMuted = !LocalMuted;
                        VoiceHud.ShowMute(LocalMuted);
                    }
                }
            }

            if (!inGame)
            {
                _transmitting = false;
                _walkieTxWas = false;
                WorldSoundPickup.SetActive(false);
                for (int i = 0; i < _frames.Count; i++)
                    VoiceFramePool.Return(_frames[i].Samples);
                _frames.Clear();
                return;
            }

            bool down = DeathStateTracker.LocalNightDeath;

            bool ptt = !down && !LocalMuted && ((_pttKey != KeyCode.None && Input.GetKey(_pttKey) && !UiInputLock.IsHeld)
                || (VoicePadInput.Check(ModConfig.VoicePadTalkButton?.Value ?? "DpadLeft", down: false) && WalkieTxAllowed()));
            bool openMic = !string.Equals(ModConfig.VoiceMode?.Value ?? "ptt", "ptt",
                StringComparison.OrdinalIgnoreCase);

            _walkieTx = false;
            try
            {
                string walkie = ModConfig.WalkieItemName?.Value ?? "walkie_talkie";
                if (!string.IsNullOrEmpty(walkie))
                {
                    InvItemClass cur = Player.Instance.currentItem;
                    if (!InvItemClass.isNull(cur) && cur.type == walkie)
                        _walkieTx = !down && !LocalMuted && RadioTalkHeld() && WalkieTxAllowed() && LocalRadioLive;
                }
            }
            catch (Exception ex) { ModLog.Swallowed(ex); }

            if (_toneWalkie && Time.unscaledTime < _toneUntil)
                _walkieTx = true;
            PumpTestTone(net);

            TickWalkie(_walkieTx, ReceivingOnOwnRadio());

            if (_walkieTx != _walkieTxWas)
            {
                _walkieTxWas = _walkieTx;
                PlayLocalSquelch(_walkieTx);
            }

            if (ptt || _walkieTx)
                _stopLinger = Time.unscaledTime + LingerSec;
            if (_walkieTx)
                _walkieSendUntil = Time.unscaledTime + LingerSec;

            WorldSoundPickup.SetActive(_walkieTx
                && ModConfig.VoiceRadioWorldSounds != null && ModConfig.VoiceRadioWorldSounds.Value);

            bool send = !down && !LocalMuted && !SelfTestEnabled
                && (ptt || _walkieTx || Time.unscaledTime < _stopLinger || (openMic && VoiceMic.GateOpen));
            bool ending = !send && _transmitting;

            if (send && !_transmitting && _prerollCount > 0)
            {
                for (int i = 0; i < _prerollCount; i++)
                    SendFrame(net, _preroll[i], endOfSpurt: false);
            }

            for (int i = 0; i < _frames.Count; i++)
            {
                VoiceCapturedFrame f = _frames[i];
                if (send)
                {
                    SendFrame(net, f, endOfSpurt: false);
                }
                else if (ending)
                {
                    // Final fade-out frame with explicit FlagEndOfSpurt so receivers close squelch immediately.
                    ApplyTailFade(f.Samples);
                    SendFrame(net, f, endOfSpurt: true);
                    ending = false;
                }
                PushPreroll(f);
            }
            // If talk ended on a frame with no new mic packet ready, send a short faded copy of the last frame.
            if (ending && _prerollCount > 0)
            {
                float[] tail = VoiceFramePool.Rent();
                Array.Copy(_preroll[_prerollCount - 1].Samples, tail, VoiceCodec.PacketSamples);
                ApplyTailFade(tail);
                SendFrame(net, new VoiceCapturedFrame { Samples = tail, Vad = 0f }, endOfSpurt: true);
                VoiceFramePool.Return(tail);
            }

            _transmitting = send;
            _frames.Clear();
        }

        private static void ApplyTailFade(float[] samples)
        {
            if (samples == null)
                return;
            int n = samples.Length;
            for (int i = 0; i < n; i++)
            {
                float fade = 1f - (float)i / n;
                samples[i] *= fade * fade;
            }
        }

        private static void RefreshKey(string text, KeyCode fallback, string settingName, ref string cachedText, ref KeyCode cachedKey)
        {
            if (string.Equals(text, cachedText, StringComparison.Ordinal))
                return;
            cachedText = text;
            if (string.IsNullOrEmpty(text) || string.Equals(text, "None", StringComparison.OrdinalIgnoreCase)
                || string.Equals(text, "Off", StringComparison.OrdinalIgnoreCase))
            {
                cachedKey = KeyCode.None;
                return;
            }
            try
            {
                cachedKey = (KeyCode)Enum.Parse(typeof(KeyCode), text, ignoreCase: true);
            }
            catch
            {
                ModLog.Warn(LogCat.Audio, "Bad " + settingName + " — using " + fallback);
                cachedKey = fallback;
            }
        }

        // ------------------------------------------------------------------
        // Live processed microphone loopback test (Settings > Voice)
        // ------------------------------------------------------------------

        private static void ResetSelfTest()
        {
            if (_selfTestSpeaker != null && _selfTestSpeaker.Go != null)
                UnityEngine.Object.Destroy(_selfTestSpeaker.Go);
            _selfTestSpeaker = null;
        }

        private static void PumpSelfTest(List<VoiceCapturedFrame> frames)
        {
            if (frames.Count == 0)
                return;
            if (_selfTestSpeaker == null || _selfTestSpeaker.Go == null)
            {
                _selfTestSpeaker = CreateSpeaker(int.MinValue + 1);
                _selfTestSpeaker.Go.name = "YokWare_VoiceSelfTest";
                _selfTestSpeaker.FixedPrime = true;
                _selfTestSpeaker.MinPrimeSec = 0.04f;
                _selfTestSpeaker.Beh.PrimeSamples = (int)(VoiceCodec.SampleRate * 0.04f);
                _selfTestSpeaker.Beh.TargetSamples = (int)(VoiceCodec.SampleRate * 0.04f);
                _selfTestSpeaker.Src.spatialBlend = 0f;
            }
            Speaker s = _selfTestSpeaker;
            float user = UserVoiceVolume;
            s.Boost = Mathf.Max(user, 1f);
            float vol = Mathf.Min(user, 1f);
            s.Projection = LocalProjection;
            s.EffDirectGain = VoiceCodec.ProfileFor(LocalProjection).DirectGain;
            s.Beh.Volume = Mathf.Clamp(vol * VoiceOutLevel, 0f, 2f);
            s.LastData = Time.unscaledTime;
            for (int i = 0; i < frames.Count; i++)
            {
                Array.Copy(frames[i].Samples, _selfTestBuf, VoiceCodec.PacketSamples);
                WriteVoice(s, _selfTestBuf, VoiceCodec.PacketSamples, endOfSpurt: false);
            }
        }

        // ------------------------------------------------------------------
        // Test pilot tone generator
        // ------------------------------------------------------------------

        private static float _toneUntil; // process-scoped: test pilot tone
        private static bool _toneWalkie; // process-scoped: test pilot tone
        private static double _tonePhase; // process-scoped: test pilot tone
        private static readonly float[] _toneFrame = new float[VoiceCodec.PacketSamples]; // process-scoped: scratch
        private static float _toneNext; // process-scoped: test pilot tone pacing

        internal static void SendTestTone(float seconds, bool walkie)
        {
            _toneUntil = Time.unscaledTime + seconds;
            _toneWalkie = walkie;
            _toneNext = Time.unscaledTime;
        }

        private static void PumpTestTone(LanNetworkManager net)
        {
            const float frameSec = VoiceCodec.PacketSec;
            while (Time.unscaledTime < _toneUntil && _toneNext <= Time.unscaledTime)
            {
                _toneNext += frameSec;
                float[] frame = _toneFrame;
                for (int i = 0; i < frame.Length; i++)
                {
                    frame[i] = 0.14f * (float)Math.Sin(_tonePhase);
                    _tonePhase += 2.0 * Math.PI * 440.0 / VoiceCodec.SampleRate;
                }
                bool last = _toneNext >= _toneUntil;
                SendFrame(net, new VoiceCapturedFrame { Samples = frame, Vad = 1f }, endOfSpurt: last);
            }
        }

        private static bool ReceivingOnOwnRadio()
        {
            foreach (Speaker s in _speakers.Values)
            {
                if (s.Radio != null && s.Radio.Mode == HearMode.OwnRadio && Time.unscaledTime - s.LastData < 0.5f)
                    return true;
            }
            return false;
        }

        private static string WalkieStateText(byte st)
        {
            byte p = WalkieStates.Power(st);
            string t = p == WalkieStates.None ? "none" : p == WalkieStates.Off ? "off" : p == WalkieStates.Pocket ? "pocket" : "hand";
            return WalkieStates.IsUnderground(st) ? t + "+underground" : t;
        }

        internal static void SetRadioPower(bool on) => _radioOn = on;

        internal static string Describe()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("mic=").Append(VoiceMic.Running ? "'" + VoiceMic.RunningDevice + "' level=" + VoiceMic.Level.ToString("0.00") : "off")
              .Append(" mode=").Append(LocalProjection)
              .Append(LocalMuted ? "(muted)" : "")
              .Append(" devices=").Append(VoiceMic.Devices.Length)
              .Append(" walkie=").Append(WalkieStateText(LocalWalkieState))
              .Append(" battery=").Append(Mathf.RoundToInt(Charge() * 100f)).Append('%')
              .Append(" sent=").Append(_seq);
            foreach (Speaker s in _speakers.Values)
            {
                Speaker r = s.Radio;
                sb.Append(" | p").Append(s.Id).Append(" mode=").Append(s.Projection)
                  .Append(" buf=").Append(s.RingBuf.Buffered)
                  .Append(" jit=").Append((s.Jitter.TargetSec * 1000f).ToString("0")).Append("ms")
                  .Append(" under=").Append(s.Beh != null ? s.Beh.AudioUnderruns : 0)
                  .Append(" vol=").Append(s.Beh != null ? s.Beh.Volume.ToString("0.00") : "-")
                  .Append(" radio=").Append(r != null ? r.Mode.ToString() : "-").Append(s.WalkieActive ? " walkie" : "")
                  .Append(" radioVol=").Append(r != null && r.Beh != null ? r.Beh.Volume.ToString("0.00") : "-")
                  .Append(" q=").Append(r != null ? r.RadioQuality.ToString("0.00") : "-")
                  .Append(r != null && r.Doubling > 0f ? " doubling=" + r.Doubling.ToString("0.00") : "")
                  .Append(" age=").Append((Time.unscaledTime - s.LastData).ToString("0.0")).Append("s");
            }
            return sb.ToString();
        }

        private static KeyCode _talkKey = KeyCode.Mouse1; // process-scoped: config cache
        private static string _talkKeyText; // process-scoped: config cache

        private static KeyCode RadioTalkKey()
        {
            RefreshKey(ModConfig.VoiceRadioTalkKey?.Value ?? "Mouse1", KeyCode.Mouse1, "VoiceRadioTalkKey", ref _talkKeyText, ref _talkKey);
            return _talkKey;
        }

        internal static bool PadMode
        {
            get
            {
                try
                {
                    Globals g = Singleton<Globals>.Instance;
                    return g != null && g.controllerMode;
                }
                catch (Exception ex)
                {
                    ModLog.Swallowed(ex);
                    return false;
                }
            }
        }

        private static bool PadAction(string action, bool down)
        {
            if (action == null || !PadMode)
                return false;
            try
            {
                InputScript input = Singleton<InputScript>.Instance;
                Rewired.Player rp = input != null ? input.rewiredPlayer : null;
                return rp != null && (down ? rp.GetButtonDown(action) : rp.GetButton(action));
            }
            catch (Exception ex)
            {
                ModLog.Swallowed(ex);
                return false;
            }
        }

        internal const string PadTalkAction = "Aim";
        internal const string PadKnobAction = "Attack";

        private static bool RadioTalkHeld()
        {
            KeyCode k = RadioTalkKey();
            return (k != KeyCode.None && Input.GetKey(k)) || PadAction(PadTalkAction, down: false);
        }

        private static bool WalkieTxAllowed()
        {
            if (UiInputLock.IsHeld || Core.mainMenu || Core.loadingGame || Core.forbidInputs)
                return false;

            Player p = Player.Instance;
            if (p == null || !p.alive || p.dying)
                return false;
            if (p.Inventory != null && p.Inventory.open)
                return false;
            if (p.openedItemInventory != null || p.openedItemInventory2 != null)
                return false;
            if (p.inMenu())
                return false;

            MainMenu pause = Singleton<MainMenu>.Instance;
            return pause == null || !pause.gameObject.activeInHierarchy;
        }

        /// <summary>
        /// Calibrated baseline gain paired with <see cref="VoiceVocalLeveler"/> (-18 dBFS target)
        /// and <see cref="ModConfig.VoiceGain"/> (1.4): brings normal speech RMS to ~-13 dBFS
        /// (modestly louder than the previous default) while keeping close-range shouts strictly
        /// peak-limited under full scale.
        /// </summary>
        private const float VoiceBaseGain = 1.15f;

        /// <summary>
        /// Output scale after <see cref="VoiceLimiter"/> (Ceiling 0.78): holds maximum peaks to
        /// ~0.92 of full scale at default volume, loud and clear without clipping.
        /// </summary>
        private const float VoiceOutLevel = 1.18f;

        private const float LimitKnee = 0.78f;

        private static float SoftLimit(float x)
        {
            float a = x < 0f ? -x : x;
            if (a <= LimitKnee)
                return x;
            float over = (a - LimitKnee) / (1f - LimitKnee);
            float y = LimitKnee + (1f - LimitKnee) * (float)Math.Tanh(over);
            return x < 0f ? -y : y;
        }

        public static void OnVoiceData(VoiceDataMessage msg)
        {
            var net = ModRuntime.Network;
            if (net != null && msg.PlayerId == net.LocalPlayerId)
                return;
            if (DeathStateTracker.IsRemoteNightDead(msg.PlayerId))
                return;

            VoiceProjection proj = (VoiceProjection)VoiceDataMessage.UnpackProjection(msg.Flags);
            bool walkie = (msg.Flags & VoiceDataMessage.FlagWalkie) != 0;
            VoiceHearing.Heard(msg.PlayerId, proj, msg.Level / 255f, walkie);

            if (ModConfig.VoiceEnabled == null || !ModConfig.VoiceEnabled.Value)
                return;
            if (msg.Data == null || msg.Data.Length == 0)
                return;

            Speaker speaker = EnsureSpeaker(msg.PlayerId);
            speaker.Jitter.Push(msg.Seq, msg.Flags, msg.Level, msg.Data, msg.Data.Length, Time.unscaledTime);
            // Drain immediately available in-order packets so clean LAN links incur zero extra frame delay.
            DrainJitter(speaker);
        }

        private static void SendFrame(LanNetworkManager net, VoiceCapturedFrame captured, bool endOfSpurt)
        {
            try
            {
                float[] frame = captured.Samples;
                bool walkie = endOfSpurt
                    ? _lastSentWalkie
                    : (_walkieTx || Time.unscaledTime < _walkieSendUntil);
                _lastSentWalkie = !endOfSpurt && walkie;

                bool world = walkie && !endOfSpurt && frame.Length == VoiceCodec.PacketSamples
                    && WorldSoundPickup.Read(_worldTx, VoiceCodec.PacketSamples);

                float activity = VoiceCodec.ActivityOf(frame, frame.Length, captured.Vad);
                int playerId = Math.Max(net.LocalPlayerId, 0);
                ushort seq = _seq++;

                byte flags = VoiceDataMessage.PackProjection((byte)LocalProjection);
                if (walkie)
                    flags |= VoiceDataMessage.FlagWalkie;
                if (world)
                    flags |= VoiceDataMessage.FlagWorld;
                if (endOfSpurt)
                    flags |= VoiceDataMessage.FlagEndOfSpurt;

                byte activityByte = (byte)Mathf.RoundToInt(activity * 255f);
                if (net.Role == NetworkRole.Host)
                    VoiceHearing.Heard(net.LocalPlayerId, LocalProjection, activity, walkie);

                TxJob job = RentTxJob(frame.Length);
                Array.Copy(frame, job.Voice, frame.Length);
                job.VoiceCount = frame.Length;
                job.HasWorld = world;
                if (world)
                    Array.Copy(_worldTx, job.World, VoiceCodec.PacketSamples);
                job.PlayerId = playerId;
                job.Seq = seq;
                job.Flags = flags;
                job.Level = activityByte;
                QueueEncode(job);

                if (walkie)
                {
                    float[] heard = frame;
                    if (world)
                    {
                        heard = _echoMix;
                        for (int i = 0; i < VoiceCodec.PacketSamples; i++)
                            heard[i] = frame[i] + _worldTx[i] * WorldRxGain;
                    }
                    FeedSelfEcho(heard, activity, LocalProjection, endOfSpurt);
                }
            }
            catch (Exception ex)
            {
                if (NetLogThrottle.ShouldLog("voice-send", 10f, out _))
                    ModLog.Warn(LogCat.Audio, "Voice send: " + ex.Message);
            }
        }

        private static void DrainJitter(Speaker speaker)
        {
            if (speaker == null)
                return;
            double now = Time.unscaledTime;
            while (speaker.Jitter.TryPop(now, out VoiceJitterBuffer.Entry entry, out int missingBefore))
            {
                DecodeEntry(speaker, entry, missingBefore);
            }
        }

        private static void DecodeEntry(Speaker speaker, VoiceJitterBuffer.Entry entry, int lost)
        {
            try
            {
                int voiceAt = 0;
                int voiceBytes = entry.Length;
                int worldBytes = 0;
                if ((entry.Flags & VoiceDataMessage.FlagWorld) != 0)
                {
                    if (entry.Length <= WorldPrefixBytes)
                        return;
                    voiceAt = WorldPrefixBytes;
                    voiceBytes = entry.Data[0] | (entry.Data[1] << 8);
                    worldBytes = entry.Length - voiceAt - voiceBytes;
                    if (voiceBytes <= 0 || worldBytes <= 0)
                        return;
                }

                VoiceDecoder dec = speaker.VoiceDec ?? (speaker.VoiceDec = new VoiceDecoder());
                int samples = 0;
                if (lost > MaxFilledPackets)
                {
                    dec.Reset();
                    speaker.WorldDec?.Reset();
                }
                else if (lost > 0)
                {
                    if (Time.unscaledTime - speaker.LastData < SameTalkSec)
                    {
                        for (int i = 1; i < lost; i++)
                            samples += dec.Conceal(_decodeBuf, samples);
                        samples += dec.Recover(entry.Data, voiceAt, voiceBytes, _decodeBuf, samples);
                        speaker.Recovered += lost;
                    }
                    else
                    {
                        dec.Reset();
                        speaker.WorldDec?.Reset();
                    }
                }

                int voiceStart = samples;
                int voiceSamples = dec.Decode(entry.Data, voiceAt, voiceBytes, _decodeBuf, samples);
                if (voiceSamples <= 0)
                    return;
                samples += voiceSamples;

                int worldSamples = 0;
                if (worldBytes > 0)
                {
                    VoiceDecoder wdec = speaker.WorldDec ?? (speaker.WorldDec = new VoiceDecoder());
                    worldSamples = wdec.Decode(entry.Data, voiceAt + voiceBytes, worldBytes, _worldRx, 0);
                }

                bool walkieNow = (entry.Flags & VoiceDataMessage.FlagWalkie) != 0;
                bool endOfSpurt = (entry.Flags & VoiceDataMessage.FlagEndOfSpurt) != 0;
                VoiceProjection proj = (VoiceProjection)VoiceDataMessage.UnpackProjection(entry.Flags);

                bool keyed = walkieNow && !speaker.WalkieActive;
                if (walkieNow != speaker.WalkieActive)
                {
                    speaker.WalkieActive = walkieNow;
                    PlayTalkerClick(speaker, keyDown: walkieNow);
                }
                speaker.Walkie = walkieNow;
                speaker.Projection = proj;
                speaker.Activity = entry.Level / 255f;
                speaker.PacketsIn++;
                speaker.LastData = Time.unscaledTime;

                Speaker radio = speaker.Radio;
                if (walkieNow)
                {
                    ClaimChannel(speaker.Id);
                    radio = EnsureRadioSpeaker(speaker);
                    radio.WalkieActive = true;
                    radio.Projection = proj;
                    radio.Activity = speaker.Activity;
                    radio.LastData = speaker.LastData;
                    radio.RadioHoldUntil = 0f;
                    if (keyed)
                        PlaceNow(speaker);
                }
                else if (radio != null)
                {
                    radio.WalkieActive = false;
                    if (radio.RadioWasActive)
                    {
                        radio.RadioWasActive = false;
                        WriteSquelchTail(radio);
                    }
                }

                // Direct proximity voice from where the talker stands.
                WriteVoice(speaker, _decodeBuf, samples, endOfSpurt);

                // Radio transmission on own or nearest walkie.
                if (walkieNow && radio != null && radio.RadioMode)
                {
                    if (worldSamples > 0)
                    {
                        int n = Math.Min(voiceSamples, worldSamples);
                        for (int i = 0; i < n; i++)
                            _decodeBuf[voiceStart + i] += _worldRx[i] * WorldRxGain;
                    }
                    WriteVoice(radio, _decodeBuf, samples, endOfSpurt);
                }

                // Explicit end-of-spurt closes the walkie immediately without waiting 0.30 s.
                if (endOfSpurt && walkieNow)
                {
                    speaker.WalkieActive = false;
                    PlayTalkerClick(speaker, keyDown: false);
                    if (radio != null)
                    {
                        radio.WalkieActive = false;
                        if (radio.RadioWasActive)
                        {
                            radio.RadioWasActive = false;
                            WriteSquelchTail(radio);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                speaker?.VoiceDec?.Reset();
                speaker?.WorldDec?.Reset();
                if (NetLogThrottle.ShouldLog("voice-decode", 10f, out _))
                    ModLog.Warn(LogCat.Audio, "Voice decode: " + ex.Message);
            }
        }

        private static void WriteVoice(Speaker speaker, float[] buf, int samples, bool endOfSpurt)
        {
            float gain = (ModConfig.VoiceGain?.Value ?? 1.4f) * VoiceBaseGain;
            float boost = speaker.Boost;
            bool radioMode = speaker.RadioMode && speaker.WalkieActive;
            bool radioStart = radioMode && !speaker.RadioWasActive;
            if (radioMode)
                speaker.RadioWasActive = true;
            if (radioStart)
            {
                speaker.RadioHp = Biquad.HighPass(RadioLowHz, _sampleRate);
                speaker.RadioLp = Biquad.LowPass(RadioHighHz, _sampleRate);
                StartStatic(speaker);
                speaker.BeepPos = 0;
                speaker.VoiceShare = VoiceShareOf(speaker.RadioQuality);
            }

            if (radioMode)
                RadioPacket(speaker, buf, samples);

            // Update subtle per-mode tonal EQ when the talker changes Whisper / Normal / Shout.
            if (!radioMode && speaker.ToneEqFor != speaker.Projection)
            {
                speaker.ToneEqFor = speaker.Projection;
                if (speaker.Projection == VoiceProjection.Shout)
                    speaker.ToneEq = VoiceToneEq.Peaking(2600f, 2.0f, 1.0f, _sampleRate);
                else if (speaker.Projection == VoiceProjection.Whisper)
                    speaker.ToneEq = VoiceToneEq.HighShelf(5500f, -2.0f, _sampleRate);
                else
                    speaker.ToneEq = VoiceToneEq.Neutral();
            }

            // Apply projection gain before the limiter so Shout (+1.5 dB) stays strictly peak-safe!
            float projGain = radioMode ? speaker.EffRadioGain : speaker.EffDirectGain;
            bool fresh = speaker.RingBuf.Buffered == 0 && (speaker.Beh == null || speaker.Beh.Priming);
            int n = Math.Min(samples, speaker.RingBuf.FreeSpace);
            if (n <= 0)
                return;

            float[] pre = Scratch(ref _writePre, n);
            float[] post = Scratch(ref _writePost, n);
            for (int i = 0; i < n; i++)
            {
                float sample = buf[i] * gain * projGain;
                if (radioMode)
                    sample = RadioSample(speaker, sample);
                else
                    sample = speaker.ToneEq.Run(sample);
                pre[i] = sample * boost;
            }

            if (fresh)
                speaker.Limiter.Reset();
            Limit(speaker, pre, post, n);

            Wake(speaker);
            speaker.RingBuf.Write(post, 0, n);
            if (endOfSpurt && speaker.Beh != null)
                speaker.Beh.PrimeRelease = true;
        }

        private static void Limit(Speaker speaker, float[] pre, float[] post, int n)
        {
            VoiceLimiter limiter = speaker.Limiter;
            for (int i = 0; i < n; i++)
                post[i] = SoftLimit(limiter.Process(pre[i]));
        }

        private static float[] _writePre = new float[0]; // process-scoped: scratch (game thread)
        private static float[] _writePost = new float[0]; // process-scoped: scratch (game thread)

        private static float[] Scratch(ref float[] buf, int n)
        {
            if (buf.Length < n)
                buf = new float[Math.Max(n, 4096)];
            return buf;
        }

        private const float IdlePauseSec = 1f;

        private static void IdlePause(Speaker s)
        {
            if (s == null || s.Src == null)
                return;
            bool idle = s.RingBuf.Buffered == 0 && (s.Beh == null || s.Beh.Priming);
            idle = idle && Time.unscaledTime - s.LastData > IdlePauseSec && (s.Reverb == null || !s.Reverb.enabled);
            if (idle && !s.Paused)
            {
                s.Src.Pause();
                s.Paused = true;
            }
            else if (!idle && s.Paused)
            {
                Wake(s);
            }
        }

        private static void Wake(Speaker s)
        {
            if (!s.Paused)
                return;
            s.Paused = false;
            if (s.Beh != null)
                s.Beh.Resumed = true;
            if (s.Src != null)
                s.Src.UnPause();
        }

        private static AudioClip CarrierClip()
        {
            if (_carrier != null)
                return _carrier;
            var ones = new float[4800];
            for (int i = 0; i < ones.Length; i++)
                ones[i] = 1f;
            _carrier = AudioClip.Create("yokware_voice_carrier", ones.Length, 1, 48000, false);
            _carrier.SetData(ones, 0);
            return _carrier;
        }
    }
}
