using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Twisty.Config;
using Twisty.Jarvis;
using UnityEngine;

namespace Twisty.Recording;

/// <summary>Something that takes audio samples from an audio thread. <see cref="Push"/> must never block or throw.</summary>
internal interface IAudioSink
{
    /// <summary><paramref name="count"/> interleaved samples of <paramref name="channels"/> channels at <paramref name="rate"/> Hz.</summary>
    void Push(float[] data, int count, int channels, int rate);
}

/// <summary>
/// Records the sound of a video while it is being recorded, to two WAV files next to it: what you hear (the game's
/// final mix, read at the <see cref="AudioListener"/> by <see cref="ListenerTap"/>) and your microphone (the game's own
/// outgoing voice stream through <c>Jarvis/VoiceTap.cs</c> while you are in a room and sending, otherwise
/// <see cref="LocalMic"/>; both go through <see cref="MicResampler"/>, so the track keeps one format). The recorder
/// muxes them into the MP4 once ffmpeg has finished it.
/// <para>
/// Audio threads only copy into a ring buffer; a background thread writes the files. Both tracks start when the
/// first video frame is captured (<see cref="OpenGate"/>) and are kept on the wall clock like the video: when a
/// source goes quiet (the mic is muted or push-to-talk is up, the listener changed with the scene) the gap is filled
/// with silence, so the sound stays in sync.
/// </para>
/// </summary>
#pragma warning disable CA1001 // Released by Finish (the writer thread closes the files, then the wake event goes).
internal sealed class AudioCapture
#pragma warning restore CA1001
{
    private const int TickMs = 50;

    internal readonly PcmTrack Game;
    internal readonly PcmTrack Mic;

    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _stop;
    private long _gate;   // Stopwatch timestamp of the first video frame; 0 until then
    private readonly MicResampler _micIn;
    private ListenerTap? _listenerTap;
    private float _nextListenerCheck;

    /// <summary>Starts capturing (nothing is kept until <see cref="OpenGate"/>). Main thread.</summary>
    internal AudioCapture(string gamePath, string micPath)
    {
        Game = new PcmTrack(this, gamePath);
        Mic = new PcmTrack(this, micPath);
        Game.Enabled = Settings.RecordGameAudio == null || Settings.RecordGameAudio.Value;
        Mic.Enabled = Settings.RecordMic == null || Settings.RecordMic.Value;
        ListenerTap.Rate = AudioSettings.outputSampleRate;
        ListenerTap.Target = Game;
        _micIn = new MicResampler(Mic);
        VoiceTap.MicSink = _micIn;
        AttachListener();
        _thread = new Thread(WriterLoop) { IsBackground = true, Name = "Twisty audio writer" };
        _thread.Start();
    }

    internal long Gate => Interlocked.Read(ref _gate);

    /// <summary>The first video frame was just captured: keep audio from now on. Main thread.</summary>
    internal void OpenGate()
    {
        if (Interlocked.Read(ref _gate) == 0)
            Interlocked.Exchange(ref _gate, Stopwatch.GetTimestamp());
    }

    /// <summary>Follows the settings and keeps the listener tapped (it can change with the scene). Main thread, every frame.</summary>
    internal void Tick()
    {
        Game.Enabled = Settings.RecordGameAudio == null || Settings.RecordGameAudio.Value;
        Mic.Enabled = Settings.RecordMic == null || Settings.RecordMic.Value;
        float now = Time.unscaledTime;
        if (now < _nextListenerCheck)
            return;
        _nextListenerCheck = now + 1f;
        if (_listenerTap == null || !_listenerTap.isActiveAndEnabled)
            AttachListener();
    }

    /// <summary>Stops taking samples. Main thread; <see cref="Finish"/> then completes the files (any thread).</summary>
    internal void Detach()
    {
        if (ReferenceEquals(ListenerTap.Target, Game))
            ListenerTap.Target = null;
        if (ReferenceEquals(VoiceTap.MicSink, _micIn))
            VoiceTap.MicSink = null;
        if (_listenerTap != null)
            UnityEngine.Object.Destroy(_listenerTap);
        _listenerTap = null;
    }

    /// <summary>Writes what is left and closes both files. Blocks; call off the main thread.</summary>
    internal void Finish()
    {
        _stop = true;
        _wake.Set();
        if (_thread.Join(10000))
            _wake.Dispose();
    }

    private void AttachListener()
    {
        if (_listenerTap != null)
        {
            UnityEngine.Object.Destroy(_listenerTap);
            _listenerTap = null;
        }
        AudioListener? listener = FindListener();
        if (listener == null)
            return;
        // A listener can only be tapped by a component on its own GameObject.
        if (!listener.TryGetComponent(out _listenerTap))
            _listenerTap = listener.gameObject.AddComponent<ListenerTap>();
    }

    private static AudioListener? FindListener()
    {
        GorillaTagger? tagger = GorillaTagger.Instance;
        if (tagger != null && tagger.mainCamera != null
            && tagger.mainCamera.TryGetComponent(out AudioListener own) && own.isActiveAndEnabled)
            return own;
        AudioListener[] all = UnityEngine.Object.FindObjectsByType<AudioListener>(FindObjectsSortMode.None);
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] != null && all[i].isActiveAndEnabled)
                return all[i];
        }
        return null;
    }

    private void WriterLoop()
    {
        while (true)
        {
            bool last = _stop;
            long gate = Interlocked.Read(ref _gate);
            if (gate != 0)
            {
                long now = Stopwatch.GetTimestamp();
                Game.Drain(gate, now, last);
                Mic.Drain(gate, now, last);
            }
            if (last)
                break;
            _wake.WaitOne(TickMs);
        }
        Game.Close();
        Mic.Close();
    }
}

