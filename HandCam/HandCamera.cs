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
/// A camera you set up in the world: hold X (left hand) or A (right hand) for a second and it appears in front of you;
/// hold again to put it away (or, if it is far away, to bring it back).
/// <para>
/// The device is drawn in the tablet's glass style: a live preview screen on the left with FLIP (back or front lens)
/// under it, SMOOTH and FOV steppers, REC and PHOTO on the right, and a handle on each side. Squeeze grip on a handle to carry it (one hand, or both for a
/// steadier hold); let go and it stays where it is. Buttons are pressed with a fingertip like the tablet, and the
/// trigger of a hand holding a handle also takes a photo. SMOOTH eases the lens's motion so handheld shots don't shake.
/// </para>
/// <para>
/// Photos are JPEGs in <c>BepInEx/Twisty/Photos</c> (GPU readback, encoded off the main thread). REC records video
/// from this camera through the recorder (<see cref="Recorder.CameraSource"/>). The camera sees what the game's own
/// third-person camera sees, so your gorilla shows up in shots; Twisty's UI is left out unless
/// <c>Camera.ShowTwistyUi</c> is on. Everything here is local: nothing reaches the network.
/// </para>
/// </summary>
public sealed class HandCamera : MonoBehaviour, Recorder.IFrameSource
{
    public static HandCamera? Instance { get; private set; }

    public bool IsOpen { get; private set; }
    internal string? LastPhotoPath { get; private set; }
    internal int PhotosTaken { get; private set; }
    /// <summary>True when the front lens (above the screen, facing whoever looks at the screen) is in use.</summary>
    internal bool Flipped { get; private set; }

    // ---- device layout (device-local metres; faces look toward -Z, the player; the lens looks along +Z) ------
    private const float W = 0.24f, H = 0.12f, Pad = 0.008f, G = 0.004f;
    private const float ScreenW = 0.14f, ScreenH = ScreenW * 9f / 16f;
    private const float ScreenCx = -W * 0.5f + Pad + ScreenW * 0.5f;
    private const float ScreenCy = H * 0.5f - Pad - ScreenH * 0.5f;
    private const float FrontLensY = H * 0.5f - 0.0028f;   // in the strip above the screen
    private const float HandleGap = 0.026f, HandleBarW = 0.024f, HandleH = 0.105f, HandleY = -0.004f;
    private const float HandleX = W * 0.5f + HandleGap + HandleBarW * 0.5f;
    private const float Outer = HandleX + HandleBarW * 0.5f;
    // How close a hand must be to a handle to grab it (device-local).
    private const float GrabMarginXY = 0.035f, GrabMarginZ = 0.07f;

    // ---- behaviour ---------------------------------------------------------------------------------------
    private const float OpenSeconds = 0.15f, CloseSeconds = 0.09f;
    private const float PreviewFps = 30f;
    private const int PreviewWidth = 512, PreviewHeight = 288;
    private const float MinEffectiveScale = 0.8f;
    /// <summary>The device is designed at 0.24 x 0.12 m (handles excluded) and shown this much bigger.</summary>
    private const float DeviceScale = 1.3f;
    private const int FovStep = 10, FovMin = 20, FovMax = 110, SmoothMax = 5;
    /// <summary>Lens rotation easing per SMOOTH level (1/s; 0 = none). Position eases twice as fast.</summary>
    private static readonly float[] s_smoothRates = { 0f, 20f, 12f, 7f, 4f, 2.2f };

    private GameObject? _root;
    private Transform? _rootT;
    private Transform? _deviceT;
    private Transform? _bodyT;
    private Renderer? _screen;
    private Material? _screenMat;
    private Renderer? _flash;
    private GameObject? _recDot;
    private TextMeshPro? _recTime, _info, _smoothValue, _fovValue;
    private GlassButton? _photo, _rec, _flip, _smoothDown, _smoothUp, _fovDown, _fovUp;
    private readonly GameObject?[] _handles = new GameObject?[2];
    private readonly GlassTone[] _handleTone = { GlassTone.Raised, GlassTone.Raised };
    private readonly ButtonPresser[] _pressers = { new(), new() };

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
    private Vector3 _pos;
    private Quaternion _rot = Quaternion.identity;
    private bool _hasLens;
    private Vector3 _lensPos;
    private Quaternion _lensRot = Quaternion.identity;
    private float _flashUntil;
    private float _statusUntil;
    private bool _statusShown = true;
    private int _shownRecSecs = int.MinValue;
    private int _shownSmooth = -1, _shownFov = -1;
    private int _shownFfmpeg = -1;
    private bool _ffmpegBusy;

