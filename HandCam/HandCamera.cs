using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using BepInEx;
using GorillaLocomotion;
using TMPro;
using Twisty.Config;
using Twisty.Input;
using Twisty.Jarvis;
using Twisty.Recording;
using Twisty.UI;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Twisty.HandCam;

/// <summary>
/// A camera you set up in the world: hold X (left hand) or A (right hand) for a second and it appears in front of you;
/// hold again to put it away (or, if it is far away, to bring it back). The X in its top right corner closes it too.
/// Putting it away while it records keeps recording, from where the device was (LOCK: still following you); stop it
/// with the tablet's REC, the record button, or by taking the camera out again. Put away and not recording, the lens
/// draws nothing.
/// <para>
/// The device is one glass body in the tablet's style with a grip built into each end: squeeze grip on one to carry
/// it (one hand, or both for a steadier hold); let go and it stays where it is. Its face has the live preview, a mode
/// row under it (3RD, 1ST, SELFIE, LOCK), SMOOTH and FOV steppers, FLIP, MIC and MUTE (for others) on the left, and REC and PHOTO on the
/// right. Buttons are pressed with a fingertip like the tablet, and the trigger of a hand holding a grip takes a photo.
/// </para>
/// <para>
/// Modes: SELFIE films through the device's own lens, the one facing you (FLIP: the one facing away). LOCK
/// does the same but keeps the device where it was relative to you (your position and the way you face) as you move;
/// grip it to move it, and it locks again where you let go. 1ST films your view and 3RD films you from behind (FLIP:
/// from the front), both while the device stays wherever you left it. SMOOTH eases the lens so shots don't shake.
/// </para>
/// <para>
/// Photos are JPEGs in <c>BepInEx/Twisty/Photos</c> (GPU readback, encoded off the main thread). REC records video,
/// with the game's sound and your microphone, from this camera through the recorder (<see cref="Recorder.CameraSource"/>).
/// The lens renders only what it needs: the preview while you can see the screen, and while recording just the
/// frames the video uses (also when put away); put away and not recording, nothing; photos and videos keep their full size when the game's render scale is lowered (by
/// TwistyFPS, for one). Everything here is local: nothing reaches the network.
/// </para>
/// </summary>
public sealed class HandCamera : MonoBehaviour, Recorder.IFrameSource
{
    /// <summary>Where the picture comes from.</summary>
    internal enum Mode
    {
        /// <summary>The device's own lens, wherever the device is.</summary>
        Selfie = 0,
        /// <summary>Your eyes.</summary>
        First = 1,
        /// <summary>Behind you (FLIP: in front of you).</summary>
        Third = 2,
        /// <summary>The device's lens, with the device following you.</summary>
        Lock = 3,
    }

    public static HandCamera? Instance { get; private set; }

    public bool IsOpen { get; private set; }
    internal string? LastPhotoPath { get; private set; }
    internal int PhotosTaken { get; private set; }
    internal Mode CurrentMode => _mode;

    // ---- device layout (device-local metres; faces look toward -Z, the player; the lens looks along +Z) ------
    // UI/RemoteCamera.cs draws other people's from the same numbers.
    // The face between the grips: a left column, the screen with the mode row and a hint under it, a right column.
    internal const float CW = 0.25f, CH = 0.124f, Pad = 0.008f, G = 0.004f;
    internal const float Top = CH * 0.5f, Bottom = -CH * 0.5f;
    internal const float ColW = 0.044f, ColGap = 0.006f;
    internal const float LeftColX = -CW * 0.5f + ColW * 0.5f, RightColX = CW * 0.5f - ColW * 0.5f;
    internal const float FrameW = CW - 2f * (ColW + ColGap), FrameBorder = 0.0025f;
    internal const float ScreenW = FrameW - 2f * FrameBorder, ScreenH = ScreenW * 9f / 16f;
    internal const float ScreenCy = Top - FrameBorder - ScreenH * 0.5f;
    internal const float ModeH = 0.018f;
    internal const float ModeY = ScreenCy - ScreenH * 0.5f - FrameBorder - G - ModeH * 0.5f;
    private const float InfoY = (ModeY - ModeH * 0.5f + Bottom) * 0.5f;
    internal const float FrontLensY = Top + Pad * 0.5f;   // in the strip above the screen
    // The grips, built into the ends of the body.
    internal const float GripW = 0.028f, GripH = CH - 0.006f;
    internal const float GripX = CW * 0.5f + 0.007f + GripW * 0.5f;
    internal const float BodyW = 2f * (GripX + GripW * 0.5f + Pad), BodyH = CH + 2f * Pad;
    // How close a hand must be to a grip to take it (device-local): generous outward, tight toward the buttons.
    private const float GrabOut = 0.035f, GrabIn = 0.012f, GrabY = 0.03f, GrabZ = 0.07f;

    // ---- behaviour ---------------------------------------------------------------------------------------
    private const float OpenSeconds = 0.2f;   // presses and grabs wait this long after it comes out
    private const float PreviewFps = 30f;
    private const int PreviewWidth = 512, PreviewHeight = 288;
    private const float MinEffectiveScale = 0.8f;
    /// <summary>The device is designed at the sizes above and shown this much bigger.</summary>
    private const float DeviceScale = 1.3f;
    private const int FovStep = 10, FovMin = 20, FovMax = 110, SmoothMax = 5;
    /// <summary>Lens rotation easing per SMOOTH level (1/s; 0 = none). Position eases twice as fast.</summary>
    private static readonly float[] s_smoothRates = { 0f, 20f, 12f, 7f, 4f, 2.2f };
    /// <summary>The mode row, left to right.</summary>
    internal static readonly Mode[] ModeRow = { Mode.Third, Mode.First, Mode.Selfie, Mode.Lock };
    internal static readonly string[] ModeLabels = { "3RD", "1ST", "SELFIE", "LOCK" };

    private GameObject? _root;
    private Transform? _rootT;
    private Transform? _deviceT;
    private Transform? _bodyT;
    private GlassHalo? _halo;
    private LaserSurface? _surface;
    private float _open, _openV;     // open/close spring (0 put away .. 1 out, overshoots on the way out)
    private Renderer? _screen;
    private Material? _screenMat;
    private Renderer? _flash;
    private GameObject? _recDot;
    private TextMeshPro? _recTime, _info, _smoothValue, _fovValue;
    private GlassButton? _photo, _rec, _flip, _mic, _mute, _close, _smoothDown, _smoothUp, _fovDown, _fovUp;
    private readonly GlassButton?[] _modeButtons = new GlassButton?[4];
    private readonly GameObject?[] _handles = new GameObject?[2];
    private readonly GlassTone[] _handleTone = { GlassTone.Cell, GlassTone.Cell };
    private readonly ButtonPresser[] _pressers = { new(), new() };

    private Camera? _cam;
    private RenderTexture? _frame;     // what the lens draws when it isn't recording
    private RenderTexture? _preview;   // what the screen shows: a copy of the last picture, never the one being drawn
    private RenderTexture? _drawnInto; // drawn last frame; copied to the screen next frame
    private readonly List<Renderer> _ownRenderers = new(96);
    private bool _deviceInShot;        // the device's renderers are on a layer the lens draws, for this one picture
    private bool _uiHiddenForShot;     // alerts and Jarvis's caption are hidden for this one picture
    private RenderTexture? _video;
    private RenderTexture? _photoRt;
    private RenderTexture? _photoOut;
    private float _nextPreview;
    private bool _capturing;