#pragma warning disable CA1001 // The file is closed by Close() on the writer thread when the recording ends.
/// <summary>
/// One audio track: a ring buffer filled from an audio thread and written as 16-bit PCM WAV by the writer thread.
/// The file is only created once the first samples arrive, so a source that never played leaves no file.
/// <para>
/// Keeping it on the wall clock: samples are written back to back, except after a pause in arrivals (the mic is
/// muted or push-to-talk is up, the listener changed with the scene). Such a pause leaves a marker, and once a
/// little more sound has come in the writer compares where the newest sample belongs (its arrival time) with where
/// it would land: if it would land early by more than the usual lag, the difference is written as silence first.
/// A stall that is made up by a burst (a hitch, then the backlog all at once) catches up by itself and adds nothing.
/// </para>
/// </summary>
internal sealed class PcmTrack : IAudioSink
#pragma warning restore CA1001
{
    private const int Capacity = 1 << 19;           // floats: about 5 s of 48 kHz stereo
    private const int Chunk = 8192;                 // floats converted per write
    private const int Marks = 32;
    private const double PauseSeconds = 0.1;        // no samples for this long: a possible gap
    private const double ConfirmSeconds = 0.15;     // then wait this long to tell a gap from a backlog
    private const double GapSeconds = 0.06;         // landing early by more than this (beyond the usual lag) = a gap

    internal readonly string Path;

    private readonly AudioCapture _owner;
    private readonly float[] _ring = new float[Capacity];
    private readonly byte[] _bytes = new byte[Chunk * 2];
    private readonly object _pushLock = new();
    // producer (audio thread), under _pushLock
    private long _written;    // floats pushed
    private long _lastPush;   // Stopwatch timestamp of the newest push
    private readonly long[] _markPos = new long[Marks];     // float index where samples resumed after a pause
    private readonly long[] _markTicks = new long[Marks];   // when they resumed
    private int _markHead, _markTail;
    private volatile int _channels;
    private volatile int _rate;
    private volatile bool _enabled = true;

    // writer thread
    private long _read;       // floats taken
    private FileStream? _file;
    private long _framesOut;
    private double _lag;      // usual (arrival - placement) in frames, once known
    private bool _hasLag;
    private bool _failed;

    internal PcmTrack(AudioCapture owner, string path)
    {
        _owner = owner;
        Path = path;
    }

    /// <summary>False: incoming samples are ignored (the gap becomes silence).</summary>
    internal bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    /// <summary>True once the file holds sound (set on the writer thread; read it after <see cref="AudioCapture.Finish"/>).</summary>
    internal bool HasAudio { get; private set; }

    internal string? Error { get; private set; }

    // ------------------------------------------------------------------ audio thread

    public void Push(float[] data, int count, int channels, int rate)
    {
        if (!_enabled || data == null || count <= 0 || channels <= 0 || rate <= 0 || _owner.Gate == 0)
            return;
        long now = Stopwatch.GetTimestamp();
        lock (_pushLock)
        {
            if (_channels == 0)
            {
                _rate = rate;
                _channels = channels;
            }
            else if (channels != _channels || rate != _rate)
            {
                return;   // the format changed (a new voice stream): skip it, the gap becomes silence
            }
            count = Math.Min(count, data.Length);
            long w = _written;
            if (w + count - Interlocked.Read(ref _read) > Capacity)
                return;   // the writer fell far behind; the marker below places what comes next
            if ((_lastPush == 0 || now - _lastPush > (long)(PauseSeconds * Stopwatch.Frequency)) && _markHead - _markTail < Marks)
            {
                _markPos[_markHead % Marks] = w;
                _markTicks[_markHead % Marks] = now;
                _markHead++;
            }
            int at = (int)(w % Capacity);
            int first = Math.Min(count, Capacity - at);
            Array.Copy(data, 0, _ring, at, first);
            if (count > first)
                Array.Copy(data, first, _ring, 0, count - first);
            _lastPush = now;
            Interlocked.Exchange(ref _written, w + count);
        }
    }

    // ------------------------------------------------------------------ writer thread

    /// <summary>Writes what has arrived. <paramref name="final"/>: the recording ended, decide pending gaps now.</summary>
    internal void Drain(long gate, long now, bool final = false)
    {
        int ch = _channels, rate = _rate;
        if (_failed || ch == 0 || rate == 0)
            return;
        try
        {
            EnsureFile(ch, rate);
            double perTick = (double)rate / Stopwatch.Frequency;
            while (true)
            {
                long written, lastPush, markPos = 0, markTicks = 0;
                bool hasMark;
                lock (_pushLock)
                {
                    written = _written;
                    lastPush = _lastPush;
                    hasMark = _markTail < _markHead;
                    if (hasMark)
                    {
                        markPos = _markPos[_markTail % Marks];
                        markTicks = _markTicks[_markTail % Marks];
                    }
                }

                if (hasMark && markPos <= _read)
                {
                    // Samples resumed after a pause. Wait for a little more to arrive, then see whether they are
                    // late (a real gap: fill it) or were only held up (a backlog that has caught up: nothing to do).
                    if (!final && (now - markTicks) * perTick < ConfirmSeconds * rate)
                        return;
                    double belongsAt = (lastPush - gate) * perTick;   // where the newest sample belongs
                    double landsAt = _framesOut + (written - _read) / ch;
                    double early = belongsAt - landsAt - (_hasLag ? _lag : 0.0);
                    if (early > GapSeconds * rate)
                        WriteSilence((long)early, ch);
                    lock (_pushLock)
                        _markTail++;
                    continue;
                }

                long limit = hasMark ? markPos : written;
                long n = limit - _read;
                n -= n % ch;
                if (n > 0)
                    WriteSamples(n, ch);
                if (!hasMark && n > 0 && _read == written)
                {
                    // Everything is written: learn the usual lag between arrival and placement.
                    double lag = (lastPush - gate) * perTick - _framesOut;
                    _lag = _hasLag ? _lag + (lag - _lag) * 0.05 : lag;
                    _hasLag = true;
                }
                return;
            }
        }
        catch (Exception ex)
        {
            _failed = true;
            Error = ex.Message;
        }
    }

    private void WriteSamples(long floats, int ch)
    {
        while (floats > 0)
        {
            int n = (int)Math.Min(floats, Chunk);
            n -= n % ch;
            int at = (int)(_read % Capacity);
            for (int i = 0; i < n; i++)
            {
                float v = _ring[(at + i) & (Capacity - 1)] * 32767f;
                short s = (short)(v > 32767f ? 32767f : v < -32768f ? -32768f : v);
                _bytes[i * 2] = (byte)s;
                _bytes[i * 2 + 1] = (byte)(s >> 8);
            }
            _file!.Write(_bytes, 0, n * 2);
            _framesOut += n / ch;
            Interlocked.Exchange(ref _read, _read + n);
            floats -= n;
            HasAudio = true;
        }
    }

    private void WriteSilence(long frames, int ch)
    {
        Array.Clear(_bytes, 0, _bytes.Length);
        long bytes = frames * ch * 2;
        while (bytes > 0)
        {
            int n = (int)Math.Min(bytes, _bytes.Length);
            _file!.Write(_bytes, 0, n);
            bytes -= n;
        }
        _framesOut += frames;
    }

    private void EnsureFile(int ch, int rate)
    {
        if (_file != null)
            return;
        _file = new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
        WriteHeader(_file, ch, rate, -1);   // sizes unknown until Close (a file left by a crash still plays)
    }

    internal void Close()
    {
        FileStream? f = _file;
        _file = null;
        if (f == null)
            return;
        try
        {
            long data = f.Position - 44;
            f.Position = 0;
            WriteHeader(f, _channels, _rate, data);
        }
        catch (Exception ex)
        {
            Error ??= ex.Message;
        }
        finally
        {
            f.Dispose();
        }
    }

    /// <summary>A 44-byte PCM WAV header; <paramref name="dataBytes"/> below 0 writes the "unknown size" marker.</summary>
    private static void WriteHeader(Stream s, int channels, int rate, long dataBytes)
    {
        uint data = dataBytes < 0 ? uint.MaxValue : (uint)Math.Min(dataBytes, uint.MaxValue - 36);
        using var w = new BinaryWriter(s, Encoding.ASCII, leaveOpen: true);
        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write(dataBytes < 0 ? uint.MaxValue : 36 + data);
        w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16);
        w.Write((short)1);
        w.Write((short)channels);
        w.Write(rate);
        w.Write(rate * channels * 2);
        w.Write((short)(channels * 2));
        w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write(data);
        w.Flush();
    }
}

