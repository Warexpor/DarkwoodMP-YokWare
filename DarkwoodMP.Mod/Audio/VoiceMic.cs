using System;
using System.Collections.Generic;
using System.Threading;
using DWMPHorde.Config;
using DWMPHorde.Logging;
using DWMPHorde.Networking;
using UnityEngine;

namespace DWMPHorde.Audio
{
    /// <summary>One processed 20 ms microphone packet paired with its RNNoise neural speech probability.</summary>
    internal struct VoiceCapturedFrame
    {
        internal float[] Samples;
        /// <summary>RNNoise speech probability (0..1), or -1 when noise suppression is off.</summary>
        internal float Vad;
    }

    /// <summary>
    /// This player's microphone through Unity's <c>Microphone</c> (any install, no Steam):
    /// recorded at 48 kHz where supported, high-pass filtered at 85 Hz, cleaned by
    /// <see cref="RnNoise"/> (with neural VAD), resampled cleanly 2:1 to 24 kHz, speech-gated
    /// auto-leveled (<see cref="VoiceVocalLeveler"/>), and cut into 20 ms packets on a dedicated
    /// worker thread. Stays warm across loading screens and clamps stale hitch bursts.
    /// </summary>
    internal static class VoiceMic
    {
        private const int FrameSamples = VoiceCodec.PacketSamples;
        private const float GateHoldSec = 0.32f;
        /// <summary>Seconds the looping Unity recording holds.</summary>
        private const int RingSec = 3;
        /// <summary>Initial startup audio discarded to suppress Windows WASAPI start clicks.</summary>
        private const float StartupDiscardSec = 0.06f;
        /// <summary>If a game hitch accumulates more than this much unread audio, skip ahead to fresh samples.</summary>
        private const float MaxHitchLagSec = 0.25f;
        private const float HitchKeepSec = 0.08f;

        private static AudioClip _clip; // process-scoped: the running recording
        private static string _device; // process-scoped: device the recording runs on ("" default)
        private static string _wanted; // process-scoped: the setting the recording was started for
        private static int _rate; // process-scoped: the recording's own rate
        private static int _readPos; // process-scoped: next unread sample in the looping clip
        private static bool _primedPos; // process-scoped: true once GetPosition first moves past 0
        private static int _discardSamples; // process-scoped: startup click samples remaining to drop
        private static Worker _worker; // process-scoped: the running recording's processing thread
        private static readonly List<VoiceCapturedFrame> _done = new List<VoiceCapturedFrame>(8); // process-scoped: scratch
        private static bool _warnedSuppression; // process-scoped: log once
        private static float _floorDb = -62f; // process-scoped: tracked room noise floor
        private static float _gateUntil; // process-scoped: open-mic gate hangover
        private static bool _warnedNoDevice; // process-scoped: log once
        private static float _nextRetry; // process-scoped: device retry

        /// <summary>Normalized RMS level (0..1) of the latest frame, for the Voice screen meter.</summary>
        internal static float Level { get; private set; }
        /// <summary>Combined speech activity (0..1) of the latest frame.</summary>
        internal static float Activity { get; private set; }
        /// <summary>RNNoise speech probability (0..1) of the latest frame, or -1 if suppression is off.</summary>
        internal static float LastVad { get; private set; } = -1f;
        /// <summary>The latest frame's loudness in dBFS.</summary>
        internal static float Db { get; private set; } = -120f;
        /// <summary>The open-mic gate is open (speech detected above the room floor).</summary>
        internal static bool GateOpen => Time.unscaledTime < _gateUntil;
        internal static bool Running => _clip != null;
        /// <summary>The device the recording runs on, as Unity names it ("" when none is running).</summary>
        internal static string RunningDevice => _clip != null ? (_device ?? "") : "";

        /// <summary>The input devices Unity sees, in its order.</summary>
        internal static string[] Devices
        {
            get
            {
                try { return Microphone.devices ?? new string[0]; }
                catch (Exception ex) { ModLog.Swallowed(ex); return new string[0]; }
            }
        }

