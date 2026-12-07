using System;
using System.Threading;

namespace DWMPHorde.Audio
{
    /// <summary>
    /// Rebuilds a voice stream between its samples for playback at the sound card's rate using a
    /// Kaiser-windowed sinc low-pass filter. Includes fast blended kernels for 2:1 (24 kHz -> 48 kHz)
    /// and 3:1 (16 kHz -> 48 kHz) as well as continuous phase interpolation for 44.1 kHz, 96 kHz,
    /// and subtle clock-drift rate adjustments.
    /// </summary>
    internal sealed class VoiceInterpolator
    {
        private const int Half = 16;
        private const int Taps = 2 * Half;
        private const int Phases = 128;
        private const double Cutoff = 0.92;
        private const double KaiserBeta = 7.0;

        /// <summary>How late the output is, in samples of the stream.</summary>
        internal const int DelaySamples = Half - 1;

        private static readonly float[] Table = BuildTable();

        private static readonly float HalfKey = 0.5f;
        private static readonly float ThirdKey = (float)(1.0 / 3.0);
        private static readonly float TwoThirdsKey = (float)(2.0 / 3.0);
        private static readonly float[] HalfKernel = Blend(HalfKey);
        private static readonly float[] ThirdKernel = Blend(ThirdKey);
        private static readonly float[] TwoThirdsKernel = Blend(TwoThirdsKey);

        private readonly float[] _hist = new float[2 * Taps];
        private int _oldest;

        internal void Push(float sample)
        {
            _hist[_oldest] = sample;
            _hist[_oldest + Taps] = sample;
            if (++_oldest == Taps)
                _oldest = 0;
        }

        internal float At(float frac)
        {
            float[] hist = _hist;
            int o = _oldest;
            if (frac == 0f)
                return Dot(hist, o, Table, 0);
            if (frac == HalfKey)
                return Dot(hist, o, HalfKernel, 0);
            if (frac == ThirdKey)
                return Dot(hist, o, ThirdKernel, 0);
            if (frac == TwoThirdsKey)
                return Dot(hist, o, TwoThirdsKernel, 0);
            float fp = frac * Phases;
            int p = (int)fp;
            if (p >= Phases)
                p = Phases - 1;
            float a = fp - p;
            int r0 = p * Taps;
            int r1 = r0 + Taps;
            float s0 = 0f, s1 = 0f;
            for (int j = 0; j < Taps; j++)
            {
                float h = hist[o + j];
                s0 += h * Table[r0 + j];
                s1 += h * Table[r1 + j];
            }
            return s0 + (s1 - s0) * a;
        }

        private static float Dot(float[] hist, int o, float[] kernel, int k0)
        {
            float s = 0f;
            for (int j = 0; j < Taps; j++)
                s += hist[o + j] * kernel[k0 + j];
            return s;
        }

        internal void Clear()
        {
            Array.Clear(_hist, 0, _hist.Length);
            _oldest = 0;
        }

        private static float[] Blend(float frac)
        {
            float fp = frac * Phases;
            int p = (int)fp;
            float a = fp - p;
            int r0 = p * Taps;
            int r1 = r0 + Taps;
            var k = new float[Taps];
            for (int j = 0; j < Taps; j++)
                k[j] = Table[r0 + j] + (Table[r1 + j] - Table[r0 + j]) * a;
            return k;
        }

        private static float[] BuildTable()
        {
            var table = new float[(Phases + 1) * Taps];
            double i0Beta = BesselI0(KaiserBeta);
            for (int p = 0; p <= Phases; p++)
            {
                double f = (double)p / Phases;
                double sum = 0;
                int row = p * Taps;
                for (int j = 0; j < Taps; j++)
                {
                    double t = f + Half - 1 - j;
                    double u = t / Half;
                    double w = Math.Abs(u) >= 1.0 ? 0.0 : BesselI0(KaiserBeta * Math.Sqrt(1.0 - u * u)) / i0Beta;
                    double arg = Math.PI * Cutoff * t;
                    double h = Cutoff * (Math.Abs(arg) < 1e-9 ? 1.0 : Math.Sin(arg) / arg) * w;
                    table[row + j] = (float)h;
                    sum += h;
                }
                for (int j = 0; j < Taps; j++)
                    table[row + j] = (float)(table[row + j] / sum);
            }
            return table;
        }

