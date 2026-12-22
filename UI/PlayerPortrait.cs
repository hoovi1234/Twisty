using System;
using Twisty.Config;
using Twisty.Input;
using Twisty.Players;
using TMPro;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// The card that floats beside the menu while you inspect a player: their gorilla, live, plus their name, distance and
/// verdict. Drag across the view with the laser (trigger held) to spin it around them; let go and it drifts on from
/// there. Two views, switched with the card's VIEW button and kept in <c>Tablet.InspectHologram</c>:
/// <list type="bullet">
/// <item>3D (default): a hologram of the gorilla in the terrain around them (<see cref="PortraitHologram"/>).</item>
/// <item>2D: a small camera of the card's own that orbits them slowly. It sees what the game's third-person camera
/// sees, minus <c>LCKHide</c> and Twisty's UI layer, through a depth slab around the player (near and far clip planes
/// around them), so walls between you and them drop out. At CLOSE range the slab hugs the player, who stands alone on
/// a dark backdrop; at longer ranges the camera pulls back and up and the slab widens, so the map around them shows.
/// It renders only while the card shows, at <see cref="Fps"/>, into a small texture.</item>
/// </list>
/// The RANGE button (<c>Tablet.InspectRange</c>) sets how much of the surroundings either view shows. Everything is local.
/// </summary>
internal sealed class PlayerPortrait
{
    // Card layout (card-local metres, face toward -Z, at menu scale 1).
    public const float CardW = 0.118f;
    public const float CardH = TabletLayout.Height;
    private const float CardRadius = 0.014f;
    private const float Pad = 0.008f;
    private const float ScreenW = CardW - 2f * Pad;
    private const float ScreenH = 0.114f;
    private const float ScreenCy = CardH * 0.5f - Pad - 0.012f - ScreenH * 0.5f;

    private const int TexW = 320, TexH = 358;   // ScreenW : ScreenH
    private const float ButtonH = 0.016f;
    private const float ButtonsY = ScreenCy - ScreenH * 0.5f - 0.003f - ButtonH * 0.5f;
    private const float Fps = 30f;
    private const float FovDeg = 26f;
    private const float RangeFovDeg = 34f;     // 2D at RANGE 4 M and up
    private const float RangeElevationDeg = 24f;
    private const float HoloCloseRange = 2.5f;  // the 3D view's radius at CLOSE

    // RANGE steps (Tablet.InspectRange): world metres around the player; 0 is CLOSE.
    private static readonly float[] RangeMetres = { 0f, 4f, 10f, 20f };
    private static readonly string[] RangeLabels = { "RANGE CLOSE", "RANGE 4 M", "RANGE 10 M", "RANGE 20 M" };
    private const float AutoSwayDeg = 38f;      // the camera drifts this far either side of the player's front
    private const float AutoSwaySpeed = 0.35f;
    private const float DragDegPerMetre = 1600f;  // the card's width is about half a turn
    private const float ResumeAfter = 2.5f;      // seconds after a drag before the drift resumes

    private readonly GameObject _root;
    private readonly Transform _rootT;
    private readonly Transform _cardT;
    private readonly LaserSurface _surface;
    private readonly GlassHalo _halo;
    private readonly TextMeshPro _name;
    private readonly TextMeshPro _distance;
    private readonly TextMeshPro _verdict;
    private readonly TextMeshPro _hint;
    private readonly GameObject _liveDot;
    private readonly Renderer? _swatch;
    private readonly MeshRenderer _verdictBar;
    private readonly GameObject _away;
    private readonly MeshRenderer _picture;
    private readonly PortraitHologram _hologram;
    private readonly GlassButton _viewButton;
    private readonly GlassButton _rangeButton;
    private float _side;            // -1: left of the menu, +1: right of it
    private Vector3 _restPos;
    private Quaternion _restRot;

    private Camera? _cam;
    private RenderTexture? _rt;
    private Material? _screenMat;
    private float _nextRender;