        /// <summary>Keep the mic running (or stop it) and collect finished 20 ms frames.</summary>
        internal static void Tick(bool want, List<VoiceCapturedFrame> frames)
        {
            if (!want)
            {
                Stop();
                return;
            }
            string device = ModConfig.VoiceMicDevice?.Value ?? "";
            if (_clip != null && !string.Equals(device, _wanted, StringComparison.Ordinal))
            {
                Stop();
                _nextRetry = 0f;
            }
            if (_clip == null && !Start(device))
                return;
            if (!IsRecording())
            {
                Stop();
                return;
            }
            Pump(frames);
        }

        internal static void Stop()
        {
            if (_clip == null)
                return;
            try { Microphone.End(DeviceArg(_device)); }
            catch (Exception ex) { ModLog.Swallowed(ex); /* already gone */ }
            _clip = null;
            if (_worker != null)
                _worker.Stop();
            _worker = null;
            _primedPos = false;
            _discardSamples = 0;
            Level = 0f;
            Activity = 0f;
            LastVad = -1f;
            Db = -120f;
        }

        private static string DeviceArg(string device) => string.IsNullOrEmpty(device) ? null : device;

        private static bool IsRecording()
        {
            try { return Microphone.IsRecording(DeviceArg(_device)); }
            catch (Exception ex) { ModLog.Swallowed(ex); return false; }
        }

        private static bool Start(string device)
        {
            if (Time.unscaledTime < _nextRetry)
                return false;
            _nextRetry = Time.unscaledTime + 3f;
            string wanted = device;
            string[] devices = Devices;
            if (devices.Length == 0)
            {
                if (!_warnedNoDevice)
                {
                    _warnedNoDevice = true;
                    ModLog.Warn(LogCat.Audio, "[Voice] no microphone found");
                }
                return false;
            }
            if (!string.IsNullOrEmpty(device) && Array.IndexOf(devices, device) < 0)
            {
                if (NetLogThrottle.ShouldLog("voice-mic-missing", 60f, out _))
                    ModLog.Warn(LogCat.Audio, "[Voice] microphone '" + device + "' not found, using the default");
                device = "";
            }
            try
            {
                Microphone.GetDeviceCaps(DeviceArg(device), out int min, out int max);
                int rate = VoiceMicChain.ModelRate;
                if (min > 0 || max > 0)
                    rate = Mathf.Clamp(rate, min > 0 ? min : rate, max > 0 ? max : rate);
                AudioClip clip = Microphone.Start(DeviceArg(device), true, RingSec, rate);
                if (clip == null)
                    return false;
                int actualRate = clip.frequency > 0 ? clip.frequency : rate;
                Worker worker;
                try
                {
                    worker = new Worker(actualRate);
                }
                catch
                {
                    Microphone.End(DeviceArg(device));
                    throw;
                }
                _clip = clip;
                _device = device;
                _wanted = wanted;
                _rate = actualRate;
                _readPos = 0;
                _primedPos = false;
                _discardSamples = Mathf.RoundToInt(actualRate * StartupDiscardSec);
                _worker = worker;
                _warnedNoDevice = false;
                ModLog.Event(LogCat.Audio, "[Voice] microphone '" + (string.IsNullOrEmpty(device) ? devices[0] + "' (default)" : device + "'")
                    + " at " + _rate + " Hz");
                return true;
            }
            catch (Exception ex)
            {
                ModLog.Warn(LogCat.Audio, "[Voice] microphone start failed: " + ex.Message);
                return false;
            }
        }

