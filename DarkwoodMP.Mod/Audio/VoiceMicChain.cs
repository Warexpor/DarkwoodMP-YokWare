using System;
using System.Collections.Generic;

namespace DWMPHorde.Audio
{
    /// <summary>
    /// Second-order Butterworth high-pass filter (85 Hz at 48 kHz) that removes microphone
    /// sub-bass rumble, desk bumps, and plosive DC before noise suppression and leveling.
    /// Transparent across the vocal band (0.00 dB at 1 kHz).
    /// </summary>
    internal struct VoiceHighPass
    {
        private float _b0, _b1, _b2, _a1, _a2;
        private float _x1, _x2, _y1, _y2;

        internal static VoiceHighPass Create(float cutoffHz, float sampleRate)
        {
            double w = 2.0 * Math.PI * cutoffHz / sampleRate;
            double cos = Math.Cos(w);
            double alpha = Math.Sin(w) / (2.0 * 0.70710678);
            double a0 = 1.0 + alpha;
            double b0 = (1.0 + cos) * 0.5;
            double b1 = -(1.0 + cos);
            double b2 = (1.0 + cos) * 0.5;
            double a1 = -2.0 * cos;
            double a2 = 1.0 - alpha;
            return new VoiceHighPass
            {
                _b0 = (float)(b0 / a0),
                _b1 = (float)(b1 / a0),
                _b2 = (float)(b2 / a0),
                _a1 = (float)(a1 / a0),
                _a2 = (float)(a2 / a0)
            };
        }

        internal float Run(float x)
        {
            float y = _b0 * x + _b1 * _x1 + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;
            _x2 = _x1; _x1 = x;
            _y2 = _y1; _y1 = y;
            return y;
        }

        internal void Reset()
        {
            _x1 = _x2 = _y1 = _y2 = 0f;
        }
    }

    /// <summary>
    /// Speech-gated vocal auto-leveler and soft compressor on the transmit path. Lifts quiet
    /// microphones smoothly toward a comfortable speech target (-18 dBFS RMS, capped at +8 dB
    /// makeup) and gently compresses hot peaks above -14 dBFS, while freezing its gain during
    /// non-speech so room noise never pumps up between words.
    /// </summary>
    internal sealed class VoiceVocalLeveler
    {
        private const float TargetRms = 0.126f;    // -18 dBFS
        private const float CompKneeRms = 0.200f;  // -14 dBFS
        private const float CompRatio = 2.5f;
        private const float MaxMakeupGain = 2.51f; // +8 dB max lift
        private const float MinGain = 0.35f;       // -9 dB max pull-down
        private const float SpeechFloorRms = 0.008f; // -42 dBFS floor to prevent lifting pure hiss

        private float _envRms = TargetRms;
        private float _gain = 1f;

        internal float CurrentGain => _gain;

        internal void Reset()
        {
            _envRms = TargetRms;
            _gain = 1f;
        }

        /// <summary>
        /// Levels one packet in place. <paramref name="speechActive"/> freezes gain adjustments
        /// during silence/background noise.
        /// </summary>
        internal void Process(float[] frame, int count, bool speechActive)
        {
            if (count <= 0)
                return;

            double sum = 0;
            for (int i = 0; i < count; i++)
                sum += frame[i] * (double)frame[i];
            float rms = (float)Math.Sqrt(sum / count);

            float prevGain = _gain;
            if (speechActive && rms >= SpeechFloorRms)
            {
                // Fast attack when voice gets loud, slow natural release for quiet speech.
                float envCoeff = rms > _envRms ? 0.35f : 0.06f;
                _envRms += (rms - _envRms) * envCoeff;

                float desired;
                if (_envRms < TargetRms)
                {
                    desired = Math.Min(MaxMakeupGain, TargetRms / Math.Max(_envRms, SpeechFloorRms));
                }
                else if (_envRms > CompKneeRms)
                {
                    float over = _envRms / CompKneeRms;
                    float compressed = CompKneeRms * (float)Math.Pow(over, 1.0 / CompRatio);
                    desired = Math.Max(MinGain, compressed / _envRms);
                }
                else
                {
                    desired = 1f;
                }

                float gainCoeff = desired < _gain ? 0.35f : 0.08f;
                _gain += (desired - _gain) * gainCoeff;
            }
            else if (!speechActive)
            {
                // Relax very slowly back toward unity during extended silence.
                _gain += (1f - _gain) * 0.01f;
            }

            // Smooth gain across the packet so step changes never click.
            float gStep = (_gain - prevGain) / count;
            float g = prevGain;
            for (int i = 0; i < count; i++)
            {
                float v = frame[i] * g;
                frame[i] = v > 0.9f || v < -0.9f
                    ? Math.Sign(v) * (0.9f + 0.1f * (float)Math.Tanh((Math.Abs(v) - 0.9f) * 10f))
                    : v;
                g += gStep;
            }
        }
    }

    /// <summary>
    /// What the microphone's sound goes through between the recording and the codec, as one
    /// stream: brought to 48 kHz (the rate RNNoise was trained at), high-pass filtered at 85 Hz
    /// to strip rumble, cleaned by <see cref="RnNoise"/> (also capturing its neural speech
    /// probability), brought down to the 24 kHz voice rate through a Kaiser-sinc low-pass
    /// (exact 2:1), set to the mic volume, and cut into 20 ms packets. Pure C#, no Unity.
    /// </summary>
    internal sealed class VoiceMicChain
    {
        /// <summary>The rate the recording is asked for.</summary>
        internal const int ModelRate = RnNoise.SampleRate;
        private const int FrameSamples = VoiceCodec.PacketSamples;
        private const float ToModelScale = 32768f;

