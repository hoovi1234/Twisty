using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using BepInEx;
using GorillaLocomotion;
using TMPro;
using Twisty.Config;
using Twisty.Input;
using Twisty.Recording;
using Twisty.UI;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Twisty.HandCam;

/// <summary>
/// A camera you hold: hold X (left hand) or A (right hand) for a second to take it out, hold again to put it away.
/// <para>
/// The device is drawn in the tablet's glass style: a live preview screen, PHOTO and REC, HANDHELD / VLOG, zoom and
/// FLIP, pressed with the other hand's fingertip like the tablet; the holding hand's trigger also takes a photo.
/// HANDHELD holds it above your hand the way the tablet is held, screen toward you, lens where you look. VLOG puts it on the end of a selfie stick, turned to keep you framed
/// with a level horizon. FLIP swaps front and back lens.
/// </para>
/// <para>
/// Photos are JPEGs in <c>BepInEx/Twisty/Photos</c> (GPU readback, encoded off the main thread). REC records video
/// from this camera through the recorder (<see cref="Recorder.CameraSource"/>). The camera sees what the game's own
/// third-person camera sees, so your gorilla shows up in vlog shots; Twisty's UI and the stick are left out unless
/// <c>Camera.ShowTwistyUi</c> is on. Everything here is local: nothing reaches the network.
/// </para>
/// </summary>
public sealed class HandCamera : MonoBehaviour, Recorder.IFrameSource
{
    internal enum Mode { Handheld, Vlog }

    public static HandCamera? Instance { get; private set; }

    public bool IsOpen { get; private set; }
    public bool InLeftHand { get; private set; }
    internal Mode CurrentMode { get; private set; } = Mode.Handheld;
    internal bool Flipped { get; private set; }
    internal string? LastPhotoPath { get; private set; }
    internal int PhotosTaken { get; private set; }

    // ---- device layout (device-local metres; faces look toward -Z, the player) -----------------------------
    private const float W = 0.20f, H = 0.12f, Pad = 0.008f, G = 0.004f;
    private const float ScreenW = 0.138f, ScreenH = ScreenW * 9f / 16f;
    private const float ScreenCx = -W * 0.5f + Pad + ScreenW * 0.5f;
    private const float ScreenCy = H * 0.5f - Pad - ScreenH * 0.5f;
    private const float FrontLensY = H * 0.5f - 0.003f;   // in the strip above the screen
    private const float RearLensX = W * 0.5f - 0.03f, RearLensY = H * 0.5f - 0.025f;

    // ---- behaviour ---------------------------------------------------------------------------------------
    private const float OpenSeconds = 0.15f, CloseSeconds = 0.09f;
    private const float PreviewFps = 30f;
    private const int PreviewWidth = 512, PreviewHeight = 288;
    private const float MinEffectiveScale = 0.8f;
    /// <summary>The device is designed at 0.20 x 0.12 m and shown this much bigger, about the tablet's size.</summary>
    private const float DeviceScale = 1.45f;
    private static readonly float[] s_fovs = { 72f, 58f, 44f, 32f, 22f };

    private GameObject? _root;
    private Transform? _rootT;
    private Transform? _bodyT;
    private Transform? _stickT;
    private Renderer? _screen;
    private Material? _screenMat;
    private Renderer? _flash;
    private TextMeshPro? _modeLabel, _zoomLabel, _recLabel, _status;
    private GlassButton? _photo, _rec, _handheld, _vlog, _flip, _zoomOut, _zoomIn;
    private readonly ButtonPresser _presser = new();

    private Camera? _cam;
    private RenderTexture? _preview;
    private RenderTexture? _video;
    private RenderTexture? _photoRt;
    private float _nextPreview;
    private bool _capturing;

    private AudioSource? _audio;
    private AudioClip? _click;

    private bool _closing;
    private float _animStart;
    private bool _hasSmooth;
    private Vector3 _smoothPos;
    private Quaternion _smoothRot = Quaternion.identity;
    private int _zoom;
    private float _flashUntil;
    private float _statusUntil;
    private int _shownRecSecs = int.MinValue;
    private string? _shownMode;
    private int _shownZoom = -1;
    private int _layoutStamp = -1;

