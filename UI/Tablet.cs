using System;
using System.Collections.Generic;
using GorillaLocomotion;
using Twisty.Config;
using Twisty.Environment;
using Twisty.Input;
using Twisty.Players;
using TMPro;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// The hand-held glass tablet. Y toggles it on the left hand, B on the right hand. Buttons are pressed with the
/// index fingertip of the other hand using pure-math hit tests (no colliders anywhere).
/// <para>
/// Tablet-local space: origin at the panel centre, +X right, +Y up, the visible face looks toward -Z (the player).
/// All sizes are metres at TabletScale 1 and player scale 1.
/// </para>
/// </summary>
public sealed class TabletController : MonoBehaviour
{
    public static TabletController? Instance { get; private set; }

    public enum Page { Players, Inspect, Lobby, World, Settings, Theme }

    /// <summary>True while the tablet is shown (false as soon as a close starts).</summary>
    public bool IsOpen { get; private set; }

    /// <summary>Which hand holds the tablet (meaningful while <see cref="IsOpen"/>).</summary>
    public bool InLeftHand { get; private set; }

    /// <summary>Currently displayed page.</summary>
    internal Page CurrentPage => _page;

    // ---- tuning -------------------------------------------------------------------------------------------
    private const float MinEffectiveScale = 0.8f;
    private const float OpenSeconds = 0.15f;
    private const float CloseSeconds = 0.09f;
    private const float PosDamping = 25f;
    private const float RotDamping = 18f;
    private const float RefreshInterval = 0.2f;      // ≤ 5 Hz text refresh
    private const float PressDebounce = 0.25f;
    private const float PressMargin = 0.004f;
    private const float HoverDepth = 0.025f;         // hover visual when the fingertip is this close in front
    private const float ArmDepth = 0.06f;            // a press must come from the front, within this depth
    private const float OpenPressGrace = 0.2f;       // ignore touches right after opening

    // ---- state --------------------------------------------------------------------------------------------
    private Page _page = Page.Players;
    private bool _built;
    private int _buildAttempts;
    private float _nextBuildAttempt;

    private GameObject? _root;
    private Transform? _rootT;
    private Transform? _bodyT;
    private TabletHeader? _header;
    private TabletPage?[] _pages = Array.Empty<TabletPage?>();
    private Transform? _pagesT;
    private float _prebuildAt = -1f;

    private float _animStart;
    private bool _closing;
    private bool _snapPlacement;
    private Vector3 _smoothLocalPos;
    private Quaternion _smoothLocalRot = Quaternion.identity;
    private bool _hasSmooth;

    private float _nextRefresh;
    private bool _dirty = true;

    // press state (rebuilt every frame into the *Next sets, then swapped; no allocations in steady state)
    private HashSet<GlassButton> _inside = new();
    private HashSet<GlassButton> _insideNext = new();
    private HashSet<GlassButton> _armed = new();
    private HashSet<GlassButton> _armedNext = new();
    private GlassButton? _hoverButton;
    private Vector3 _prevTip;
    private bool _hasPrevTip;
    private float _lastPressTime = -10f;
    private float _openedAt;

    private PlayerTracker? _subscribedTracker;
    private LaserPointer? _subscribedLaser;

    // ---- desktop mirror -----------------------------------------------------------------------------------
    /// <summary>Set by the desktop window while the tablet mirror is shown.</summary>
    internal static bool MirrorWanted;
    /// <summary>The mirror camera frames the tablet with this much extra room (1 = edge to edge).</summary>
    internal const float MirrorMargin = 1.03f;
    private const int MirrorWidth = 1400;
    private const int MirrorHeight = 980;   // same aspect as the tablet (0.30 x 0.21)
    private const float MirrorDistance = 0.5f;
    // Where the tablet waits while only the desktop mirror shows it: far above the play space, out of sight.
    private static readonly Vector3 ParkPosition = new(0f, 3000f, 0f);
    private Camera? _mirrorCam;
    private RenderTexture? _mirrorRT;
    private Transform? _faceT;
    private bool _parked;
    private GlassButton? _mouseHover;
    private TextPeek? _peek;