/// <summary>
/// Sits on the <see cref="AudioListener"/>'s GameObject while a video records: Unity hands it the final mix of
/// everything you hear (on the audio thread), and it passes a copy to <see cref="Target"/>. The sound itself is
/// left untouched.
/// </summary>
internal sealed class ListenerTap : MonoBehaviour
{
    internal static volatile IAudioSink? Target;
    internal static volatile int Rate = 48000;

    private void OnAudioFilterRead(float[] data, int channels)
    {
        try
        {
            Target?.Push(data, data.Length, channels, Rate);
        }
        catch
        {
            // Never disturb the game's audio.
        }
    }
}

/// <summary>
/// Turns every microphone frame into mono at <see cref="OutRate"/> before it reaches the mic track, which keeps the
/// format of its first frame: the room's voice stream and <see cref="LocalMic"/> can differ in rate and channels, and
/// the recording switches between them as you join, leave, mute or use push-to-talk. Linear interpolation, carrying
/// the fractional position and the last sample across frames. Pushed from Photon's audio thread or the main thread.
/// </summary>
internal sealed class MicResampler : IAudioSink
{
    internal const int OutRate = 48000;

    private readonly IAudioSink _target;
    private readonly object _lock = new();
    private float[] _out = new float[4096];
    private int _inRate;
    private double _pos;     // next output position, in input frames of the current chunk (-1..0 means "after _prev")
    private float _prev;