    // hold-to-open, per hand (0 left / X, 1 right / A)
    private readonly float[] _holdStart = { -1f, -1f };
    private readonly bool[] _holdFired = new bool[2];
    private readonly int[] _holdTicks = new int[2];

    private void Awake()
    {
        Instance = this;
        _audio = gameObject.AddComponent<AudioSource>();
        _audio.playOnAwake = false;
        _audio.spatialBlend = 0f;
        _audio.volume = 0.6f;
    }

    private void OnDestroy()
    {
        if (Recorder.CameraSource == (Recorder.IFrameSource)this)
            Recorder.CameraSource = null;
        if (_root != null)
            Destroy(_root);
        if (_cam != null)
            Destroy(_cam.gameObject);
        DestroySafe(_preview);
        DestroySafe(_video);
        DestroySafe(_photoRt);
        DestroySafe(_screenMat);
        DestroySafe(_click);
        if (Instance == this)
            Instance = null;
    }

    private static void DestroySafe(UnityEngine.Object? o)
    {
        if (o != null)
            Destroy(o);
    }

    // ------------------------------------------------------------------ public API

    /// <summary>The camera's current picture, for the recorder. Null while closed.</summary>
    public RenderTexture? Frame => IsOpen && _cam != null ? _cam.targetTexture == _video ? _video : null : null;

    /// <summary>Opens the camera in a hand (or moves it there). The tablet leaves that hand.</summary>
    public void Open(bool leftHand)
    {
        if (!EnsureBuilt())
            return;
        TabletController? tablet = TabletController.Instance;
        if (tablet != null && tablet.IsOpen && tablet.InLeftHand == leftHand)
            tablet.Close();

        bool switching = IsOpen && InLeftHand != leftHand;
        if (IsOpen && !switching && !_closing)
            return;
        IsOpen = true;
        _closing = false;
        InLeftHand = leftHand;
        _animStart = Time.unscaledTime;
        _hasSmooth = false;
        _presser.Reset();
        _root!.SetActive(true);
        Recorder.CameraSource = this;
        HandInput.Haptic(leftHand, 0.3f, 0.06f);
    }

    public void Close()
    {
        if (!IsOpen)
            return;
        Recorder? rec = Recorder.Instance;
        if (rec != null && rec.RecordingFromCamera)
            rec.StopRecording();
        IsOpen = false;
        _closing = _root != null && _root.activeSelf;
        _animStart = Time.unscaledTime;
        _presser.Reset();
        if (_cam != null)
            _cam.enabled = false;
        HandInput.Haptic(InLeftHand, 0.15f, 0.03f);
    }

    /// <summary>Puts the camera away if it is in that hand (the tablet is opening there).</summary>
    internal void CloseIfIn(bool leftHand)
    {
        if (IsOpen && InLeftHand == leftHand)
            Close();
    }

    /// <summary>True while a fingertip is near the open camera, so the laser can step aside.</summary>
    internal bool IsNear(Vector3 world, float margin)
    {
        if (!IsOpen || _bodyT == null || _root == null || !_root.activeInHierarchy)
            return false;
        Vector3 p = _bodyT.InverseTransformPoint(world);
        return Mathf.Abs(p.x) <= W * 0.5f + margin && Mathf.Abs(p.y) <= H * 0.5f + margin && Mathf.Abs(p.z) <= margin + 0.05f;
    }

    // ------------------------------------------------------------------ frame loop

    private void Update()
    {
        try
        {
            HandInput.Poll();
            PollHold(left: true);
            PollHold(left: false);
            if (IsOpen && Settings.CameraTriggerShutter != null && Settings.CameraTriggerShutter.Value && HandInput.TriggerDown(InLeftHand))
                TakePhoto();
        }
        catch (Exception ex)
        {
            Log.Once("HandCamera.Update", ex);
        }
    }