        private static void Pump(List<VoiceCapturedFrame> frames)
        {
            int pos = Microphone.GetPosition(DeviceArg(_device));
            int len = _clip.samples;
            if (pos < 0 || len <= 0)
                return;
            // Wait until the driver actually begins writing samples, then discard the startup click window.
            if (!_primedPos)
            {
                if (pos == 0)
                    return;
                _primedPos = true;
                _readPos = pos;
                return;
            }
            int n = (pos - _readPos + len) % len;
            if (n <= 0)
                return;

            if (_discardSamples > 0)
            {
                if (n <= _discardSamples)
                {
                    _discardSamples -= n;
                    _readPos = pos;
                    return;
                }
                _readPos = (_readPos + _discardSamples) % len;
                n -= _discardSamples;
                _discardSamples = 0;
            }

            // Clamp huge freeze/hitch bursts so a game stall never dumps seconds of stale audio.
            int maxLag = Mathf.RoundToInt(_rate * MaxHitchLagSec);
            if (n > maxLag)
            {
                int keep = Mathf.RoundToInt(_rate * HitchKeepSec);
                _readPos = (pos - keep + len) % len;
                n = keep;
            }

            float[] read = _worker.Rent(n);
            ReadClip(read, n, _readPos, len);
            _readPos = pos;

            float gain = VolumeScale.Clamp(ModConfig.VoiceMicVolume?.Value ?? 1f);
            bool suppress = ModConfig.VoiceNoiseSuppression == null || ModConfig.VoiceNoiseSuppression.Value;
            float strength = ModConfig.VoiceNoiseSuppressionStrength?.Value ?? ModConfig.DefaultNoiseSuppressionStrength;
            _worker.Push(read, n, gain, suppress, strength);

            _done.Clear();
            _worker.Take(_done);
            for (int i = 0; i < _done.Count; i++)
            {
                Measure(_done[i]);
                frames.Add(_done[i]);
            }
            _done.Clear();

            string error = _worker.Error;
            if (error != null)
            {
                if (NetLogThrottle.ShouldLog("voice-mic-worker", 60f, out _))
                    ModLog.Error(LogCat.Audio, "[Voice] microphone processing stopped: " + error);
                Stop();
                return;
            }
            string suppression = _worker.SuppressionError;
            if (suppression != null && !_warnedSuppression)
            {
                _warnedSuppression = true;
                ModLog.Warn(LogCat.Audio, "[Voice] noise suppression unavailable: " + suppression);
            }
        }

        private static readonly float[][] _pieces = new float[31][]; // process-scoped: scratch

        private static void ReadClip(float[] dst, int n, int from, int len)
        {
            int at = 0;
            for (int bit = 30; bit >= 0 && at < n; bit--)
            {
                int size = 1 << bit;
                if ((n & size) == 0)
                    continue;
                float[] piece = _pieces[bit] ?? (_pieces[bit] = new float[size]);
                _clip.GetData(piece, (from + at) % len);
                Array.Copy(piece, 0, dst, at, size);
                at += size;
            }
        }

        private sealed class Worker
        {
            private struct Chunk
            {
                internal float[] Data;
                internal int Count;
                internal float Gain;
                internal bool Suppress;
                internal float Strength;
            }

            private readonly VoiceMicChain _chain;
            private readonly VoiceVocalLeveler _leveler = new VoiceVocalLeveler();
            private readonly Queue<Chunk> _in = new Queue<Chunk>();
            private readonly List<VoiceCapturedFrame> _ready = new List<VoiceCapturedFrame>();
            private readonly AutoResetEvent _wake = new AutoResetEvent(false);
            private readonly Stack<float[]> _free = new Stack<float[]>(4);
            private volatile bool _stop;
            private volatile string _error;
            private volatile string _suppressionError;

            internal string Error => _error;
            internal string SuppressionError => _suppressionError;

            internal Worker(int rate)
            {
                _chain = new VoiceMicChain(rate);
                new Thread(Run) { IsBackground = true, Name = "YokWare voice mic" }.Start();
            }

            internal float[] Rent(int n)
            {
                float[] buf = null;
                lock (_free)
                {
                    if (_free.Count > 0)
                        buf = _free.Pop();
                }
                if (buf == null || buf.Length < n)
                {
                    int size = 1024;
                    while (size < n)
                        size <<= 1;
                    buf = new float[size];
                }
                return buf;
            }