    internal MicResampler(IAudioSink target) => _target = target;

    public void Push(float[] data, int count, int channels, int rate)
    {
        if (data == null || channels <= 0 || rate <= 0)
            return;
        int frames = Math.Min(count, data.Length) / channels;
        if (frames <= 0)
            return;
        lock (_lock)
        {
            if (rate != _inRate)
            {
                _inRate = rate;   // a new source: start clean
                _pos = 0;
                _prev = Mono(data, 0, channels);
            }
            double step = (double)rate / OutRate;
            int need = (int)((frames + 1) / step) + 2;
            if (_out.Length < need)
                _out = new float[need];   // rare: only when a larger frame size shows up

            int n = 0;
            double p = _pos;
            while (p < frames - 1)
            {
                int i = (int)Math.Floor(p);
                float t = (float)(p - i);
                float a = i < 0 ? _prev : Mono(data, i, channels);
                float b = Mono(data, i + 1, channels);
                _out[n++] = a + (b - a) * t;
                p += step;
            }
            _pos = p - frames;
            _prev = Mono(data, frames - 1, channels);
            if (n > 0)
                _target.Push(_out, n, 1, OutRate);
        }
    }

    private static float Mono(float[] data, int frame, int channels)
    {
        if (channels == 1)
            return data[frame];
        float sum = 0f;
        int at = frame * channels;
        for (int c = 0; c < channels; c++)
            sum += data[at + c];
        return sum / channels;
    }
}