    private void LateUpdate()
    {
        try
        {
            if (_root == null || (!IsOpen && !_closing))
                return;
            if (!Place())
            {
                _root.SetActive(false);
                if (_cam != null)
                    _cam.enabled = false;
                return;
            }
            if (!Animate())
                return;
            if (!IsOpen)
                return;

            bool animDone = Time.unscaledTime - _animStart >= OpenSeconds;
            _presser.Update(_rootT!, HandInput.FingerTip(!InLeftHand), animDone);
            RenderPolicy();
            RefreshUi();
        }
        catch (Exception ex)
        {
            Log.Once("HandCamera.LateUpdate", ex);
        }
    }

    /// <summary>Hold X / A for <c>Camera.HoldSeconds</c>: opens there, closes if it is already there.</summary>
    private void PollHold(bool left)
    {
        int h = left ? 0 : 1;
        bool held = Usable(left) && PrimaryHeld(left);
        if (!held)
        {
            _holdStart[h] = -1f;
            _holdFired[h] = false;
            _holdTicks[h] = 0;
            return;
        }
        float now = Time.unscaledTime;
        if (_holdStart[h] < 0f)
            _holdStart[h] = now;
        if (_holdFired[h])
            return;

        float hold = Settings.CameraHoldSeconds != null ? Mathf.Clamp(Settings.CameraHoldSeconds.Value, 0.3f, 3f) : 1f;
        float t = (now - _holdStart[h]) / hold;
        // Two light ticks on the way, so you can feel it coming.
        if (_holdTicks[h] < 2 && t >= (_holdTicks[h] + 1) / 3f)
        {
            _holdTicks[h]++;
            HandInput.Haptic(left, 0.06f, 0.015f);
        }
        if (t < 1f)
            return;
        _holdFired[h] = true;
        if (IsOpen && InLeftHand == left)
            Close();
        else
            Open(left);
    }

    private static bool PrimaryHeld(bool left)
    {
        ControllerInputPoller? poller = ControllerInputPoller.instance;
        GTPlayer? player = GTPlayer.Instance;
        if (poller == null || (player != null && player.inOverlay))
            return false;
        return left ? poller.leftControllerPrimaryButton : poller.rightControllerPrimaryButton;
    }

    /// <summary>
    /// The camera may use this hand's X / A: it is on, and neither the record button nor Jarvis is bound to it
    /// (they act on press, so they would fire on every hold).
    /// </summary>
    internal static bool Usable(bool left)
    {
        if (Settings.CameraEnabled != null && !Settings.CameraEnabled.Value)
            return false;
        int binding = left ? 1 : 2;
        if (Settings.RecordButton != null && Settings.RecordButton.Value == binding)
            return false;
        return !(Settings.JarvisEnabled != null && Settings.JarvisEnabled.Value && Settings.JarvisButton != null && Settings.JarvisButton.Value == binding);
    }

    // ------------------------------------------------------------------ placement

