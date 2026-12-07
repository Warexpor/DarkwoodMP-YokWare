using System;
using System.Collections.Generic;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using UnityEngine;

namespace DWMPHorde.Audio
{
    /// <summary>
    /// Playback: one 3D speaker per talker driven by explicit Whisper / Normal / Shout projection
    /// profiles, multi-wall doorway-friendly occlusion, adaptive jitter target depth, and walkie
    /// routing.
    /// </summary>
    public static partial class VoiceChatService
    {
        private const float IdleReapSec = 30f;
        private const float ActivityReleaseSec = 0.45f;
        /// <summary>Vanilla's sound-blocking layers (<c>Character.heardSound</c>: walls and solid world).</summary>
        private const int OcclusionMask = 32769;
        private const float FullPanDistance = 300f;
        internal const float NearRadioRange = 260f;
        private const float NearRadioFull = 45f;
        private const float NearRadioVolume = 0.7f;
        // Multi-wall attenuation: 1 wall stays intelligible, 2+ walls muffle deeply.
        private const float OneWallVolume = 0.78f;
        private const float DeepWallVolume = 0.52f;
        private const float OneWallCutoff = 2800f;
        private const float DeepWallCutoff = 1350f;
        private const float ChannelHoldSec = 0.35f;

        private static int _radioHolder; // reset-in: Reset
        private static float _radioHolderAt; // reset-in: Reset
        private static readonly RaycastHit[] _occHits = new RaycastHit[8]; // process-scoped: non-alloc raycast scratch

        private static void ClaimChannel(int id)
        {
            if (_radioHolder == 0 || _radioHolder == id || Time.unscaledTime - _radioHolderAt > ChannelHoldSec)
            {
                _radioHolder = id;
                _radioHolderAt = Time.unscaledTime;
            }
        }

        private static bool HoldsChannel(int id)
            => _radioHolder == id && Time.unscaledTime - _radioHolderAt <= ChannelHoldSec;

        private static bool IsInside(LanNetworkManager net, int playerId)
        {
            var proxy = playerId > 0 && net != null ? net.GetProxy(playerId) : null;
            if (proxy == null)
                return false;
            Vector3 at = proxy.transform.position;
            int frame = Time.frameCount;
            if (_insideMemo.TryGetValue(playerId, out InsideMemo memo) && memo.Frame == frame && memo.At == at && memo.Proxy == proxy)
                return memo.Inside;
            WorldProxyEffectNetHandlers.RefreshStandInGround(proxy);
            CharBase cb = proxy.CachedCharBase;
            bool inside = cb != null && cb.isInside;
            if (_insideMemo.Count > 64)
                _insideMemo.Clear();
            _insideMemo[playerId] = new InsideMemo { Frame = frame, At = at, Proxy = proxy, Inside = inside };
            return inside;
        }

        private struct InsideMemo
        {
            public int Frame;
            public Vector3 At;
            public Players.RemotePlayerProxy Proxy;
            public bool Inside;
        }

        private static readonly Dictionary<int, InsideMemo> _insideMemo = new Dictionary<int, InsideMemo>(); // process-scoped: per-frame cache

        private static Speaker EnsureSpeaker(int id)
        {
            if (_speakers.TryGetValue(id, out Speaker existing) && existing.Go != null)
                return existing;
            if (existing != null)
                DestroySpeaker(existing);
            Speaker s = CreateSpeaker(id);
            _speakers[id] = s;
            return s;
        }