    /// <summary>The mirror image, or null while the mirror is not rendering.</summary>
    internal RenderTexture? MirrorTexture => _mirrorCam != null && _mirrorCam.enabled ? _mirrorRT : null;

    // ---- lifecycle ----------------------------------------------------------------------------------------

    private void Awake()
    {
        Instance = this;
        EnvironmentController.Changed += OnEnvironmentChanged;
    }

    private void OnDestroy()
    {
        try
        {
            if (Instance == this)
                Instance = null;
            EnvironmentController.Changed -= OnEnvironmentChanged;
            if (_subscribedTracker != null)
            {
                _subscribedTracker.PlayersChanged -= OnPlayersChanged;
                _subscribedTracker.SelectionChanged -= OnSelectionChanged;
                _subscribedTracker = null;
            }
            if (_subscribedLaser != null)
            {
                _subscribedLaser.Changed -= OnLaserChanged;
                _subscribedLaser = null;
            }
            if (_root != null)
                Destroy(_root);
            if (_mirrorCam != null)
                Destroy(_mirrorCam.gameObject);
            if (_mirrorRT != null)
                Destroy(_mirrorRT);
        }
        catch (Exception ex)
        {
            Log.Once("Tablet.OnDestroy", ex);
        }
    }

    private void Update()
    {
        try
        {
            HandInput.Poll();
            EnsureSubscriptions();

            if (HandInput.YDown)
                Toggle(left: true);
            else if (HandInput.BDown)
                Toggle(left: false);
        }
        catch (Exception ex)
        {
            Log.Once("Tablet.Update", ex);
        }
    }

    private void LateUpdate()
    {
        try
        {
            LateUpdateTablet();
        }
        catch (Exception ex)
        {
            Log.Once("Tablet.LateUpdate", ex);
        }

        try
        {
            SyncMirror();
        }
        catch (Exception ex)
        {
            Log.Once("Tablet.SyncMirror", ex);
        }
    }

    private void LateUpdateTablet()
    {
        if (!IsOpen && !_closing)
        {
            // Not in a hand: park it out of sight for the desktop mirror, or keep it hidden.
            if (MirrorWanted && EnsureBuilt() && _root != null)
            {
                Park();
                RefreshIfDue();
                return;
            }
            if (_parked)
            {
                _parked = false;
                ClearMouseHover();
                if (_root != null)
                    _root.SetActive(false);
            }
            TryPrebuild();
            return;
        }
        if (_parked)
        {
            _parked = false;
            ClearMouseHover();
        }

        if (!EnsureBuilt() || _root == null)
            return;

        if (!Place())
        {
            // Player not spawned / transforms missing: keep hidden until they come back.
            if (_root.activeSelf)
                _root.SetActive(false);
            return;
        }

        if (!Animate())
            return; // close finished

        if (IsOpen)
        {
            HandlePresses();
            RefreshIfDue();
        }
    }

    // ---- desktop mirror -----------------------------------------------------------------------------------

    private void Park()
    {
        _parked = true;
        if (!_root!.activeSelf)
            _root.SetActive(true);
        _rootT!.SetPositionAndRotation(ParkPosition, Quaternion.identity);
        _rootT.localScale = Vector3.one;
        if (_bodyT != null)
            _bodyT.localScale = Vector3.one;
    }

    /// <summary>Points the mirror camera at the tablet face (wherever it is) and enables it while wanted.</summary>
    private void SyncMirror()
    {
        bool want = MirrorWanted && _root != null && _root.activeInHierarchy && _faceT != null;
        if (!want)
        {
            if (_mirrorCam != null && _mirrorCam.enabled)
                _mirrorCam.enabled = false;
            return;
        }

        EnsureMirrorCamera();
        float scale = Mathf.Max(0.01f, _faceT!.lossyScale.y);
        Vector3 forward = _faceT.forward;   // the face looks toward -forward, so the camera sits on that side
        _mirrorCam!.transform.SetPositionAndRotation(_faceT.position - forward * (MirrorDistance * scale), _faceT.rotation);
        _mirrorCam.orthographicSize = TabletLayout.Height * 0.5f * MirrorMargin * scale;
        _mirrorCam.nearClipPlane = (MirrorDistance - 0.05f) * scale;
        _mirrorCam.farClipPlane = (MirrorDistance + 0.05f) * scale;
        _mirrorCam.cullingMask = 1 << GlassTheme.Layer;
        if (!_mirrorCam.enabled)
            _mirrorCam.enabled = true;
    }