    // show/hide spring (0 hidden .. 1 shown)
    private float _show, _showV;
    private bool _want;

    // orbit
    private PlayerInfo? _target;
    private float _yawOffset;       // set by dragging
    private float _swayClock;
    private float _dragStartX;
    private float _dragStartYaw;
    private bool _dragging;
    private float _resumeAt;
    private float _yawSmooth, _yawV;
    private bool _hasYaw;

    // shown values
    private int _version = int.MinValue;
    private int _tenthsShown = int.MinValue;
    private int _visibleShown = -1;
    private int _modeShown = -1;

    public PlayerPortrait(Transform parent)
    {
        _root = new GameObject("Portrait");
        _rootT = _root.transform;
        _rootT.SetParent(parent, false);
        SetSide(-1f, 0f);

        _halo = UIKit.Halo(_rootT, "Halo", Vector3.zero, new Vector2(CardW, CardH), CardRadius);
        _halo.Strength = 0.3f;
        _cardT = UIKit.Panel(_rootT, "Card", Vector3.zero, new Vector2(CardW, CardH), GlassTone.Base, CardRadius).transform;
        _surface = _cardT.gameObject.AddComponent<LaserSurface>();
        _surface.Size = new Vector2(CardW, CardH);
        _surface.Halo = _halo;
        _surface.Pressed = OnPressed;
        _surface.Dragged = OnDragged;
        _surface.Released = OnReleased;

        const float L = -CardW * 0.5f + Pad;
        float topY = CardH * 0.5f - Pad - 0.005f;
        _liveDot = UIKit.Dot(_cardT, "LiveDot", new Vector3(L + 0.003f, topY, TabletLayout.ZContent), 0.0055f, GlassTheme.Bad);
        TabletLayout.Text(_cardT, "LiveCaption", L + 0.008f, topY, 0.05f, 0.009f, 0.45f, TextAlignmentOptions.Left, GlassTheme.TextDim, "LIVE VIEW");
        _distance = TabletLayout.Text(_cardT, "Distance", CardW * 0.5f - Pad - 0.05f, topY, 0.05f, 0.009f, 0.45f,
            TextAlignmentOptions.Right, GlassTheme.TextDim);

        // The picture, in a dark frame.
        Transform frame = UIKit.Panel(_cardT, "Frame", new Vector3(0f, ScreenCy, TabletLayout.ZContent),
            new Vector2(ScreenW + 0.004f, ScreenH + 0.004f), GlassTone.Dark, 0.008f).transform;
        _rt = new RenderTexture(TexW, TexH, 24, RenderTextureFormat.ARGB32) { name = "TwistyPortrait", antiAliasing = 2 };
        _screenMat = GlassTheme.CreateScreenMaterial(_rt, 1);
        _picture = Quad(frame, "Picture", ScreenW, ScreenH, -0.0006f);
        _picture.sharedMaterial = _screenMat;

        // The 3D view floats in front of the frame.
        _hologram = new PortraitHologram(_cardT, new Vector3(0f, ScreenCy - 0.012f, -0.05f), UIKit.ComputeBand(_cardT));

        // View and range.
        float bw = (ScreenW - 0.004f) * 0.5f;
        _viewButton = TabletLayout.Button(_cardT, "View", "3D VIEW", -bw * 0.5f - 0.002f, ButtonsY, bw, ButtonH, ToggleView, 0.42f);
        _rangeButton = TabletLayout.Button(_cardT, "Range", RangeLabels[0], bw * 0.5f + 0.002f, ButtonsY, bw, ButtonH, NextRange, 0.42f);

        // Shown over the picture when the player's gorilla isn't loaded (too far, or gone).
        _away = new GameObject("Away");
        _away.transform.SetParent(frame, false);
        TabletLayout.Paragraph(_away.transform, "Text", 0f, 0f, ScreenW - 0.01f, 0.03f, 0.55f, GlassTheme.TextDim, "OUT OF SIGHT");
        _away.SetActive(false);

        _hint = TabletLayout.Text(frame, "Hint", -ScreenW * 0.5f + 0.004f, -ScreenH * 0.5f + 0.006f, ScreenW - 0.008f, 0.008f, 0.36f,
            TextAlignmentOptions.Center, GlassTheme.TextDim, "DRAG TO SPIN");

        // Name, verdict.
        float nameY = ButtonsY - ButtonH * 0.5f - 0.004f - 0.008f;
        var swatch = UIKit.Dot(_cardT, "Swatch", new Vector3(L + 0.004f, nameY, TabletLayout.ZContent), 0.008f, Color.white);
        _swatch = TabletLayout.DotRenderer(swatch);
        _name = TabletLayout.Text(_cardT, "Name", L + 0.010f, nameY, ScreenW - 0.010f, 0.014f, 0.72f, TextAlignmentOptions.Left, GlassTheme.Text);
        float verdictY = nameY - 0.016f;
        _verdict = TabletLayout.Text(_cardT, "Verdict", L, verdictY, ScreenW, 0.010f, 0.48f, TextAlignmentOptions.Left, GlassTheme.Good);
        _verdictBar = Quad(_cardT, "VerdictBar", ScreenW, 0.0022f, TabletLayout.ZContent - 0.0005f);
        _verdictBar.transform.localPosition = new Vector3(0f, -CardH * 0.5f + Pad + 0.001f, TabletLayout.ZContent - 0.0005f);
        _verdictBar.sharedMaterial = GlassTheme.SolidWhite(1);
        GlassTheme.TintDot(_verdictBar, GlassTheme.Good);

        _root.SetActive(false);
    }

