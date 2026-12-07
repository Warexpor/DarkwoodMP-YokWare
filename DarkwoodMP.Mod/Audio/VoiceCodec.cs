using System;
using Concentus.Enums;
using Concentus.Structs;

namespace DWMPHorde.Audio
{
    /// <summary>
    /// Explicit voice projection mode chosen by the talker (Whisper, Normal, Shout). Replaces
    /// microphone-RMS range scaling so audible distance and creature alerts are predictable and
    /// independent of microphone hardware gain.
    /// </summary>
    public enum VoiceProjection : byte
    {
        Normal = 0,
        Whisper = 1,
        Shout = 2
    }

    /// <summary>Acoustic and creature-hearing parameters for one <see cref="VoiceProjection"/> mode.</summary>
    internal readonly struct VoiceProjectionProfile
    {
        public readonly float FullDist;
        public readonly float MaxDist;
        public readonly float FalloffExp;
        public readonly float DirectGain;
        public readonly float RadioGain;
        public readonly float AirCutoffFar;
        public readonly float EnemyAlertRange;
        public readonly float DistantEchoStart;

        public VoiceProjectionProfile(
            float fullDist,
            float maxDist,
            float falloffExp,
            float directGain,
            float radioGain,
            float airCutoffFar,
            float enemyAlertRange,
            float distantEchoStart)
        {
            FullDist = fullDist;
            MaxDist = maxDist;
            FalloffExp = falloffExp;
            DirectGain = directGain;
            RadioGain = radioGain;
            AirCutoffFar = airCutoffFar;
            EnemyAlertRange = enemyAlertRange;
            DistantEchoStart = distantEchoStart;
        }
    }

    /// <summary>
    /// The voice codec: 24 kHz mono super-wideband Opus in 20 ms packets, through the managed
    /// Concentus port compiled into the mod (ThirdParty/Concentus). Every voice packet carries
    /// in-band FEC for the preceding frame so a dropped packet recovers cleanly.
    /// </summary>
    internal static class VoiceCodec
    {
        public const int SampleRate = 24000;
        /// <summary>Samples in one packet (20 ms at 24 kHz).</summary>
        public const int PacketSamples = 480;
        /// <summary>Duration of one packet in seconds.</summary>
        public const float PacketSec = PacketSamples / (float)SampleRate;
        /// <summary>Maximum bytes one encoded Opus block can take.</summary>
        public const int MaxBlockBytes = 480;
        /// <summary>A talker's voice, in bits per second (VBR).</summary>
        public const int VoiceBitrate = 36000;
        /// <summary>The sounds a keyed radio picks up around its talker (narrow radio band).</summary>
        public const int WorldBitrate = 20000;

        /// <summary>
        /// Minimum normalized speech activity (0..1) before a talker counts as actually speaking
        /// for creature hearing (prevents silent push-to-talk holds from alerting enemies).
        /// </summary>
        public const float SpeechActivityThreshold = 0.08f;

        /// <summary>Baseline normal-speech reference max range (used to scale custom VoiceMaxDistance).</summary>
        public const float ReferenceNormalMaxDist = 1550f;

        private static readonly VoiceProjectionProfile WhisperProfile = new VoiceProjectionProfile(
            fullDist: 110f,
            maxDist: 420f,
            falloffExp: 1.15f,
            directGain: 0.67f,     // -3.5 dB intimate whisper
            radioGain: 0.75f,      // -2.5 dB softer on radio
            airCutoffFar: 5000f,
            enemyAlertRange: 0f,   // completely stealth-safe
            distantEchoStart: 0f);

        private static readonly VoiceProjectionProfile NormalProfile = new VoiceProjectionProfile(
            fullDist: 380f,
            maxDist: 1550f,
            falloffExp: 0.80f,
            directGain: 1.00f,     // 0.0 dB reference
            radioGain: 1.00f,
            airCutoffFar: 3800f,
            enemyAlertRange: 170f, // close to vanilla walking footstep (150)
            distantEchoStart: 0f);

