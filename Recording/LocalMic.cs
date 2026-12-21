using System;
using System.Reflection;
using VoiceRecorder = Photon.Voice.Unity.Recorder;
using Twisty.Jarvis;
using UnityEngine;

namespace Twisty.Recording;

/// <summary>
/// Your microphone when the game's voice stream can't supply it: outside a room, while the game has you muted, or
/// while push-to-talk is up (Photon skips the voice processors then, so <see cref="VoiceTap"/> sees nothing). It feeds
/// the same consumers as the tap through <see cref="VoiceTap.Deliver"/> (the recording and the camera's meter) and
/// keeps a capture for Jarvis.
/// <para>
/// One owner for the device. When the game itself records with Unity's microphone, this reads the game's own clip and
/// never starts or stops the device; otherwise it opens the default device and lets it go before the game starts
/// recording (<c>RecorderStartPatch</c>), so the two never fight over it. Main thread only.
/// </para>
/// </summary>
internal sealed class LocalMic : MonoBehaviour
{
    private const int ClipSeconds = 2;
    private const int Chunk = 1024;              // frames per read: about 21 ms at 48 kHz
    private const float TapQuietSeconds = 0.25f; // the room voice has been silent this long: take over
    private const float TapLiveSeconds = 1f;     // ...live this long: give the device back
    private const float RetrySeconds = 1.5f;
    private const float StallSeconds = 1f;

    internal static LocalMic? Instance { get; private set; }

    private static Func<AudioClip, float[], int, bool>? s_getData;
    private static PropertyInfo? s_micProp;
    private static FieldInfo? s_deviceField;

    private AudioClip? _clip;
    private string? _device;
    private bool _own;          // we started the device (and must stop it)
    private int _readPos;
    private int _lastPos;
    private float _lastMove;
    private float[] _buf = Array.Empty<float>();
    private float _tapQuietSince = -1f, _tapLiveSince = -1f, _nextTry;

    // Jarvis's capture (interleaved, at the clip's rate).
    private float[]? _capture;
    private int _captureLen;

    /// <summary>True while a microphone clip is being read.</summary>
    internal bool Running => _clip != null;

    private void Awake() => Instance = this;

    private void OnDestroy()
    {
        Release();
        if (Instance == this)
            Instance = null;
    }

    private void Update()
    {
        try
        {
            Tick();
        }
        catch (Exception ex)
        {
            Log.Once("LocalMic.Update", ex);
            Release();
        }
    }

    private void Tick()
    {
        float now = Time.unscaledTime;
        bool tapLive = VoiceTap.Live;
        if (tapLive)
        {
            _tapQuietSince = -1f;
            if (_tapLiveSince < 0f)
                _tapLiveSince = now;
        }
        else
        {
            _tapLiveSince = -1f;
            if (_tapQuietSince < 0f)
                _tapQuietSince = now;
        }

        bool feed = VoiceTap.MicSink != null || VoiceTap.MeterWanted;
        bool capturing = _capture != null;
        // Take over once the room voice has been quiet a moment; give the device back once it has been live a while
        // (push-to-talk taps don't open and close the device each time). Jarvis's capture keeps it open regardless.
        bool wanted = capturing || (feed && (Running
            ? !(tapLive && now - _tapLiveSince >= TapLiveSeconds)
            : !tapLive && now - _tapQuietSince >= TapQuietSeconds));

        if (!wanted)
        {
            Release();
            return;
        }
        if (!Running)
        {
            if (now < _nextTry)
                return;
            _nextTry = now + RetrySeconds;
            if (!Open())
                return;
        }
        Read(now, deliver: feed && !tapLive);
    }

    // ------------------------------------------------------------------ Jarvis

    /// <summary>Starts keeping what the mic hears, up to <paramref name="maxSeconds"/>. False when no mic can be read.</summary>
    internal bool StartCapture(int maxSeconds)
    {
        if (!Running && !Open())
            return false;
        _capture = new float[Math.Max(1, maxSeconds) * _clip!.frequency * _clip.channels];
        _captureLen = 0;
        return true;
    }

    /// <summary>Stops keeping and returns what was heard (interleaved), or null.</summary>
    internal float[]? StopCapture(out int rate, out int channels, out int count)
    {
        if (Running)
            Read(Time.unscaledTime, deliver: false);   // the last few milliseconds
        float[]? buf = _capture;
        rate = _clip != null ? _clip.frequency : 0;
        channels = _clip != null ? _clip.channels : 1;
        count = _captureLen;
        _capture = null;
        _captureLen = 0;
        return buf != null && count > 0 && rate > 0 ? buf : null;
    }

    // ------------------------------------------------------------------ the device

    /// <summary>The game is about to start (or restart) its recorder: give the device back first.</summary>
    internal static void BeforeGameRecords()
    {
        LocalMic? mic = Instance;
        if (mic != null && mic._own)
        {
            mic.Release();
            mic._nextTry = Time.unscaledTime + RetrySeconds;
        }
    }

