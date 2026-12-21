using System;
using System.Threading;
using Photon.Voice;
using Twisty.Recording;

namespace Twisty.Jarvis;

/// <summary>
/// A processor in the game's own outgoing voice stream (Photon Voice), added in front of the built-in processors.
/// It copies microphone frames while Jarvis is listening and, during a video recording, into
/// <see cref="MicSink"/> (so the mic is never opened twice), and, when asked, replaces the outgoing audio with
/// Jarvis's voice so the room hears it, or with silence while <see cref="MuteOthers"/> is on (your recording, meter
/// and Jarvis still get your voice). Photon only runs it while you are in a room and the game is sending your voice;
/// the rest of the time <see cref="LocalMic"/> feeds the same consumers through <see cref="Deliver"/>.
/// <para>
/// <see cref="Process"/> runs on Photon's audio thread; everything shared is under one lock. Frames may arrive at
/// the microphone's rate rather than the voice's, so the rate is worked out from each frame's length and the
/// voice's fixed frame duration.
/// </para>
/// </summary>
internal sealed class VoiceTap
{
    private const int MaxRate = 48000;

    /// <summary>
    /// Where microphone frames go while a video records (<see cref="AudioCapture"/>), before anything is injected, so
    /// the recording has your own voice. Shared by every tap, so a new voice stream (a new room) keeps feeding it.
    /// </summary>
    internal static volatile IAudioSink? MicSink;

    /// <summary>
    /// Set while the hand camera's mic meter shows: each frame then reports its peak (<see cref="TakeMicPeak"/>), the
    /// same samples a recording would get.
    /// </summary>
    internal static volatile bool MeterWanted;

    /// <summary>
    /// Twisty's own mute: the room hears silence (or Jarvis, when he speaks in the mic) while the game keeps sending, so
    /// frames still reach the recording, the meter and Jarvis. Not saved: every session starts unmuted.
    /// </summary>
    internal static volatile bool MuteOthers;

    private static float s_micPeak;   // highest |sample| since the meter last took it
    private static int s_lastFrameTick;
    private static volatile bool s_anyFrames;

    /// <summary>True while the game's voice stream is passing frames through a tap (in a room and sending).</summary>
    internal static bool Live => s_anyFrames && unchecked(System.Environment.TickCount - Volatile.Read(ref s_lastFrameTick)) < 300;

    /// <summary>
    /// Hands one microphone frame to the recording (<see cref="MicSink"/>) and the camera's meter. Called on Photon's
    /// audio thread by a tap and on the main thread by <see cref="LocalMic"/>; never both for long (the local mic stays
    /// quiet while <see cref="Live"/>).
    /// </summary>
    internal static void Deliver(float[] buf, int length, int channels, int rate)
    {
        IAudioSink? sink = MicSink;
        sink?.Push(buf, length, channels, rate);
        if (!MeterWanted)
            return;
        float peak = 0f;
        for (int i = 0; i < length; i++)
        {
            float a = Math.Abs(buf[i]);
            if (a > peak)
                peak = a;
        }
        // A meter: losing one frame's peak to a race with TakeMicPeak is fine.
        if (peak > Volatile.Read(ref s_micPeak))
            Volatile.Write(ref s_micPeak, peak);
    }

    /// <summary>The loudest sample (0..1) since the last call, then starts over. Main thread.</summary>
    internal static float TakeMicPeak() => Interlocked.Exchange(ref s_micPeak, 0f);

    private readonly object _lock = new();
    private readonly int _channels;
    private readonly int _frameDurationUs;
    private readonly int _fallbackRate;

    private volatile int _lastFrameTick;
    private volatile bool _hasFrames;

    private volatile bool _busy;    // capturing or injecting: lets idle frames skip all work

    private float[]? _capture;
    private int _captureLen;
    private int _captureRate;

    private float[]? _inject;       // mono
    private double _injectPos;
    private int _injectRate;

    private VoiceTap(VoiceInfo info)
    {
        _channels = Math.Max(1, info.Channels);
        _frameDurationUs = info.FrameDurationUs;
        _fallbackRate = info.SamplingRate;
    }

    /// <summary>Adds a tap to <paramref name="voice"/>. Null when the voice carries neither float nor 16-bit samples.</summary>
    public static VoiceTap? Attach(LocalVoice voice)
    {
        var tap = new VoiceTap(voice.Info);
        switch (voice)
        {
            case LocalVoiceFramed<float> f:
                f.AddPreProcessor(new FloatProcessor(tap));
                return tap;
            case LocalVoiceFramed<short> s:
                s.AddPreProcessor(new ShortProcessor(tap));
                return tap;
            default:
                return null;
        }
    }

    /// <summary>True while microphone frames keep arriving (the voice is live).</summary>
    public bool Flowing => _hasFrames && unchecked(System.Environment.TickCount - _lastFrameTick) < 500;

    public bool Injecting
    {
        get
        {
            lock (_lock)
                return _inject != null;
        }
    }

    /// <summary>Starts copying microphone frames, up to <paramref name="maxSeconds"/>.</summary>
    public void StartCapture(int maxSeconds)
    {
        var buffer = new float[maxSeconds * MaxRate * _channels];
        lock (_lock)
        {
            _capture = buffer;
            _captureLen = 0;
            _captureRate = 0;
            _busy = true;
        }
    }