        private static double BesselI0(double x)
        {
            double sum = 1.0, term = 1.0, q = x * x / 4.0;
            for (int k = 1; k < 40; k++)
            {
                term *= q / (k * (double)k);
                sum += term;
                if (term < 1e-12 * sum)
                    break;
            }
            return sum;
        }
    }

    /// <summary>
    /// Look-ahead brickwall peak limiter that keeps received voice (including close-range shouts
    /// and user volume boosts) strictly below <see cref="Ceiling"/> without waveform distortion.
    /// </summary>
    internal sealed class VoiceLimiter
    {
        internal const int LookSamples = 96; // 4 ms at 24 kHz
        /// <summary>The ceiling: peaks are held smoothly to this level.</summary>
        internal const float Ceiling = 0.78f;
        private const float AttackSec = 0.001f;
        private const float ReleaseSec = 0.14f;

        private readonly float[] _delay = new float[LookSamples];
        private readonly float _attack;
        private readonly float _release;
        private int _pos;
        private int _hold;
        private float _peak;
        private float _gain = 1f;

        internal VoiceLimiter(int sampleRate)
        {
            _attack = 1f - (float)Math.Exp(-1.0 / (sampleRate * AttackSec));
            _release = 1f - (float)Math.Exp(-1.0 / (sampleRate * ReleaseSec));
        }

        internal float Process(float x)
        {
            float a = x < 0f ? -x : x;
            if (a >= _peak)
            {
                _peak = a;
                _hold = LookSamples;
            }
            else if (_hold > 0)
                _hold--;
            else
                _peak += (a - _peak) * _release;

            float target = _peak > Ceiling ? Ceiling / _peak : 1f;
            _gain += (target - _gain) * (target < _gain ? _attack : _release);

            float y = _delay[_pos] * _gain;
            _delay[_pos] = x;
            _pos = (_pos + 1) % LookSamples;
            return y;
        }

        internal void Reset()
        {
            Array.Clear(_delay, 0, LookSamples);
            _pos = 0;
            _hold = 0;
            _peak = 0f;
            _gain = 1f;
        }
    }

    /// <summary>
    /// Subtle per-projection tonal EQ (RBJ peaking / high-shelf biquad): gives Shout a gentle
    /// +2 dB presence lift around 2.6 kHz so it sounds projected without ear-blasting volume, and
    /// gives Whisper a soft warm high-shelf above 5.5 kHz while keeping consonants crisp.
    /// </summary>
    internal struct VoiceToneEq
    {
        private float _b0, _b1, _b2, _a1, _a2;
        private float _x1, _x2, _y1, _y2;
        private bool _active;

        internal static VoiceToneEq Neutral() => new VoiceToneEq { _active = false };

        internal static VoiceToneEq Peaking(float hz, float gainDb, float q, float sampleRate)
        {
            double a = Math.Pow(10.0, gainDb / 40.0);
            double w = 2.0 * Math.PI * Math.Min(hz, sampleRate * 0.45f) / sampleRate;
            double cos = Math.Cos(w);
            double alpha = Math.Sin(w) / (2.0 * q);
            double b0 = 1.0 + alpha * a;
            double b1 = -2.0 * cos;
            double b2 = 1.0 - alpha * a;
            double a0 = 1.0 + alpha / a;
            double a1 = -2.0 * cos;
            double a2 = 1.0 - alpha / a;
            return new VoiceToneEq
            {
                _b0 = (float)(b0 / a0),
                _b1 = (float)(b1 / a0),
                _b2 = (float)(b2 / a0),
                _a1 = (float)(a1 / a0),
                _a2 = (float)(a2 / a0),
                _active = true
            };
        }