    private void EnsureMirrorCamera()
    {
        if (_mirrorCam != null)
            return;
        _mirrorRT = new RenderTexture(MirrorWidth, MirrorHeight, 24, RenderTextureFormat.ARGB32)
        {
            name = "TwistyTabletMirror",
            antiAliasing = 4,
        };
        var go = new GameObject("TwistyMirrorCamera");
        DontDestroyOnLoad(go);
        _mirrorCam = go.AddComponent<Camera>();
        _mirrorCam.enabled = false;
        _mirrorCam.orthographic = true;
        _mirrorCam.clearFlags = CameraClearFlags.SolidColor;
        _mirrorCam.backgroundColor = new Color(0.06f, 0.05f, 0.07f, 1f);
        _mirrorCam.stereoTargetEye = StereoTargetEyeMask.None;
        _mirrorCam.allowHDR = false;
        _mirrorCam.useOcclusionCulling = false;
        _mirrorCam.targetTexture = _mirrorRT;
    }

    /// <summary>
    /// Mouse on the desktop mirror. <paramref name="uv"/> is the pointer in the mirror image (0..1, origin bottom
    /// left) or null when outside. Hover is shown only while the tablet is parked, so it never fights the fingertip.
    /// </summary>
    internal void MirrorPointer(Vector2? uv, bool click)
    {
        GlassButton? hit = null;
        Vector3? pointer = null;
        if (uv.HasValue && _faceT != null && _rootT != null && _root != null && _root.activeInHierarchy)
        {
            Vector2 p = uv.Value;
            Vector3 local = new((p.x - 0.5f) * TabletLayout.Width * MirrorMargin, (p.y - 0.5f) * TabletLayout.Height * MirrorMargin, 0f);
            Vector3 world = _faceT.TransformPoint(local);
            pointer = world;
            float best = float.MaxValue;
            IReadOnlyList<GlassButton> all = GlassButton.All;
            for (int i = 0; i < all.Count; i++)
            {
                GlassButton b = all[i];
                if (b == null || !b.isActiveAndEnabled || !b.transform.IsChildOf(_rootT) || !b.HitTest(world, 0f))
                    continue;
                float area = b.Size.x * b.Size.y;   // the smallest button under the pointer is the innermost
                if (area < best)
                {
                    best = area;
                    hit = b;
                }
            }
        }

        // The mouse drives the text peek only while the tablet is parked; in VR the fingertip owns it.
        if (_parked)
            _peek?.Update(pointer, 0.002f);

        if (_parked && hit != _mouseHover)
        {
            ClearMouseHover();
            if (hit != null)
                hit.SetHover(true);
            _mouseHover = hit;
        }

        if (click && hit != null)
            hit.Press();
    }

    private void ClearMouseHover()
    {
        if (_mouseHover != null)
            _mouseHover.SetHover(false);
        _mouseHover = null;
    }

    // ---- public API ---------------------------------------------------------------------------------------

    /// <summary>Opens the tablet on the given hand (or moves it there if open on the other hand).</summary>
    public void Open(bool leftHand)
    {
        bool switching = IsOpen && InLeftHand != leftHand;
        if (IsOpen && !switching && !_closing)
            return;

        IsOpen = true;
        _closing = false;
        InLeftHand = leftHand;
        _animStart = Time.unscaledTime;
        _openedAt = Time.unscaledTime;
        _snapPlacement = true;
        _dirty = true;
        ResetPressState();
        if (_root != null && !_root.activeSelf)
            _root.SetActive(true);
        HandInput.Haptic(leftHand, 0.15f, 0.03f);
    }

    /// <summary>Closes the tablet (short scale-out, then hidden).</summary>
    public void Close()
    {
        if (!IsOpen)
            return;
        IsOpen = false;
        _closing = _root != null && _root.activeSelf;
        _animStart = Time.unscaledTime;
        ResetPressState();
    }