    private AudioSource? _audio;
    private AudioClip? _click;

    // mode and lens
    private Mode _mode = Mode.Selfie;
    private bool _modeLoaded;
    private int _savedMode = -1;       // Camera.Mode as last seen, to follow changes made in the desktop window
    private bool _selfieBack;          // SELFIE / LOCK: the back lens (default: the front one, facing whoever looks at the screen)
    private bool _thirdFront;          // 3RD: from the front (default: from behind)
    private bool _hasLock;
    private Vector3 _lockPos;          // device position in your frame, per unit of player scale
    private Quaternion _lockRot = Quaternion.identity;
    private bool _hasLens;
    private Mode _lensMode;
    private Vector3 _lensOffset;       // from the lens anchor (you, or the world origin in SELFIE)
    private Quaternion _lensRot = Quaternion.identity;

    private bool _closing;
    private float _animStart;
    private Vector3 _pos;
    private Quaternion _rot = Quaternion.identity;
    private float _flashUntil;
    private float _statusUntil;
    private bool _statusShown = true;
    private int _shownHint = -1;
    private int _shownRecSecs = int.MinValue;
    private int _shownSmooth = -1, _shownFov = -1;
    private int _shownFfmpeg = -1;
    private int _shownMode = -1;
    private int _shownFlip = -1;
    private int _shownMic = -1;
    private int _shownMute = -1;
    private bool _ffmpegBusy;

    // mic meter (OBS-style): green to -20 dB, yellow to -9 dB, red to 0, over a -60 dB floor
    private const float MeterFloorDb = -60f, MeterYellowDb = -20f, MeterRedDb = -9f;
    private const float MeterFallDbPerSec = 20f, MeterHoldSeconds = 1.5f;
    private static readonly Color s_meterGreen = new(0.3f, 0.85f, 0.35f, 1f);
    private static readonly Color s_meterYellow = new(0.95f, 0.8f, 0.2f, 1f);
    private static readonly Color s_meterRed = new(0.95f, 0.25f, 0.2f, 1f);
    private readonly MeshRenderer?[] _meterFill = new MeshRenderer?[3];
    private MeshRenderer? _meterHold;
    private TextMeshPro? _meterLabel;
    private float _meterLeft, _meterWidth;
    private float _meterDb = MeterFloorDb, _holdDb = MeterFloorDb, _holdUntil;
    private int _meterMicShown = -1;
    private bool _awaitSave;           // this camera's video is still being finished (sound added)

    // per hand (0 left, 1 right)
    private readonly float[] _holdStart = { -1f, -1f };
    private readonly bool[] _holdFired = new bool[2];
    private readonly int[] _holdTicks = new int[2];
    private readonly bool[] _gripPrev = new bool[2];
    private readonly bool[] _grab = new bool[2];
    private readonly int[] _grabSide = new int[2];   // which grip: 0 left, 1 right
    private readonly int[] _near = { -1, -1 };      // the grip a free hand is near, or -1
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

    private void OnEnable()
    {
        RenderPipelineManager.beginCameraRendering += OnBeginCamera;
        RenderPipelineManager.endCameraRendering += OnEndCamera;
    }