        internal static VoiceToneEq HighShelf(float hz, float gainDb, float sampleRate)
        {
            double a = Math.Pow(10.0, gainDb / 40.0);
            double w = 2.0 * Math.PI * Math.Min(hz, sampleRate * 0.45f) / sampleRate;
            double cos = Math.Cos(w);
            double sin = Math.Sin(w);
            double alpha = sin * 0.5 * Math.Sqrt(2.0);
            double twoSqrtAAlpha = 2.0 * Math.Sqrt(a) * alpha;
            double b0 = a * ((a + 1.0) + (a - 1.0) * cos + twoSqrtAAlpha);
            double b1 = -2.0 * a * ((a - 1.0) + (a + 1.0) * cos);
            double b2 = a * ((a + 1.0) + (a - 1.0) * cos - twoSqrtAAlpha);
            double a0 = (a + 1.0) - (a - 1.0) * cos + twoSqrtAAlpha;
            double a1 = 2.0 * ((a - 1.0) - (a + 1.0) * cos);
            double a2 = (a + 1.0) - (a - 1.0) * cos - twoSqrtAAlpha;
            return new VoiceToneEq
            {
                _b0 = (float)(b0 / a0),
                _b1 = (float)(b1 / a0),
                _b2 = (float)(b2 / a0),
                _a1 = (float)(a1 / a0),
                _a2 = (float)(a2 / a0),
                _active = true
            };
        }

        internal float Run(float x)
        {
            if (!_active)
                return x;
            float y = _b0 * x + _b1 * _x1 + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;
            _x2 = _x1; _x1 = x;
            _y2 = _y1; _y1 = y;
            return y;
        }
    }

    /// <summary>
    /// Lock-free single-producer / single-consumer audio ring buffer between the game thread
    /// (writer) and Unity's <c>OnAudioFilterRead</c> thread (reader). Eliminates lock contention
    /// and priority inversion on the real-time sound card callback.
    /// </summary>
    internal sealed class VoiceRingBuffer
    {
        private readonly float[] _buf;
        private readonly int _mask;
        private int _write;
        private int _read;

        internal int Capacity => _buf.Length;

        internal VoiceRingBuffer(int powerOfTwoCapacity = 32768)
        {
            int cap = 1024;
            while (cap < powerOfTwoCapacity)
                cap <<= 1;
            _buf = new float[cap];
            _mask = cap - 1;
        }

        internal int Buffered
        {
            get
            {
                int w = Volatile.Read(ref _write);
                int r = Volatile.Read(ref _read);
                int avail = w - r;
                if (avail < 0)
                    return 0;
                return avail > _buf.Length ? _buf.Length : avail;
            }
        }

        internal int FreeSpace => _buf.Length - Buffered;

        /// <summary>Producer thread: appends up to <paramref name="count"/> samples; returns samples written.</summary>
        internal int Write(float[] src, int offset, int count)
        {
            int w = _write;
            int r = Volatile.Read(ref _read);
            int free = _buf.Length - (w - r);
            if (free <= 0 || count <= 0)
                return 0;
            int n = count < free ? count : free;
            for (int i = 0; i < n; i++)
                _buf[(w + i) & _mask] = src[offset + i];
            Volatile.Write(ref _write, w + n);
            return n;
        }

        /// <summary>Consumer thread: reads the next sample if available.</summary>
        internal bool TryRead(out float sample)
        {
            int r = _read;
            int w = Volatile.Read(ref _write);
            if (w - r <= 0)
            {
                sample = 0f;
                return false;
            }
            sample = _buf[r & _mask];
            Volatile.Write(ref _read, r + 1);
            return true;
        }