        private static Speaker CreateSpeaker(int id)
        {
            if (_root == null)
            {
                _root = new GameObject("YokWare_Voice");
                UnityEngine.Object.DontDestroyOnLoad(_root);
            }

            var s = new Speaker { Id = id };
            s.Go = new GameObject("YokWare_Voice_" + id);
            s.Go.transform.SetParent(_root.transform, false);
            s.Src = s.Go.AddComponent<AudioSource>();
            s.Beh = s.Go.AddComponent<VoiceSpeakerBehaviour>();
            MixerRunsScripts = true;
            s.Beh.S = s;
            s.Beh.SrcRate = (int)_sampleRate;
            s.Muffle = s.Go.AddComponent<AudioLowPassFilter>();
            s.Muffle.cutoffFrequency = 22000f;
            s.Src.clip = CarrierClip();
            s.Src.loop = true;
            s.Src.playOnAwake = false;
            s.Src.volume = 1f;
            s.Src.spatialBlend = 0f;
            s.Src.rolloffMode = AudioRolloffMode.Custom;
            s.Src.SetCustomCurve(AudioSourceCurveType.CustomRolloff, AnimationCurve.Constant(0f, 1f, 1f));
            s.Src.minDistance = 1f;
            s.Src.maxDistance = 100000f;
            s.Src.dopplerLevel = 0f;
            s.Src.spread = 60f;
            s.Src.bypassReverbZones = true;
            s.Src.reverbZoneMix = 0f;
            s.Reverb = s.Go.AddComponent<AudioReverbFilter>();
            RoomReverb.Setup(s.Reverb);
            s.Src.Play();

            var click = new GameObject("YokWare_VoiceClick_" + id);
            click.transform.SetParent(s.Go.transform, false);
            s.Click = click.AddComponent<AudioSource>();
            s.Click.playOnAwake = false;
            s.Click.spatialBlend = 1f;
            s.Click.rolloffMode = AudioRolloffMode.Linear;
            s.Click.minDistance = NearRadioFull;
            s.Click.maxDistance = NearRadioRange;
            s.Click.dopplerLevel = 0f;
            s.ClickMuffle = click.AddComponent<AudioLowPassFilter>();
            s.ClickMuffle.cutoffFrequency = 22000f;
            s.ClickReverb = click.AddComponent<AudioReverbFilter>();
            RoomReverb.Setup(s.ClickReverb);
            return s;
        }

        private static void UpdateSpeakers()
        {
            if (Time.unscaledTime >= _nextStatsLog)
            {
                _nextStatsLog = Time.unscaledTime + 10f;
                if (_txPackets > 0 || HasRecentRx())
                {
                    ModLog.Trace(LogCat.Audio, () =>
                    {
                        string line = "[Voice] 10s tx=" + _txPackets;
                        if (_txPackets > 0)
                            line += " enc=" + (_encodeTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / _txPackets).ToString("0.00") + "ms";
                        line += WorldSoundPickup.TakeStats();
                        foreach (Speaker s in _speakers.Values)
                        {
                            int under = s.Beh != null ? s.Beh.AudioUnderruns : 0;
                            if (s.Beh != null)
                                s.Beh.AudioUnderruns = 0;
                            s.PacketsIn = 0;
                            line += " | p" + s.Id + " mode=" + s.Projection
                                + " buf=" + s.RingBuf.Buffered + " jit=" + (s.Jitter.TargetSec * 1000f).ToString("0") + "ms"
                                + " under=" + under + " filled=" + s.Recovered
                                + (s.Radio != null && s.Radio.RadioMode ? " radio" : "")
                                + (s.TargetOcclusion > 0f ? " wall=" + s.TargetOcclusion.ToString("0.0") : "");
                        }
                        return line;
                    });
                }
                _txPackets = 0;
                _encodeTicks = 0;
                foreach (Speaker s in _speakers.Values)
                    s.Recovered = 0;
            }

            if (_speakers.Count == 0)
                return;

            float dt = Time.unscaledDeltaTime;
            float vol = UserVoiceVolume;
            // Custom VoiceFullVolumeDistance / VoiceMaxDistance act as clean proportional scales (default 450 / 2000 = 1.0x).
            float fullScale = Mathf.Clamp((ModConfig.VoiceFullVolumeDistance?.Value ?? 450f) / 450f, 0.25f, 4f);
            float maxScale = Mathf.Clamp((ModConfig.VoiceMaxDistance?.Value ?? 2000f) / 2000f, 0.25f, 4f);
            Vector3 listen = LocalAudioService.GetListenPosition();
            RefreshNearestRadiosForFrame(ModRuntime.Network, listen);

            _reap.Clear();
            foreach (Speaker s in _speakers.Values)
            {
                if (s.Go == null || (Time.unscaledTime - s.LastData > IdleReapSec && s.RingBuf.Buffered == 0))
                {
                    _reap.Add(s.Id);
                    continue;
                }

                // Drain reorder buffer on every frame so packets waiting past the reorder grace window decode cleanly.
                DrainJitter(s);
                UpdateSpeaker(s, dt, vol, fullScale, maxScale, listen);
            }

            foreach (int id in _reap)
            {
                if (_speakers.TryGetValue(id, out Speaker dead))
                    DestroySpeaker(dead);
                _speakers.Remove(id);
            }
        }