            internal void Push(float[] data, int count, float gain, bool suppress, float strength)
            {
                lock (_in)
                    _in.Enqueue(new Chunk { Data = data, Count = count, Gain = gain, Suppress = suppress, Strength = strength });
                _wake.Set();
            }

            internal void Take(List<VoiceCapturedFrame> frames)
            {
                lock (_ready)
                {
                    frames.AddRange(_ready);
                    _ready.Clear();
                }
            }

            internal void Stop()
            {
                _stop = true;
                _wake.Set();
            }

            private void Run()
            {
                var frames = new List<float[]>(8);
                var vads = new List<float>(8);
                try
                {
                    while (!_stop)
                    {
                        _wake.WaitOne(250);
                        while (!_stop)
                        {
                            Chunk chunk;
                            lock (_in)
                            {
                                if (_in.Count == 0)
                                    break;
                                chunk = _in.Dequeue();
                            }
                            _chain.Strength = chunk.Strength;
                            _chain.Process(chunk.Data, chunk.Count, chunk.Gain, chunk.Suppress, frames, vads);
                            lock (_free)
                            {
                                if (_free.Count < 4)
                                    _free.Push(chunk.Data);
                            }
                            if (_chain.SuppressionError != null)
                                _suppressionError = _chain.SuppressionError;
                            if (frames.Count > 0)
                            {
                                lock (_ready)
                                {
                                    for (int i = 0; i < frames.Count; i++)
                                    {
                                        float vad = i < vads.Count ? vads[i] : -1f;
                                        float[] samples = frames[i];
                                        bool speech = vad >= 0f
                                            ? vad >= 0.45f
                                            : VoiceCodec.DbOf(samples, samples.Length) > -42f;
                                        _leveler.Process(samples, samples.Length, speech);
                                        _ready.Add(new VoiceCapturedFrame { Samples = samples, Vad = vad });
                                    }
                                }
                                frames.Clear();
                                vads.Clear();
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (ex is System.Threading.ThreadAbortException)
                        return;
                    ModLog.Swallowed(ex);
                    _error = ex.GetType().Name + ": " + ex.Message;
                }
            }
        }

        private static void Measure(VoiceCapturedFrame frame)
        {
            float db = VoiceCodec.DbOf(frame.Samples, frame.Samples.Length);
            Db = db;
            LastVad = frame.Vad;
            Level = VoiceCodec.LevelOf(frame.Samples, frame.Samples.Length);
            Activity = VoiceCodec.ActivityOf(frame.Samples, frame.Samples.Length, frame.Vad);

            float dt = FrameSamples / (float)VoiceCodec.SampleRate;
            // Track room noise floor: drop quickly to quiet frames, creep up slowly on non-speech frames.
            bool likelySpeech = frame.Vad >= 0.55f;
            if (db < _floorDb)
                _floorDb = db;
            else if (!likelySpeech)
                _floorDb = Mathf.Min(_floorDb + 1.5f * dt, db);

            float sens = Mathf.Clamp01(ModConfig.VoiceOpenMicSensitivity?.Value ?? 0.5f);
            bool open;
            if (frame.Vad >= 0f)
            {
                // Neural VAD + floor gate: high sensitivity opens easily on quiet whispers; low rejects room chatter.
                float vadMin = Mathf.Lerp(0.75f, 0.25f, sens);
                float overFloor = Mathf.Lerp(10f, 3f, sens);
                float minDb = Mathf.Lerp(-46f, -58f, sens);
                open = (frame.Vad >= vadMin && db > Mathf.Max(_floorDb + overFloor, minDb))
                    || db > Mathf.Max(_floorDb + 16f, -34f);
            }
            else
            {
                float overFloor = Mathf.Lerp(18f, 6f, sens);
                float minDb = Mathf.Lerp(-44f, -60f, sens);
                open = db > Mathf.Max(_floorDb + overFloor, minDb);
            }

            if (open)
                _gateUntil = Time.unscaledTime + GateHoldSec;
        }
    }
}