        /// <summary>Consumer thread: drops up to <paramref name="count"/> oldest samples (used for emergency backlog trim).</summary>
        internal int Skip(int count)
        {
            int r = _read;
            int w = Volatile.Read(ref _write);
            int avail = w - r;
            if (avail <= 0 || count <= 0)
                return 0;
            int n = count < avail ? count : avail;
            Volatile.Write(ref _read, r + n);
            return n;
        }

        /// <summary>Resets indices when the audio source is paused/idle.</summary>
        internal void Clear()
        {
            Volatile.Write(ref _read, Volatile.Read(ref _write));
        }
    }

    /// <summary>
    /// Per-speaker packet reorder and adaptive jitter controller. Buffers slightly out-of-order
    /// UDP packets in an 8-slot ring indexed by sequence number, estimates arrival jitter via
    /// RFC 3550 EWMA, and computes an adaptive target playout depth (60..180 ms).
    /// </summary>
    internal sealed class VoiceJitterBuffer
    {
        internal const int SlotCount = 8;
        internal const float MinTargetSec = 0.060f;
        internal const float MaxTargetSec = 0.180f;
        internal const float BaseTargetSec = 0.045f;

        internal struct Entry
        {
            public bool Occupied;
            public ushort Seq;
            public byte Flags;
            public byte Level;
            public byte[] Data;
            public int Length;
            public double ArrivedAt;
        }

        private readonly Entry[] _slots = new Entry[SlotCount];
        private bool _hasExpected;
        private ushort _expectedSeq;
        private bool _hasArrival;
        private double _lastArrival;
        private ushort _lastArrivedSeq;
        private double _jitterSec;
        private int _queued;
        private bool _discontinuity;

        internal int Queued => _queued;
        internal float JitterSec => (float)_jitterSec;

        /// <summary>Adaptive playout target delay in seconds (60 ms on clean LAN, up to 180 ms under jitter).</summary>
        internal float TargetSec
        {
            get
            {
                float t = BaseTargetSec + 2.5f * (float)_jitterSec;
                return t < MinTargetSec ? MinTargetSec : t > MaxTargetSec ? MaxTargetSec : t;
            }
        }

        internal void Reset()
        {
            for (int i = 0; i < SlotCount; i++)
                _slots[i].Occupied = false;
            _hasExpected = false;
            _hasArrival = false;
            _jitterSec = 0.0;
            _queued = 0;
            _discontinuity = false;
        }

        /// <summary>
        /// Inserts an incoming packet into the reorder queue. Returns false if the packet is a
        /// duplicate or too old (already played).
        /// </summary>
        internal bool Push(ushort seq, byte flags, byte level, byte[] data, int length, double nowSec)
        {
            if (data == null || length <= 0)
                return false;

            // Update RFC 3550 inter-arrival jitter estimate for packets in the same talk spurt.
            if (_hasArrival)
            {
                short seqDelta = (short)(seq - _lastArrivedSeq);
                double wallDelta = nowSec - _lastArrival;
                if (seqDelta > 0 && seqDelta <= 6 && wallDelta >= 0.0 && wallDelta < 0.35)
                {
                    double expectedDelta = seqDelta * VoiceCodec.PacketSec;
                    double d = Math.Abs(wallDelta - expectedDelta);
                    _jitterSec += (d - _jitterSec) * (1.0 / 16.0);
                }
                else if (wallDelta >= 0.35)
                {
                    // Gentle relaxation across talk pauses so jitter recovers cleanly.
                    _jitterSec *= 0.85;
                }
            }
            _hasArrival = true;
            _lastArrival = nowSec;
            _lastArrivedSeq = seq;

            if (!_hasExpected)
            {
                _hasExpected = true;
                _expectedSeq = seq;
            }
            else
            {
                short ahead = (short)(seq - _expectedSeq);
                if (ahead < 0)
                {
                    // Huge wrap/restart (> 1000 behind): speaker restarted from a fresh sequence.
                    if (ahead < -1000)
                    {
                        Reset();
                        _hasExpected = true;
                        _expectedSeq = seq;
                        _discontinuity = true;
                    }
                    else
                    {
                        // Late packet already passed.
                        return false;
                    }
                }
                else if (ahead >= SlotCount)
                {
                    // Jumped forward (long pause or burst loss): advance window so this packet fits.
                    if (ahead > 24)
                    {
                        ClearSlots();
                        _expectedSeq = seq;
                        _discontinuity = true;
                    }
                    else
                    {
                        while ((short)(seq - _expectedSeq) >= SlotCount)
                        {
                            int dropIdx = _expectedSeq & (SlotCount - 1);
                            if (_slots[dropIdx].Occupied)
                            {
                                _slots[dropIdx].Occupied = false;
                                _queued--;
                            }
                            _expectedSeq++;
                        }
                    }
                }
            }

            int idx = seq & (SlotCount - 1);
            if (_slots[idx].Occupied && _slots[idx].Seq == seq)
                return false; // duplicate

            if (!_slots[idx].Occupied)
                _queued++;
            byte[] copy = _slots[idx].Data;
            if (copy == null || copy.Length < length)
                copy = new byte[Math.Max(length, VoiceCodec.MaxBlockBytes)];
            Buffer.BlockCopy(data, 0, copy, 0, length);
            _slots[idx] = new Entry
            {
                Occupied = true,
                Seq = seq,
                Flags = flags,
                Level = level,
                Data = copy,
                Length = length,
                ArrivedAt = nowSec
            };
            return true;
        }