    /// <summary>
    /// Hangs the card off the menu's left (-1) or right (+1) edge, <paramref name="extra"/> metres further out (past the
    /// side strip), turned a little toward you so the two wrap around your view.
    /// </summary>
    public void SetSide(float side, float extra)
    {
        const float gap = 0.014f;
        _side = side;
        _restPos = new Vector3(side * (TabletLayout.Width * 0.5f + extra + gap + CardW * 0.5f), 0f, -0.012f);
        _restRot = Quaternion.Euler(0f, side * 20f, 0f);
        _rootT.localPosition = _restPos;
        _rootT.localRotation = _restRot;
    }

    /// <summary>Who to show (null: slide the card away). Call every frame from the menu's LateUpdate.</summary>
    public void Update(PlayerInfo? info, float menuOpen)
    {
        float dt = UiMotion.Dt;
        _want = info != null;
        if (!_want && _cam != null && _cam.enabled)
            _cam.enabled = false;
        if (info != null && !ReferenceEquals(info, _target))
        {
            _target = info;
            _version = int.MinValue;
            _tenthsShown = int.MinValue;
            _yawOffset = 0f;
            _hasYaw = false;
            _swayClock = 0f;
            _hologram.Invalidate();
        }

        UiMotion.Spring(ref _show, ref _showV, _want ? 1f : 0f, _want ? 15f : 22f, _want ? 0.62f : 1f, dt);
        float show = Mathf.Clamp(_show, 0f, 1.2f) * Mathf.Clamp01(menuOpen);
        if (!_want && _show < 0.02f)
        {
            _show = 0f;
            _showV = 0f;
            if (_root.activeSelf)
                _root.SetActive(false);
            if (_cam != null && _cam.enabled)
                _cam.enabled = false;
            _target = null;
            _dragging = false;
            _hologram.SetVisible(false);
            _modeShown = -1;
            return;
        }
        if (!_root.activeSelf)
            _root.SetActive(true);

        // Slides out from behind the menu's edge, swinging open like a door.
        float hidden = 1f - Mathf.Clamp01(show);
        _rootT.localPosition = _restPos + new Vector3(-_side * CardW * 0.55f * hidden, 0f, 0.02f * hidden);
        _rootT.localRotation = _restRot * Quaternion.Euler(0f, _side * 70f * hidden, 0f);
        float s = Mathf.Max(0.001f, Mathf.Lerp(0.7f, 1f, show));
        _rootT.localScale = new Vector3(s, s, s);
        _halo.Fade = Mathf.Clamp01(show);
        _surface.enabled = show > 0.9f;

        PlayerInfo? p = _target;
        if (p == null)
            return;
        RefreshText(p);
        Film(p, dt);
    }