    /// <summary>
    /// True while <paramref name="worldPoint"/> is within <paramref name="margin"/> metres (tablet-local, i.e. at
    /// design scale) of the visible tablet's box. Used by the laser to step aside while a fingertip pokes buttons.
    /// </summary>
    internal bool IsNear(Vector3 worldPoint, float margin)
    {
        if (!IsOpen || _rootT == null || _root == null || !_root.activeInHierarchy)
            return false;
        Vector3 p = _rootT.InverseTransformPoint(worldPoint);
        return Mathf.Abs(p.x) <= TabletLayout.Width * 0.5f + margin
            && Mathf.Abs(p.y) <= TabletLayout.Height * 0.5f + margin
            && Mathf.Abs(p.z) <= margin + 0.05f;
    }

    /// <summary>Switches the visible page (remembered while closed).</summary>
    public void ShowPage(Page p)
    {
        _page = p;
        _dirty = true;
        if (!_built)
            return;
        try
        {
            ApplyPageVisibility();
            ResetPressState();
            RefreshNow(force: true);
        }
        catch (Exception ex)
        {
            Log.Once("Tablet.ShowPage", ex);
        }
    }

    private void Toggle(bool left)
    {
        if (IsOpen && InLeftHand == left)
            Close();
        else
            Open(left);
    }

    // ---- events -------------------------------------------------------------------------------------------

    private void EnsureSubscriptions()
    {
        PlayerTracker? tracker = PlayerTracker.Instance;
        if (!ReferenceEquals(tracker, _subscribedTracker))
        {
            if (_subscribedTracker != null)
            {
                _subscribedTracker.PlayersChanged -= OnPlayersChanged;
                _subscribedTracker.SelectionChanged -= OnSelectionChanged;
            }
            _subscribedTracker = tracker;
            if (tracker != null)
            {
                tracker.PlayersChanged += OnPlayersChanged;
                tracker.SelectionChanged += OnSelectionChanged;
            }
            _dirty = true;
        }

        LaserPointer? laser = LaserPointer.Instance;
        if (!ReferenceEquals(laser, _subscribedLaser))
        {
            if (_subscribedLaser != null)
                _subscribedLaser.Changed -= OnLaserChanged;
            _subscribedLaser = laser;
            if (laser != null)
                laser.Changed += OnLaserChanged;
            _dirty = true;
        }
    }

    private void OnPlayersChanged() => _dirty = true;
    private void OnSelectionChanged(PlayerInfo? _) => _dirty = true;
    private void OnEnvironmentChanged() => _dirty = true;

    private void OnLaserChanged(bool _)
    {
        // Laser state is shown on several buttons; reflect it immediately for snappy feedback.
        if (!_built)
            return;
        try
        {
            RefreshNow(force: false);
        }
        catch (Exception ex)
        {
            Log.Once("Tablet.OnLaserChanged", ex);
        }
    }

    // ---- build --------------------------------------------------------------------------------------------

    /// <summary>
    /// Builds the (hidden) tablet a couple of seconds after the UI theme is ready so the first Y/B press does not
    /// pay for hundreds of GameObjects; only the Players page and header exist up front, other pages build on first view.
    /// </summary>
    private void TryPrebuild()
    {
        if (_built || !GlassTheme.Ready || _buildAttempts > 0)
            return;
        float now = Time.unscaledTime;
        if (_prebuildAt < 0f)
            _prebuildAt = now + 2f;
        if (now >= _prebuildAt)
            EnsureBuilt();
    }

    private bool EnsureBuilt()
    {
        if (_built)
            return true;
        if (Time.unscaledTime < _nextBuildAttempt || !GlassTheme.TryInit())
            return false;

        try
        {
            Build();
            _built = true;
            ApplyPageVisibility();
            RefreshNow(force: true);
        }
        catch (Exception ex)
        {
            Log.Once("Tablet.Build", ex);
            if (_root != null)
                Destroy(_root);
            _root = null;
            _rootT = null;
            _bodyT = null;
            _header = null;
            _pages = Array.Empty<TabletPage?>();
            _pagesT = null;
            _buildAttempts++;
            _nextBuildAttempt = _buildAttempts >= 3 ? float.MaxValue : Time.unscaledTime + 5f;
        }
        return _built;
    }

