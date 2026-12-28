using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using BepInEx;
using GorillaNetworking;
using Newtonsoft.Json;
using Twisty.Config;
using Twisty.Input;
using Twisty.Players;
using UnityEngine;
using UnityEngine.Rendering;

namespace Twisty.Recording;

/// <summary>
/// One record toggle that drives two independent outputs:
/// <list type="bullet">
/// <item><b>Evidence log</b>: every 0.25 s one JSON line with every player's name, IDs, position, speed, reach,
/// FPS, ping and active flags (with reasons).</item>
/// <item><b>Video</b>: the desktop view, captured at the end of the frame, scaled down on the GPU, read back
/// asynchronously and piped as raw RGBA to ffmpeg (H.264 MP4) by a background thread. The game's sound and your
/// microphone are recorded alongside (<see cref="AudioCapture"/>) and muxed into the MP4 when it is finished.</item>
/// </list>
/// Either output can fail or be disabled without affecting the other. Toggled from the desktop window, the
/// tablet, or a bound controller button (<see cref="Settings.RecordButton"/>).
/// </summary>
#pragma warning disable CA1001 // Unity component: resources are released in OnDestroy / StopRecording, not Dispose.
public sealed class Recorder : MonoBehaviour
#pragma warning restore CA1001
{
    public static Recorder? Instance { get; private set; }

    private const float LogInterval = 0.25f;
    private const int MaxQueuedFrames = 6;
    private const int MaxInFlightReadbacks = 3;

    public bool IsRecording { get; private set; }
    public bool VideoActive => _videoActive;
    public float StartedAt { get; private set; }
    public string? LastLogPath { get; private set; }
    public string? LastVideoPath { get; private set; }
    public string? LastError { get; private set; }
    public int DroppedFrames => _dropped;

    /// <summary>Folder recordings are written to (config, or BepInEx/Twisty/Recordings).</summary>
    public static string Folder
    {
        get
        {
            string configured = Settings.RecordingFolder != null ? Settings.RecordingFolder.Value : "";
            return string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(Paths.BepInExRootPath, "Twisty", "Recordings")
                : configured.Trim();
        }
    }

    // ---- evidence log
    private StreamWriter? _log;
    private float _nextLogSample;
    private float _nextLogFlush;

    // ---- video
    private volatile bool _videoActive;
    private Process? _ffmpeg;
    private Stream? _stdin;
    private Thread? _writer;
    private readonly Queue<byte[]> _queue = new();
    private readonly Stack<byte[]> _pool = new();
    private readonly object _lock = new();
    private readonly AutoResetEvent _signal = new(false);
    private volatile bool _writerStop;
    private volatile string? _writerError;
    private volatile string? _ffmpegLastLine;
    private RenderTexture? _full;
    private RenderTexture? _scaled;
    private int _inFlight;
    private int _dropped;
    private float _nextFrame;
    private Coroutine? _capture;
    private bool _fromCamera;
    private string? _ffmpegExe;
    private AudioCapture? _audio;
    private int _finishing;
    private readonly ConcurrentQueue<KeyValuePair<bool, string>> _notes = new();

    /// <summary>A source of video frames other than the screen (the hand camera, <c>HandCam/HandCamera.cs</c>).</summary>
    internal interface IFrameSource
    {
        /// <summary>The latest frame, or null when there is none right now (the frame is then skipped).</summary>
        RenderTexture? Frame { get; }
    }

    /// <summary>Set by the hand camera; used by <see cref="StartRecording(bool)"/> with <c>fromCamera</c>.</summary>
    internal static IFrameSource? CameraSource;

    /// <summary>True while recording video from <see cref="CameraSource"/> instead of the screen.</summary>
    public bool RecordingFromCamera => IsRecording && _fromCamera;

    /// <summary>
    /// True when the end of this frame captures a camera frame, so the camera renders only the frames the video uses
    /// (not every headset frame). Valid from LateUpdate.
    /// </summary>
    internal bool CameraFrameDue => _videoActive && _fromCamera && Time.unscaledTime >= _nextFrame;

    /// <summary>True while a finished video is still being written (ffmpeg closing it, the sound being added).</summary>
    public bool Saving => Volatile.Read(ref _finishing) > 0;

    /// <summary>How the last video ended once <see cref="Saving"/> is false: 1 saved, 2 saved without sound, 3 failed (0 none yet).</summary>
    internal int LastSaveResult => Volatile.Read(ref _saveResult);
    private int _saveResult;

    // ---- record button
    private bool _prevButton;

    private void Awake()
    {
        Instance = this;
    }

    private void OnDestroy()
    {
        StopRecording();
        if (Instance == this)
            Instance = null;
        if (_full != null)
            Destroy(_full);
        if (_scaled != null)
            Destroy(_scaled);
    }

    private void OnApplicationQuit() => StopRecording();

    /// <summary>Starts or stops recording.</summary>
    public void Toggle()
    {
        if (IsRecording)
            StopRecording();
        else
            StartRecording();
    }

    private void Update()
    {
        try
        {
            PollRecordButton();
            while (_notes.TryDequeue(out KeyValuePair<bool, string> note))
            {
                if (note.Key)
                {
                    Log.Info("[Recorder] " + note.Value);
                }
                else
                {
                    LastError = note.Value;
                    Log.Warn("[Recorder] " + note.Value);
                }
            }
            if (!IsRecording)
                return;
            _audio?.Tick();

            float now = Time.unscaledTime;
            if (_log != null && now >= _nextLogSample)
            {
                _nextLogSample = now + LogInterval;
                WriteSample(now);
                if (now >= _nextLogFlush)
                {
                    _nextLogFlush = now + 1f;
                    _log.Flush();
                }
            }

            if (_videoActive)
            {
                string? err = _writerError;
                if (err == null && _ffmpeg != null && _ffmpeg.HasExited)
                    err = "ffmpeg stopped: " + (_ffmpegLastLine ?? "exit code " + _ffmpeg.ExitCode);
                if (err != null)
                {
                    LastError = err;
                    Log.Warn("[Recorder] " + err);
                    StopVideo();
                    if (_log == null)
                        IsRecording = false;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Once("Recorder.Update", ex);
        }
    }

    // ------------------------------------------------------------------ start / stop

    public void StartRecording() => StartRecording(fromCamera: false);

    /// <summary>
    /// Starts the log and video. <paramref name="fromCamera"/>: only video, from <see cref="CameraSource"/> at 16:9
    /// (whatever <c>Recording.Log</c> and <c>Recording.Video</c> say). Video needs ffmpeg: with none found, this starts
    /// its one-time download (<see cref="FfmpegSetup"/>) and records without video (a camera recording doesn't start).
    /// </summary>
    public void StartRecording(bool fromCamera)
    {
        if (IsRecording)
            return;
        if (fromCamera && CameraSource == null)
        {
            LastError = "The camera is not open.";
            return;
        }
        _fromCamera = fromCamera;
        LastError = null;
        _dropped = 0;

        string folder = Folder;
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex)
        {
            LastError = "Cannot create " + folder + ": " + ex.Message;
            return;
        }

        string stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        bool any = false;

        if (!fromCamera && (Settings.RecordLog == null || Settings.RecordLog.Value))
        {
            try
            {
                string path = Path.Combine(folder, "twisty-" + stamp + ".jsonl");
                _log = new StreamWriter(path, false, new UTF8Encoding(false));
                LastLogPath = path;
                _nextLogSample = 0f;
                any = true;
            }
            catch (Exception ex)
            {
                LastError = "Log: " + ex.Message;
                _log = null;
            }
        }

        if (fromCamera || Settings.RecordVideo == null || Settings.RecordVideo.Value)
        {
            string? ffmpeg = FfmpegSetup.Executable;
            if (ffmpeg == null)
            {
                FfmpegSetup.Begin(this);
                LastError = "Video: getting ffmpeg first (a one-time " + FfmpegSetup.DownloadMb.ToString(CultureInfo.InvariantCulture)
                    + " MB download). Start again once it's ready.";
            }
            else
            {
                string path = Path.Combine(folder, (fromCamera ? "twisty-cam-" : "twisty-") + stamp + ".mp4");
                if (StartVideo(path, ffmpeg))
                {
                    LastVideoPath = path;
                    any = true;
                }
            }
        }

        if (!any)
        {
            LastError ??= "Turn on the log or video first.";
            return;
        }

        IsRecording = true;
        StartedAt = Time.unscaledTime;
        Pulse();
        Log.Info("[Recorder] started" + (LastLogPath != null && _log != null ? " log " + LastLogPath : "")
            + (_videoActive ? " video " + LastVideoPath : ""));
    }

    public void StopRecording()
    {
        if (!IsRecording)
            return;
        IsRecording = false;

        if (_log != null)
        {
            try
            {
                _log.Flush();
                _log.Dispose();
            }
            catch (Exception ex)
            {
                Log.Once("Recorder.CloseLog", ex);
            }
            _log = null;
        }

        StopVideo();
        Pulse();
        Log.Info("[Recorder] stopped");
    }

    private static void Pulse()
    {
        HandInput.Haptic(true, 0.4f, 0.08f);
        HandInput.Haptic(false, 0.4f, 0.08f);
    }

    // ------------------------------------------------------------------ evidence log

    private void WriteSample(float now)
    {
        if (_log == null)
            return;
        PlayerTracker? tracker = PlayerTracker.Instance;
        float t = Time.time;

        using var json = new JsonTextWriter(_log) { CloseOutput = false, Formatting = Formatting.None };
        json.WriteStartObject();
        json.WritePropertyName("t");
        json.WriteValue(Math.Round(now - StartedAt, 2));
        json.WritePropertyName("utc");
        json.WriteValue(DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
        json.WritePropertyName("room");
        json.WriteValue(tracker != null ? tracker.RoomCode : "");
        json.WritePropertyName("players");
        json.WriteStartArray();
        if (tracker != null)
        {
            IReadOnlyList<PlayerInfo> players = tracker.Players;
            for (int i = 0; i < players.Count; i++)
            {
                PlayerInfo p = players[i];
                json.WriteStartObject();
                json.WritePropertyName("name"); json.WriteValue(p.DisplayName);
                json.WritePropertyName("userId"); json.WriteValue(p.UserId);
                json.WritePropertyName("actor"); json.WriteValue(p.ActorNumber);
                json.WritePropertyName("platform"); json.WriteValue(p.Platform.Short);
                json.WritePropertyName("master"); json.WriteValue(p.IsMaster);
                if (p.Rig != null)
                {
                    Vector3 pos = p.Rig.syncPos;
                    json.WritePropertyName("pos");
                    json.WriteStartArray();
                    json.WriteValue(Math.Round(pos.x, 2));
                    json.WriteValue(Math.Round(pos.y, 2));
                    json.WriteValue(Math.Round(pos.z, 2));
                    json.WriteEndArray();
                }
                json.WritePropertyName("speed"); json.WriteValue(Math.Round(p.SpeedNow, 2));
                json.WritePropertyName("speedPeak10s"); json.WriteValue(Math.Round(p.SpeedPeak.Get(t), 2));
                json.WritePropertyName("reach"); json.WriteValue(Math.Round(p.ReachNow, 2));
                json.WritePropertyName("fps"); json.WriteValue(p.HasPacket ? p.Fps : -1);
                json.WritePropertyName("ping"); json.WriteValue(p.HasPacket ? p.Ping : -1);
                json.WritePropertyName("headset"); json.WriteValue(p.Tweaks < 0 || (p.Tweaks == 0 && p.OnPc) ? "" : HeadsetTweaks.Names(p.Tweaks));
                json.WritePropertyName("hz"); json.WriteValue(p.HeadsetHz);
                json.WritePropertyName("flags");
                json.WriteStartObject();
                for (int f = 0; f < SuspicionInfo.All.Length; f++)
                {
                    Suspicion flag = SuspicionInfo.All[f];
                    if (!p.HasFlag(flag))
                        continue;
                    json.WritePropertyName(SuspicionInfo.Label(flag));
                    json.WriteValue(p.GetReason(flag));
                }
                json.WriteEndObject();
                json.WriteEndObject();
            }
        }
        json.WriteEndArray();
        json.WriteEndObject();
        json.Flush();
        _log.WriteLine();
    }

    // ------------------------------------------------------------------ video

    private bool StartVideo(string path, string ffmpeg)
    {
        if (!SystemInfo.supportsAsyncGPUReadback)
        {
            LastError = "Video: this GPU path has no async readback.";
            return false;
        }

        int sw = Mathf.Max(2, Screen.width), sh = Mathf.Max(2, Screen.height);
        int wantH = Settings.VideoHeight != null ? Settings.VideoHeight.Value : 720;
        // The camera renders its own frames at 16:9; the screen is captured at the window's aspect, no taller than it.
        int h = (_fromCamera ? wantH : Mathf.Min(wantH, sh)) & ~1;
        int w = (_fromCamera ? Mathf.RoundToInt(h * 16f / 9f) : Mathf.RoundToInt(h * (float)sw / sh)) & ~1;
        int fps = Settings.VideoFps != null ? Settings.VideoFps.Value : 30;
        int flipSetting = Settings.VideoFlip != null ? Settings.VideoFlip.Value : 0;
        // ScreenCapture output is upside down on top-origin APIs (D3D/Vulkan) and the readback starts at the
        // bottom row; the two cancel out there. On OpenGL only the readback flip remains. A camera's render texture
        // is never upside down, so its frames always need the flip.
        bool autoFlip = _fromCamera || !SystemInfo.graphicsUVStartsAtTop;
        bool flip = flipSetting == 1 || (flipSetting == 0 && autoFlip);

        string args = string.Format(CultureInfo.InvariantCulture,
            "-hide_banner -loglevel error -y -f rawvideo -pix_fmt rgba -s {0}x{1} -use_wallclock_as_timestamps 1 -i - {2}-r {3} -c:v libx264 -preset ultrafast -crf 23 -pix_fmt yuv420p \"{4}\"",
            w, h, flip ? "-vf vflip " : "", fps, path);

        try
        {
            var psi = new ProcessStartInfo(ffmpeg, args)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            _ffmpeg = Process.Start(psi);
            if (_ffmpeg == null)
                throw new InvalidOperationException("Process.Start returned null");
            _ffmpeg.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data))
                    _ffmpegLastLine = e.Data;
            };
            _ffmpeg.BeginErrorReadLine();
            _stdin = _ffmpeg.StandardInput.BaseStream;
        }
        catch (Exception ex)
        {
            LastError = "Video: could not start ffmpeg (" + ffmpeg + "): " + ex.Message + ". Set Recording.FfmpegPath, or clear it to use the downloaded copy.";
            _ffmpeg = null;
            _stdin = null;
            return false;
        }

        EnsureTextures(sw, sh, w, h);
        _ffmpegExe = ffmpeg;
        try
        {
            string stem = Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path));
            _audio = new AudioCapture(stem + ".game.wav", stem + ".mic.wav");
        }
        catch (Exception ex)
        {
            _audio = null;
            Log.Once("Recorder.Audio", ex);
        }
        _ffmpegLastLine = null;
        _writerError = null;
        _writerStop = false;
        lock (_lock)
            _queue.Clear();
        _videoActive = true;
        _nextFrame = Time.unscaledTime;
        _writer = new Thread(WriterLoop) { IsBackground = true, Name = "Twisty video writer" };
        _writer.Start();
        _capture = StartCoroutine(CaptureLoop(fps));
        return true;
    }

    private void EnsureTextures(int sw, int sh, int w, int h)
    {
        if (_full == null || _full.width != sw || _full.height != sh)
        {
            if (_full != null)
                Destroy(_full);
            _full = new RenderTexture(sw, sh, 0, RenderTextureFormat.ARGB32) { name = "TwistyCaptureFull" };
        }
        if (_scaled == null || _scaled.width != w || _scaled.height != h)
        {
            if (_scaled != null)
                Destroy(_scaled);
            _scaled = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32) { name = "TwistyCaptureScaled" };
        }
    }

    private IEnumerator CaptureLoop(int fps)
    {
        var endOfFrame = new WaitForEndOfFrame();
        float step = 1f / Mathf.Max(1, fps);
        while (_videoActive)
        {
            yield return endOfFrame;
            if (!_videoActive || _full == null || _scaled == null)
                break;

            float now = Time.unscaledTime;
            if (now < _nextFrame)
                continue;
            _nextFrame = Mathf.Max(_nextFrame + step, now);

            int queued;
            lock (_lock)
                queued = _queue.Count;
            if (_inFlight >= MaxInFlightReadbacks || queued >= MaxQueuedFrames)
            {
                _dropped++;
                continue;
            }

            try
            {
                if (_fromCamera)
                {
                    RenderTexture? frame = CameraSource?.Frame;
                    if (frame == null)
                        continue;
                    Graphics.Blit(frame, _scaled);
                }
                else
                {
                    // The window can be resized mid-recording; the output size stays fixed.
                    if (_full.width != Screen.width || _full.height != Screen.height)
                        EnsureTextures(Mathf.Max(2, Screen.width), Mathf.Max(2, Screen.height), _scaled.width, _scaled.height);
                    ScreenCapture.CaptureScreenshotIntoRenderTexture(_full);
                    Graphics.Blit(_full, _scaled);
                }
                _inFlight++;
                AsyncGPUReadback.Request(_scaled, 0, TextureFormat.RGBA32, OnReadback);
                // The sound starts with the first picture, so the two line up.
                _audio?.OpenGate();
            }
            catch (Exception ex)
            {
                Log.Once("Recorder.Capture", ex);
                _writerError = "Capture failed: " + ex.Message;
            }
        }
    }

    private void OnReadback(AsyncGPUReadbackRequest req)
    {
        _inFlight--;
        if (!_videoActive || req.hasError)
            return;
        try
        {
            Unity.Collections.NativeArray<byte> data = req.GetData<byte>();
            byte[] buffer;
            lock (_lock)
                buffer = _pool.Count > 0 && _pool.Peek().Length == data.Length ? _pool.Pop() : new byte[data.Length];
            data.CopyTo(buffer);
            lock (_lock)
                _queue.Enqueue(buffer);
            _signal.Set();
        }
        catch (Exception ex)
        {
            Log.Once("Recorder.Readback", ex);
        }
    }

    private void WriterLoop()
    {
        while (true)
        {
            byte[]? frame = null;
            lock (_lock)
            {
                if (_queue.Count > 0)
                    frame = _queue.Dequeue();
            }

            if (frame == null)
            {
                if (_writerStop)
                    return;
                _signal.WaitOne(100);
                continue;
            }

            try
            {
                _stdin?.Write(frame, 0, frame.Length);
            }
            catch (Exception ex)
            {
                _writerError = "Writing to ffmpeg failed: " + (_ffmpegLastLine ?? ex.Message);
                return;
            }

            lock (_lock)
            {
                if (_pool.Count < MaxQueuedFrames)
                    _pool.Push(frame);
            }
        }
    }

    private void StopVideo()
    {
        if (!_videoActive && _ffmpeg == null)
            return;
        _videoActive = false;
        if (_capture != null)
        {
            StopCoroutine(_capture);
            _capture = null;
        }

        // Finish on a background thread: drain queued frames, close stdin so ffmpeg writes the MP4 index, then add
        // the sound.
        Thread? writer = _writer;
        Stream? stdin = _stdin;
        Process? ffmpeg = _ffmpeg;
        AudioCapture? audio = _audio;
        string? exe = _ffmpegExe;
        string? video = LastVideoPath;
        float micVolume = Settings.MicVolume != null ? Mathf.Clamp(Settings.MicVolume.Value, 0.25f, 4f) : 1f;
        _writer = null;
        _stdin = null;
        _ffmpeg = null;
        _audio = null;
        _writerStop = true;
        _signal.Set();
        audio?.Detach();

        Interlocked.Increment(ref _finishing);
        var closer = new Thread(() =>
        {
            bool videoOk = false;
            try
            {
                writer?.Join(5000);
                stdin?.Close();
                if (ffmpeg != null)
                {
                    if (ffmpeg.WaitForExit(20000))
                        videoOk = ffmpeg.ExitCode == 0;
                    else
                        ffmpeg.Kill();
                    ffmpeg.Dispose();
                }
            }
            catch
            {
                // Best effort; the process is gone either way.
            }
            int result = videoOk ? AudioMux.SavedNoSound : AudioMux.Failed;
            try
            {
                if (audio != null)
                {
                    audio.Finish();
                    if (exe != null && video != null)
                        result = AudioMux.Run(exe, video, videoOk, audio, micVolume, _notes);
                }
            }
            catch (Exception ex)
            {
                _notes.Enqueue(new KeyValuePair<bool, string>(false, "Adding the sound failed: " + ex.Message));
            }
            finally
            {
                // The result is published before the count drops, so whoever sees Saving end sees it.
                Interlocked.Exchange(ref _saveResult, result);
                Interlocked.Decrement(ref _finishing);
            }
        }) { IsBackground = true, Name = "Twisty video close" };
        closer.Start();
    }

    // ------------------------------------------------------------------ record button

    /// <summary>Label for a <see cref="Settings.RecordButton"/> value.</summary>
    public static string ButtonName(int b) => HandInput.BindingName(b);

    private void PollRecordButton()
    {
        int binding = Settings.RecordButton != null ? Settings.RecordButton.Value : 0;
        bool down = HandInput.BindingHeld(binding);
        if (down && !_prevButton)
            Toggle();
        _prevButton = down;
    }
}