    /// <summary>Hides the card at once and stops its camera (the menu finished closing).</summary>
    public void Hide()
    {
        _want = false;
        _show = 0f;
        _showV = 0f;
        _target = null;
        _dragging = false;
        if (_cam != null && _cam.enabled)
            _cam.enabled = false;
        _hologram.SetVisible(false);
        _modeShown = -1;
        if (_root.activeSelf)
            _root.SetActive(false);
    }

    public void Destroy()
    {
        _hologram.Destroy();
        if (_cam != null)
            UnityEngine.Object.Destroy(_cam.gameObject);
        if (_rt != null)
            UnityEngine.Object.Destroy(_rt);
        if (_screenMat != null)
            UnityEngine.Object.Destroy(_screenMat);
        _cam = null;
        _rt = null;
        _screenMat = null;
    }

    // ------------------------------------------------------------------ view and range

    private static bool Hologram => Settings.InspectHologram.Value;

    private static int RangeIndex => Mathf.Clamp(Settings.InspectRange.Value, 0, RangeMetres.Length - 1);

    private void ToggleView() => Settings.InspectHologram.Value = !Settings.InspectHologram.Value;

    private void NextRange() => Settings.InspectRange.Value = (RangeIndex + 1) % RangeMetres.Length;

    /// <summary>Button labels, the picture and the hologram for the current view. Cheap when nothing changed.</summary>
    private void RefreshMode(bool visible)
    {
        bool holo = Hologram;
        int range = RangeIndex;
        int mode = (holo ? 1 : 0) | (range << 1) | (visible ? 64 : 0);
        if (mode == _modeShown)
            return;
        _modeShown = mode;
        _viewButton.SetLabel(holo ? "3D VIEW" : "2D VIEW");
        _viewButton.Toggled = holo;
        _rangeButton.SetLabel(RangeLabels[range]);
        TabletLayout.SetActive(_picture.gameObject, !holo);
        _hologram.SetVisible(holo && visible);
        if (holo && _cam != null && _cam.enabled)
            _cam.enabled = false;
    }

    // ------------------------------------------------------------------ dragging

    private void OnPressed(Vector2 local)
    {
        _dragging = true;
        _dragStartX = local.x;
        _dragStartYaw = _yawOffset;
        _halo.Kick(0.35f);
    }

    private void OnDragged(Vector2 local)
    {
        if (!_dragging)
            return;
        _yawOffset = _dragStartYaw + (local.x - _dragStartX) * DragDegPerMetre;
        _resumeAt = Time.unscaledTime + ResumeAfter;
    }

    private void OnReleased()
    {
        _dragging = false;
        _resumeAt = Time.unscaledTime + ResumeAfter;
    }

    // ------------------------------------------------------------------ text

    private void RefreshText(PlayerInfo info)
    {
        if (info.Version != _version)
        {
            _version = info.Version;
            _name.SetText(info.DisplayName.Length > 0 ? info.DisplayName : "...");
            TabletLayout.SetDotColor(_swatch, TabletLayout.Opaque(info.PlayerColor));
            Severity level = info.Level;
            Color c = TabletLayout.SeverityColor(level);
            _verdict.SetText(TabletLayout.SeverityLabel(level));
            TabletLayout.SetColor(_verdict, c);
            GlassTheme.TintDot(_verdictBar, c);
        }

        int tenths = -1;
        VRRig? rig = info.Rig;
        Transform? head = HandInput.Head;
        if (rig != null && head != null && rig.gameObject.activeInHierarchy)
            tenths = Mathf.Min(Mathf.RoundToInt((rig.transform.position - head.position).magnitude * 10f), 99999);
        if (tenths != _tenthsShown)
        {
            _tenthsShown = tenths;
            if (tenths < 0)
                _distance.SetText("--");
            else
                _distance.SetText("{0:1} M", tenths / 10f);
        }

        TabletLayout.SetActive(_liveDot, tenths >= 0 && Time.unscaledTime % 1.2f < 0.75f);
    }

