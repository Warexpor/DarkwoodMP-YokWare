using System;
using System.Collections.Generic;
using DWMPHorde.Config;
using DWMPHorde.Networking;
using UnityEngine;
using DWMPHorde.Logging;

namespace DWMPHorde.Audio
{
    /// <summary>
    /// Other players' radios as things in the world around this player: this player's own
    /// transmission coming out of a radio near them, and the knob of a radio someone near them
    /// switches on or off.
    /// </summary>
    public static partial class VoiceChatService
    {
        private const int SelfEchoId = int.MinValue;
        private const float SelfPrimeSec = 0.045f;

        private static Speaker _selfEcho; // reset-in: ResetSelfEcho
        private static float[] _selfBuf; // process-scoped: scratch
        private static int _selfNearId; // reset-in: ResetSelfEcho

        private static void ResetSelfEcho()
        {
            if (_selfEcho != null && _selfEcho.Go != null)
                UnityEngine.Object.Destroy(_selfEcho.Go);
            _selfEcho = null;
            _selfNearId = 0;
        }

        private static void FeedSelfEcho(float[] frame, float activity, VoiceProjection proj, bool endOfSpurt)
        {
            Speaker s = _selfEcho;
            if (s == null || s.Go == null || _selfNearId == 0 || !s.RadioMode)
                return;
            if (_selfBuf == null || _selfBuf.Length < frame.Length)
                _selfBuf = new float[frame.Length];
            Array.Copy(frame, _selfBuf, frame.Length);
            s.Projection = proj;
            s.EffRadioGain = VoiceCodec.ProfileFor(proj).RadioGain;
            s.Activity = activity;
            s.LastData = Time.unscaledTime;
            WriteVoice(s, _selfBuf, frame.Length, endOfSpurt);
            if (endOfSpurt && s.RadioWasActive)
            {
                s.RadioWasActive = false;
                WriteSquelchTail(s);
            }
        }

        private static void UpdateSelfEcho(LanNetworkManager net, float dt)
        {
            Speaker s = _selfEcho;
            Player p = Player.Instance;
            bool wanted = _walkieTx && net != null && p != null;
            if (s == null || s.Go == null)
            {
                if (!wanted)
                    return;
                s = _selfEcho = CreateSpeaker(SelfEchoId);
                s.FixedPrime = true;
                s.MinPrimeSec = SelfPrimeSec;
                if (s.Beh != null)
                {
                    s.Beh.PrimeSamples = (int)(VoiceCodec.SampleRate * SelfPrimeSec);
                    s.Beh.TargetSamples = (int)(VoiceCodec.SampleRate * SelfPrimeSec);
                }
            }

            float since = Time.unscaledTime - s.LastData;
            FlushShortSpurt(s, since);
            if (s.RadioWasActive && since > 0.32f)
            {
                s.RadioWasActive = false;
                WriteSquelchTail(s);
            }
            if (!wanted && since > IdleReapSec && s.RingBuf.Buffered == 0)
            {
                ResetSelfEcho();
                return;
            }

            float radioUser = UserRadioVolume;
            s.Boost = Mathf.Max(radioUser, 1f);
            float vol = Mathf.Min(radioUser, 1f);
            Vector3 listen = LocalAudioService.GetListenPosition();
            float outVol = 0f;
            float outCutoff = 22000f;
            Vector3 radioPos = Vector3.zero;
            int nearId = net != null && p != null && (wanted || since < 1f)
                ? NearestRadio(net, net.LocalPlayerId, listen, out radioPos) : 0;
            if (nearId != 0)
            {
                byte carrier = net.RemotePlayers.TryGetValue(nearId, out RemotePlayerState cst) && cst != null ? cst.WalkieState : (byte)0;
                float quality = RadioQuality(p.transform.position, radioPos, p.isInside, IsInside(net, nearId),
                    LocalUnderground, WalkieStates.IsUnderground(carrier));
                if (RadioLinked(net.LocalPlayerId, nearId))
                {
                    bool hand = WalkieStates.InHand(carrier);
                    float d = DistXz(listen, radioPos);
                    float range = hand ? NearRadioRange : NearRadioRange * 0.7f;
                    outVol = Mathf.InverseLerp(range, NearRadioFull, d) * vol * NearRadioVolume * (hand ? 1f : PocketVolume);
                    if (nearId != s.NearRadioId || Time.unscaledTime >= s.NextRadioOcclusionCheck)
                    {
                        s.NextRadioOcclusionCheck = Time.unscaledTime + 0.12f;
                        s.TargetRadioOcclusion = MeasureWallOcclusion(listen, radioPos);
                    }
                    s.RadioOcclusion = Mathf.MoveTowards(s.RadioOcclusion, s.TargetRadioOcclusion, dt * 5.5f);
                    outCutoff = hand ? 22000f : PocketCutoff;
                    ApplyWallMuffle(s.RadioOcclusion, ref outVol, ref outCutoff);
                    s.RadioQuality = quality;
                    s.FarStatic = FarStaticGain(quality);
                    s.Go.transform.position = radioPos;

                    if (s.Reverb != null && Time.unscaledTime >= s.NextInsideCheck)
                    {
                        s.NextInsideCheck = Time.unscaledTime + 0.5f;
                        s.ReverbInside = IsInside(net, nearId);
                    }
                    RoomReverb.Drive(s.Reverb, s.ReverbInside, dt);
                }
                else
                {
                    nearId = 0;
                }
            }
            s.NearRadioId = nearId;
            _selfNearId = nearId;
            s.Mode = HearMode.NearRadio;
            bool radioOn = nearId != 0 || s.RadioWasActive;
            s.RadioMode = radioOn;
            s.WalkieActive = radioOn;
            s.ActivityEnv = since > 0.35f ? 0f : s.Activity;

            if (s.Beh != null)
                s.Beh.Volume = Mathf.Clamp(outVol * VoiceOutLevel, 0f, 2f);
            if (s.Muffle != null)
            {
                s.SmoothCutoff = Mathf.Lerp(s.SmoothCutoff, outCutoff, Mathf.Clamp01(dt * 8f));
                s.Muffle.cutoffFrequency = s.SmoothCutoff;
            }
            if (s.Src != null && nearId != 0)
            {
                float blend = Mathf.Lerp(0.35f, 1f, Mathf.Clamp01(DistXz(listen, radioPos) / FullPanDistance));
                s.Blend = Mathf.MoveTowards(s.Blend, blend, dt * 3f);
                s.Src.spatialBlend = s.Blend;
            }
            IdlePause(s);
        }