    private bool Open()
    {
        if (Microphone.devices.Length == 0)
            return false;
        s_getData ??= CreateGetData();
        if (s_getData == null)
            return false;

        VoiceRecorder? rec = NetworkSystem.Instance != null ? NetworkSystem.Instance.localRecorder : null;
        if (rec != null && rec.IsRecording && rec.MicrophoneType == VoiceRecorder.MicType.Unity)
        {
            // The game holds the device through Unity: read its clip, never start or stop it.
            if (!GameClip(rec, out AudioClip? clip, out string? device))
                return false;
            Begin(clip!, device, own: false);
            return true;
        }
        if (Microphone.IsRecording(null))
            return false;   // someone else has the default device

        Microphone.GetDeviceCaps(null, out int min, out int max);
        int rate = min == 0 && max == 0 ? 48000 : Mathf.Clamp(48000, min, max);
        AudioClip? own = Microphone.Start(null, true, ClipSeconds, rate);
        if (own == null)
            return false;
        Begin(own, null, own: true);
        return true;
    }

    private void Begin(AudioClip clip, string? device, bool own)
    {
        _clip = clip;
        _device = device;
        _own = own;
        int pos = Microphone.GetPosition(device);
        _readPos = pos;
        _lastPos = pos;
        _lastMove = Time.unscaledTime;
        int need = Chunk * Math.Max(1, clip.channels);
        if (_buf.Length != need)
            _buf = new float[need];
    }

    private void Release()
    {
        if (_clip == null)
            return;
        if (_own)
        {
            // If the game has since started recording with Unity's microphone it now owns the device: leave it.
            VoiceRecorder? rec = NetworkSystem.Instance != null ? NetworkSystem.Instance.localRecorder : null;
            bool gameUses = rec != null && rec.IsRecording && rec.MicrophoneType == VoiceRecorder.MicType.Unity;
            if (!gameUses)
                Microphone.End(null);
            Destroy(_clip);
        }
        _clip = null;
        _device = null;
        _own = false;
    }

    private void Read(float now, bool deliver)
    {
        AudioClip clip = _clip!;
        int samples = clip.samples;
        int pos = Microphone.GetPosition(_device);
        if (pos != _lastPos)
        {
            _lastPos = pos;
            _lastMove = now;
        }
        else if (now - _lastMove > StallSeconds)
        {
            Release();   // the device stopped (unplugged, or taken over): try again later
            _nextTry = now + RetrySeconds;
            return;
        }
        if (samples <= 0)
            return;

        int ch = Math.Max(1, clip.channels);
        int avail = (pos - _readPos + samples) % samples;
        while (avail >= Chunk)
        {
            if (!s_getData!(clip, _buf, _readPos))   // wraps round the end of the looping clip
                return;
            if (deliver)
                VoiceTap.Deliver(_buf, _buf.Length, ch, clip.frequency);
            float[]? cap = _capture;
            if (cap != null)
            {
                int n = Math.Min(_buf.Length, cap.Length - _captureLen);
                if (n > 0)
                {
                    Array.Copy(_buf, 0, cap, _captureLen, n);
                    _captureLen += n;
                }
            }
            _readPos = (_readPos + Chunk) % samples;
            avail -= Chunk;
        }
    }

    /// <summary>The clip and device of the game's Unity microphone (Photon's MicWrapper), by reflection.</summary>
    private static bool GameClip(VoiceRecorder rec, out AudioClip? clip, out string? device)
    {
        clip = null;
        device = null;
        object? input = rec.InputSource;
        if (input == null)
            return false;
        Type t = input.GetType();
        s_micProp ??= t.GetProperty("Mic", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        s_deviceField ??= t.GetField("device", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (s_micProp == null || s_micProp.DeclaringType == null || !s_micProp.DeclaringType.IsAssignableFrom(t))
            return false;
        clip = s_micProp.GetValue(input) as AudioClip;
        device = s_deviceField != null && s_deviceField.DeclaringType != null && s_deviceField.DeclaringType.IsAssignableFrom(t)
            ? s_deviceField.GetValue(input) as string
            : rec.UnityMicrophoneDevice;
        if (string.IsNullOrEmpty(device))
            device = null;
        return clip != null;
    }

    /// <summary>
    /// AudioClip.GetData(float[], int) as a delegate (no allocation per call): the compiler also sees a Span overload,
    /// and Span is missing from the .NET Framework reference assemblies this project builds against.
    /// </summary>
    private static Func<AudioClip, float[], int, bool>? CreateGetData()
    {
        try
        {
            MethodInfo? m = typeof(AudioClip).GetMethod("GetData", new[] { typeof(float[]), typeof(int) });
            return m == null ? null : (Func<AudioClip, float[], int, bool>)Delegate.CreateDelegate(typeof(Func<AudioClip, float[], int, bool>), m);
        }
        catch (Exception ex)
        {
            Log.Once("LocalMic.GetData", ex);
            return null;
        }
    }
}