    // ------------------------------------------------------------------ the camera

    private void Film(PlayerInfo info, float dt)
    {
        VRRig? rig = info.Rig;
        bool visible = rig != null && !rig.isOfflineVRRig && rig.gameObject.activeInHierarchy;
        int v = visible ? 1 : 0;
        if (v != _visibleShown)
        {
            _visibleShown = v;
            TabletLayout.SetActive(_away, !visible);
            TabletLayout.SetActive(_hint.gameObject, visible);
        }
        RefreshMode(visible);
        bool holo = Hologram;
        if (!visible || (!holo && _rt == null))
        {
            if (_cam != null && _cam.enabled)
                _cam.enabled = false;
            return;
        }

        float now = Time.unscaledTime;
        if (!_dragging && now >= _resumeAt)
            _swayClock += dt;
        float yawTarget = _yawOffset + AutoSwayDeg * Mathf.Sin(_swayClock * AutoSwaySpeed);
        if (!_hasYaw)
        {
            _yawSmooth = yawTarget;
            _yawV = 0f;
            _hasYaw = true;
        }
        else
        {
            UiMotion.Spring(ref _yawSmooth, ref _yawV, yawTarget, _dragging ? 18f : 6f, 0.9f, dt);
        }

        float range = RangeMetres[RangeIndex];
        if (holo)
        {
            Hologram3D(rig!, range > 0f ? range : HoloCloseRange);
            return;
        }

        if (now < _nextRender)
        {
            if (_cam != null && _cam.enabled)
                _cam.enabled = false;
            return;
        }
        _nextRender = Mathf.Max(_nextRender + 1f / Fps, now);

        if (!EnsureCamera())
            return;

        float sf = rig!.scaleFactor;
        if (!(sf > 0.01f) || float.IsNaN(sf))
            sf = 1f;
        Vector3 body = LaserPointer.BodyPosition(rig);
        Vector3 head = LaserPointer.TryHeadPosition(rig, out Vector3 hp) ? hp : body + Vector3.up * 0.35f * sf;
        Vector3 center = Vector3.Lerp(body, head, 0.4f);
        Vector3 up = Vector3.up;
        Vector3 fwd = Vector3.ProjectOnPlane(rig.transform.forward, up);
        if (fwd.sqrMagnitude < 1e-4f)
            fwd = Vector3.forward;
        fwd.Normalize();

        Vector3 dir = Quaternion.AngleAxis(_yawSmooth, up) * fwd;
        Vector3 camPos;
        float near, far;
        if (range <= 0f)
        {
            // CLOSE: the player alone.
            camPos = center + dir * (2.05f * sf) + up * (0.22f * sf);
            float d0 = (center - camPos).magnitude;
            near = d0 - 0.85f * sf;
            far = d0 + 1.1f * sf;
            _cam!.fieldOfView = FovDeg;
        }
        else
        {
            // Pulled back and up so a circle of the range fits, with the slab widened to it: what's between you and
            // the player beyond that still drops out, the ground and anything near them shows.
            float half = RangeFovDeg * 0.5f * Mathf.Deg2Rad;
            float dist = range * 1.1f / Mathf.Tan(half);
            float el = RangeElevationDeg * Mathf.Deg2Rad;
            camPos = center + dir * (dist * Mathf.Cos(el)) + up * (dist * Mathf.Sin(el));
            near = dist - range * 1.25f;
            far = dist + range * 1.25f;
            _cam!.fieldOfView = RangeFovDeg;
        }
        Vector3 look = center - camPos;
        _cam.transform.SetPositionAndRotation(camPos, Quaternion.LookRotation(look, up));
        _cam.nearClipPlane = Mathf.Max(0.03f, near);
        _cam.farClipPlane = Mathf.Max(_cam.nearClipPlane + 0.1f, far);
        _cam.cullingMask = CullingMask();
        _cam.backgroundColor = Backdrop();
        _cam.enabled = true;
    }