        private const float KnobRangeShare = 0.6f;

        private static readonly Dictionary<int, byte> _knobStates = new Dictionary<int, byte>(); // reset-in: Reset
        private static AudioSource _knobSrc; // process-scoped: 3D source for other players' knobs
        private static AudioLowPassFilter _knobMuffle; // process-scoped: with _knobSrc
        private static AudioReverbFilter _knobReverb; // process-scoped: with _knobSrc

        private static void TickRemoteKnobs(LanNetworkManager net)
        {
            if (net == null || Player.Instance == null)
                return;
            foreach (Players.RemotePlayerProxy proxy in net.EnumerateRemoteProxies())
            {
                if (proxy == null || proxy.PlayerId <= 0)
                    continue;
                if (!net.RemotePlayers.TryGetValue(proxy.PlayerId, out RemotePlayerState st) || st == null)
                    continue;
                byte now = WalkieStates.Power(st.WalkieState);
                bool known = _knobStates.TryGetValue(proxy.PlayerId, out byte was);
                _knobStates[proxy.PlayerId] = now;
                if (!known || was == now || !proxy.isActiveAndEnabled)
                    continue;
                bool turned = (was == WalkieStates.Off && now == WalkieStates.Hand)
                    || (was == WalkieStates.Hand && now == WalkieStates.Off);
                if (turned)
                    PlayRemoteKnob(net, proxy);
            }
        }

        private static void PlayRemoteKnob(LanNetworkManager net, Players.RemotePlayerProxy proxy)
        {
            try
            {
                Vector3 at = proxy.transform.position;
                Vector3 listen = LocalAudioService.GetListenPosition();
                if (DistXz(listen, at) >= NearRadioRange * KnobRangeShare)
                    return;
                AudioClip clip = KnobTake();
                if (clip == null)
                    return;
                if (_knobSrc == null)
                {
                    if (_root == null)
                    {
                        _root = new GameObject("YokWare_Voice");
                        UnityEngine.Object.DontDestroyOnLoad(_root);
                    }
                    var go = new GameObject("YokWare_RadioKnob");
                    go.transform.SetParent(_root.transform, false);
                    _knobSrc = go.AddComponent<AudioSource>();
                    _knobSrc.playOnAwake = false;
                    _knobSrc.spatialBlend = 1f;
                    _knobSrc.rolloffMode = AudioRolloffMode.Linear;
                    _knobSrc.minDistance = NearRadioFull * KnobRangeShare;
                    _knobSrc.maxDistance = NearRadioRange * KnobRangeShare;
                    _knobSrc.dopplerLevel = 0f;
                    _knobMuffle = go.AddComponent<AudioLowPassFilter>();
                    _knobReverb = go.AddComponent<AudioReverbFilter>();
                    RoomReverb.Setup(_knobReverb);
                }
                float occ = MeasureWallOcclusion(listen, at);
                float volScale = 1f;
                float cut = 22000f;
                ApplyWallMuffle(occ, ref volScale, ref cut);
                _knobSrc.transform.position = at;
                _knobMuffle.cutoffFrequency = cut;
                RoomReverb.Set(_knobReverb, IsInside(net, proxy.PlayerId));
                float vol = OneShotLevel(UserRadioVolume * 0.3f * KnobLevel * volScale);
                _knobSrc.PlayOneShot(clip, vol);
            }
            catch (Exception ex) { ModLog.Swallowed(ex); }
        }
    }
}