        private static readonly VoiceProjectionProfile ShoutProfile = new VoiceProjectionProfile(
            fullDist: 700f,
            maxDist: 3500f,
            falloffExp: 0.55f,     // long carrying tail across clearings and woods
            directGain: 1.19f,     // +1.5 dB close cap (ear-safe through limiter)
            radioGain: 1.19f,
            airCutoffFar: 2400f,
            enemyAlertRange: 520f, // farther than running (350), near melee clang (600)
            distantEchoStart: 1000f);

        public static VoiceProjectionProfile ProfileFor(VoiceProjection mode)
        {
            switch (mode)
            {
                case VoiceProjection.Whisper: return WhisperProfile;
                case VoiceProjection.Shout: return ShoutProfile;
                default: return NormalProfile;
            }
        }

        /// <summary>Cycles Whisper -> Normal -> Shout -> Whisper.</summary>
        public static VoiceProjection Cycle(VoiceProjection current)
        {
            switch (current)
            {
                case VoiceProjection.Whisper: return VoiceProjection.Normal;
                case VoiceProjection.Normal: return VoiceProjection.Shout;
                default: return VoiceProjection.Whisper;
            }
        }

        public static VoiceProjection ParseProjection(string text)
        {
            if (string.IsNullOrEmpty(text))
                return VoiceProjection.Normal;
            if (string.Equals(text, "whisper", StringComparison.OrdinalIgnoreCase))
                return VoiceProjection.Whisper;
            if (string.Equals(text, "shout", StringComparison.OrdinalIgnoreCase))
                return VoiceProjection.Shout;
            return VoiceProjection.Normal;
        }

        public static string ProjectionLabel(VoiceProjection mode)
        {
            switch (mode)
            {
                case VoiceProjection.Whisper: return "Whisper";
                case VoiceProjection.Shout: return "Shout";
                default: return "Normal";
            }
        }

        /// <summary>
        /// Computes proximity attenuation (0..1) for a talker at <paramref name="dist"/> under
        /// explicit projection parameters.
        /// </summary>
        public static float DistanceFalloff(float dist, float fullDist, float maxDist, float falloffExp)
        {
            if (maxDist <= 1f || dist >= maxDist)
                return 0f;
            float full = Math.Min(fullDist, maxDist * 0.65f);
            if (dist <= full)
                return 1f;
            float t = (maxDist - dist) / (maxDist - full);
            if (t <= 0f)
                return 0f;
            if (t >= 1f)
                return 1f;
            return (float)Math.Pow(t, falloffExp);
        }

        /// <summary>
        /// Creature alert radius for a talker in <paramref name="mode"/>, gated on actual speech
        /// activity so silent push-to-talk holds do not trigger monsters.
        /// </summary>
        public static float EnemyAlertRangeFor(VoiceProjection mode, float activity)
        {
            if (activity < SpeechActivityThreshold)
                return 0f;
            return ProfileFor(mode).EnemyAlertRange;
        }

        /// <summary>
        /// Normalized RMS level (0..1) from dBFS (-50..-10 -> 0..1), used for the Voice screen
        /// meter and speech-presence detection.
        /// </summary>
        public static float LevelOf(float[] samples, int count)
        {
            float db = DbOf(samples, count);
            float t = (db + 50f) / 40f;
            return t < 0f ? 0f : t > 1f ? 1f : t;
        }

        /// <summary>
        /// Combines acoustic RMS level with optional RNNoise VAD probability (negative if
        /// suppression is off) into a 0..1 speech-activity indicator.
        /// </summary>
        public static float ActivityOf(float[] samples, int count, float vad)
        {
            float rms = LevelOf(samples, count);
            if (vad < 0f)
                return rms;
            // Quiet speech with strong neural speech confidence still counts as active speech;
            // non-speech noise (low VAD) is heavily damped unless very loud.
            float weighted = rms * (0.25f + 0.75f * vad);
            if (vad >= 0.55f && rms >= 0.03f)
                weighted = Math.Max(weighted, Math.Min(1f, rms * 1.4f + 0.08f));
            return weighted < 0f ? 0f : weighted > 1f ? 1f : weighted;
        }

