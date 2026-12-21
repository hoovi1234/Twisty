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
/// The floating glass menu. Y or B summons it in front of you, a little below eye level; press either again to put it
/// away (or, when you've turned away from it, to call it back). It floats: it bobs gently, springs open, and drifts
/// back in front of you when you turn more than <see cref="FollowDeadzone"/> degrees away (<c>Tablet.FollowView</c>).
/// You point at it with either hand's laser (<see cref="LaserPointer"/>): the beam stops on the glass with a cursor,
/// buttons light up under it, and the trigger clicks them. While you inspect a player, a card beside it shows their
/// gorilla live (<see cref="PlayerPortrait"/>).
/// <para>
/// Menu-local space: origin at the panel centre, +X right, +Y up, the visible face looks toward -Z (the player).
/// All sizes are metres at menu scale 1; the menu is shown <see cref="FloatScale"/> times bigger, further away.
/// </para>
/// </summary>
public sealed class TabletController : MonoBehaviour
{
    public static TabletController? Instance { get; private set; }

    public enum Page { Players, Inspect, Lobby, World, Settings, Theme }

    /// <summary>True while the menu is shown (false as soon as a close starts).</summary>
    public bool IsOpen { get; private set; }

    /// <summary>Currently displayed page.</summary>
    internal Page CurrentPage => _page;

    // ---- tuning -------------------------------------------------------------------------------------------
    private const float MinEffectiveScale = 0.8f;
    /// <summary>The design is shown this much bigger, as it floats further away than a hand-held tablet.</summary>
    private const float FloatScale = 1.6f;
    private const float FloatDistance = 0.6f;        // metres from the eyes at player scale 1
    private const float FloatDrop = 0.13f;           // below eye level
    private const float FollowDeadzone = 32f;        // degrees you can look away before it drifts after you
    private const float RecallAngle = 40f;           // Y/B with the menu further than this from your gaze calls it back
    private const float RefreshInterval = 0.2f;      // ≤ 5 Hz text refresh
    private const float OpenPressGrace = 0.25f;      // ignore clicks right after opening
    private const float BobHeight = 0.0035f;
    private const float BobSpeed = 1.35f;
    private const float SwayDeg = 0.7f;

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
    private LaserSurface? _surface;
    private GlassHalo? _halo;
    private PlayerPortrait? _portrait;

    private bool _closing;
    private bool _snapPlacement;
    private float _openedAt;

    // placement springs, in the player's turn frame (see Place)
    private Vector3 _posL, _posV;
    private float _yaw, _yawV, _yawTarget;
    private bool _following;
    private Quaternion _rotSmooth = Quaternion.identity;
    private float _bobClock;

    // open/close spring (0 closed .. 1 open, overshoots on the way in)
    private float _open, _openV;

    // page slide-in
    private float _pageX, _pageXV, _pageS = 1f, _pageSV;
    private Transform? _pageAnimT;

    private float _nextRefresh;
    private bool _dirty = true;

    private PlayerTracker? _subscribedTracker;
    private LaserPointer? _subscribedLaser;

    // ---- desktop mirror -----------------------------------------------------------------------------------
    /// <summary>Set by the desktop window while the menu mirror is shown.</summary>
    internal static bool MirrorWanted;
    /// <summary>The mirror camera frames the menu with this much extra room (1 = edge to edge).</summary>
    internal const float MirrorMargin = 1.03f;
    private const int MirrorWidth = 1400;
    private const int MirrorHeight = 980;   // same aspect as the menu (0.30 x 0.21)
    private const float MirrorDistance = 0.5f;
    // Where the menu waits while only the desktop mirror shows it: far above the play space, out of sight.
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
            _portrait?.Destroy();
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
                Summon(left: true);
            else if (HandInput.BDown)
                Summon(left: false);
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
            // Put away: park it out of sight for the desktop mirror, or keep it hidden.
            if (MirrorWanted && EnsureBuilt() && _root != null)
            {
                Park();
                _portrait?.Update(null, 0f);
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

        float dt = UiMotion.Dt;
        if (!Place(dt))
        {
            // Player not spawned / transforms missing: keep hidden until they come back.
            if (_root.activeSelf)
                _root.SetActive(false);
            return;
        }

        if (!Animate(dt))
            return; // close finished

        AnimatePage(dt);
        _header?.Animate(dt);
        _portrait?.Update(PortraitTarget(), _open);

        if (IsOpen)
        {
            // The laser's spot on the glass reveals cut-off text, like the mouse on the desktop mirror.
            Vector3? point = LaserPointer.Instance != null && _rootT != null ? LaserPointer.Instance.UiPointOn(_rootT) : null;
            if (_peek != null && Time.unscaledTime - _openedAt > OpenPressGrace && _peek.Update(point, 0.004f))
                UiSound.Hover();
            RefreshIfDue();
        }
    }