        private static void UpdateSpeaker(Speaker s, float dt, float vol, float fullScale, float maxScale, Vector3 listen)
        {
            Speaker r = s.Radio;
            float user = vol * VoicePlayerVolumes.Get(s.Id);
            float radioUser = user * VolumeScale.Clamp(ModConfig.VoiceRadioVolume?.Value ?? 1f);
            s.Boost = Mathf.Max(user, 1f);
            if (r != null)
                r.Boost = Mathf.Max(radioUser, 1f);
            vol = Mathf.Min(user, 1f);
            float radioLevel = Mathf.Min(radioUser, 1f);

            // Feed adaptive jitter target depth into both playback behaviours.
            UpdateAdaptiveDepth(s, s.Jitter.TargetSec);
            if (r != null)
                UpdateAdaptiveDepth(r, s.Jitter.TargetSec);

            float since = Time.unscaledTime - s.LastData;
            FlushShortSpurt(s, since);
            if (r != null)
                FlushShortSpurt(r, since);

            // Fallback end-of-walkie timeout in case the final FlagEndOfSpurt packet was lost.
            if (s.WalkieActive && since > 0.32f)
            {
                s.WalkieActive = false;
                if (r != null)
                    r.WalkieActive = false;
                PlayTalkerClick(s, keyDown: false);
            }

            if (r != null && r.RadioWasActive && since > 0.32f)
            {
                r.RadioWasActive = false;
                WriteSquelchTail(r);
            }

            float act = since > 0.35f ? 0f : s.Activity;
            s.ActivityEnv = act > s.ActivityEnv ? act : Mathf.MoveTowards(s.ActivityEnv, act, dt / ActivityReleaseSec);

            // Smoothly interpolate explicit Whisper / Normal / Shout parameters (no step clicks on switch).
            VoiceProjectionProfile prof = VoiceCodec.ProfileFor(s.Projection);
            float targetFull = prof.FullDist * fullScale;
            float targetMax = prof.MaxDist * maxScale;
            if (!s.EffInitialized || dt <= 0f)
            {
                s.EffInitialized = true;
                s.EffFullDist = targetFull;
                s.EffMaxDist = targetMax;
                s.EffFalloffExp = prof.FalloffExp;
                s.EffDirectGain = prof.DirectGain;
                s.EffRadioGain = prof.RadioGain;
                s.EffAirCutoffFar = prof.AirCutoffFar;
            }
            else
            {
                float k = Mathf.Clamp01(dt * 8f);
                s.EffFullDist = Mathf.Lerp(s.EffFullDist, targetFull, k);
                s.EffMaxDist = Mathf.Lerp(s.EffMaxDist, targetMax, k);
                s.EffFalloffExp = Mathf.Lerp(s.EffFalloffExp, prof.FalloffExp, k);
                s.EffDirectGain = Mathf.Lerp(s.EffDirectGain, prof.DirectGain, k);
                s.EffRadioGain = Mathf.Lerp(s.EffRadioGain, prof.RadioGain, k);
                s.EffAirCutoffFar = Mathf.Lerp(s.EffAirCutoffFar, prof.AirCutoffFar, k);
            }
            if (r != null)
            {
                r.EffDirectGain = s.EffDirectGain;
                r.EffRadioGain = s.EffRadioGain;
            }

            // Direct proximity voice from where the talker stands.
            var net = ModRuntime.Network;
            float proxVol = 0f;
            float cutoff = 22000f;
            float dist = float.MaxValue;
            Vector3 talkerPos = Vector3.zero;
            var proxy = net?.GetProxy(s.Id);
            bool talkerHere = Player.Instance != null && proxy != null && proxy.transform != null;
            if (talkerHere)
            {
                talkerPos = proxy.transform.position;
                dist = DistXz(listen, talkerPos);

                float falloff = VoiceCodec.DistanceFalloff(dist, s.EffFullDist, s.EffMaxDist, s.EffFalloffExp);
                proxVol = falloff * vol;
                cutoff = Mathf.Lerp(s.EffAirCutoffFar, 22000f, falloff);

                if (falloff > 0f)
                {
                    if (Time.unscaledTime >= s.NextOcclusionCheck)
                    {
                        s.NextOcclusionCheck = Time.unscaledTime + 0.12f;
                        s.TargetOcclusion = MeasureWallOcclusion(listen, talkerPos);
                    }
                    s.Occlusion = Mathf.MoveTowards(s.Occlusion, s.TargetOcclusion, dt * 5.5f);
                    ApplyWallMuffle(s.Occlusion, ref proxVol, ref cutoff);
                }
            }
            bool talkerInside = talkerHere && IsInsideCached(s, net, s.Id);

            // Radio playback (own walkie or nearby player's walkie playing out loud).
            float radioVol = 0f;
            float radioCutoff = 22000f;
            HearMode mode = HearMode.Direct;
            bool tail = false;
            int nearRadioId = 0;
            Vector3 nearRadioPos = Vector3.zero;
            if (r != null)
            {
                bool holder = s.WalkieActive && HoldsChannel(s.Id);
                bool doubling = s.WalkieActive && !holder && _radioHolder != 0 && HoldsChannel(_radioHolder);
                bool onAir = holder || doubling;
                float airShare = doubling ? DoublingUnderShare : 1f;
                bool talkerUnder = PeerUnderground(net, s.Id);

                byte local = LocalWalkieState;
                float ownRadioVol = 0f;
                float ownQuality = 0f;
                int localId = net != null ? net.LocalPlayerId : 0;
                if (onAir && WalkieStates.Live(local) && !_walkieTx && talkerHere && RadioLinked(s.Id, localId))
                {
                    ownQuality = RadioQuality(talkerPos, listen, talkerInside, Player.Instance != null && Player.Instance.isInside,
                        talkerUnder, LocalUnderground);
                    ownRadioVol = radioLevel * 0.9f * airShare * (WalkieStates.InHand(local) ? 1f : PocketVolume);
                }
                float nearRadioVol = 0f;
                float nearQuality = 0f;
                float nearRadioCutoff = 22000f;
                nearRadioId = onAir && net != null && talkerHere ? NearestRadio(net, s.Id, listen, out nearRadioPos) : 0;
                if (nearRadioId != 0)
                {
                    byte carrier = net.RemotePlayers.TryGetValue(nearRadioId, out RemotePlayerState cst) && cst != null ? cst.WalkieState : (byte)0;
                    nearQuality = RadioQuality(talkerPos, nearRadioPos, talkerInside, IsInside(net, nearRadioId),
                        talkerUnder, WalkieStates.IsUnderground(carrier));
                    if (RadioLinked(s.Id, nearRadioId))
                    {
                        bool hand = WalkieStates.InHand(carrier);
                        float d = DistXz(listen, nearRadioPos);
                        float range = hand ? NearRadioRange : NearRadioRange * 0.7f;
                        nearRadioVol = Mathf.InverseLerp(range, NearRadioFull, d) * radioLevel * NearRadioVolume * airShare * (hand ? 1f : PocketVolume);
                        if (nearRadioId != r.NearRadioId || Time.unscaledTime >= r.NextRadioOcclusionCheck)
                        {
                            r.NextRadioOcclusionCheck = Time.unscaledTime + 0.12f;
                            r.TargetRadioOcclusion = MeasureWallOcclusion(listen, nearRadioPos);
                        }
                        r.RadioOcclusion = Mathf.MoveTowards(r.RadioOcclusion, r.TargetRadioOcclusion, dt * 5.5f);
                        nearRadioCutoff = hand ? 22000f : PocketCutoff;
                        ApplyWallMuffle(r.RadioOcclusion, ref nearRadioVol, ref nearRadioCutoff);
                    }
                }
                r.NearRadioId = nearRadioId;

                tail = r.Mode != HearMode.Direct && Time.unscaledTime < r.RadioHoldUntil;

                mode = r.Mode;
                if (!tail)
                {
                    float current = (mode == HearMode.OwnRadio ? ownRadioVol : mode == HearMode.NearRadio ? nearRadioVol : 0f) * 1.15f;
                    if (ownRadioVol > current) { mode = HearMode.OwnRadio; current = ownRadioVol * 1.15f; }
                    if (nearRadioVol > current) mode = HearMode.NearRadio;
                    if (mode == HearMode.OwnRadio && ownRadioVol <= 0f) mode = HearMode.Direct;
                    if (mode == HearMode.NearRadio && nearRadioVol <= 0f) mode = HearMode.Direct;
                    r.Mode = mode;
                    r.RadioMode = mode != HearMode.Direct;

                    r.RadioQuality = mode == HearMode.NearRadio ? nearQuality : mode == HearMode.OwnRadio ? ownQuality : 0f;
                    r.FarStatic = FarStaticGain(r.RadioQuality);
                }
                r.Doubling = Mathf.MoveTowards(r.Doubling, holder && AnyoneDoubling(s.Id) ? 1f : 0f, dt * 6f);

                radioVol = tail ? r.HeldVol
                    : mode == HearMode.OwnRadio ? ownRadioVol : mode == HearMode.NearRadio ? nearRadioVol : 0f;
                radioCutoff = tail ? r.HeldCutoff
                    : mode == HearMode.OwnRadio ? (WalkieStates.InHand(local) ? 22000f : PocketCutoff)
                    : mode == HearMode.NearRadio ? nearRadioCutoff : 22000f;
                if (!tail && mode != HearMode.Direct)
                {
                    r.HeldVol = radioVol;
                    r.HeldCutoff = radioCutoff;
                }
            }

            // Cap combined direct + radio level so close talkers never double-peak.
            float both = proxVol + radioVol;
            float cap = Mathf.Max(vol, radioLevel);
            float share = both > cap && both > 0f ? cap / both : 1f;

            if (r != null)
            {
                if (!tail && mode == HearMode.NearRadio)
                    r.Go.transform.position = nearRadioPos;
                else if (!tail && mode == HearMode.OwnRadio)
                    r.Go.transform.position = listen;
                if (r.Reverb != null && !tail && mode != HearMode.Direct && Time.unscaledTime >= r.NextInsideCheck)
                {
                    r.NextInsideCheck = Time.unscaledTime + 0.5f;
                    r.ReverbInside = mode == HearMode.OwnRadio
                        ? Player.Instance != null && Player.Instance.isInside
                        : IsInside(net, nearRadioId);
                }
                RoomReverb.Drive(r.Reverb, r.ReverbInside, dt);
                IdlePause(r);
                if (r.Beh != null)
                    r.Beh.Volume = Mathf.Clamp(radioVol * share * VoiceOutLevel, 0f, 2f);
                if (r.Muffle != null)
                {
                    r.SmoothCutoff = Mathf.Lerp(r.SmoothCutoff, radioCutoff, Mathf.Clamp01(dt * 8f));
                    r.Muffle.cutoffFrequency = r.SmoothCutoff;
                }
                if (r.Src != null && !tail)
                {
                    float blend = mode == HearMode.NearRadio
                        ? Mathf.Lerp(0.35f, 1f, Mathf.Clamp01(DistXz(listen, nearRadioPos) / FullPanDistance)) : 0f;
                    r.Blend = Mathf.MoveTowards(r.Blend, blend, dt * 3f);
                    r.Src.spatialBlend = r.Blend;
                }
            }

            if (talkerHere)
                s.Go.transform.position = talkerPos;
            if (s.Click != null)
            {
                if (talkerHere)
                    s.Click.transform.position = talkerPos;
                float clickVol = 1f;
                float clickCut = 22000f;
                ApplyWallMuffle(s.Occlusion, ref clickVol, ref clickCut);
                s.Click.volume = clickVol;
                if (s.ClickMuffle != null)
                    s.ClickMuffle.cutoffFrequency = clickCut;
                RoomReverb.Drive(s.ClickReverb, talkerInside, dt);
            }

            // Indoor room reverb, OR subtle distant outdoor echo tail for far shouts across the woods.
            bool distantShout = !talkerInside && prof.DistantEchoStart > 0f && dist > prof.DistantEchoStart && dist < s.EffMaxDist;
            RoomReverb.Drive(s.Reverb, talkerInside || distantShout, dt);
            IdlePause(s);

            if (s.Beh != null)
                s.Beh.Volume = Mathf.Clamp(proxVol * share * VoiceOutLevel, 0f, 2f);
            if (s.Muffle != null)
            {
                s.SmoothCutoff = Mathf.Lerp(s.SmoothCutoff, cutoff, Mathf.Clamp01(dt * 8f));
                s.Muffle.cutoffFrequency = s.SmoothCutoff;
            }
            if (s.Src != null)
            {
                float blend = dist == float.MaxValue
                    ? 0f : Mathf.Lerp(0.35f, 1f, Mathf.Clamp01(dist / FullPanDistance));
                s.Blend = Mathf.MoveTowards(s.Blend, blend, dt * 3f);
                s.Src.spatialBlend = s.Blend;
            }
        }