    // per hand (0 left, 1 right)
    private readonly float[] _holdStart = { -1f, -1f };
    private readonly bool[] _holdFired = new bool[2];
    private readonly int[] _holdTicks = new int[2];
    private readonly bool[] _gripPrev = new bool[2];
    private readonly bool[] _grab = new bool[2];
    private readonly int[] _grabSide = new int[2];   // which handle: 0 left, 1 right
    private readonly int[] _near = { -1, -1 };      // the handle a free hand is near, or -1
    private Vector3 _grabPos;                        // device pose in the grab frame
    private Quaternion _grabRot = Quaternion.identity;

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
    public RenderTexture? Frame => IsOpen && _cam != null && _cam.targetTexture == _video ? _video : null;

    /// <summary>Takes out the camera in front of you (or brings it back there).</summary>
    public void Open(bool fromLeft)
    {
        if (!EnsureBuilt() || !SpawnPose(out _pos, out _rot))
            return;
        IsOpen = true;
        _closing = false;
        _animStart = Time.unscaledTime;
        _hasLens = false;
        ReleaseAll();
        _root!.SetActive(true);
        Recorder.CameraSource = this;
        HandInput.Haptic(fromLeft, 0.3f, 0.06f);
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
        ReleaseAll();
        if (_cam != null)
            _cam.enabled = false;
    }

    /// <summary>True while that hand holds a handle (its laser steps aside and its trigger is the shutter).</summary>
    internal bool IsHeldBy(bool left) => IsOpen && _grab[left ? 0 : 1];

    /// <summary>True while a point is near the open camera, so the laser can step aside.</summary>
    internal bool IsNear(Vector3 world, float margin)
    {
        if (!IsOpen || _bodyT == null || _root == null || !_root.activeInHierarchy)
            return false;
        Vector3 p = _bodyT.InverseTransformPoint(world);
        return Mathf.Abs(p.x) <= Outer + margin && Mathf.Abs(p.y) <= H * 0.5f + margin && Mathf.Abs(p.z) <= margin + 0.05f;
    }

    // ------------------------------------------------------------------ frame loop

    private void Update()
    {
        try
        {
            HandInput.Poll();
            PollHold(left: true);
            PollHold(left: false);
            PollGrab(left: true);
            PollGrab(left: false);
            if (IsOpen && Settings.CameraTriggerShutter != null && Settings.CameraTriggerShutter.Value
                && ((_grab[0] && HandInput.TriggerDown(true)) || (_grab[1] && HandInput.TriggerDown(false))))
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
            for (int h = 0; h < 2; h++)
                _pressers[h].Update(_rootT!, _grab[h] ? null : HandInput.FingerTip(h == 0), animDone);
            UpdateHandles();
            RenderPolicy();
            RefreshUi();
        }
        catch (Exception ex)
        {
            Log.Once("HandCamera.LateUpdate", ex);
        }
    }