    private bool Place()
    {
        Transform? controller = HandInput.Controller(InLeftHand);
        Transform? hand = HandInput.HandFollower(InLeftHand);
        Transform? head = HandInput.Head;
        if (controller == null || hand == null || head == null || _rootT == null || _bodyT == null || _stickT == null)
            return false;

        float playerScale = HandInput.PlayerScale;
        float userScale = Settings.TabletScale != null ? Mathf.Clamp(Settings.TabletScale.Value, 0.8f, 2f) : 1f;
        float scale = Mathf.Max(playerScale, MinEffectiveScale);   // stick and lens: the player's size
        float size = Mathf.Max(userScale * playerScale, MinEffectiveScale) * DeviceScale;   // the device: like the tablet
        Vector3 handPos = hand.position;
        Vector3 fwd = controller.forward;
        bool vlog = CurrentMode == Mode.Vlog;

        Vector3 targetPos;
        Quaternion targetRot;
        if (!vlog)
        {
            // Placed like the tablet: just above the hand, level, screen turned to your head, so the lens looks where
            // you look.
            Vector3 towardHead = head.position - handPos;
            towardHead.y = 0f;
            float flat = towardHead.magnitude;
            towardHead = flat > 1e-4f ? towardHead / flat : Vector3.zero;
            targetPos = handPos + Vector3.up * ((H * 0.5f + 0.015f) * size) + towardHead * (0.04f * playerScale);
            Vector3 look = targetPos - head.position;
            targetRot = look.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(look, Vector3.up) : Quaternion.LookRotation(fwd, Vector3.up);
            TabletLayout.SetActive(_stickT.gameObject, false);
        }
        else
        {
            float length = (Settings.CameraStickLength != null ? Mathf.Clamp(Settings.CameraStickLength.Value, 0.3f, 1.5f) : 0.8f) * scale;
            Vector3 tip = handPos + fwd * length;
            TabletLayout.SetActive(_stickT.gameObject, true);
            SelfieStick.Layout(_stickT, handPos, fwd, length, scale);

            // A gimbal on the tip with a level horizon. +Z (the rear lens) points away from your head, so the screen
            // and front lens face you; FLIP points the rear lens along the stick instead. The clamp holds the bottom
            // edge, so the device sits above the tip.
            Vector3 away = Flipped ? fwd : tip - head.position;
            if (away.sqrMagnitude < 1e-6f)
                away = fwd;
            targetRot = Quaternion.LookRotation(away, Vector3.up);
            targetPos = tip + targetRot * Vector3.up * (H * 0.5f * size);
        }

        Transform? frame = ReferenceFrame();
        Vector3 localPos = frame != null ? frame.InverseTransformPoint(targetPos) : targetPos;
        Quaternion localRot = frame != null ? Quaternion.Inverse(frame.rotation) * targetRot : targetRot;
        if (!_hasSmooth)
        {
            _smoothPos = localPos;
            _smoothRot = localRot;
            _hasSmooth = true;
        }
        else
        {
            // The stick end floats a little (a gimbal); the handheld follows like the tablet.
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            _smoothPos = Vector3.Lerp(_smoothPos, localPos, 1f - Mathf.Exp(-(vlog ? 14f : 25f) * dt));
            _smoothRot = Quaternion.Slerp(_smoothRot, localRot, 1f - Mathf.Exp(-(vlog ? 7f : 18f) * dt));
        }
        Vector3 pos = frame != null ? frame.TransformPoint(_smoothPos) : _smoothPos;
        Quaternion rot = frame != null ? frame.rotation * _smoothRot : _smoothRot;
        _bodyT.parent!.SetPositionAndRotation(pos, rot);
        _bodyT.parent.localScale = new Vector3(size, size, size);
        return true;
    }

    private static Transform? ReferenceFrame()
    {
        GTPlayer? player = GTPlayer.Instance;
        if (player == null)
            return null;
        return player.turnParent != null ? player.turnParent.transform : player.transform;
    }

    private bool Animate()
    {
        float elapsed = Time.unscaledTime - _animStart;
        float s;
        if (_closing)
        {
            float t = Mathf.Clamp01(elapsed / CloseSeconds);
            if (t >= 1f)
            {
                _closing = false;
                _bodyT!.localScale = Vector3.one;
                _root!.SetActive(false);
                return false;
            }
            s = Mathf.Lerp(1f, 0.6f, t * t);
        }
        else
        {
            float inv = 1f - Mathf.Clamp01(elapsed / OpenSeconds);
            s = Mathf.Lerp(0.35f, 1f, 1f - inv * inv * inv);
        }
        if (!_root!.activeSelf)
            _root.SetActive(true);
        _bodyT!.localScale = new Vector3(s, s, 1f);
        return true;
    }

    // ------------------------------------------------------------------ the lens camera