        private static void UpdateAdaptiveDepth(Speaker s, float targetSec)
        {
            if (s == null || s.Beh == null || s.FixedPrime)
                return;
            int samples = Mathf.Clamp(Mathf.RoundToInt(targetSec * VoiceCodec.SampleRate),
                (int)(VoiceCodec.SampleRate * VoiceJitterBuffer.MinTargetSec),
                (int)(VoiceCodec.SampleRate * VoiceJitterBuffer.MaxTargetSec));
            s.Beh.PrimeSamples = samples;
            s.Beh.TargetSamples = samples;
        }

        private static void FlushShortSpurt(Speaker s, float since)
        {
            if (s.Beh != null && s.Beh.Priming && s.RingBuf.Buffered > 0 && since > PrimeFlushSec)
                s.Beh.PrimeRelease = true;
        }

        private static Speaker EnsureRadioSpeaker(Speaker s)
        {
            if (s.Radio == null || s.Radio.Go == null)
            {
                s.Radio = CreateSpeaker(s.Id);
                s.Radio.Go.name = "YokWare_VoiceRadio_" + s.Id;
            }
            return s.Radio;
        }

        private static void DestroySpeaker(Speaker s)
        {
            if (s == null)
                return;
            if (s.Go != null)
                UnityEngine.Object.Destroy(s.Go);
            if (s.Radio != null && s.Radio.Go != null)
                UnityEngine.Object.Destroy(s.Radio.Go);
            s.Radio = null;
        }