    private void Build()
    {
        _root = new GameObject("TwistyTablet");
        DontDestroyOnLoad(_root);
        _rootT = _root.transform;
        _root.AddComponent<TabletBand>();   // everything below renders in the tablet queue band
        // Note: not created inactive; TMP's Awake would run late and reset fonts/materials assigned before it.

        // The body is what the open/close animation scales; the root carries placement and user scale.
        var body = new GameObject("Body");
        _bodyT = body.transform;
        _bodyT.SetParent(_rootT, false);

        // Everything else is parented under the background so UIKit's depth ordering draws it on top of the glass.
        Transform background = UIKit.Panel(_bodyT, "Background", Vector3.zero,
            new Vector2(TabletLayout.Width, TabletLayout.Height), GlassTone.Base, TabletLayout.OuterRadius).transform;
        _faceT = background;

        _header = new TabletHeader(this, background);

        var content = new GameObject("Pages").transform;
        content.SetParent(background, false);
        _pagesT = content;
        _pages = new TabletPage?[6];
        _pages[(int)Page.Players] = new PlayersPage(this, content);

        _peek = new TextPeek(background);
        _peek.Rescan(_rootT);

        _root.SetActive(IsOpen || _closing);
    }

    private TabletPage? EnsurePage(int i)
    {
        if ((uint)i >= (uint)_pages.Length)
            return null;
        TabletPage? page = _pages[i];
        if (page == null && _pagesT != null)
        {
            page = (Page)i switch
            {
                Page.Inspect => new InspectPage(this, _pagesT),
                Page.Lobby => new LobbyPage(this, _pagesT),
                Page.World => new WorldPage(this, _pagesT),
                Page.Settings => new SettingsPage(this, _pagesT),
                Page.Theme => new ThemePage(this, _pagesT),
                _ => new PlayersPage(this, _pagesT),
            };
            _pages[i] = page;
            if (_rootT != null)
                _peek?.Rescan(_rootT);
        }
        return page;
    }

    private void ApplyPageVisibility()
    {
        EnsurePage((int)_page);
        for (int i = 0; i < _pages.Length; i++)
            _pages[i]?.SetVisible(i == (int)_page);
        _header?.SetActiveTab(_page);
    }

    // ---- placement & animation ----------------------------------------------------------------------------

    /// <summary>
    /// Floats the tablet just above the holding hand, facing the head. Smoothing is done in the player's
    /// turn frame so locomotion and snap turns never make the tablet lag behind, while hand tremor is damped.
    /// </summary>
    private bool Place()
    {
        if (_rootT == null)
            return false;
        Transform? hand = HandInput.HandFollower(InLeftHand);
        Transform? head = HandInput.Head;
        if (hand == null || head == null)
            return false;

        float playerScale = HandInput.PlayerScale;
        float userScale = Settings.TabletScale != null ? Mathf.Clamp(Settings.TabletScale.Value, 0.8f, 2f) : 1f;
        // Readability floor: small players / small TabletScale never shrink the text below ~80 % of its design size.
        float total = Mathf.Max(userScale * playerScale, MinEffectiveScale);

        Vector3 handPos = hand.position;
        Vector3 headPos = head.position;
        Vector3 towardHead = headPos - handPos;
        towardHead.y = 0f;
        float flatLen = towardHead.magnitude;
        towardHead = flatLen > 1e-4f ? towardHead / flatLen : Vector3.zero;

        // Lift scales with the tablet size so its lower edge stays near the hand at any TabletScale.
        Vector3 targetPos = handPos + Vector3.up * (0.10f * total) + towardHead * (0.04f * playerScale);
        Vector3 look = targetPos - headPos;
        Quaternion targetRot = look.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(look, Vector3.up) : _rootT.rotation;

        Transform? frame = ReferenceFrame();
        Vector3 localPos = frame != null ? frame.InverseTransformPoint(targetPos) : targetPos;
        Quaternion localRot = frame != null ? Quaternion.Inverse(frame.rotation) * targetRot : targetRot;

        if (_snapPlacement || !_hasSmooth)
        {
            _smoothLocalPos = localPos;
            _smoothLocalRot = localRot;
            _hasSmooth = true;
            _snapPlacement = false;
        }
        else
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            _smoothLocalPos = Vector3.Lerp(_smoothLocalPos, localPos, 1f - Mathf.Exp(-PosDamping * dt));
            _smoothLocalRot = Quaternion.Slerp(_smoothLocalRot, localRot, 1f - Mathf.Exp(-RotDamping * dt));
        }