        /// <summary>
        /// Pops the next in-order packet if ready. If the expected sequence is missing but a
        /// later packet has waited long enough (or the buffer is filling), advances past the hole
        /// and reports <paramref name="missingBefore"/> so the decoder can run FEC/PLC.
        /// </summary>
        internal bool TryPop(double nowSec, out Entry entry, out int missingBefore)
        {
            entry = default;
            missingBefore = 0;
            if (!_hasExpected || _queued <= 0)
                return false;

            int idx = _expectedSeq & (SlotCount - 1);
            if (_slots[idx].Occupied && _slots[idx].Seq == _expectedSeq)
            {
                entry = _slots[idx];
                _slots[idx].Occupied = false;
                _queued--;
                _expectedSeq++;
                if (_discontinuity)
                {
                    _discontinuity = false;
                    missingBefore = SlotCount + 1;
                }
                return true;
            }

            // Expected packet is missing; check if a subsequent packet has waited past the
            // reorder grace window (one frame + jitter, capped at 55 ms) or queue is getting full.
            double reorderGrace = Math.Min(0.055, Math.Max(0.022, VoiceCodec.PacketSec + _jitterSec));
            int firstAhead = -1;
            double oldestArrival = double.MaxValue;
            for (int off = 1; off < SlotCount; off++)
            {
                ushort cand = (ushort)(_expectedSeq + off);
                int cidx = cand & (SlotCount - 1);
                if (_slots[cidx].Occupied && _slots[cidx].Seq == cand)
                {
                    if (firstAhead < 0)
                        firstAhead = off;
                    if (_slots[cidx].ArrivedAt < oldestArrival)
                        oldestArrival = _slots[cidx].ArrivedAt;
                }
            }

            if (firstAhead < 0)
                return false;

            if (_queued < 3 && (nowSec - oldestArrival) < reorderGrace)
                return false;

            missingBefore = _discontinuity ? SlotCount + 1 : firstAhead;
            _discontinuity = false;
            _expectedSeq = (ushort)(_expectedSeq + firstAhead);
            int hitIdx = _expectedSeq & (SlotCount - 1);
            entry = _slots[hitIdx];
            _slots[hitIdx].Occupied = false;
            _queued--;
            _expectedSeq++;
            return true;
        }

        private void ClearSlots()
        {
            for (int i = 0; i < SlotCount; i++)
                _slots[i].Occupied = false;
            _queued = 0;
        }
    }
}