    /// <summary>The player the portrait card shows: the inspected one, while their PLAYER or LIVE tab is up.</summary>
    private PlayerInfo? PortraitTarget()
    {
        if (!IsOpen || _page != Page.Inspect)
            return null;
        if ((uint)Page.Inspect < (uint)_pages.Length && _pages[(int)Page.Inspect] is InspectPage inspect && !inspect.ShowsPlayer)
            return null;
        return PlayerTracker.Instance?.Selected;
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
        {
            _bodyT.localScale = Vector3.one;
            _bodyT.localPosition = Vector3.zero;
            _bodyT.localRotation = Quaternion.identity;
        }
    }

    /// <summary>Points the mirror camera at the menu face (wherever it is) and enables it while wanted.</summary>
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
    /// left) or null when outside. Hover is shown only while the menu is parked, so it never fights the laser.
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
                if (b == null || !b.isActiveAndEnabled || !b.transform.IsChildOf(_faceT) || !b.HitTest(world, 0f))
                    continue;
                float area = b.Size.x * b.Size.y;   // the smallest button under the pointer is the innermost
                if (area < best)
                {
                    best = area;
                    hit = b;
                }
            }
        }

        // The mouse drives the text peek only while the menu is parked; in VR the laser owns it.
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

    /// <summary>Opens the menu in front of you. <paramref name="fromLeft"/> says which controller buzzes.</summary>
    public void Open(bool fromLeft)
    {
        if (IsOpen && !_closing)
            return;

        bool fromClosed = !_closing || _open < 0.3f;
        IsOpen = true;
        _closing = false;
        _openedAt = Time.unscaledTime;
        if (fromClosed)
        {
            _snapPlacement = true;
            _open = 0f;
            _openV = 0f;
        }
        _dirty = true;
        _peek?.Hide();
        if (_surface != null)
            _surface.ReadyAt = Time.unscaledTime + OpenPressGrace;
        if (_root != null && !_root.activeSelf)
            _root.SetActive(true);
        HandInput.Haptic(fromLeft, 0.15f, 0.03f);
        UiSound.Open();
    }

    /// <summary>Closes the menu (it springs shut, then hides).</summary>
    public void Close()
    {
        if (!IsOpen)
            return;
        IsOpen = false;
        _closing = _root != null && _root.activeSelf;
        _peek?.Hide();
        UiSound.Close();
    }

    /// <summary>Switches the visible page (remembered while closed).</summary>
    public void ShowPage(Page p)
    {
        Page before = _page;
        _page = p;
        _dirty = true;
        if (!_built)
            return;
        try
        {
            ApplyPageVisibility();
            _peek?.Hide();
            RefreshNow(force: true);
            if (p != before)
                StartPageAnim((int)p > (int)before ? 1f : -1f);
        }
        catch (Exception ex)
        {
            Log.Once("Tablet.ShowPage", ex);
        }
    }

    /// <summary>
    /// Y or B: opens the menu; with it open, puts it away, unless you've turned away from it, which calls it back in
    /// front of you instead.
    /// </summary>
    private void Summon(bool left)
    {
        if (!IsOpen)
        {
            Open(left);
            return;
        }
        if (OutOfView())
        {
            _following = true;
            HandInput.Haptic(left, 0.12f, 0.03f);
            UiSound.Open();
            return;
        }
        Close();
        HandInput.Haptic(left, 0.1f, 0.02f);
    }

    /// <summary>True when the menu is well away from where you look.</summary>
    private bool OutOfView()
    {
        Transform? head = HandInput.Head;
        if (head == null || _rootT == null)
            return false;
        Vector3 d = _rootT.position - head.position;
        return d.sqrMagnitude > 1e-6f && Vector3.Angle(head.forward, d) > RecallAngle;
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
    /// Builds the (hidden) menu a couple of seconds after the UI theme is ready so the first Y/B press does not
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
            _portrait?.Destroy();
            _portrait = null;
            if (_root != null)
                Destroy(_root);
            _root = null;
            _rootT = null;
            _bodyT = null;
            _header = null;
            _surface = null;
            _halo = null;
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

        // The body is what the open/close animation moves; the root carries placement and user scale.
        var body = new GameObject("Body");
        _bodyT = body.transform;
        _bodyT.SetParent(_rootT, false);

        var size = new Vector2(TabletLayout.Width, TabletLayout.Height);
        _halo = UIKit.Halo(_bodyT, "Halo", Vector3.zero, size, TabletLayout.OuterRadius);

        // Everything else is parented under the background so UIKit's depth ordering draws it on top of the glass.
        Transform background = UIKit.Panel(_bodyT, "Background", Vector3.zero, size, GlassTone.Base, TabletLayout.OuterRadius).transform;
        _faceT = background;
        _surface = background.gameObject.AddComponent<LaserSurface>();
        _surface.Size = size;
        _surface.Halo = _halo;

        _header = new TabletHeader(this, background);

        var content = new GameObject("Pages").transform;
        content.SetParent(background, false);
        _pagesT = content;
        _pages = new TabletPage?[6];
        _pages[(int)Page.Players] = new PlayersPage(this, content);

        _peek = new TextPeek(background);
        _peek.Rescan(_rootT);

        // The portrait card hangs off the left edge, turned a little toward you, so the two wrap around your view.
        const float gap = 0.014f;
        var cardPos = new Vector3(-TabletLayout.Width * 0.5f - gap - PlayerPortrait.CardW * 0.5f, 0f, -0.012f);
        _portrait = new PlayerPortrait(_bodyT, cardPos, Quaternion.Euler(0f, -20f, 0f));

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
    /// Floats the menu in front of you. Everything is worked out in the player's turn frame (position and rotation
    /// only), so running, swinging and snap turns carry it along rigidly; inside that frame it is a set of springs: the
    /// way it faces only follows your head once you look more than <see cref="FollowDeadzone"/> degrees away, and its
    /// position eases after its target, which makes it drift and settle rather than stick to your face.
    /// </summary>
    private bool Place(float dt)
    {
        if (_rootT == null)
            return false;
        Transform? head = HandInput.Head;
        if (head == null)
            return false;

        Transform? frame = ReferenceFrame();
        Vector3 fpos = frame != null ? frame.position : Vector3.zero;
        Quaternion frot = frame != null ? frame.rotation : Quaternion.identity;
        Quaternion inv = Quaternion.Inverse(frot);

        Vector3 headL = inv * (head.position - fpos);
        Vector3 fwdL = inv * head.forward;
        fwdL.y = 0f;
        if (fwdL.sqrMagnitude < 0.02f)
        {
            // Looking straight up or down: the top of the head points the way you face.
            Vector3 upL = inv * head.up;
            fwdL = new Vector3(upL.x, 0f, upL.z) * (Vector3.Dot(head.forward, frot * Vector3.up) < 0f ? 1f : -1f);
        }
        float headYaw = fwdL.sqrMagnitude > 1e-6f ? Mathf.Atan2(fwdL.x, fwdL.z) * Mathf.Rad2Deg : _yaw;

        float playerScale = HandInput.PlayerScale;
        float userScale = Settings.TabletScale != null ? Mathf.Clamp(Settings.TabletScale.Value, 0.8f, 2f) : 1f;
        // Readability floor: small players / small sizes never shrink the text below ~80 % of its design size.
        float total = Mathf.Max(userScale * playerScale, MinEffectiveScale) * FloatScale;
        float reach = Mathf.Max(playerScale, 0.5f);
        float dist = FloatDistance * reach * (0.8f + 0.2f * userScale);
        float drop = FloatDrop * reach;

        bool follow = Settings.MenuFollow == null || Settings.MenuFollow.Value;
        if (_snapPlacement)
        {
            _yaw = _yawTarget = headYaw;
            _yawV = 0f;
            _following = false;
        }
        else
        {
            if (!_following && follow && Mathf.Abs(Mathf.DeltaAngle(_yawTarget, headYaw)) > FollowDeadzone)
                _following = true;
            if (_following)
            {
                _yawTarget = headYaw;
                if (Mathf.Abs(Mathf.DeltaAngle(_yaw, headYaw)) < 3f)
                    _following = false;
            }
            UiMotion.SpringAngle(ref _yaw, ref _yawV, _yawTarget, 6.5f, 0.85f, dt);
        }

        float yawRad = _yaw * Mathf.Deg2Rad;
        var dirL = new Vector3(Mathf.Sin(yawRad), 0f, Mathf.Cos(yawRad));
        Vector3 targetL = new Vector3(headL.x, headL.y - drop, headL.z) + dirL * dist;
        if (_snapPlacement)
        {
            _posL = targetL;
            _posV = Vector3.zero;
            _snapPlacement = false;
        }
        else
        {
            UiMotion.Spring(ref _posL, ref _posV, targetL, 5.5f, 0.78f, dt);
        }

        // A slow bob and sway, so it reads as floating rather than bolted to the air.
        _bobClock += dt;
        float bob = Mathf.Sin(_bobClock * BobSpeed) * BobHeight * total / FloatScale;
        Vector3 pos = fpos + frot * (_posL + new Vector3(0f, bob, 0f));

        Vector3 look = pos - head.position;
        Vector3 up = frot * Vector3.up;
        Quaternion want = look.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(look, up) : _rootT.rotation;
        want *= Quaternion.Euler(Mathf.Sin(_bobClock * 0.9f) * SwayDeg * 0.6f, 0f, Mathf.Sin(_bobClock * 0.7f + 1.3f) * SwayDeg);
        _rotSmooth = !_root!.activeSelf || _open < 0.05f ? want : Quaternion.Slerp(_rotSmooth, want, 1f - Mathf.Exp(-14f * dt));

        _rootT.SetPositionAndRotation(pos, _rotSmooth);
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

    /// <summary>
    /// Open: a bouncy spring from nothing (it rises into place and tips up to face you, overshooting a touch). Close:
    /// a firm spring back down and away. Returns false once fully closed.
    /// </summary>
    private bool Animate(float dt)
    {
        if (_bodyT == null || _root == null)
            return false;

        if (_closing)
            UiMotion.Spring(ref _open, ref _openV, 0f, 24f, 1f, dt);
        else
            UiMotion.Spring(ref _open, ref _openV, 1f, 13f, 0.55f, dt);

        if (_closing && _open < 0.04f)
        {
            _closing = false;
            _open = 0f;
            _openV = 0f;
            _bodyT.localScale = Vector3.one;
            _bodyT.localPosition = Vector3.zero;
            _bodyT.localRotation = Quaternion.identity;
            _portrait?.Hide();
            _root.SetActive(false);
            return false;
        }

        if (!_root.activeSelf)
            _root.SetActive(true);
        float k = Mathf.Max(_open, 0f);
        float s = Mathf.Max(0.001f, Mathf.Lerp(0.3f, 1f, Mathf.Min(k, 1.15f)));
        float rest = 1f - Mathf.Clamp01(k);
        _bodyT.localScale = new Vector3(s, s, s);
        _bodyT.localPosition = new Vector3(0f, -0.06f * rest, 0.03f * rest);
        _bodyT.localRotation = Quaternion.Euler(-28f * rest, 0f, 0f);
        if (_halo != null)
            _halo.Fade = Mathf.Clamp01(k);
        return true;
    }

    private void StartPageAnim(float dir)
    {
        int i = (int)_page;
        _pageAnimT = (uint)i < (uint)_pages.Length ? _pages[i]?.Transform : null;
        _pageX = dir * 0.016f;
        _pageXV = 0f;
        _pageS = 0.96f;
        _pageSV = 0f;
        _halo?.Kick(0.25f);
    }

    /// <summary>A new page glides in from the side of its tab and settles with a little spring.</summary>
    private void AnimatePage(float dt)
    {
        if (_pageAnimT == null)
            return;
        UiMotion.Spring(ref _pageX, ref _pageXV, 0f, 22f, 0.72f, dt);
        UiMotion.Spring(ref _pageS, ref _pageSV, 1f, 22f, 0.72f, dt);
        if (UiMotion.Settled(_pageX, _pageXV, 0f, 0.00005f) && UiMotion.Settled(_pageS, _pageSV, 1f, 0.0005f))
        {
            _pageX = 0f;
            _pageS = 1f;
            _pageAnimT.localPosition = Vector3.zero;
            _pageAnimT.localScale = Vector3.one;
            _pageAnimT = null;
            return;
        }
        _pageAnimT.localPosition = new Vector3(_pageX, 0f, 0f);
        _pageAnimT.localScale = new Vector3(_pageS, _pageS, 1f);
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

/// <summary>Header (wordmark, room info, LASER toggle) and the page tab row with its sliding indicator.</summary>
internal sealed class TabletHeader
{
    private readonly TextMeshPro _room;
    private readonly TextMeshPro _count;
    private readonly GlassButton _laser;
    private readonly GlassButton[] _tabs;
    private readonly TextMeshPro _subtitle;
    private readonly Transform _indicator;
    private readonly MeshRenderer _indicatorR;
    private readonly float _tabW;
    private int _recSecsShown = -2;

    private string? _roomShown;
    private int _countShown = int.MinValue;
    private bool _laserShown;

    // indicator spring (x in header-local metres) and its colour
    private float _indX, _indV;
    private bool _indPlaced;
    private int _activeTab;
    private Color _indColor = new(-1f, -1f, -1f, -1f);

    private static readonly string[] TabNames = { "PLAYERS", "INSPECT", "LOBBY", "WORLD", "SETTINGS", "THEME" };

    /// <summary>Subtitle when not recording: what it is, and which release is running.</summary>
    private static string Tagline => s_tagline ??= "PLAYER CHECK" + GlassTheme.Separator + "V" + Constants.Version;
    private static string? s_tagline;

    private const float IndicatorH = 0.0017f;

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

        // LASER toggle: the player-picking laser (the menu's own pointer always works).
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
        _tabW = tabW;
        for (int i = 0; i < TabNames.Length; i++)
        {
            var page = (TabletController.Page)i;
            float cx = TabX(i);
            _tabs[i] = TabletLayout.Fit(GlassButton.Create(root, "Tab" + TabNames[i], TabNames[i], new Vector3(cx, TabletLayout.TabsY, TabletLayout.ZButton),
                new Vector2(tabW, TabletLayout.TabsH), () => owner.ShowPage(page), GlassTone.Raised, 0.52f));
        }

        // A glowing bar under the active tab that slides (and stretches) to the next one.
        var ind = new GameObject("TabIndicator");
        _indicator = ind.transform;
        _indicator.SetParent(root, false);
        _indicator.localPosition = new Vector3(TabX(0), TabletLayout.TabsY - TabletLayout.TabsH * 0.5f - 0.0036f, TabletLayout.ZContent);
        _indicator.localScale = new Vector3(tabW * 0.5f, IndicatorH, 1f);
        ind.AddComponent<MeshFilter>().sharedMesh = GlassTheme.Quad;
        _indicatorR = ind.AddComponent<MeshRenderer>();
        _indicatorR.sharedMaterial = GlassTheme.SolidWhite(1);
        GlassTheme.Configure(_indicatorR);
    }

    private float TabX(int i) => TabletLayout.Left + _tabW * 0.5f + i * (_tabW + TabletLayout.Gap);

    public void SetActiveTab(TabletController.Page page)
    {
        _activeTab = (int)page;
        for (int i = 0; i < _tabs.Length; i++)
            _tabs[i].Toggled = i == (int)page;
    }

    /// <summary>Per frame while the menu shows: the indicator's spring and colour.</summary>
    public void Animate(float dt)
    {
        float target = TabX(_activeTab);
        if (!_indPlaced)
        {
            _indPlaced = true;
            _indX = target;
            _indV = 0f;
        }
        UiMotion.Spring(ref _indX, ref _indV, target, 20f, 0.68f, dt);
        // Stretches with speed, like a drop of liquid.
        float w = _tabW * 0.5f + Mathf.Min(Mathf.Abs(_indV) * 0.045f, _tabW * 0.9f);
        Vector3 p = _indicator.localPosition;
        _indicator.localPosition = new Vector3(_indX, p.y, p.z);
        _indicator.localScale = new Vector3(w, IndicatorH, 1f);

        Color a = GlassTheme.Accent;
        var c = new Color(Mathf.Lerp(a.r, 1f, 0.35f), Mathf.Lerp(a.g, 1f, 0.35f), Mathf.Lerp(a.b, 1f, 0.35f), 0.95f);
        if (c != _indColor)
        {
            _indColor = c;
            GlassTheme.TintDot(_indicatorR, c);
        }
    }

    public void Refresh(bool force)
    {
        // Subtitle doubles as the recording indicator, and says when the camera's MUTE has you muted for others.
        Recording.Recorder? rec = Recording.Recorder.Instance;
        int recSecs = rec != null && rec.IsRecording ? (int)(Time.unscaledTime - rec.StartedAt) : Jarvis.VoiceTap.MuteOthers ? -3 : -1;
        if (force || recSecs != _recSecsShown)
        {
            _recSecsShown = recSecs;
            if (recSecs == -3)
            {
                _subtitle.SetText("MUTED FOR OTHERS");
                _subtitle.color = GlassTheme.Warn;
            }
            else if (recSecs < 0)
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