        Vector3 pos = frame != null ? frame.TransformPoint(_smoothLocalPos) : _smoothLocalPos;
        Quaternion rot = frame != null ? frame.rotation * _smoothLocalRot : _smoothLocalRot;
        _rootT.SetPositionAndRotation(pos, rot);
        _rootT.localScale = new Vector3(total, total, total);
        return true;
    }

    private static Transform? ReferenceFrame()
    {
        GTPlayer? player = GTPlayer.Instance;
        if (player == null)
            return null;
        if (player.turnParent != null)
            return player.turnParent.transform;
        return player.transform;
    }

    /// <summary>Scale-in on open (ease-out cubic), quick scale-out on close. Returns false once fully closed.</summary>
    private bool Animate()
    {
        if (_bodyT == null || _root == null)
            return false;

        float elapsed = Time.unscaledTime - _animStart;
        float s;
        if (_closing)
        {
            float t = Mathf.Clamp01(elapsed / CloseSeconds);
            if (t >= 1f)
            {
                _closing = false;
                _bodyT.localScale = Vector3.one;
                _root.SetActive(false);
                return false;
            }
            float k = t * t;
            s = Mathf.Lerp(1f, 0.6f, k);
        }
        else
        {
            float t = Mathf.Clamp01(elapsed / OpenSeconds);
            float inv = 1f - t;
            float k = 1f - inv * inv * inv;
            s = Mathf.Lerp(0.35f, 1f, k);
        }

        if (!_root.activeSelf)
            _root.SetActive(true);
        _bodyT.localScale = new Vector3(s, s, 1f);
        return true;
    }

    // ---- pressing -----------------------------------------------------------------------------------------

    private void ResetPressState()
    {
        _peek?.Hide();
        _inside.Clear();
        _armed.Clear();
        _hasPrevTip = false;
        if (_hoverButton != null)
        {
            try
            {
                _hoverButton.SetHover(false);
            }
            catch (Exception ex)
            {
                Log.Once("Tablet.SetHover", ex);
            }
            _hoverButton = null;
        }
    }

    /// <summary>
    /// Fingertip of the free hand vs. every active tablet button. A press fires once on entering a button's
    /// volume, only when the finger came from the front (armed last frame) or swept through the face plane
    /// between frames (fast pokes), with a global debounce.
    /// </summary>
    private void HandlePresses()
    {
        if (_rootT == null)
            return;

        bool pressLeft = !InLeftHand;
        Vector3? tipN = HandInput.FingerTip(pressLeft);
        if (tipN == null)
        {
            ResetPressState();
            return;
        }

        Vector3 tip = tipN.Value;
        float now = Time.unscaledTime;
        bool animDone = now - _animStart >= OpenSeconds;
        bool canPress = animDone && now - _openedAt >= OpenPressGrace && now - _lastPressTime >= PressDebounce;

        GlassButton? hover = null;
        float hoverDepth = float.MaxValue;
        GlassButton? fire = null;

        _insideNext.Clear();
        _armedNext.Clear();

        IReadOnlyList<GlassButton> all = GlassButton.All;
        for (int i = 0; i < all.Count; i++)
        {
            GlassButton btn = all[i];
            if (btn == null || !btn.Interactable)
                continue;
            Transform bt = btn.transform;
            if (!bt.IsChildOf(_rootT))
                continue;

            Vector3 lp = bt.InverseTransformPoint(tip);
            Vector2 half = btn.Size * 0.5f;
            bool inRect = Mathf.Abs(lp.x) <= half.x + PressMargin && Mathf.Abs(lp.y) <= half.y + PressMargin;

            bool inside = btn.HitTest(tip, PressMargin);
            bool swept = false;
            if (!inside && _hasPrevTip && lp.z >= 0f)
            {
                Vector3 pp = bt.InverseTransformPoint(_prevTip);
                if (pp.z < 0f && pp.z > -ArmDepth)
                {
                    float k = pp.z / (pp.z - lp.z);
                    Vector3 x = Vector3.LerpUnclamped(pp, lp, k);
                    swept = Mathf.Abs(x.x) <= half.x + PressMargin && Mathf.Abs(x.y) <= half.y + PressMargin;
                }
            }

            if (inside)
                _insideNext.Add(btn);
            if (inRect && lp.z < 0.002f && lp.z > -ArmDepth)
                _armedNext.Add(btn);

            if (inRect && lp.z > -HoverDepth && lp.z < 0.01f)
            {
                float depth = Mathf.Abs(lp.z);
                if (depth < hoverDepth)
                {
                    hoverDepth = depth;
                    hover = btn;
                }
            }

            if (fire == null && canPress && (inside || swept) && !_inside.Contains(btn) && (_armed.Contains(btn) || swept))
                fire = btn;
        }

        (_inside, _insideNext) = (_insideNext, _inside);
        (_armed, _armedNext) = (_armedNext, _armed);
        _prevTip = tip;
        _hasPrevTip = true;

        // Hovering over cut-off text shows all of it (works alongside button hover; pushing in still presses).
        if (_peek != null && animDone && _peek.Update(tip, HoverDepth))
            HandInput.Haptic(pressLeft, 0.12f, 0.02f);

        if (!ReferenceEquals(hover, _hoverButton))
        {
            try
            {
                if (_hoverButton != null)
                    _hoverButton.SetHover(false);
                hover?.SetHover(true);
            }
            catch (Exception ex)
            {
                Log.Once("Tablet.SetHover", ex);
            }
            _hoverButton = hover;
        }

        if (fire != null)
        {
            _lastPressTime = now;
            // Mark it inside so a swept press can't refire next frame.
            _inside.Add(fire);
            HandInput.Haptic(pressLeft, 0.25f, 0.04f);
            try
            {
                fire.Press();
            }
            catch (Exception ex)
            {
                Log.Once("Tablet.Press", ex);
            }
        }
    }

    // ---- refresh ------------------------------------------------------------------------------------------

    private void RefreshIfDue()
    {
        float now = Time.unscaledTime;
        if (now < _nextRefresh)
            return;
        _nextRefresh = now + RefreshInterval;
        RefreshNow(force: false);
    }

    /// <summary>Refreshes header + visible page. Pages compare cached values, so this is cheap when idle.</summary>
    internal void RefreshNow(bool force)
    {
        if (!_built)
            return;
        force |= _dirty;
        _dirty = false;
        _header?.Refresh(force);
        int index = (int)_page;
        if ((uint)index < (uint)_pages.Length)
            _pages[index]?.Refresh(force);
    }

    /// <summary>Called by pages after a button changed state they display, for immediate feedback.</summary>
    internal void MarkDirty() => _dirty = true;

    // ---- helpers used by pages ----------------------------------------------------------------------------

    internal static bool LaserEnabled => LaserPointer.Instance != null && LaserPointer.Instance.Enabled;

    internal static void ToggleLaser()
    {
        LaserPointer? laser = LaserPointer.Instance;
        if (laser != null)
            laser.Enabled = !laser.Enabled;
    }
}