    /// <summary>Stops copying and returns what was captured (interleaved), or null if nothing was.</summary>
    public float[]? StopCapture(out int rate, out int channels, out int count)
    {
        lock (_lock)
        {
            float[]? buf = _capture;
            rate = _captureRate;
            channels = _channels;
            count = _captureLen;
            _capture = null;
            _busy = _inject != null;
            return rate > 0 && count > 0 ? buf : null;
        }
    }

    /// <summary>Plays <paramref name="mono"/> into the outgoing voice instead of the microphone until it ends.</summary>
    public void Inject(float[] mono, int rate)
    {
        lock (_lock)
        {
            _inject = mono;
            _injectPos = 0;
            _injectRate = rate;
            _busy = true;
        }
    }

    public void StopInject()
    {
        lock (_lock)
        {
            _inject = null;
            _busy = _capture != null;
        }
    }

    // ------------------------------------------------------------------ audio thread

    /// <summary>Marks a frame as seen without touching it (nothing to capture or inject).</summary>
    private void Touch()
    {
        int now = System.Environment.TickCount;
        _lastFrameTick = now;
        _hasFrames = true;
        Volatile.Write(ref s_lastFrameTick, now);
        s_anyFrames = true;
    }

    /// <summary>True when a frame needs <see cref="Process"/> (not just <see cref="Touch"/>).</summary>
    private bool Wanted => _busy || MicSink != null || MeterWanted || MuteOthers;

    /// <summary>Records, captures and/or injects one frame. Returns true when <paramref name="buf"/> was changed.</summary>
    private bool Process(float[] buf, int length)
    {
        bool changed = false;
        int ch = _channels;
        int frames = length / ch;
        int rate = _frameDurationUs > 0 ? (int)(frames * 1_000_000L / _frameDurationUs) : _fallbackRate;
        if (rate <= 0)
            return false;

        Deliver(buf, length, ch, rate);
        if (!_busy)
        {
            Touch();
            return Silence(buf, length);
        }

        lock (_lock)
        {
            float[]? cap = _capture;
            if (cap != null)
            {
                if (_captureRate == 0)
                    _captureRate = rate;
                int n = Math.Min(length, cap.Length - _captureLen);
                if (n > 0)
                {
                    Array.Copy(buf, 0, cap, _captureLen, n);
                    _captureLen += n;
                }
            }

            float[]? inj = _inject;
            if (inj != null)
            {
                double step = (double)_injectRate / rate;
                double pos = _injectPos;
                for (int f = 0; f < frames; f++)
                {
                    int i = (int)pos;
                    float v = 0f;
                    if (i < inj.Length)
                    {
                        float a = inj[i];
                        float b = i + 1 < inj.Length ? inj[i + 1] : a;
                        v = a + (b - a) * (float)(pos - i);
                    }
                    for (int c = 0; c < ch; c++)
                        buf[f * ch + c] = v;
                    pos += step;
                }
                _injectPos = pos;
                changed = true;
                if (pos >= inj.Length)
                {
                    _inject = null;
                    _busy = _capture != null;
                }
            }
            else
            {
                changed = Silence(buf, length);
            }
        }

        Touch();
        return changed;
    }

    /// <summary>Blanks the outgoing frame while <see cref="MuteOthers"/> is on. Returns true when it did.</summary>
    private static bool Silence(float[] buf, int length)
    {
        if (!MuteOthers)
            return false;
        Array.Clear(buf, 0, length);
        return true;
    }

    private sealed class FloatProcessor : IProcessor<float>
    {
        private readonly VoiceTap _tap;

        public FloatProcessor(VoiceTap tap) => _tap = tap;

        public float[] Process(float[] buf)
        {
            try
            {
                if (buf == null)
                    return buf!;
                if (_tap.Wanted)
                    _tap.Process(buf, buf.Length);
                else
                    _tap.Touch();
            }
            catch
            {
                // Never break the game's voice chat; a failed frame just passes through.
            }
            return buf!;
        }

        public void Dispose()
        {
        }
    }

    private sealed class ShortProcessor : IProcessor<short>
    {
        private readonly VoiceTap _tap;
        private float[] _scratch = Array.Empty<float>();

        public ShortProcessor(VoiceTap tap) => _tap = tap;

        public short[] Process(short[] buf)
        {
            try
            {
                if (buf == null)
                    return buf!;
                if (!_tap.Wanted)
                {
                    _tap.Touch();
                    return buf;
                }
                int n = buf.Length;
                if (_scratch.Length < n)
                    _scratch = new float[n];
                for (int i = 0; i < n; i++)
                    _scratch[i] = buf[i] / 32768f;
                if (!_tap.Process(_scratch, n))
                    return buf;
                for (int i = 0; i < n; i++)
                {
                    float v = _scratch[i] * 32767f;
                    buf[i] = (short)(v > 32767f ? 32767f : v < -32768f ? -32768f : v);
                }
            }
            catch
            {
                // Never break the game's voice chat; a failed frame just passes through.
            }
            return buf;
        }

        public void Dispose()
        {
        }
    }
}