    private void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
        RenderPipelineManager.endCameraRendering -= OnEndCamera;
        EndOwnShot();
        VoiceTap.MeterWanted = false;
    }

    private void OnDestroy()
    {
        if (Recorder.CameraSource == (Recorder.IFrameSource)this)
            Recorder.CameraSource = null;
        if (_root != null)
            Destroy(_root);
        if (_cam != null)
            Destroy(_cam.gameObject);
        DestroySafe(_frame);
        DestroySafe(_preview);
        DestroySafe(_video);
        DestroySafe(_photoRt);
        DestroySafe(_photoOut);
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

    /// <summary>The camera's current picture, for the recorder (also while put away, which doesn't stop REC).</summary>
    public RenderTexture? Frame => _cam != null && _cam.targetTexture == _video ? _video : null;

    /// <summary>True while REC records from this camera.</summary>
    internal static bool Recording => Recorder.Instance is { RecordingFromCamera: true };

    /// <summary>The tablet's CAMERA button: takes the camera out in front of you, or puts it away (REC goes on).</summary>
    internal void ToggleFromMenu()
    {
        if (IsOpen)
            Close();
        else
            Open(fromLeft: false, haptic: false);   // the button's own press already buzzed
    }

    /// <summary>What the tablet shows for the camera: its mode while out.</summary>
    internal string ModeLabel => _mode switch
    {
        Mode.First => "1ST",
        Mode.Third => "3RD",
        Mode.Lock => "LOCK",
        _ => "SELFIE",
    };

    /// <summary>Takes out the camera in front of you (or, locked, where you locked it; or brings it back).</summary>
    public void Open(bool fromLeft) => Open(fromLeft, haptic: true);

    private void Open(bool fromLeft, bool haptic)
    {
        if (!EnsureBuilt())
            return;
        LoadMode();
        if (!(_mode == Mode.Lock && LockedPose(out _pos, out _rot)) && !SpawnPose(out _pos, out _rot))
            return;
        if (!_closing || _open < 0.3f)
        {
            _open = 0f;
            _openV = 0f;
        }
        IsOpen = true;
        _closing = false;
        _animStart = Time.unscaledTime;
        _hasLens = false;
        ReleaseAll();
        _root!.SetActive(true);
        if (_surface != null)
            _surface.ReadyAt = Time.unscaledTime + 0.25f;
        UiSound.Open();
        Recorder.CameraSource = this;
        if (haptic)
            HandInput.Haptic(fromLeft, 0.3f, 0.06f);
    }

    public void Close()
    {
        if (!IsOpen)
            return;
        IsOpen = false;
        VoiceTap.MeterWanted = false;
        _closing = _root != null && _root.activeSelf;
        if (_closing)
            UiSound.Close();
        _animStart = Time.unscaledTime;
        ReleaseAll();
        // Recording goes on with the device put away (see LateUpdate); otherwise the lens stops drawing now.
        if (_cam != null && !_capturing && !Recording)
            _cam.enabled = false;
    }

    /// <summary>True while that hand holds a grip (its laser steps aside and its trigger is the shutter).</summary>
    internal bool IsHeldBy(bool left) => IsOpen && _grab[left ? 0 : 1];

    /// <summary>Where the device is and how big, while it is out: what other Twisty users are shown.</summary>
    internal bool TryGetPlace(out Vector3 pos, out Quaternion rot, out float scale)
    {
        pos = _pos;
        rot = _rot;
        scale = 1f;
        if (!IsOpen || _deviceT == null || _root == null || !_root.activeSelf)
            return false;
        scale = _deviceT.localScale.x;
        return true;
    }

    /// <summary>True while a point is near the open camera, so the laser can step aside.</summary>
    internal bool IsNear(Vector3 world, float margin)
    {
        if (!IsOpen || _bodyT == null || _root == null || !_root.activeInHierarchy)
            return false;
        Vector3 p = _bodyT.InverseTransformPoint(world);
        return Mathf.Abs(p.x) <= BodyW * 0.5f + margin && Mathf.Abs(p.y) <= BodyH * 0.5f + margin && Mathf.Abs(p.z) <= margin + 0.05f;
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
            if (_root == null)
                return;
            if (!IsOpen && !_closing)
            {
                PutAway();
                return;
            }
            if (!Place())
            {
                _root.SetActive(false);
                if (_cam != null)
                    _cam.enabled = false;
                return;
            }
            bool shown = Animate();
            if (!IsOpen)
            {
                PutAway();   // closing: the device shrinks away, the lens films on if REC is on
                return;
            }
            if (!shown)
                return;

            bool animDone = Time.unscaledTime - _animStart >= OpenSeconds;
            for (int h = 0; h < 2; h++)
                _pressers[h].Update(_rootT!, _grab[h] ? null : HandInput.FingerTip(h == 0), animDone);
            if (!IsOpen)
                return;   // its X was pressed
            SyncModeSetting();
            UpdateHandles();
            RenderPolicy();
            RefreshUi();
            UpdateMeter();
        }
        catch (Exception ex)
        {
            Log.Once("HandCamera.LateUpdate", ex);
        }
    }

    /// <summary>
    /// Put away: while REC records from the camera, the hidden device keeps its place (LOCK: follows you) and the lens
    /// keeps taking the frames the video uses; otherwise the lens draws nothing.
    /// </summary>
    private void PutAway()
    {
        if (Recording)
        {
            if (Place())
                RenderPolicy();
            return;
        }
        if (_cam != null && _cam.enabled && !_capturing)
            _cam.enabled = false;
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
        if (_mode == Mode.Lock)
            return false;   // it is always where you locked it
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

    /// <summary>
    /// Grip on a grip picks the camera up; releasing lets go, and it stays where it is (locked: it locks again there).
    /// </summary>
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
            if (_mode == Mode.Lock && !_grab[0] && !_grab[1])
                CaptureLock();
            HandInput.Haptic(left, 0.1f, 0.02f);
            return;
        }

        int side = NearGrip(left);
        _near[h] = side;
        if (!pressed || side < 0)
            return;
        _grab[h] = true;
        _grabSide[h] = side;
        _pressers[h].Reset();
        Regrab();
        HandInput.Haptic(left, 0.3f, 0.04f);
    }

    /// <summary>The grip (0 left, 1 right) this hand is close enough to take, or -1.</summary>
    private int NearGrip(bool left)
    {
        Transform? hand = HandInput.HandFollower(left);
        if (hand == null || _bodyT == null)
            return -1;
        Vector3 p = _bodyT.InverseTransformPoint(hand.position);
        if (Mathf.Abs(p.y) > GripH * 0.5f + GrabY || Mathf.Abs(p.z) > GrabZ)
            return -1;
        float x = Mathf.Abs(p.x);
        if (x < GripX - GripW * 0.5f - GrabIn || x > GripX + GripW * 0.5f + GrabOut)
            return -1;
        return p.x < 0f ? 0 : 1;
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

    /// <summary>
    /// Your frame: the head's position, turned only by the way you face (around the player's up), so a locked camera
    /// or the 3RD view turns with you but doesn't tip when you look up or down.
    /// </summary>
    private static bool PlayerFrame(out Vector3 pos, out Quaternion rot, out Vector3 up)
    {
        pos = Vector3.zero;
        rot = Quaternion.identity;
        up = GTPlayerTransform.Up;
        if (up.sqrMagnitude < 0.5f)
            up = Vector3.up;
        Transform? head = HandInput.Head;
        if (head == null)
            return false;
        Vector3 f = Vector3.ProjectOnPlane(head.forward, up);
        if (f.sqrMagnitude < 0.04f)
        {
            // Looking almost straight down (or up): the top of the head points the way you face (or away).
            f = Vector3.ProjectOnPlane(Vector3.Dot(head.forward, up) < 0f ? head.up : -head.up, up);
            if (f.sqrMagnitude < 1e-6f)
                return false;
        }
        pos = head.position;
        rot = Quaternion.LookRotation(f.normalized, up);
        return true;
    }

    /// <summary>LOCK: remembers where the device is relative to you.</summary>
    private void CaptureLock()
    {
        if (!PlayerFrame(out Vector3 fp, out Quaternion fr, out _))
            return;
        float s = Mathf.Max(HandInput.PlayerScale, 0.1f);
        Quaternion inv = Quaternion.Inverse(fr);
        _lockPos = inv * (_pos - fp) / s;
        _lockRot = inv * _rot;
        _hasLock = true;
    }

    /// <summary>LOCK: where the device belongs relative to you now (it follows your size too).</summary>
    private bool LockedPose(out Vector3 pos, out Quaternion rot)
    {
        pos = Vector3.zero;
        rot = Quaternion.identity;
        if (!_hasLock || !PlayerFrame(out Vector3 fp, out Quaternion fr, out _))
            return false;
        pos = fp + fr * (_lockPos * Mathf.Max(HandInput.PlayerScale, 0.1f));
        rot = fr * _lockRot;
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
        else if (_mode == Mode.Lock && LockedPose(out Vector3 lp, out Quaternion lr))
        {
            _pos = lp;
            _rot = lr;
        }
        float playerScale = HandInput.PlayerScale;
        float userScale = Settings.TabletScale != null ? Mathf.Clamp(Settings.TabletScale.Value, 0.8f, 2f) : 1f;
        float size = Mathf.Max(userScale * playerScale, MinEffectiveScale) * DeviceScale;
        _deviceT.SetPositionAndRotation(_pos, _rot);
        _deviceT.localScale = new Vector3(size, size, size);
        return true;
    }

    /// <summary>
    /// Out: a bouncy spring, popping up from small with a little overshoot. Away: a firm spring down to nothing.
    /// Returns false once fully put away. The body only scales (the lens is placed from it).
    /// </summary>
    private bool Animate()
    {
        float dt = UiMotion.Dt;
        if (_closing)
            UiMotion.Spring(ref _open, ref _openV, 0f, 26f, 1f, dt);
        else
            UiMotion.Spring(ref _open, ref _openV, 1f, 14f, 0.5f, dt);
        if (_closing && _open < 0.05f)
        {
            _closing = false;
            _open = 0f;
            _openV = 0f;
            _bodyT!.localScale = Vector3.one;
            _root!.SetActive(false);
            return false;
        }
        if (!_root!.activeSelf)
            _root.SetActive(true);
        float k = Mathf.Max(_open, 0f);
        float s = Mathf.Max(0.001f, Mathf.Lerp(0.3f, 1f, Mathf.Min(k, 1.15f)));
        _bodyT!.localScale = new Vector3(s, s, s);
        if (_halo != null)
        {
            _halo.Fade = Mathf.Clamp01(k);
            // Recording: the glow turns red and breathes faster, so you can tell from across the room.
            bool rec = Recording;
            _halo.Override = rec ? GlassTheme.Bad : default;
            _halo.Speed = rec ? 4.2f : 1.6f;
            _halo.Breathe = rec ? 0.55f : 0.28f;
        }
        return true;
    }

    /// <summary>Grip tones: accent while held, hover while a free hand is close enough to take it.</summary>
    private void UpdateHandles()
    {
        for (int side = 0; side < 2; side++)
        {
            GlassTone tone = GlassTone.Cell;
            for (int h = 0; h < 2; h++)
            {
                if (_grab[h] && _grabSide[h] == side)
                    tone = GlassTone.Accent;
                else if (tone == GlassTone.Cell && !_grab[h] && _near[h] == side)
                    tone = GlassTone.Hover;
            }
            if (tone == _handleTone[side] || _handles[side] == null)
                continue;
            if (tone == GlassTone.Hover && _handleTone[side] == GlassTone.Cell)
                HandInput.Haptic(_near[0] == side, 0.05f, 0.01f);
            _handleTone[side] = tone;
            UIKit.SetPanelTone(_handles[side]!, tone);
        }
    }

    // ------------------------------------------------------------------ modes

    private void LoadMode()
    {
        if (_modeLoaded)
            return;
        _modeLoaded = true;
        _savedMode = Settings.CameraMode != null ? Settings.CameraMode.Value : 0;
        _mode = FromSetting(_savedMode);
    }

    private static Mode FromSetting(int value) => value switch
    {
        1 => Mode.First,
        2 => Mode.Third,
        _ => Mode.Selfie,
    };

    /// <summary>Follows a mode picked in the desktop window (it also unlocks).</summary>
    private void SyncModeSetting()
    {
        int saved = Settings.CameraMode != null ? Settings.CameraMode.Value : 0;
        if (saved == _savedMode)
            return;
        _savedMode = saved;
        Mode m = FromSetting(saved);
        if (m != _mode)
        {
            _mode = m;
            _hasLens = false;
            _statusUntil = 0f;
        }
    }

    /// <summary>
    /// A mode button. LOCK locks the device where it is now (relative to you); pressed again, or SELFIE pressed, it
    /// unlocks and the device stays where it is. 3RD, 1ST and SELFIE are saved for next time.
    /// </summary>
    private void SetMode(Mode mode)
    {
        if (mode == Mode.Lock)
        {
            if (_mode == Mode.Lock)
            {
                _mode = Mode.Selfie;
            }
            else
            {
                CaptureLock();
                if (!_hasLock)
                    return;
                _mode = Mode.Lock;
            }
        }
        else
        {
            _mode = mode;
        }
        if (_mode != Mode.Lock && Settings.CameraMode != null)
        {
            Settings.CameraMode.Value = (int)_mode;
            _savedMode = (int)_mode;
        }
        _hasLens = false;
        _statusUntil = 0f;   // show the new mode's hint now
    }

    /// <summary>FLIP turns the view around: the other lens in SELFIE / LOCK, the other side of you in 3RD.</summary>
    private void Flip()
    {
        if (_mode == Mode.Third)
            _thirdFront = !_thirdFront;
        else if (_mode != Mode.First)
            _selfieBack = !_selfieBack;
        _hasLens = false;
        _statusUntil = 0f;
    }

    /// <summary>FLIP is lit when the view is turned from the mode's usual one.</summary>
    private bool Flipped => _mode == Mode.Third ? _thirdFront : _mode != Mode.First && _selfieBack;

    private static void ToggleMic()
    {
        if (Settings.RecordMic != null)
            Settings.RecordMic.Value = !Settings.RecordMic.Value;
    }

    /// <summary>MUTE: the room stops hearing you; the recording, the meter and Jarvis still do.</summary>
    private void ToggleMute()
    {
        VoiceTap.MuteOthers = !VoiceTap.MuteOthers;
        Status(VoiceTap.MuteOthers ? "MUTED FOR OTHERS" : "OTHERS HEAR YOU");
    }

    // ------------------------------------------------------------------ the lens camera

    private static int SmoothLevel => Settings.CameraSmooth != null ? Mathf.Clamp(Settings.CameraSmooth.Value, 0, SmoothMax) : 2;

    private static int Fov => Settings.CameraFov != null ? Mathf.Clamp(Settings.CameraFov.Value, FovMin, FovMax) : 70;

    /// <summary>
    /// Where the lens should be this frame. The anchor is what the eased offset is measured from: you (LOCK, 1ST,
    /// 3RD), so moving fast doesn't leave the lens behind, or the world (SELFIE).
    /// </summary>
    private bool LensTarget(out Vector3 anchor, out Vector3 pos, out Quaternion rot)
    {
        anchor = Vector3.zero;
        pos = Vector3.zero;
        rot = Quaternion.identity;
        switch (_mode)
        {
            case Mode.First:
            {
                Transform? eyes = Eyes();
                if (eyes == null)
                    return false;
                anchor = pos = eyes.position;
                rot = eyes.rotation;
                return true;
            }
            case Mode.Third:
                return ThirdPersonPose(_thirdFront, out anchor, out pos, out rot);
            default:
            {
                if (_bodyT == null)
                    return false;
                bool front = !_selfieBack;
                pos = front
                    ? _bodyT.TransformPoint(new Vector3(0f, FrontLensY, -0.003f))
                    : _bodyT.TransformPoint(new Vector3(0f, ScreenCy, 0.004f));
                rot = Quaternion.LookRotation(front ? -_bodyT.forward : _bodyT.forward, _bodyT.up);
                if (_mode == Mode.Lock && PlayerFrame(out Vector3 head, out _, out _))
                    anchor = head;
                return true;
            }
        }
    }

    /// <summary>The headset's camera (your eyes), or the head.</summary>
    private static Transform? Eyes()
    {
        GTPlayer? player = GTPlayer.Instance;
        if (player != null && player.mainCamera != null)
            return player.mainCamera.transform;
        return HandInput.Head;
    }

    /// <summary>
    /// 3RD: behind you (or in front), a little above your head and looking slightly down at it, turned with you.
    /// Walls between you and that spot pull it in, so it never films from inside one.
    /// </summary>
    private static bool ThirdPersonPose(bool front, out Vector3 anchor, out Vector3 pos, out Quaternion rot)
    {
        pos = Vector3.zero;
        rot = Quaternion.identity;
        if (!PlayerFrame(out anchor, out Quaternion frame, out Vector3 up))
            return false;
        float s = Mathf.Max(HandInput.PlayerScale, 0.1f);
        float dist = (Settings.CameraThirdPersonDistance != null ? Mathf.Clamp(Settings.CameraThirdPersonDistance.Value, 0.5f, 4f) : 1.5f) * s;
        Vector3 head = anchor;
        Vector3 want = head + frame * (front ? Vector3.forward : Vector3.back) * dist + up * (0.35f * s);
        Vector3 ray = want - head;
        float len = ray.magnitude;
        if (len > 1e-4f)
        {
            ray /= len;
            GTPlayer? player = GTPlayer.Instance;
            int mask = player != null ? player.locomotionEnabledLayers.value : Physics.DefaultRaycastLayers;
            if (Physics.SphereCast(head, 0.08f * s, ray, out RaycastHit hit, len, mask, QueryTriggerInteraction.Ignore))
                want = head + ray * Mathf.Max(hit.distance - 0.02f * s, 0.15f * s);
        }
        pos = want;
        Vector3 look = head + up * (0.15f * s) - want;
        rot = look.sqrMagnitude > 1e-8f ? Quaternion.LookRotation(look, up) : frame;
        return true;
    }

    /// <summary>
    /// Aims the lens (eased by SMOOTH) and decides what it renders this frame: while REC records from it, only the
    /// frames the video takes; otherwise the preview at 30 fps while you can see the screen. Nothing while a photo
    /// frame is being taken (that frame owns the camera).
    /// </summary>
    private void RenderPolicy()
    {
        if (_cam == null || _bodyT == null || _capturing)
            return;
        if (_deviceInShot || _uiHiddenForShot)
            EndOwnShot();   // the lens's last picture didn't finish
        if (_drawnInto != null)
        {
            if (IsOpen)
                CopyToScreen(_drawnInto);   // put away, nobody sees the screen
            _drawnInto = null;
        }
        if (LensTarget(out Vector3 anchor, out Vector3 pos, out Quaternion look))
        {
            Vector3 offset = pos - anchor;
            float rate = s_smoothRates[SmoothLevel];
            if (!_hasLens || rate <= 0f || _lensMode != _mode)
            {
                _lensOffset = offset;
                _lensRot = look;
                _lensMode = _mode;
                _hasLens = true;
            }
            else
            {
                float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
                _lensOffset = Vector3.Lerp(_lensOffset, offset, 1f - Mathf.Exp(-rate * 2f * dt));
                _lensRot = Quaternion.Slerp(_lensRot, look, 1f - Mathf.Exp(-rate * dt));
            }
            _cam.transform.SetPositionAndRotation(anchor + _lensOffset, _lensRot);
        }
        float scale = Mathf.Max(HandInput.PlayerScale, 0.1f);
        _cam.fieldOfView = Fov;
        Camera? eyes = _mode == Mode.First ? EyeCamera() : null;
        _cam.nearClipPlane = eyes != null ? eyes.nearClipPlane : (_mode == Mode.Third ? 0.05f : 0.02f) * scale;
        _cam.cullingMask = CullingMask(_mode);

        Recorder? rec = Recorder.Instance;
        bool recording = rec != null && rec.RecordingFromCamera;
        RenderTexture want = recording ? EnsureVideoTexture() : _frame!;
        if (_cam.targetTexture != want)
            _cam.targetTexture = want;
        bool render;
        if (recording)
        {
            render = rec!.CameraFrameDue;
        }
        else if (!IsOpen)
        {
            render = false;
        }
        else
        {
            float now = Time.unscaledTime;
            render = now >= _nextPreview && ScreenInView();
            if (render)
                _nextPreview = Mathf.Max(_nextPreview + 1f / PreviewFps, now);
        }
        _cam.enabled = render;

        // The front lens's preview is mirrored, like a phone selfie; saved photos and videos are not.
        bool mirror = _mode is Mode.Selfie or Mode.Lock && !_selfieBack;
        Vector3 sc = _screen!.transform.localScale;
        float wantX = mirror ? -ScreenW : ScreenW;
        if (!Mathf.Approximately(sc.x, wantX))
            _screen.transform.localScale = new Vector3(wantX, sc.y, 1f);
    }

    /// <summary>True when you could be looking at the screen: in front of you, facing you, not far off.</summary>
    private bool ScreenInView()
    {
        Transform? head = HandInput.Head;
        if (head == null || _bodyT == null)
            return true;
        Vector3 d = _bodyT.position - head.position;
        float dist = d.magnitude;
        if (dist < 0.05f)
            return true;
        if (dist > 8f * Mathf.Max(HandInput.PlayerScale, 0.3f))
            return false;
        if (Vector3.Dot(head.forward, d) < 0.2f * dist)
            return false;   // well outside where you look
        return Vector3.Dot(_bodyT.forward, d) > 0f;   // the screen faces -Z: you are on that side
    }

    private static Camera? EyeCamera()
    {
        GTPlayer? player = GTPlayer.Instance;
        if (player != null && player.mainCamera != null)
            return player.mainCamera;
        return Camera.main;
    }

    /// <summary>
    /// How much bigger to render so the picture keeps its size when the game's render scale is below 1 (TwistyFPS
    /// lowers it, and adapts it to your frame rate). URP renders every camera, including this one, at that scale and
    /// stretches it to the target; a target this much bigger is rendered at the size asked for, then scaled to it.
    /// </summary>
    private static float RenderScaleBoost()
    {
        if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset urp)
            return 1f;
        float s = urp.renderScale;
        // URP ignores scales within 0.05 of 1 (the game itself runs at 0.95, which it does apply).
        return s >= 1f || s <= 0.05f || Mathf.Abs(1f - s) < 0.05f ? 1f : Mathf.Min(1f / s, 2.5f);
    }

    private static void Boosted(int w, int h, out int bw, out int bh)
    {
        float boost = RenderScaleBoost();
        bw = Mathf.Min(Mathf.RoundToInt(w * boost), 4096) & ~1;
        bh = Mathf.Min(Mathf.RoundToInt(h * boost), 4096) & ~1;
    }

    private RenderTexture EnsureVideoTexture()
    {
        int h = (Settings.VideoHeight != null ? Settings.VideoHeight.Value : 720) & ~1;
        int w = Mathf.RoundToInt(h * 16f / 9f) & ~1;
        Boosted(w, h, out int bw, out int bh);
        if (_video == null || _video.width != bw || _video.height != bh)
        {
            if (_cam != null && _cam.targetTexture == _video)
                _cam.targetTexture = null;
            DestroySafe(_video);
            _video = new RenderTexture(bw, bh, 24, RenderTextureFormat.ARGB32) { name = "TwistyCameraVideo" };
        }
        return _video;
    }

    /// <summary>
    /// SELFIE, LOCK and 3RD: what the game's third-person camera sees, so your own gorilla is in the shot. 1ST: what
    /// your headset sees. Both minus what the game hides from its own camera (<c>LCKHide</c>) and Twisty's UI layer,
    /// unless <c>Camera.TwistyUi</c> puts the nametags and tablet in this mode's shots (by default SELFIE and LOCK).
    /// In 1ST the camera itself is drawn anyway (see <see cref="OnBeginCamera"/>).
    /// </summary>
    private static int CullingMask(Mode mode)
    {
        int mask = ~0;
        Camera? source = null;
        if (mode == Mode.First)
        {
            source = EyeCamera();
        }
        else
        {
            GorillaTagger? tagger = GorillaTagger.Instance;
            // The camera, not its GameObject, is what TwistyFPS switches off in VR; it is still found here.
            source = tagger != null && tagger.thirdPersonCamera != null ? tagger.thirdPersonCamera.GetComponentInChildren<Camera>(true) : null;
            if (source == null)
                source = Camera.main;
        }
        if (source != null)
            mask = source.cullingMask;
        int hide = LayerMask.NameToLayer("LCKHide");
        if (hide >= 0)
            mask &= ~(1 << hide);
        if (!TwistyUiInShot(mode))
            mask &= ~(1 << GlassTheme.Layer);
        return mask;
    }

    /// <summary>True when Twisty's nametags and tablet belong in this mode's shots (<c>Camera.TwistyUi</c>).</summary>
    private static bool TwistyUiInShot(Mode mode)
    {
        int ui = Settings.CameraTwistyUi != null ? Settings.CameraTwistyUi.Value : 1;
        return ui >= 2 || (ui == 1 && mode is Mode.Selfie or Mode.Lock);
    }

    // ------------------------------------------------------------------ the lens's own picture

    /// <summary>
    /// Just before the lens draws. 1ST: the camera in your hands is part of what you see, so its renderers move to a
    /// layer the lens draws, for this one picture only (Twisty's UI layer stays out unless asked for). Other modes,
    /// when Twisty's UI is in the shot: alerts and Jarvis's caption hang in front of your eyes (alerts draw over
    /// everything), so they are hidden from it.
    /// </summary>
    private void OnBeginCamera(ScriptableRenderContext context, Camera cam)
    {
        if (cam != _cam || _root == null)
            return;
        try
        {
            int mask = cam.cullingMask;
            int ui = 1 << GlassTheme.Layer;
            if (_mode == Mode.First)
            {
                int layer = (mask & ui) != 0 ? -1 : LowestLayer(mask);
                if (layer >= 0)
                {
                    _root.GetComponentsInChildren(false, _ownRenderers);
                    for (int i = 0; i < _ownRenderers.Count; i++)
                        _ownRenderers[i].gameObject.layer = layer;
                    _deviceInShot = true;
                }
            }
            else if ((mask & ui) != 0)
            {
                Hud.Instance?.HideFromCamera(true);
                JarvisCaption.HideFromCamera(true);
                _uiHiddenForShot = true;
            }
        }
        catch (Exception ex)
        {
            Log.Once("HandCamera.BeginShot", ex);
        }
    }

    private void OnEndCamera(ScriptableRenderContext context, Camera cam)
    {
        if (cam != _cam)
            return;
        try
        {
            _drawnInto = cam.targetTexture;
            EndOwnShot();
        }
        catch (Exception ex)
        {
            Log.Once("HandCamera.EndShot", ex);
        }
    }

    /// <summary>Puts back what <see cref="OnBeginCamera"/> changed.</summary>
    private void EndOwnShot()
    {
        if (_deviceInShot)
        {
            _deviceInShot = false;
            int layer = GlassTheme.Layer;
            for (int i = 0; i < _ownRenderers.Count; i++)
            {
                Renderer r = _ownRenderers[i];
                if (r != null)
                    r.gameObject.layer = layer;
            }
            _ownRenderers.Clear();
        }
        if (_uiHiddenForShot)
        {
            _uiHiddenForShot = false;
            Hud.Instance?.HideFromCamera(false);
            JarvisCaption.HideFromCamera(false);
        }
    }

    private static int LowestLayer(int mask)
    {
        for (int l = 0; l < 32; l++)
        {
            if ((mask & (1 << l)) != 0)
                return l;
        }
        return -1;
    }

    /// <summary>
    /// The screen shows a copy of the lens's last picture rather than the texture it draws into: in 1ST the camera is
    /// in its own shot, and a texture can't be shown while it is being drawn.
    /// </summary>
    private void CopyToScreen(RenderTexture source)
    {
        if (_preview == null || !source.IsCreated())
            return;
        RenderTexture? active = RenderTexture.active;
        Graphics.Blit(source, _preview);
        RenderTexture.active = active;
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
        Boosted(w, h, out int bw, out int bh);
        if (_photoRt == null || _photoRt.width != bw || _photoRt.height != bh)
        {
            DestroySafe(_photoRt);
            _photoRt = new RenderTexture(bw, bh, 24, RenderTextureFormat.ARGB32) { name = "TwistyCameraPhoto" };
        }

        RenderTexture? before = _cam!.targetTexture;
        _cam.targetTexture = _photoRt;
        _cam.enabled = true;
        yield return new WaitForEndOfFrame();
        _cam.targetTexture = before;
        _cam.enabled = false;
        _capturing = false;

        // Rendered bigger to make up for a lowered render scale: bring it to the size asked for.
        RenderTexture shot = _photoRt;
        if (bw != w || bh != h)
        {
            if (_photoOut == null || _photoOut.width != w || _photoOut.height != h)
            {
                DestroySafe(_photoOut);
                _photoOut = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32) { name = "TwistyCameraPhotoOut" };
            }
            Graphics.Blit(_photoRt, _photoOut);
            shot = _photoOut;
        }

        Flash();
        AsyncGPUReadbackRequest req = AsyncGPUReadback.Request(shot, 0, TextureFormat.RGBA32);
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
            _awaitSave = true;
            _statusUntil = 0f;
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
        _shownHint = -1;
    }

    /// <summary>The line under the mode row when no status is showing: what the current mode does.</summary>
    private int Hint(Recorder? rec)
    {
        if (_awaitSave)
            return 0;
        if (rec != null && rec.RecordingFromCamera)
        {
            bool game = Settings.RecordGameAudio == null || Settings.RecordGameAudio.Value;
            bool mic = Settings.RecordMic == null || Settings.RecordMic.Value;
            return game ? (mic ? 1 : 2) : (mic ? 3 : 4);
        }
        return _mode switch
        {
            Mode.Lock => 5,
            Mode.First => 6,
            Mode.Third => _thirdFront ? 8 : 7,
            _ => _selfieBack ? 10 : 9,
        };
    }

    private static string HintText(int hint) => hint switch
    {
        0 => "SAVING VIDEO...",
        1 => "RECORDING GAME + MIC",
        2 => "RECORDING GAME SOUND",
        3 => "RECORDING MIC ONLY",
        4 => "RECORDING, NO SOUND",
        5 => "LOCKED TO YOU: GRIP TO MOVE",
        6 => "FILMING WHAT YOU SEE",
        7 => "FILMING YOU FROM BEHIND",
        8 => "FILMING YOU FROM THE FRONT",
        10 => "BACK LENS: GRIP TO MOVE IT",
        _ => "GRIP A HANDLE TO MOVE IT",
    };

    private void RefreshUi()
    {
        float now = Time.unscaledTime;
        Recorder? rec = Recorder.Instance;
        if (_awaitSave && (rec == null || !rec.Saving))
        {
            _awaitSave = false;
            int result = rec != null ? rec.LastSaveResult : AudioMux.Failed;
            bool soundWanted = Settings.RecordGameAudio == null || Settings.RecordGameAudio.Value
                || Settings.RecordMic == null || Settings.RecordMic.Value;
            if (result == AudioMux.Saved || (result == AudioMux.SavedNoSound && !soundWanted))
                Status("VIDEO SAVED");
            else
                Status(result == AudioMux.SavedNoSound ? "SAVED, NO SOUND (SEE F2)" : "VIDEO NOT SAVED (SEE F2)");
        }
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
            _shownHint = -1;
        }
        else if (_ffmpegBusy)
        {
            _ffmpegBusy = false;
            _shownFfmpeg = -1;
            Status(FfmpegSetup.Current == FfmpegSetup.State.Ready ? "FFMPEG READY: PRESS REC" : "FFMPEG FAILED (SEE F2)");
        }
        else if (!_statusShown || now >= _statusUntil)
        {
            int hint = Hint(rec);
            if (_statusShown || hint != _shownHint)
            {
                _statusShown = false;
                _shownHint = hint;
                _info!.SetText(HintText(hint));
                TabletLayout.SetColor(_info, GlassTheme.TextDim);
            }
        }

        int mode = (int)_mode;
        if (mode != _shownMode)
        {
            _shownMode = mode;
            for (int i = 0; i < _modeButtons.Length; i++)
                _modeButtons[i]!.Toggled = ModeRow[i] == _mode;
            _flip!.Interactable = _mode != Mode.First;
        }
        int flip = Flipped ? 1 : 0;
        if (flip != _shownFlip)
        {
            _shownFlip = flip;
            _flip!.Toggled = flip == 1;
        }
        int mic = Settings.RecordMic == null || Settings.RecordMic.Value ? 1 : 0;
        if (mic != _shownMic)
        {
            _shownMic = mic;
            _mic!.Toggled = mic == 1;
        }
        // PHOTO is lit at rest; in Wood a lit button means it is on, so there it rests white like the others.
        _photo!.SetTone(GlassTheme.Wooden ? GlassTone.Raised : GlassTone.Accent);
        int mute = VoiceTap.MuteOthers ? 1 : 0;
        if (mute != _shownMute)
        {
            _shownMute = mute;
            _mute!.Toggled = mute == 1;
            _mute.SetLabel(mute == 1 ? "MUTED" : "MUTE");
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

        // A soft glow around the body (red and quicker while it records), then one piece from grip to grip, so the
        // grips are part of the body rather than bars on arms. The laser can point at it and click its buttons.
        _halo = UIKit.Halo(body, "Halo", Vector3.zero, new Vector2(BodyW, BodyH), 0.03f);
        _halo.Strength = 0.34f;
        Transform shell = UIKit.Panel(body, "Shell", Vector3.zero, new Vector2(BodyW, BodyH), GlassTone.Base, 0.03f).transform;
        _surface = shell.gameObject.AddComponent<LaserSurface>();
        _surface.Size = new Vector2(BodyW, BodyH);
        _surface.Halo = _halo;
        for (int side = 0; side < 2; side++)
        {
            float x = side == 0 ? -GripX : GripX;
            // A dark well with the grip set in it, and a few ridges across the grip where the fingers go.
            Transform well = UIKit.Panel(shell, "GripWell" + side, new Vector3(x, 0f, -0.001f),
                new Vector2(GripW + 0.006f, GripH + 0.006f), GlassTone.Dark, (GripW + 0.006f) * 0.5f).transform;
            GameObject grip = UIKit.Panel(well, "Grip" + side, new Vector3(0f, 0f, -0.0015f), new Vector2(GripW, GripH), GlassTone.Cell, GripW * 0.5f);
            for (int i = 0; i < 4; i++)
                UIKit.Panel(grip.transform, "Ridge" + i, new Vector3(0f, (i - 1.5f) * 0.012f, -0.0008f), new Vector2(GripW * 0.42f, 0.0026f), GlassTone.Dark, 0.0013f);
            _handles[side] = grip;
            _handleTone[side] = GlassTone.Cell;
        }

        // Screen: a dark frame, the live picture, a flash, and the recording dot and time over the picture.
        Transform frame = UIKit.Panel(shell, "Frame", new Vector3(0f, ScreenCy, TabletLayout.ZContent),
            new Vector2(FrameW, ScreenH + 2f * FrameBorder), GlassTone.Dark, 0.006f).transform;
        _frame = new RenderTexture(PreviewWidth, PreviewHeight, 24, RenderTextureFormat.ARGB32) { name = "TwistyCameraFrame" };
        _preview = new RenderTexture(PreviewWidth, PreviewHeight, 0, RenderTextureFormat.ARGB32) { name = "TwistyCameraPreview" };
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
        UIKit.Dot(shell, "FrontLens", new Vector3(0f, FrontLensY, TabletLayout.ZContent), 0.004f, new Color(0.05f, 0.05f, 0.07f, 1f));
        BuildMeter(frame);

        // Under the screen: the modes, then a line that says what the mode does (or a status for a moment).
        float modeW = (FrameW - 3f * G) / 4f;
        for (int i = 0; i < ModeRow.Length; i++)
        {
            Mode m = ModeRow[i];
            float cx = -FrameW * 0.5f + modeW * 0.5f + i * (modeW + G);
            _modeButtons[i] = TabletLayout.Button(shell, "Mode" + ModeLabels[i], ModeLabels[i], cx, ModeY, modeW, ModeH, () => SetMode(m), 0.45f);
        }
        _info = TabletLayout.Text(shell, "Info", -FrameW * 0.5f, InfoY, FrameW, 0.011f, 0.4f, TextAlignmentOptions.Center, GlassTheme.TextDim);

        // Left column: SMOOTH and FOV steppers, FLIP, MIC and MUTE, spread over the full height.
        const float stepperH = 0.0255f, buttonH = 0.018f;
        float gap = (CH - 2f * stepperH - 3f * buttonH) / 4f;
        float y = Top;
        _smoothValue = Stepper(shell, "Smooth", "SMOOTH", LeftColX, y, ColW, out _smoothDown, out _smoothUp, StepSmooth);
        y -= stepperH + gap;
        _fovValue = Stepper(shell, "Fov", "FOV", LeftColX, y, ColW, out _fovDown, out _fovUp, StepFov);
        y -= stepperH + gap;
        _flip = TabletLayout.Button(shell, "Flip", "FLIP", LeftColX, y - buttonH * 0.5f, ColW, buttonH, Flip, 0.5f);
        y -= buttonH + gap;
        _mic = TabletLayout.Button(shell, "Mic", "MIC", LeftColX, y - buttonH * 0.5f, ColW, buttonH, ToggleMic, 0.5f);
        y -= buttonH + gap;
        _mute = TabletLayout.Button(shell, "Mute", "MUTE", LeftColX, y - buttonH * 0.5f, ColW, buttonH, ToggleMute, 0.5f, GlassTone.Danger);

        // Right column: X (close) in the corner, then REC and PHOTO.
        const float closeS = 0.016f;
        _close = TabletLayout.Button(shell, "Close", "X", CW * 0.5f - closeS * 0.5f, Top - closeS * 0.5f, closeS, closeS, Close, 0.55f);
        float btnTop = Top - closeS - G;
        float btnH = (btnTop - Bottom - G) * 0.5f;
        _rec = TabletLayout.Button(shell, "Rec", "REC", RightColX, btnTop - btnH * 0.5f, ColW, btnH, ToggleRecording, 0.6f, GlassTone.Danger);
        _photo = TabletLayout.Button(shell, "Photo", "PHOTO", RightColX, Bottom + btnH * 0.5f, ColW, btnH, TakePhoto, 0.6f, GlassTone.Accent);

        // The lens, on the back behind the screen.
        var back = new GameObject("Back").transform;
        back.SetParent(shell, false);
        back.localRotation = Quaternion.Euler(0f, 180f, 0f);
        back.localPosition = new Vector3(0f, 0f, 0.001f);
        UIKit.Dot(back, "LensRing", new Vector3(0f, ScreenCy, 0f), 0.04f, new Color(0.18f, 0.18f, 0.2f, 1f));
        UIKit.Dot(back, "Lens", new Vector3(0f, ScreenCy, -0.001f), 0.026f, new Color(0.03f, 0.03f, 0.05f, 1f));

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
        _cam.targetTexture = _frame;

        _root.SetActive(false);
    }

    /// <summary>
    /// The mic meter along the bottom of the picture, like OBS's mixer: a dark strip, "MIC", dim green / yellow / red
    /// zones, the level lit over them, and a peak marker that holds for a moment. It is part of the device's screen, so
    /// it shows in shots only where the device does (1ST, when you hold it in view).
    /// </summary>
    private void BuildMeter(Transform frame)
    {
        const float stripH = 0.010f, barH = 0.0035f, labelW = 0.014f, margin = 0.004f;
        float stripY = -ScreenH * 0.5f + stripH * 0.5f;
        MeshRenderer strip = Quad(frame, "MeterStrip", ScreenW, stripH, -0.0010f);
        strip.transform.localPosition = new Vector3(0f, stripY, -0.0010f);
        strip.sharedMaterial = GlassTheme.SolidWhite(1);
        GlassTheme.TintDot(strip, new Color(0f, 0f, 0f, 0.55f));

        _meterLabel = TabletLayout.Text(frame, "MeterLabel", -ScreenW * 0.5f + margin, stripY, labelW, stripH, 0.3f,
            TextAlignmentOptions.Left, GlassTheme.Text, "MIC");
        _meterLeft = -ScreenW * 0.5f + margin + labelW;
        _meterWidth = ScreenW * 0.5f - margin - _meterLeft;

        Color[] colors = { s_meterGreen, s_meterYellow, s_meterRed };
        float[] from = { MeterFloorDb, MeterYellowDb, MeterRedDb };
        float[] to = { MeterYellowDb, MeterRedDb, 0f };
        for (int i = 0; i < 3; i++)
        {
            float x0 = MeterX(from[i]), x1 = MeterX(to[i]);
            MeshRenderer zone = Quad(frame, "MeterZone" + i, x1 - x0, barH, -0.0011f);
            zone.transform.localPosition = new Vector3((x0 + x1) * 0.5f, stripY, -0.0011f);
            zone.sharedMaterial = GlassTheme.SolidWhite(1);
            Color dim = colors[i];
            dim.a = 0.22f;
            GlassTheme.TintDot(zone, dim);

            MeshRenderer fill = Quad(frame, "MeterFill" + i, 0f, barH, -0.0012f);
            fill.transform.localPosition = new Vector3(x0, stripY, -0.0012f);
            fill.sharedMaterial = GlassTheme.SolidWhite(1);
            fill.enabled = false;
            _meterFill[i] = fill;
        }
        _meterHold = Quad(frame, "MeterHold", 0.0009f, barH + 0.0015f, -0.0013f);
        _meterHold.transform.localPosition = new Vector3(_meterLeft, stripY, -0.0013f);
        _meterHold.sharedMaterial = GlassTheme.SolidWhite(1);
        GlassTheme.TintDot(_meterHold, Color.white);
        _meterHold.enabled = false;
    }

    /// <summary>Where a level sits along the meter (frame-local x).</summary>
    private float MeterX(float db) => _meterLeft + _meterWidth * Mathf.InverseLerp(MeterFloorDb, 0f, db);

    /// <summary>
    /// Mic level with OBS-like ballistics: jumps up at once, falls 20 dB/s; the peak marker holds 1.5 s, then falls.
    /// It reads what a recording gets (the room voice, or LocalMic outside a room or while muted); grey when MIC is off.
    /// </summary>
    private void UpdateMeter()
    {
        if (_meterHold == null)
            return;
        VoiceTap.MeterWanted = true;
        float now = Time.unscaledTime;
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
        float peak = VoiceTap.TakeMicPeak();
        float db = peak > 0.001f ? Mathf.Max(20f * Mathf.Log10(peak), MeterFloorDb) : MeterFloorDb;
        _meterDb = db >= _meterDb ? db : Mathf.Max(db, _meterDb - MeterFallDbPerSec * dt);
        if (db >= _holdDb)
        {
            _holdDb = db;
            _holdUntil = now + MeterHoldSeconds;
        }
        else if (now > _holdUntil)
        {
            _holdDb = Mathf.Max(_meterDb, _holdDb - MeterFallDbPerSec * dt);
        }

        int micOn = Settings.RecordMic == null || Settings.RecordMic.Value ? 1 : 0;
        if (micOn != _meterMicShown)
        {
            _meterMicShown = micOn;
            Color grey = GlassTheme.TextDim;
            GlassTheme.TintDot(_meterFill[0]!, micOn == 1 ? s_meterGreen : grey);
            GlassTheme.TintDot(_meterFill[1]!, micOn == 1 ? s_meterYellow : grey);
            GlassTheme.TintDot(_meterFill[2]!, micOn == 1 ? s_meterRed : grey);
            TabletLayout.SetColor(_meterLabel!, micOn == 1 ? GlassTheme.Text : GlassTheme.TextDim);
        }

        SetMeterFill(0, MeterFloorDb, MeterYellowDb);
        SetMeterFill(1, MeterYellowDb, MeterRedDb);
        SetMeterFill(2, MeterRedDb, 0f);
        bool hold = _holdDb > MeterFloorDb + 0.5f;
        _meterHold.enabled = hold;
        if (hold)
        {
            Transform ht = _meterHold.transform;
            Vector3 hp = ht.localPosition;
            ht.localPosition = new Vector3(MeterX(_holdDb), hp.y, hp.z);
        }
    }

    private void SetMeterFill(int i, float fromDb, float toDb)
    {
        MeshRenderer r = _meterFill[i]!;
        float top = Mathf.Min(_meterDb, toDb);
        bool lit = top > fromDb;
        r.enabled = lit;
        if (!lit)
            return;
        float x0 = MeterX(fromDb), x1 = MeterX(top);
        Transform t = r.transform;
        Vector3 p = t.localPosition, s = t.localScale;
        t.localPosition = new Vector3((x0 + x1) * 0.5f, p.y, p.z);
        t.localScale = new Vector3(x1 - x0, s.y, 1f);
    }

    /// <summary>A caption over a "- value +" row, its top at <paramref name="top"/>; returns the value label.</summary>
    private static TextMeshPro Stepper(Transform parent, string name, string caption, float cx, float top, float w,
        out GlassButton down, out GlassButton up, Action<int> step)
    {
        const float captionH = 0.008f, rowH = 0.016f, stepW = 0.013f;
        float left = cx - w * 0.5f, right = cx + w * 0.5f;
        TabletLayout.Text(parent, name + "Caption", left, top - captionH * 0.5f, w, captionH, 0.26f, TextAlignmentOptions.Center, GlassTheme.TextDim, caption);
        float y = top - captionH - 0.0015f - rowH * 0.5f;
        down = TabletLayout.Button(parent, name + "Down", "-", left + stepW * 0.5f, y, stepW, rowH, () => step(-1), 0.8f);
        up = TabletLayout.Button(parent, name + "Up", "+", right - stepW * 0.5f, y, stepW, rowH, () => step(+1), 0.8f);
        return TabletLayout.Text(parent, name + "Value", left + stepW, y, w - 2f * stepW, rowH, 0.42f, TextAlignmentOptions.Center, GlassTheme.Text);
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