/// <summary>Header (wordmark, room info, LASER toggle) and the page tab row.</summary>
internal sealed class TabletHeader
{
    private readonly TextMeshPro _room;
    private readonly TextMeshPro _count;
    private readonly GlassButton _laser;
    private readonly GlassButton[] _tabs;
    private readonly TextMeshPro _subtitle;
    private int _recSecsShown = -2;

    private string? _roomShown;
    private int _countShown = int.MinValue;
    private bool _laserShown;

    private static readonly string[] TabNames = { "PLAYERS", "INSPECT", "LOBBY", "WORLD", "SETTINGS", "THEME" };

    /// <summary>Subtitle when not recording: what it is, and which release is running.</summary>
    private static string Tagline => s_tagline ??= "PLAYER CHECK" + GlassTheme.Separator + "V" + Constants.Version;
    private static string? s_tagline;

    public TabletHeader(TabletController owner, Transform parent)
    {
        var root = new GameObject("Header").transform;
        root.SetParent(parent, false);

        const float L = TabletLayout.Left;
        const float R = TabletLayout.Right;
        const float y = TabletLayout.HeaderY;

        // Wordmark + subtitle.
        TabletLayout.Text(root, "Wordmark", L, y + 0.004f, 0.10f, 0.018f, 1.35f, TextAlignmentOptions.Left,
            GlassTheme.Text, "TWISTY");
        _subtitle = TabletLayout.Text(root, "Subtitle", L, y - 0.0095f, 0.10f, 0.010f, 0.5f, TextAlignmentOptions.Left,
            GlassTheme.TextDim, Tagline);

        // LASER toggle: the hand-UI button that controls the laser.
        const float laserW = 0.068f;
        const float laserH = TabletLayout.HeaderH - 0.004f;
        _laser = GlassButton.Create(root, "LaserToggle", "LASER", new Vector3(R - laserW * 0.5f, y, TabletLayout.ZButton),
            new Vector2(laserW, laserH), TabletController.ToggleLaser, GlassTone.Raised, 0.8f);

        // Room code + player count, right-aligned against the laser button.
        float infoRight = R - laserW - 0.006f;
        const float infoW = 0.10f;
        _room = TabletLayout.Text(root, "Room", infoRight - infoW, y + 0.0045f, infoW, 0.012f, 0.7f,
            TextAlignmentOptions.Right, GlassTheme.Text, "");
        _count = TabletLayout.Text(root, "Count", infoRight - infoW, y - 0.0075f, infoW, 0.010f, 0.5f,
            TextAlignmentOptions.Right, GlassTheme.TextDim, "");

        // Tabs.
        _tabs = new GlassButton[TabNames.Length];
        float tabW = (TabletLayout.InnerWidth - TabletLayout.Gap * (TabNames.Length - 1)) / TabNames.Length;
        for (int i = 0; i < TabNames.Length; i++)
        {
            var page = (TabletController.Page)i;
            float cx = L + tabW * 0.5f + i * (tabW + TabletLayout.Gap);
            _tabs[i] = TabletLayout.Fit(GlassButton.Create(root, "Tab" + TabNames[i], TabNames[i], new Vector3(cx, TabletLayout.TabsY, TabletLayout.ZButton),
                new Vector2(tabW, TabletLayout.TabsH), () => owner.ShowPage(page), GlassTone.Raised, 0.52f));
        }
    }