    /// <summary>
    /// Aims the lens and decides what it renders this frame: the preview at 30 fps, every frame into the video texture
    /// while REC records from it, and nothing while a photo frame is being taken (that frame owns the camera).
    /// </summary>
    private void RenderPolicy()
    {
        if (_cam == null || _bodyT == null || _capturing)
            return;
        Transform device = _bodyT;
        bool front = (CurrentMode == Mode.Vlog) != Flipped;
        Vector3 lens = front
            ? device.TransformPoint(new Vector3(ScreenCx, FrontLensY, -0.003f))
            : device.TransformPoint(new Vector3(RearLensX, RearLensY, 0.004f));
        Vector3 look = front ? -device.forward : device.forward;
        _cam.transform.SetPositionAndRotation(lens, Quaternion.LookRotation(look, device.up));
        _cam.fieldOfView = s_fovs[_zoom];
        _cam.nearClipPlane = 0.02f * Mathf.Max(HandInput.PlayerScale, 0.1f);
        _cam.cullingMask = CullingMask();

        Recorder? rec = Recorder.Instance;
        bool recording = rec != null && rec.RecordingFromCamera;
        RenderTexture want = recording ? EnsureVideoTexture() : _preview!;
        if (_cam.targetTexture != want)
        {
            _cam.targetTexture = want;
            _screenMat!.SetTexture("_BaseMap", want);
        }
        float now = Time.unscaledTime;
        bool render = recording || now >= _nextPreview;
        if (render && !recording)
            _nextPreview = Mathf.Max(_nextPreview + 1f / PreviewFps, now);
        _cam.enabled = render;

        // Selfie previews are mirrored, like a phone; saved photos and videos are not.
        Vector3 sc = _screen!.transform.localScale;
        float wantX = front ? -ScreenW : ScreenW;
        if (!Mathf.Approximately(sc.x, wantX))
            _screen.transform.localScale = new Vector3(wantX, sc.y, 1f);
    }

    private RenderTexture EnsureVideoTexture()
    {
        int h = (Settings.VideoHeight != null ? Settings.VideoHeight.Value : 720) & ~1;
        int w = Mathf.RoundToInt(h * 16f / 9f) & ~1;
        if (_video == null || _video.width != w || _video.height != h)
        {
            DestroySafe(_video);
            _video = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { name = "TwistyCameraVideo" };
        }
        return _video;
    }

    /// <summary>
    /// What the game's third-person camera sees (so your own gorilla is in the shot), minus what the game hides from
    /// its own camera (<c>LCKHide</c>) and, unless asked for, Twisty's UI layer (which also holds the stick).
    /// </summary>
    private static int CullingMask()
    {
        int mask = ~0;
        GorillaTagger? tagger = GorillaTagger.Instance;
        Camera? third = tagger != null && tagger.thirdPersonCamera != null ? tagger.thirdPersonCamera.GetComponentInChildren<Camera>() : null;
        if (third != null)
            mask = third.cullingMask;
        else if (Camera.main != null)
            mask = Camera.main.cullingMask;
        int hide = LayerMask.NameToLayer("LCKHide");
        if (hide >= 0)
            mask &= ~(1 << hide);
        if (Settings.CameraShowTwistyUi == null || !Settings.CameraShowTwistyUi.Value)
            mask &= ~(1 << GlassTheme.Layer);
        return mask;
    }

    // ------------------------------------------------------------------ photo

    internal void TakePhoto()
    {
        if (!IsOpen || _capturing || _cam == null)
            return;
        StartCoroutine(Photo());
    }