        private static void PlaceNow(Speaker s)
        {
            if (s == null || s.Go == null)
                return;
            float fullScale = Mathf.Clamp((ModConfig.VoiceFullVolumeDistance?.Value ?? 450f) / 450f, 0.25f, 4f);
            float maxScale = Mathf.Clamp((ModConfig.VoiceMaxDistance?.Value ?? 2000f) / 2000f, 0.25f, 4f);
            UpdateSpeaker(s, 0f, UserVoiceVolume, fullScale, maxScale, LocalAudioService.GetListenPosition());
        }

        private const float DoublingUnderShare = 0.4f;

        private static bool AnyoneDoubling(int holderId)
        {
            foreach (Speaker o in _speakers.Values)
            {
                if (o.Id != holderId && o.WalkieActive && Time.unscaledTime - o.LastData < ChannelHoldSec)
                    return true;
            }
            return _walkieTx;
        }

        private static bool IsInsideCached(Speaker s, LanNetworkManager net, int id)
        {
            if (Time.unscaledTime >= s.NextTalkerInsideCheck)
            {
                s.NextTalkerInsideCheck = Time.unscaledTime + 0.5f;
                s.TalkerInside = IsInside(net, id);
            }
            return s.TalkerInside;
        }

        private static float DistXz(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private static int _nearRadioCacheFrame = -1; // process-scoped: per-frame top-2 walkie carrier cache
        private static Vector3 _nearRadioCacheFrom; // process-scoped: with _nearRadioCacheFrame
        private static int _nearRadio1Id; // process-scoped: closest live walkie carrier this frame
        private static Vector3 _nearRadio1Pos; // process-scoped: with _nearRadio1Id
        private static int _nearRadio2Id; // process-scoped: second closest live walkie carrier this frame
        private static Vector3 _nearRadio2Pos; // process-scoped: with _nearRadio2Id

        /// <summary>
        /// Precompute the top-2 nearest live walkie carriers once per frame so per-speaker
        /// <see cref="NearestRadio"/> lookups run in O(1) instead of O(N) per speaker (O(N^2) total).
        /// </summary>
        private static void RefreshNearestRadiosForFrame(LanNetworkManager net, Vector3 from)
        {
            _nearRadioCacheFrame = Time.frameCount;
            _nearRadioCacheFrom = from;
            _nearRadio1Id = 0;
            _nearRadio2Id = 0;
            _nearRadio1Pos = Vector3.zero;
            _nearRadio2Pos = Vector3.zero;
            if (net == null)
                return;

            float best1 = 1f;
            float best2 = 1f;
            foreach (Players.RemotePlayerProxy p in net.EnumerateRemoteProxies())
            {
                if (p == null || !p.isActiveAndEnabled || p.PlayerId <= 0)
                    continue;
                if (!net.RemotePlayers.TryGetValue(p.PlayerId, out RemotePlayerState st) || st == null || !WalkieStates.Live(st.WalkieState))
                    continue;
                Vector3 pp = p.transform.position;
                float range = WalkieStates.InHand(st.WalkieState) ? NearRadioRange : NearRadioRange * 0.7f;
                float d = DistXz(from, pp);
                if (d >= range)
                    continue;
                float norm = d / range;
                if (norm < best1)
                {
                    best2 = best1;
                    _nearRadio2Id = _nearRadio1Id;
                    _nearRadio2Pos = _nearRadio1Pos;
                    best1 = norm;
                    _nearRadio1Id = p.PlayerId;
                    _nearRadio1Pos = pp;
                }
                else if (norm < best2)
                {
                    best2 = norm;
                    _nearRadio2Id = p.PlayerId;
                    _nearRadio2Pos = pp;
                }
            }
        }

        internal static int NearestRadio(LanNetworkManager net, int talkerId, Vector3 from, out Vector3 pos)
        {
            if (_nearRadioCacheFrame != Time.frameCount || _nearRadioCacheFrom != from)
                RefreshNearestRadiosForFrame(net, from);
            if (_nearRadio1Id != 0 && _nearRadio1Id != talkerId)
            {
                pos = _nearRadio1Pos;
                return _nearRadio1Id;
            }
            if (_nearRadio2Id != 0 && _nearRadio2Id != talkerId)
            {
                pos = _nearRadio2Pos;
                return _nearRadio2Id;
            }
            pos = Vector3.zero;
            return 0;
        }

        private static bool HasRecentRx()
        {
            foreach (Speaker s in _speakers.Values)
            {
                if (s.PacketsIn > 0)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Multi-wall doorway-friendly occlusion: casts 3 rays (center and +/-18 units sideways on XZ)
        /// using non-alloc RaycastNonAlloc and takes the minimum wall count (0 = clear, 0.5 = 1 wall,
        /// 1.0 = 2+ walls) so sound wraps naturally around open doorways without flickering.
        /// </summary>
        private static float MeasureWallOcclusion(Vector3 from, Vector3 to)
        {
            try
            {
                Vector3 delta = to - from;
                float mag = delta.magnitude;
                if (mag < 20f)
                    return 0f;
                Vector3 dir = delta / mag;
                int minWalls = CountWalls(from, dir, mag);
                if (minWalls == 0)
                    return 0f;

                // Perpendicular XZ offset for doorway diffraction.
                Vector3 side = new Vector3(-dir.z, 0f, dir.x);
                float sideMag = side.magnitude;
                if (sideMag > 0.001f)
                {
                    side *= 18f / sideMag;
                    int left = CountWalls(from + side, dir, mag);
                    if (left < minWalls) minWalls = left;
                    if (minWalls == 0) return 0f;
                    int right = CountWalls(from - side, dir, mag);
                    if (right < minWalls) minWalls = right;
                }

                if (minWalls <= 0) return 0f;
                return minWalls == 1 ? 0.5f : 1f;
            }
            catch (Exception ex)
            {
                ModLog.Swallowed(ex);
                return 0f;
            }
        }

        private static int CountWalls(Vector3 origin, Vector3 dir, float dist)
        {
            int hits = Physics.RaycastNonAlloc(origin, dir, _occHits, dist, OcclusionMask, QueryTriggerInteraction.Ignore);
            if (hits <= 0)
                return 0;
            // Count distinct wall intersections spaced at least 12 units apart (avoids double-counting
            // paired front/back colliders on a single thin wall).
            int distinct = 0;
            float lastDist = -100f;
            // Small insertion sort on the few hit distances.
            for (int i = 1; i < hits; i++)
            {
                RaycastHit cur = _occHits[i];
                int j = i - 1;
                while (j >= 0 && _occHits[j].distance > cur.distance)
                {
                    _occHits[j + 1] = _occHits[j];
                    j--;
                }
                _occHits[j + 1] = cur;
            }
            for (int i = 0; i < hits; i++)
            {
                if (_occHits[i].distance - lastDist >= 12f)
                {
                    distinct++;
                    lastDist = _occHits[i].distance;
                    if (distinct >= 2)
                        return 2;
                }
            }
            return distinct;
        }

        private static void ApplyWallMuffle(float occ, ref float volume, ref float cutoff)
        {
            if (occ <= 0.001f)
                return;
            float volScale;
            float wallCut;
            if (occ <= 0.5f)
            {
                float t = occ * 2f;
                volScale = Mathf.Lerp(1f, OneWallVolume, t);
                wallCut = Mathf.Lerp(22000f, OneWallCutoff, t);
            }
            else
            {
                float t = (occ - 0.5f) * 2f;
                volScale = Mathf.Lerp(OneWallVolume, DeepWallVolume, t);
                wallCut = Mathf.Lerp(OneWallCutoff, DeepWallCutoff, t);
            }
            volume *= volScale;
            if (wallCut < cutoff)
                cutoff = wallCut;
        }
    }
}