    public void SetActiveTab(TabletController.Page page)
    {
        for (int i = 0; i < _tabs.Length; i++)
            _tabs[i].Toggled = i == (int)page;
    }

    public void Refresh(bool force)
    {
        // Subtitle doubles as the recording indicator.
        Recording.Recorder? rec = Recording.Recorder.Instance;
        int recSecs = rec != null && rec.IsRecording ? (int)(Time.unscaledTime - rec.StartedAt) : -1;
        if (force || recSecs != _recSecsShown)
        {
            _recSecsShown = recSecs;
            if (recSecs < 0)
            {
                _subtitle.SetText(Tagline);
                _subtitle.color = GlassTheme.TextDim;
            }
            else
            {
                _subtitle.SetText(string.Format(System.Globalization.CultureInfo.InvariantCulture, "REC {0}:{1:00}", recSecs / 60, recSecs % 60));
                _subtitle.color = GlassTheme.Bad;
            }
        }

        bool laser = TabletController.LaserEnabled;
        if (force || laser != _laserShown)
        {
            _laserShown = laser;
            _laser.Toggled = laser;
        }

        PlayerTracker? tracker = PlayerTracker.Instance;
        string room = tracker != null ? tracker.RoomCode : "";
        if (room == null)
            room = "";
        if (force || !string.Equals(room, _roomShown, StringComparison.Ordinal))
        {
            _roomShown = room;
            _room.SetText(room.Length > 0 ? room : "OFFLINE");
            _room.color = room.Length > 0 ? GlassTheme.Text : GlassTheme.TextDim;
        }

        int count = tracker != null && room.Length > 0 ? tracker.RoomPlayerCount : -1;
        if (force || count != _countShown)
        {
            _countShown = count;
            if (count < 0)
                _count.SetText("NOT IN A ROOM");
            else if (count == 1)
                _count.SetText("1 PLAYER");
            else
                _count.SetText("{0} PLAYERS", count);
        }
    }
}
