using System;
using System.Threading;
using Photon.Voice;

namespace Twisty.Recording;

/// <summary>
/// A processor in the game's own outgoing voice stream (Photon Voice), added in front of the built-in processors by
/// <see cref="LocalMic"/>. It hands microphone frames to a video recording (<see cref="MicSink"/>, so the mic is never
/// opened twice) and to the camera's meter, and sends silence while <see cref="MuteOthers"/> is on (your recording and
/// the meter still get your voice). Photon only runs it while you are in a room and the game is sending your voice; the
/// rest of the time <see cref="LocalMic"/> feeds the same consumers through <see cref="Deliver"/>.
/// <para>
/// <see cref="Process"/> runs on Photon's audio thread. Frames may arrive at the microphone's rate rather than the voice's,
/// so the rate is worked out from each frame's length and the voice's fixed frame duration.
/// </para>
/// </summary>
internal sealed class VoiceTap
{
    /// <summary>
    /// Where microphone frames go while a video records (<see cref="AudioCapture"/>), before MUTE blanks them, so
    /// the recording has your voice. Shared by every tap, so a new voice stream (a new room) keeps feeding it.
    /// </summary>
    internal static volatile IAudioSink? MicSink;

    /// <summary>
    /// Set while the hand camera's mic meter shows: each frame then reports its peak (<see cref="TakeMicPeak"/>), the
    /// same samples a recording would get.
    /// </summary>
    internal static volatile bool MeterWanted;

    /// <summary>
    /// Twisty's own mute: the room hears silence while the game keeps sending, so frames still reach the
    /// recording and the meter. Not saved: every session starts unmuted.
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

    private readonly int _channels;
    private readonly int _frameDurationUs;
    private readonly int _fallbackRate;

    private VoiceTap(VoiceInfo info)
    {
        _channels = Math.Max(1, info.Channels);
        _frameDurationUs = info.FrameDurationUs;
        _fallbackRate = info.SamplingRate;
    }

    /// <summary>Adds a tap to <paramref name="voice"/>, unless it carries neither float nor 16-bit samples.</summary>
    internal static void Attach(LocalVoice voice)
    {
        var tap = new VoiceTap(voice.Info);
        switch (voice)
        {
            case LocalVoiceFramed<float> f:
                f.AddPreProcessor(new FloatProcessor(tap));
                break;
            case LocalVoiceFramed<short> s:
                s.AddPreProcessor(new ShortProcessor(tap));
                break;
        }
    }

    // ------------------------------------------------------------------ audio thread

    /// <summary>Marks a frame as seen without touching it.</summary>
    private static void Touch()
    {
        Volatile.Write(ref s_lastFrameTick, System.Environment.TickCount);
        s_anyFrames = true;
    }

    /// <summary>True when a frame needs <see cref="Process"/> (not just <see cref="Touch"/>).</summary>
    private static bool Wanted => MicSink != null || MeterWanted || MuteOthers;

    /// <summary>Delivers and, when muted, blanks one frame. Returns true when <paramref name="buf"/> was changed.</summary>
    private bool Process(float[] buf, int length)
    {
        int rate = _frameDurationUs > 0 ? (int)(length / _channels * 1_000_000L / _frameDurationUs) : _fallbackRate;
        if (rate > 0)
            Deliver(buf, length, _channels, rate);
        Touch();
        return Silence(buf, length);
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
                if (Wanted)
                    _tap.Process(buf, buf.Length);
                else
                    Touch();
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
                if (!Wanted)
                {
                    Touch();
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