        /// <summary>
        /// The longest the chain holds a sound back before it is in a packet's queue: RNNoise's
        /// 10 ms frame + 20 ms overlap/look-ahead plus the resampler low-passes.
        /// </summary>
        internal const float MaxDelaySec = 0.04f;

        private readonly VoiceResampler _toModel;
        private readonly VoiceResampler _toVoice = new VoiceResampler(ModelRate, VoiceCodec.SampleRate);
        private readonly List<float> _in48 = new List<float>(4096);
        private readonly List<float> _out = new List<float>(4096);
        private readonly float[] _frame48 = new float[RnNoise.FrameSize];
        private VoiceHighPass _hp48 = VoiceHighPass.Create(85f, ModelRate);
        private RnNoise _rn;
        private bool _rnBroken;
        private float _accumVad;
        private int _accumVadCount;

        /// <summary>How hard the suppression cuts (<see cref="RnNoise.Strength"/>); 1 is the model as trained.</summary>
        internal float Strength = 1f;

        /// <summary>
        /// Neural speech probability (0..1) from RNNoise for the most recently processed 10 ms
        /// frames, or -1 when suppression is off or unavailable.
        /// </summary>
        internal float LastVad { get; private set; } = -1f;

        /// <summary>Why the noise suppression could not start (null while it can).</summary>
        internal string SuppressionError { get; private set; }

        internal VoiceMicChain(int inRate)
        {
            if (inRate != ModelRate)
                _toModel = new VoiceResampler(inRate, ModelRate);
        }

        /// <summary>
        /// Take <paramref name="n"/> recorded samples (-1..1) and add the completed 20 ms packets
        /// to <paramref name="frames"/> (and optional parallel per-frame VAD values to
        /// <paramref name="vads"/>).
        /// </summary>
        internal void Process(float[] input, int n, float gain, bool suppress, List<float[]> frames, List<float> vads = null)
        {
            if (_toModel != null)
                _toModel.Process(input, n, _in48, 1f);
            else
            {
                for (int i = 0; i < n; i++)
                    _in48.Add(input[i]);
            }

            int used = 0;
            int outUsed = 0;
            while (_in48.Count - used >= RnNoise.FrameSize)
            {
                _in48.CopyTo(used, _frame48, 0, RnNoise.FrameSize);
                used += RnNoise.FrameSize;
                for (int i = 0; i < RnNoise.FrameSize; i++)
                    _frame48[i] = _hp48.Run(_frame48[i]);

                // Before the mic volume: the model hears the mic as it is, at the level it was trained for.
                if (suppress && !_rnBroken)
                {
                    float vad = Suppress(_frame48);
                    if (vad >= 0f)
                    {
                        _accumVad = Math.Max(_accumVad, vad);
                        _accumVadCount++;
                        LastVad = vad;
                    }
                }
                else
                {
                    _rn = null;
                    LastVad = -1f;
                    _accumVad = 0f;
                    _accumVadCount = 0;
                }
                _toVoice.Process(_frame48, RnNoise.FrameSize, _out, gain);

                while (_out.Count - outUsed >= FrameSamples)
                {
                    float[] frame = VoiceFramePool.Rent();
                    for (int i = 0; i < FrameSamples; i++)
                    {
                        float v = _out[outUsed + i];
                        // Soft ceiling instead of hard clipping when mic volume is turned up.
                        frame[i] = v > 0.9f || v < -0.9f ? Math.Sign(v) * (0.9f + 0.1f * (float)Math.Tanh((Math.Abs(v) - 0.9f) * 10f)) : v;
                    }
                    outUsed += FrameSamples;
                    frames.Add(frame);
                    if (vads != null)
                        vads.Add(_accumVadCount > 0 ? _accumVad : -1f);
                    _accumVad = 0f;
                    _accumVadCount = 0;
                }
            }
            if (used > 0)
                _in48.RemoveRange(0, used);
            if (outUsed > 0)
                _out.RemoveRange(0, outUsed);
        }

        private float Suppress(float[] frame)
        {
            if (_rn == null)
            {
                try
                {
                    _rn = new RnNoise();
                }
                catch (Exception ex)
                {
                    _rnBroken = true;
                    SuppressionError = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                    return -1f;
                }
            }
            for (int i = 0; i < frame.Length; i++)
                frame[i] *= ToModelScale;
            _rn.Strength = Math.Min(Math.Max(Strength, RnNoise.MinStrength), RnNoise.MaxStrength);
            float vad = _rn.Process(frame, 0);
            for (int i = 0; i < frame.Length; i++)
                frame[i] *= 1f / ToModelScale;
            return vad;
        }
    }

    /// <summary>Recycled 20 ms voice sample packets, thread-safe across capture and game threads.</summary>
    internal static class VoiceFramePool
    {
        private const int Keep = 24;
        private static readonly Stack<float[]> _free = new Stack<float[]>(Keep); // process-scoped: recycled buffers, any thread under its lock

        internal static float[] Rent()
        {
            lock (_free)
            {
                if (_free.Count > 0)
                    return _free.Pop();
            }
            return new float[VoiceCodec.PacketSamples];
        }

        internal static void Return(float[] frame)
        {
            if (frame == null || frame.Length != VoiceCodec.PacketSamples)
                return;
            lock (_free)
            {
                if (_free.Count < Keep)
                    _free.Push(frame);
            }
        }
    }
}