    /// <summary>The 3D view: the same orbit as the camera's, so dragging and the drift work the same way.</summary>
    private void Hologram3D(VRRig rig, float range)
    {
        if (_cam != null && _cam.enabled)
            _cam.enabled = false;
        float sf = rig.scaleFactor;
        if (!(sf > 0.01f) || float.IsNaN(sf))
            sf = 1f;
        Vector3 body = LaserPointer.BodyPosition(rig);
        Vector3 head = LaserPointer.TryHeadPosition(rig, out Vector3 hp) ? hp : body + Vector3.up * 0.35f * sf;
        Vector3 fwd = Vector3.ProjectOnPlane(rig.transform.forward, Vector3.up);
        if (fwd.sqrMagnitude < 1e-4f)
            fwd = Vector3.forward;
        fwd.Normalize();
        Vector3 toViewer = Quaternion.AngleAxis(_yawSmooth, Vector3.up) * fwd;
        try
        {
            _hologram.Update(rig, body, head, toViewer, range, sf);
        }
        catch (Exception ex)
        {
            Log.Once("PlayerPortrait.Hologram", ex);
        }
    }

    /// <summary>A very dark wash of the accent, so the gorilla stands out and the card matches the theme.</summary>
    private static Color Backdrop()
    {
        Color a = GlassTheme.Accent;
        return new Color(0.03f + a.r * 0.06f, 0.025f + a.g * 0.06f, 0.035f + a.b * 0.06f, 1f);
    }

    private bool EnsureCamera()
    {
        if (_cam != null)
            return true;
        try
        {
            var go = new GameObject("TwistyPortraitCamera");
            UnityEngine.Object.DontDestroyOnLoad(go);
            _cam = go.AddComponent<Camera>();
            if (Camera.main != null)
                _cam.CopyFrom(Camera.main);
            _cam.enabled = false;
            _cam.stereoTargetEye = StereoTargetEyeMask.None;
            _cam.ResetProjectionMatrix();
            _cam.ResetWorldToCameraMatrix();
            _cam.ResetCullingMatrix();
            _cam.rect = new Rect(0f, 0f, 1f, 1f);
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = Backdrop();
            _cam.fieldOfView = FovDeg;
            _cam.aspect = TexW / (float)TexH;
            _cam.allowHDR = false;
            _cam.useOcclusionCulling = false;
            _cam.targetTexture = _rt;
            return true;
        }
        catch (Exception ex)
        {
            Log.Once("PlayerPortrait.Camera", ex);
            if (_cam != null)
                UnityEngine.Object.Destroy(_cam.gameObject);
            _cam = null;
            return false;
        }
    }

    /// <summary>What the game's third-person camera draws, minus what it hides from cameras and Twisty's UI.</summary>
    private static int CullingMask()
    {
        Camera? source = null;
        GorillaTagger? tagger = GorillaTagger.Instance;
        if (tagger != null && tagger.thirdPersonCamera != null)
            source = tagger.thirdPersonCamera.GetComponentInChildren<Camera>(true);
        if (source == null)
            source = Camera.main;
        int mask = source != null ? source.cullingMask : ~0;
        int hide = LayerMask.NameToLayer("LCKHide");
        if (hide >= 0)
            mask &= ~(1 << hide);
        return mask & ~(1 << GlassTheme.Layer);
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