    private IEnumerator Photo()
    {
        _capturing = true;
        int h = Settings.CameraPhotoHeight != null ? Mathf.Clamp(Settings.CameraPhotoHeight.Value, 360, 2160) : 1080;
        int w = Mathf.RoundToInt(h * 16f / 9f);
        if (_photoRt == null || _photoRt.width != w || _photoRt.height != h)
        {
            DestroySafe(_photoRt);
            _photoRt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { name = "TwistyCameraPhoto" };
        }

        RenderTexture? before = _cam!.targetTexture;
        _cam.targetTexture = _photoRt;
        _cam.enabled = true;
        yield return new WaitForEndOfFrame();
        _cam.targetTexture = before;
        _capturing = false;

        Flash();
        AsyncGPUReadbackRequest req = AsyncGPUReadback.Request(_photoRt, 0, TextureFormat.RGBA32);
        while (!req.done)
            yield return null;
        if (req.hasError)
        {
            Status("PHOTO FAILED");
            yield break;
        }

        byte[] pixels = req.GetData<byte>().ToArray();
        string folder = PhotoFolder;
        string path = Path.Combine(folder, "twisty-photo-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff", CultureInfo.InvariantCulture) + ".jpg");
        Task save = Task.Run(() =>
        {
            byte[] jpg = ImageConversion.EncodeArrayToJPG(pixels, GraphicsFormat.R8G8B8A8_UNorm, (uint)w, (uint)h, 0, 92);
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(path, jpg);
        });
        while (!save.IsCompleted)
            yield return null;
        if (save.IsFaulted)
        {
            Log.Warn("[Camera] photo not saved: " + save.Exception?.GetBaseException().Message);
            Status("SAVE FAILED");
            yield break;
        }
        LastPhotoPath = path;
        PhotosTaken++;
        Status("SAVED #" + PhotosTaken.ToString(CultureInfo.InvariantCulture));
    }

    internal static string PhotoFolder
    {
        get
        {
            string own = Settings.CameraFolder != null ? Settings.CameraFolder.Value.Trim() : "";
            return own.Length > 0 ? own : Path.Combine(Paths.BepInExRootPath, "Twisty", "Photos");
        }
    }

    private void Flash()
    {
        _flashUntil = Time.unscaledTime + 0.25f;
        HandInput.Haptic(InLeftHand, 0.35f, 0.05f);
        if (_audio != null && Click() is AudioClip clip)
            _audio.PlayOneShot(clip);
    }

    /// <summary>A short two-part shutter click, synthesised once.</summary>
    private AudioClip? Click()
    {
        if (_click != null)
            return _click;
        const int rate = 44100;
        int n = rate * 12 / 100;
        var samples = new float[n];
        var rng = new System.Random(7);
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)rate;
            float env = Mathf.Exp(-t * 160f) + 0.7f * (t > 0.055f ? Mathf.Exp(-(t - 0.055f) * 220f) : 0f);
            samples[i] = ((float)rng.NextDouble() * 2f - 1f) * env * 0.8f;
        }
        int read = 0;
        _click = AudioClip.Create("TwistyShutter", n, 1, rate, false, data =>
        {
            for (int i = 0; i < data.Length; i++)
                data[i] = read < samples.Length ? samples[read++] : 0f;
        });
        return _click;
    }

    // ------------------------------------------------------------------ buttons

    private void ToggleRecording()
    {
        Recorder? rec = Recorder.Instance;
        if (rec == null)
            return;
        if (rec.RecordingFromCamera)
        {
            rec.StopRecording();
            Status("VIDEO SAVED");
            return;
        }
        if (rec.IsRecording)
        {
            Status("SCREEN REC IS ON");
            return;
        }
        Recorder.CameraSource = this;
        rec.StartRecording(fromCamera: true);
        if (!rec.IsRecording)
        {
            Status("REC FAILED (F2)");
            Log.Warn("[Camera] recording did not start: " + rec.LastError);
        }
    }

    private void SetMode(Mode mode)
    {
        if (CurrentMode == mode)
            return;
        CurrentMode = mode;
        _hasSmooth = false;
    }

    private void StepZoom(int dir) => _zoom = Mathf.Clamp(_zoom + dir, 0, s_fovs.Length - 1);

    private void Status(string text)
    {
        if (_status == null)
            return;
        _status.SetText(text);
        _statusUntil = Time.unscaledTime + 1.6f;
    }

    private void RefreshUi()
    {
        float now = Time.unscaledTime;
        bool vlog = CurrentMode == Mode.Vlog;
        int stamp = (vlog ? 1 : 0) | (Flipped ? 2 : 0);
        if (stamp != _layoutStamp)
        {
            _layoutStamp = stamp;
            _handheld!.Toggled = !vlog;
            _vlog!.Toggled = vlog;
            _flip!.Toggled = Flipped;
        }

        string mode = vlog ? (Flipped ? "VLOG / POV" : "VLOG") : (Flipped ? "SELFIE" : "PHOTO");
        if (!ReferenceEquals(mode, _shownMode))
        {
            _shownMode = mode;
            _modeLabel!.SetText(mode);
        }
        if (_zoom != _shownZoom)
        {
            _shownZoom = _zoom;
            float factor = Mathf.Tan(s_fovs[0] * 0.5f * Mathf.Deg2Rad) / Mathf.Tan(s_fovs[_zoom] * 0.5f * Mathf.Deg2Rad);
            _zoomLabel!.SetText("{0:1}x", factor);
            _zoomOut!.Interactable = _zoom > 0;
            _zoomIn!.Interactable = _zoom < s_fovs.Length - 1;
        }

        Recorder? rec = Recorder.Instance;
        int secs = rec != null && rec.RecordingFromCamera ? (int)(now - rec.StartedAt) : -1;
        if (secs != _shownRecSecs)
        {
            _shownRecSecs = secs;
            _rec!.Toggled = secs >= 0;
            if (secs >= 0)
                _recLabel!.SetText("REC {0}:{1:00}", secs / 60, secs % 60);
            else
                _recLabel!.SetText("");
        }

        TabletLayout.SetActive(_status!.gameObject, now < _statusUntil);
        bool flashing = now < _flashUntil;
        TabletLayout.SetActive(_flash!.gameObject, flashing);
        if (flashing)
            GlassTheme.TintDot(_flash, new Color(1f, 1f, 1f, Mathf.Clamp01((_flashUntil - now) / 0.25f) * 0.85f));
    }

    // ------------------------------------------------------------------ building

    private bool EnsureBuilt()
    {
        if (_root != null)
            return true;
        if (!GlassTheme.TryInit())
            return false;
        try
        {
            Build();
            return true;
        }
        catch (Exception ex)
        {
            Log.Once("HandCamera.Build", ex);
            if (_root != null)
                Destroy(_root);
            _root = null;
            return false;
        }
    }

    private void Build()
    {
        _root = new GameObject("TwistyCamera");
        DontDestroyOnLoad(_root);
        _rootT = _root.transform;
        _root.AddComponent<TabletBand>();

        // Placement moves "Device"; the open animation scales "Body" inside it.
        var device = new GameObject("Device").transform;
        device.SetParent(_rootT, false);
        var body = new GameObject("Body").transform;
        body.SetParent(device, false);
        _bodyT = body;

        Transform shell = UIKit.Panel(body, "Shell", Vector3.zero, new Vector2(W, H), GlassTone.Base, 0.016f).transform;

        // Screen: a dark frame, the live picture, a flash, and overlay text (text draws over the picture).
        Transform frame = UIKit.Panel(shell, "Frame", new Vector3(ScreenCx, ScreenCy, TabletLayout.ZContent),
            new Vector2(ScreenW + 0.005f, ScreenH + 0.005f), GlassTone.Dark, 0.006f).transform;
        _preview = new RenderTexture(PreviewWidth, PreviewHeight, 24, RenderTextureFormat.ARGB32) { name = "TwistyCameraPreview" };
        _screenMat = GlassTheme.CreateScreenMaterial(_preview, 1);
        _screen = Quad(frame, "Picture", ScreenW, ScreenH, -0.0006f);
        _screen.sharedMaterial = _screenMat;
        _flash = Quad(frame, "Flash", ScreenW, ScreenH, -0.0009f);
        _flash.sharedMaterial = GlassTheme.SolidWhite(1);
        _flash.gameObject.SetActive(false);

        float l = -ScreenW * 0.5f + 0.004f, top = ScreenH * 0.5f - 0.006f, bottom = -ScreenH * 0.5f + 0.006f;
        _modeLabel = TabletLayout.Text(frame, "Mode", l, top, 0.06f, 0.010f, 0.45f, TextAlignmentOptions.Left, GlassTheme.Text);
        _zoomLabel = TabletLayout.Text(frame, "Zoom", ScreenW * 0.5f - 0.004f - 0.03f, top, 0.03f, 0.010f, 0.45f, TextAlignmentOptions.Right, GlassTheme.Text);
        _recLabel = TabletLayout.Text(frame, "Rec", l, bottom, 0.06f, 0.010f, 0.45f, TextAlignmentOptions.Left, GlassTheme.Bad);
        _status = TabletLayout.Text(frame, "Status", -0.045f, 0f, 0.09f, 0.012f, 0.6f, TextAlignmentOptions.Center, GlassTheme.Text);
        _status.gameObject.SetActive(false);

        // Right column: PHOTO (large) and REC.
        float colL = ScreenCx + ScreenW * 0.5f + 0.006f, colR = W * 0.5f - Pad, colW = colR - colL, colX = (colL + colR) * 0.5f;
        float screenTop = ScreenCy + ScreenH * 0.5f;
        _photo = TabletLayout.Button(shell, "Photo", "PHOTO", colX, screenTop - 0.021f, colW, 0.042f, TakePhoto, 0.55f, GlassTone.Accent);
        _rec = TabletLayout.Button(shell, "Rec", "REC", colX, screenTop - 0.042f - G - 0.013f, colW, 0.026f, ToggleRecording, 0.55f);

        // Bottom row: HANDHELD | VLOG, zoom - +, FLIP.
        float rowY = ScreenCy - ScreenH * 0.5f - 0.006f - 0.011f, rowH = 0.022f, x = -W * 0.5f + Pad;
        _handheld = TabletLayout.Button(shell, "Handheld", "HANDHELD", x + 0.025f, rowY, 0.050f, rowH, () => SetMode(Mode.Handheld), 0.45f);
        x += 0.050f + G;
        _vlog = TabletLayout.Button(shell, "Vlog", "VLOG", x + 0.019f, rowY, 0.038f, rowH, () => SetMode(Mode.Vlog), 0.45f);
        x += 0.038f + 0.008f;
        _zoomOut = TabletLayout.Button(shell, "ZoomOut", "-", x + 0.011f, rowY, 0.022f, rowH, () => StepZoom(-1), 0.9f);
        x += 0.022f + G;
        _zoomIn = TabletLayout.Button(shell, "ZoomIn", "+", x + 0.011f, rowY, 0.022f, rowH, () => StepZoom(+1), 0.9f);
        x += 0.022f + 0.008f;
        _flip = TabletLayout.Button(shell, "Flip", "FLIP", (x + W * 0.5f - Pad) * 0.5f, rowY, W * 0.5f - Pad - x, rowH, () => Flipped = !Flipped, 0.45f);

        // Lenses: a small front one above the screen, a big rear one on the back.
        UIKit.Dot(shell, "FrontLens", new Vector3(ScreenCx, FrontLensY, TabletLayout.ZContent), 0.004f, new Color(0.05f, 0.05f, 0.07f, 1f));
        var back = new GameObject("Back").transform;
        back.SetParent(shell, false);
        back.localRotation = Quaternion.Euler(0f, 180f, 0f);
        back.localPosition = new Vector3(0f, 0f, 0.001f);
        // The back faces away, so its x runs the other way.
        UIKit.Dot(back, "LensRing", new Vector3(-RearLensX, RearLensY, 0f), 0.034f, new Color(0.18f, 0.18f, 0.2f, 1f));
        UIKit.Dot(back, "Lens", new Vector3(-RearLensX, RearLensY, -0.001f), 0.022f, new Color(0.03f, 0.03f, 0.05f, 1f));

        _stickT = SelfieStick.Build(_rootT);
        _stickT.gameObject.SetActive(false);

        var camGo = new GameObject("TwistyCameraLens");
        DontDestroyOnLoad(camGo);
        _cam = camGo.AddComponent<Camera>();
        if (Camera.main != null)
            _cam.CopyFrom(Camera.main);
        _cam.enabled = false;
        _cam.stereoTargetEye = StereoTargetEyeMask.None;
        _cam.ResetProjectionMatrix();
        _cam.ResetWorldToCameraMatrix();
        _cam.ResetCullingMatrix();
        _cam.rect = new Rect(0f, 0f, 1f, 1f);
        _cam.aspect = 16f / 9f;
        _cam.targetTexture = _preview;

        _root.SetActive(false);
    }

    private static MeshRenderer Quad(Transform parent, string name, float w, float h, float z)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = new Vector3(0f, 0f, z);
        go.transform.localScale = new Vector3(w, h, 1f);
        go.AddComponent<MeshFilter>().sharedMesh = GlassTheme.Quad;
        MeshRenderer r = go.AddComponent<MeshRenderer>();
        GlassTheme.Configure(r);
        return r;
    }
}