        public static float DbOf(float[] samples, int count)
        {
            if (count <= 0)
                return -120f;
            double sum = 0;
            for (int i = 0; i < count; i++)
                sum += samples[i] * (double)samples[i];
            return 20f * (float)Math.Log10(Math.Sqrt(sum / count) + 1e-9);
        }
    }

    /// <summary>One outgoing stream. Fed every packet that is sent, in the order sent.</summary>
    internal sealed class VoiceEncoder
    {
        private readonly OpusEncoder _enc;
        private readonly short[] _pcm = new short[VoiceCodec.PacketSamples];

        /// <param name="speech">A voice (tuned for speech, carries in-band FEC); otherwise world pickup audio.</param>
        public VoiceEncoder(bool speech)
        {
            _enc = new OpusEncoder(VoiceCodec.SampleRate, 1,
                speech ? OpusApplication.OPUS_APPLICATION_VOIP : OpusApplication.OPUS_APPLICATION_AUDIO);
            _enc.Bitrate = speech ? VoiceCodec.VoiceBitrate : VoiceCodec.WorldBitrate;
            _enc.UseVBR = true;
            _enc.Complexity = 6;
            _enc.UseDTX = false;
            if (speech)
            {
                _enc.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;
                _enc.UseInbandFEC = true;
                _enc.PacketLossPercent = 10;
            }
        }

        /// <summary>
        /// Encode one packet of samples (-1..1) into <paramref name="dst"/> from <paramref name="at"/>;
        /// returns the bytes written. Fewer than a packet's samples are padded with silence.
        /// </summary>
        public int Encode(float[] src, int count, byte[] dst, int at)
        {
            int n = Math.Min(count, VoiceCodec.PacketSamples);
            for (int i = 0; i < n; i++)
            {
                int v = (int)(src[i] * 32767f);
                _pcm[i] = (short)(v > 32767 ? 32767 : v < -32768 ? -32768 : v);
            }
            for (int i = n; i < VoiceCodec.PacketSamples; i++)
                _pcm[i] = 0;
            int room = Math.Min(VoiceCodec.MaxBlockBytes, dst.Length - at);
            return _enc.Encode(_pcm, 0, VoiceCodec.PacketSamples, dst, at, room);
        }
    }

    /// <summary>One incoming stream of one talker.</summary>
    internal sealed class VoiceDecoder
    {
        private readonly OpusDecoder _dec = new OpusDecoder(VoiceCodec.SampleRate, 1);
        private readonly short[] _pcm = new short[VoiceCodec.PacketSamples];

        /// <summary>Decode a block into <paramref name="dst"/> from <paramref name="dstAt"/> (-1..1); returns the samples written.</summary>
        public int Decode(byte[] src, int at, int length, float[] dst, int dstAt)
        {
            if (src == null || length <= 0 || at < 0 || at + length > src.Length)
                return 0;
            return Out(_dec.Decode(src, at, length, _pcm, 0, VoiceCodec.PacketSamples, false), dst, dstAt);
        }

        /// <summary>
        /// The packet lost just before this block, from the in-band FEC copy this block carries.
        /// Called before <see cref="Decode"/> of the block.
        /// </summary>
        public int Recover(byte[] src, int at, int length, float[] dst, int dstAt)
        {
            if (src == null || length <= 0 || at < 0 || at + length > src.Length)
                return 0;
            return Out(_dec.Decode(src, at, length, _pcm, 0, VoiceCodec.PacketSamples, true), dst, dstAt);
        }

        /// <summary>A lost packet with nothing to rebuild it from: the voice carries on and fades.</summary>
        public int Conceal(float[] dst, int dstAt)
        {
            return Out(_dec.Decode(null, 0, 0, _pcm, 0, VoiceCodec.PacketSamples, false), dst, dstAt);
        }

        /// <summary>Forget the stream so far (after a long break in it, or a corrupt block).</summary>
        public void Reset() => _dec.ResetState();

        private int Out(int samples, float[] dst, int dstAt)
        {
            int n = Math.Min(Math.Min(samples, VoiceCodec.PacketSamples), dst.Length - dstAt);
            for (int i = 0; i < n; i++)
                dst[dstAt + i] = _pcm[i] / 32768f;
            return n < 0 ? 0 : n;
        }
    }
}