    /// <summary>
    /// Hold X / A for <c>Camera.HoldSeconds</c>: takes the camera out in front of you; if it is out, brings it back when
    /// it is far away or behind you, else puts it away.
    /// </summary>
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
        if (!IsOpen || _closing || OutOfReach())
            Open(left);
        else
        {
            Close();
            HandInput.Haptic(left, 0.15f, 0.03f);
        }
    }

    private bool OutOfReach()
    {
        Transform? head = HandInput.Head;
        if (head == null)
            return false;
        Vector3 d = _pos - head.position;
        float reach = 1.2f * Mathf.Max(HandInput.PlayerScale, 0.3f);
        if (d.sqrMagnitude > reach * reach)
            return true;
        Vector3 fwd = head.forward;
        fwd.y = 0f;
        d.y = 0f;
        return fwd.sqrMagnitude > 1e-6f && d.sqrMagnitude > 1e-6f && Vector3.Dot(fwd.normalized, d.normalized) < 0.2f;
    }

    private static bool PrimaryHeld(bool left)
    {
        ControllerInputPoller? poller = ControllerInputPoller.instance;
        GTPlayer? player = GTPlayer.Instance;
        if (poller == null || (player != null && player.inOverlay))
            return false;
        return left ? poller.leftControllerPrimaryButton : poller.rightControllerPrimaryButton;
    }

    private static bool GripHeld(bool left)
    {
        ControllerInputPoller? poller = ControllerInputPoller.instance;
        GTPlayer? player = GTPlayer.Instance;
        if (poller == null || (player != null && player.inOverlay))
            return false;
        return left ? poller.leftGrab : poller.rightGrab;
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

    // ------------------------------------------------------------------ grabbing

    /// <summary>Grip on a handle picks the camera up; releasing grip lets go, and it stays where it is.</summary>
    private void PollGrab(bool left)
    {
        int h = left ? 0 : 1;
        bool grip = GripHeld(left);
        bool pressed = grip && !_gripPrev[h];
        _gripPrev[h] = grip;
        _near[h] = -1;
        if (!IsOpen || _closing || _bodyT == null || Time.unscaledTime - _animStart < OpenSeconds)
            return;

        if (_grab[h])
        {
            if (grip)
                return;
            _grab[h] = false;
            Regrab();
            HandInput.Haptic(left, 0.1f, 0.02f);
            return;
        }

        int side = NearHandle(left);
        _near[h] = side;
        if (!pressed || side < 0)
            return;
        _grab[h] = true;
        _grabSide[h] = side;
        _pressers[h].Reset();
        Regrab();
        HandInput.Haptic(left, 0.3f, 0.04f);
    }

    /// <summary>The handle (0 left, 1 right) this hand is close enough to grab, or -1.</summary>
    private int NearHandle(bool left)
    {
        Transform? hand = HandInput.HandFollower(left);
        if (hand == null || _bodyT == null)
            return -1;
        Vector3 p = _bodyT.InverseTransformPoint(hand.position);
        if (Mathf.Abs(p.y - HandleY) > HandleH * 0.5f + GrabMarginXY || Mathf.Abs(p.z) > GrabMarginZ)
            return -1;
        float reach = HandleBarW * 0.5f + GrabMarginXY;
        if (Mathf.Abs(p.x + HandleX) <= reach)
            return 0;
        return Mathf.Abs(p.x - HandleX) <= reach ? 1 : -1;
    }

    /// <summary>Remembers where the device sits in the current grab frame, so it doesn't jump when hands change.</summary>
    private void Regrab()
    {
        if (!GrabFrame(out Vector3 pos, out Quaternion rot))
            return;
        Quaternion inv = Quaternion.Inverse(rot);
        _grabPos = inv * (_pos - pos);
        _grabRot = inv * _rot;
    }

    /// <summary>
    /// One hand: that controller. Both hands: between them, turned by the line from left to right hand and their
    /// average "up", so two hands hold it steady and tilt it by raising one side.
    /// </summary>
    private bool GrabFrame(out Vector3 pos, out Quaternion rot)
    {
        pos = Vector3.zero;
        rot = Quaternion.identity;
        Transform? l = _grab[0] ? HandInput.Controller(true) : null;
        Transform? r = _grab[1] ? HandInput.Controller(false) : null;
        if (l != null && r != null)
        {
            Vector3 x = r.position - l.position;
            if (x.sqrMagnitude > 1e-6f)
            {
                x.Normalize();
                Vector3 up = l.up + r.up;
                up -= x * Vector3.Dot(up, x);
                if (up.sqrMagnitude < 1e-6f)
                    up = Vector3.up - x * Vector3.Dot(Vector3.up, x);
                if (up.sqrMagnitude > 1e-6f)
                {
                    pos = (l.position + r.position) * 0.5f;
                    rot = Quaternion.LookRotation(Vector3.Cross(x, up.normalized), up);
                    return true;
                }
            }
        }
        Transform? one = l != null ? l : r;
        if (one == null)
            return false;
        pos = one.position;
        rot = one.rotation;
        return true;
    }

    private void ReleaseAll()
    {
        for (int h = 0; h < 2; h++)
        {
            _grab[h] = false;
            _near[h] = -1;
            _pressers[h].Reset();
        }
    }

    // ------------------------------------------------------------------ placement

    /// <summary>In front of your head, a little below eye level, screen toward you, lens where you look.</summary>
    private static bool SpawnPose(out Vector3 pos, out Quaternion rot)
    {
        pos = Vector3.zero;
        rot = Quaternion.identity;
        Transform? head = HandInput.Head;
        if (head == null)
            return false;
        float scale = Mathf.Max(HandInput.PlayerScale, 0.3f);
        Vector3 fwd = head.forward;
        fwd.y = 0f;
        fwd = fwd.sqrMagnitude > 1e-6f ? fwd.normalized : Vector3.forward;
        pos = head.position + fwd * (0.45f * scale) + Vector3.down * (0.12f * scale);
        rot = Quaternion.LookRotation(pos - head.position, Vector3.up);
        return true;
    }

    private bool Place()
    {
        if (_deviceT == null)
            return false;
        if ((_grab[0] || _grab[1]) && GrabFrame(out Vector3 pos, out Quaternion rot))
        {
            _pos = pos + rot * _grabPos;
            _rot = rot * _grabRot;
        }
        float playerScale = HandInput.PlayerScale;
        float userScale = Settings.TabletScale != null ? Mathf.Clamp(Settings.TabletScale.Value, 0.8f, 2f) : 1f;
        float size = Mathf.Max(userScale * playerScale, MinEffectiveScale) * DeviceScale;
        _deviceT.SetPositionAndRotation(_pos, _rot);
        _deviceT.localScale = new Vector3(size, size, size);
        return true;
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

    /// <summary>Handle tones: accent while held, hover while a free hand is close enough to grab.</summary>
    private void UpdateHandles()
    {
        for (int side = 0; side < 2; side++)
        {
            GlassTone tone = GlassTone.Raised;
            for (int h = 0; h < 2; h++)
            {
                if (_grab[h] && _grabSide[h] == side)
                    tone = GlassTone.Accent;
                else if (tone == GlassTone.Raised && !_grab[h] && _near[h] == side)
                    tone = GlassTone.Hover;
            }
            if (tone == _handleTone[side] || _handles[side] == null)
                continue;
            if (tone == GlassTone.Hover && _handleTone[side] == GlassTone.Raised)
                HandInput.Haptic(_near[0] == side, 0.05f, 0.01f);
            _handleTone[side] = tone;
            UIKit.SetPanelTone(_handles[side]!, tone);
        }
    }

    // ------------------------------------------------------------------ the lens camera

    private static int SmoothLevel => Settings.CameraSmooth != null ? Mathf.Clamp(Settings.CameraSmooth.Value, 0, SmoothMax) : 2;

    private static int Fov => Settings.CameraFov != null ? Mathf.Clamp(Settings.CameraFov.Value, FovMin, FovMax) : 70;

    /// <summary>
    /// Aims the lens (eased by SMOOTH) and decides what it renders this frame: the preview at 30 fps, every frame into
    /// the video texture while REC records from it, and nothing while a photo frame is being taken (that frame owns
    /// the camera).
    /// </summary>
    private void RenderPolicy()
    {
        if (_cam == null || _bodyT == null || _capturing)
            return;
        Vector3 lens = Flipped
            ? _bodyT.TransformPoint(new Vector3(ScreenCx, FrontLensY, -0.003f))
            : _bodyT.TransformPoint(new Vector3(ScreenCx, ScreenCy, 0.004f));
        Quaternion look = Quaternion.LookRotation(Flipped ? -_bodyT.forward : _bodyT.forward, _bodyT.up);
        float rate = s_smoothRates[SmoothLevel];
        if (!_hasLens || rate <= 0f)
        {
            _lensPos = lens;
            _lensRot = look;
            _hasLens = true;
        }
        else
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            _lensPos = Vector3.Lerp(_lensPos, lens, 1f - Mathf.Exp(-rate * 2f * dt));
            _lensRot = Quaternion.Slerp(_lensRot, look, 1f - Mathf.Exp(-rate * dt));
        }
        _cam.transform.SetPositionAndRotation(_lensPos, _lensRot);
        _cam.fieldOfView = Fov;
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

        // The front lens's preview is mirrored, like a phone selfie; saved photos and videos are not.
        Vector3 sc = _screen!.transform.localScale;
        float wantX = Flipped ? -ScreenW : ScreenW;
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
    /// its own camera (<c>LCKHide</c>) and, unless asked for, Twisty's UI layer.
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
        Status("PHOTO SAVED");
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
        for (int h = 0; h < 2; h++)
        {
            if (_grab[h])
                HandInput.Haptic(h == 0, 0.35f, 0.05f);
        }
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
        if (FfmpegSetup.Busy)
            return;   // the info line shows the download
        Recorder.CameraSource = this;
        rec.StartRecording(fromCamera: true);
        if (!rec.IsRecording && !FfmpegSetup.Busy)
        {
            Status("REC FAILED (SEE F2)");
            Log.Warn("[Camera] recording did not start: " + rec.LastError);
        }
    }

    private void Flip()
    {
        Flipped = !Flipped;
        _hasLens = false;
        _flip!.Toggled = Flipped;
    }

    private static void StepSmooth(int dir)
    {
        if (Settings.CameraSmooth != null)
            Settings.CameraSmooth.Value = Mathf.Clamp(SmoothLevel + dir, 0, SmoothMax);
    }

    private static void StepFov(int dir)
    {
        if (Settings.CameraFov != null)
            Settings.CameraFov.Value = Mathf.Clamp(Fov + dir * FovStep, FovMin, FovMax);
    }

    private void Status(string text)
    {
        if (_info == null)
            return;
        _info.SetText(text);
        TabletLayout.SetColor(_info, GlassTheme.Text);
        _statusUntil = Time.unscaledTime + 1.6f;
        _statusShown = true;
    }

    private void RefreshUi()
    {
        float now = Time.unscaledTime;
        if (FfmpegSetup.Busy)
        {
            // REC is waiting for the one-time ffmpeg download.
            int pct = FfmpegSetup.Current == FfmpegSetup.State.Unpacking ? 101 : (int)(FfmpegSetup.Progress * 100f);
            if (pct != _shownFfmpeg)
            {
                _shownFfmpeg = pct;
                if (pct > 100)
                    _info!.SetText("UNPACKING FFMPEG");
                else
                    _info!.SetText("GETTING FFMPEG {0}%", pct);
                TabletLayout.SetColor(_info, GlassTheme.Text);
            }
            _ffmpegBusy = true;
            _statusShown = true;
            _statusUntil = now;
        }
        else if (_ffmpegBusy)
        {
            _ffmpegBusy = false;
            _shownFfmpeg = -1;
            Status(FfmpegSetup.Current == FfmpegSetup.State.Ready ? "FFMPEG READY: PRESS REC" : "FFMPEG FAILED (SEE F2)");
        }
        else if (_statusShown && now >= _statusUntil)
        {
            _statusShown = false;
            _info!.SetText("GRIP A HANDLE TO MOVE");
            TabletLayout.SetColor(_info, GlassTheme.TextDim);
        }

        int smooth = SmoothLevel;
        if (smooth != _shownSmooth)
        {
            _shownSmooth = smooth;
            if (smooth == 0)
                _smoothValue!.SetText("OFF");
            else
                _smoothValue!.SetText("{0}", smooth);
            _smoothDown!.Interactable = smooth > 0;
            _smoothUp!.Interactable = smooth < SmoothMax;
        }
        int fov = Fov;
        if (fov != _shownFov)
        {
            _shownFov = fov;
            _fovValue!.SetText("{0}", fov);
            _fovDown!.Interactable = fov > FovMin;
            _fovUp!.Interactable = fov < FovMax;
        }

        Recorder? rec = Recorder.Instance;
        int secs = rec != null && rec.RecordingFromCamera ? (int)(now - rec.StartedAt) : -1;
        if (secs != _shownRecSecs)
        {
            _shownRecSecs = secs;
            _rec!.Toggled = secs >= 0;
            _rec.SetLabel(secs >= 0 ? "STOP" : "REC");
            TabletLayout.SetActive(_recTime!.gameObject, secs >= 0);
            if (secs >= 0)
                _recTime.SetText("{0}:{1:00}", secs / 60, secs % 60);
        }
        TabletLayout.SetActive(_recDot!, secs >= 0 && (now - (rec != null ? rec.StartedAt : 0f)) % 1f < 0.6f);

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
        _deviceT = new GameObject("Device").transform;
        _deviceT.SetParent(_rootT, false);
        var body = new GameObject("Body").transform;
        body.SetParent(_deviceT, false);
        _bodyT = body;

        // Handles first, so the shell draws over the ends of their arms.
        for (int side = 0; side < 2; side++)
        {
            float s = side == 0 ? -1f : 1f;
            float armX = s * (W * 0.5f + HandleGap * 0.5f), armH = 0.014f, armY = HandleH * 0.5f - 0.014f;
            UIKit.Panel(body, "HandleArmTop" + side, new Vector3(armX, HandleY + armY, 0f), new Vector2(HandleGap + 0.008f, armH), GlassTone.Base, 0.005f);
            UIKit.Panel(body, "HandleArmBottom" + side, new Vector3(armX, HandleY - armY, 0f), new Vector2(HandleGap + 0.008f, armH), GlassTone.Base, 0.005f);
            _handles[side] = UIKit.Panel(body, "Handle" + side, new Vector3(s * HandleX, HandleY, 0f), new Vector2(HandleBarW, HandleH), GlassTone.Raised, 0.011f);
            _handleTone[side] = GlassTone.Raised;
        }

        Transform shell = UIKit.Panel(body, "Shell", Vector3.zero, new Vector2(W, H), GlassTone.Base, 0.016f).transform;

        // Screen: a dark frame, the live picture, a flash, and the recording dot and time over the picture.
        Transform frame = UIKit.Panel(shell, "Frame", new Vector3(ScreenCx, ScreenCy, TabletLayout.ZContent),
            new Vector2(ScreenW + 0.005f, ScreenH + 0.005f), GlassTone.Dark, 0.006f).transform;
        _preview = new RenderTexture(PreviewWidth, PreviewHeight, 24, RenderTextureFormat.ARGB32) { name = "TwistyCameraPreview" };
        _screenMat = GlassTheme.CreateScreenMaterial(_preview, 1);
        _screen = Quad(frame, "Picture", ScreenW, ScreenH, -0.0006f);
        _screen.sharedMaterial = _screenMat;
        _flash = Quad(frame, "Flash", ScreenW, ScreenH, -0.0009f);
        _flash.sharedMaterial = GlassTheme.SolidWhite(1);
        _flash.gameObject.SetActive(false);

        float dotX = ScreenW * 0.5f - 0.008f, dotY = ScreenH * 0.5f - 0.008f;
        _recDot = UIKit.Dot(frame, "RecDot", new Vector3(dotX, dotY, -0.0012f), 0.008f, GlassTheme.Bad);
        _recDot.SetActive(false);
        _recTime = TabletLayout.Text(frame, "RecTime", dotX - 0.008f - 0.04f, dotY, 0.04f, 0.010f, 0.45f, TextAlignmentOptions.Right, GlassTheme.Text);
        _recTime.gameObject.SetActive(false);

        // Under the screen: a hint, replaced by status messages for a moment.
        float infoY = (ScreenCy - ScreenH * 0.5f + (-H * 0.5f + Pad)) * 0.5f;
        const float flipW = 0.034f;
        _info = TabletLayout.Text(shell, "Info", -W * 0.5f + Pad + 0.002f, infoY, ScreenW - flipW - 0.006f, 0.012f, 0.42f, TextAlignmentOptions.Left, GlassTheme.TextDim);
        _flip = TabletLayout.Button(shell, "Flip", "FLIP", ScreenCx + ScreenW * 0.5f - flipW * 0.5f, infoY, flipW, 0.018f, Flip, 0.5f);
        UIKit.Dot(shell, "FrontLens", new Vector3(ScreenCx, FrontLensY, TabletLayout.ZContent), 0.004f, new Color(0.05f, 0.05f, 0.07f, 1f));

        // Right column: SMOOTH and FOV steppers, then REC and PHOTO.
        float colL = ScreenCx + ScreenW * 0.5f + 0.008f, colR = W * 0.5f - Pad, colW = colR - colL;
        float top = H * 0.5f - Pad, rowH = 0.02f, stepW = 0.018f;
        float smoothY = top - rowH * 0.5f, fovY = smoothY - rowH - G;
        _smoothValue = Stepper(shell, "Smooth", "SMOOTH", colL, colR, smoothY, rowH, stepW, out _smoothDown, out _smoothUp, StepSmooth);
        _fovValue = Stepper(shell, "Fov", "FOV", colL, colR, fovY, rowH, stepW, out _fovDown, out _fovUp, StepFov);

        float btnTop = fovY - rowH * 0.5f - 0.006f, btnBottom = -H * 0.5f + Pad;
        float btnH = (btnTop - btnBottom - G) * 0.5f, colX = (colL + colR) * 0.5f;
        _rec = TabletLayout.Button(shell, "Rec", "REC", colX, btnTop - btnH * 0.5f, colW, btnH, ToggleRecording, 0.6f, GlassTone.Danger);
        _photo = TabletLayout.Button(shell, "Photo", "PHOTO", colX, btnBottom + btnH * 0.5f, colW, btnH, TakePhoto, 0.6f, GlassTone.Accent);

        // The lens, on the back behind the screen.
        var back = new GameObject("Back").transform;
        back.SetParent(shell, false);
        back.localRotation = Quaternion.Euler(0f, 180f, 0f);
        back.localPosition = new Vector3(0f, 0f, 0.001f);
        // The back faces away, so its x runs the other way.
        UIKit.Dot(back, "LensRing", new Vector3(-ScreenCx, ScreenCy, 0f), 0.04f, new Color(0.18f, 0.18f, 0.2f, 1f));
        UIKit.Dot(back, "Lens", new Vector3(-ScreenCx, ScreenCy, -0.001f), 0.026f, new Color(0.03f, 0.03f, 0.05f, 1f));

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

    /// <summary>A "- CAPTION value +" row; returns the value label.</summary>
    private static TextMeshPro Stepper(Transform parent, string name, string caption, float left, float right, float y, float h, float stepW,
        out GlassButton down, out GlassButton up, Action<int> step)
    {
        down = TabletLayout.Button(parent, name + "Down", "-", left + stepW * 0.5f, y, stepW, h, () => step(-1), 0.9f);
        up = TabletLayout.Button(parent, name + "Up", "+", right - stepW * 0.5f, y, stepW, h, () => step(+1), 0.9f);
        float midL = left + stepW + G * 0.5f, midW = right - left - 2f * stepW - G;
        TabletLayout.Text(parent, name + "Caption", midL, y + 0.0045f, midW, 0.008f, 0.26f, TextAlignmentOptions.Center, GlassTheme.TextDim, caption);
        return TabletLayout.Text(parent, name + "Value", midL, y - 0.0035f, midW, 0.010f, 0.42f, TextAlignmentOptions.Center, GlassTheme.Text);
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
