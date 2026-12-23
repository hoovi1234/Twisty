using System;
using System.Collections.Generic;
using GorillaLocomotion;
using Twisty.Input;
using Twisty.Players;
using UnityEngine;
using UnityEngine.Rendering;

namespace Twisty.UI;

/// <summary>
/// The laser, on both hands. Pointed at the floating menu, the portrait card or the camera, it is the UI pointer: the
/// beam rests on the glass with a cursor, the button under it lights up, and the trigger clicks it (always on). Aimed
/// anywhere else, it picks players (on by default, the LASER toggle): only while that hand's trigger is held, the beam
/// locks onto the player nearest
/// to where you aim (within <see cref="LockDeg"/>, in line of sight, with stickiness so it doesn't flick between two),
/// and letting go of the trigger opens the locked player's Inspect page. Targeting is pure math (ray vs. head/body
/// spheres of every tracked remote rig). The beam is a camera-facing ribbon rebuilt in place every frame from cached
/// arrays (no allocations).
/// </summary>
public sealed class LaserPointer : MonoBehaviour
{
    public static LaserPointer? Instance { get; private set; }

    /// <summary>Raised whenever <see cref="Enabled"/> changes (argument = new state).</summary>
    public event Action<bool>? Changed;

    /// <summary>Remote player currently under the laser, or null.</summary>
    public PlayerInfo? Hovered { get; private set; }

    /// <summary>Player picking on/off (on by default). Toggled by the menu's LASER button; the UI pointer always works.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value)
                return;
            _enabled = value;
            _aiming = false;
            if (!value)
                SetHovered(null, tick: false);
            if (_root != null)
                _root.SetActive(false); // re-shown by the next LateUpdate when enabled and posed
            try
            {
                Changed?.Invoke(value);
            }
            catch (Exception ex)
            {
                Log.Once("LaserPointer.Changed", ex);
            }
        }
    }

    // ---- tuning -------------------------------------------------------------------------------------------
    private const float MaxLength = 60f;
    private const float HeadRadius = 0.28f;
    private const float BodyRadius = 0.38f;
    private const float LockDeg = 14f;             // lock onto the nearest rig within this cone of the aim
    private const float StickyDeg = 20f;           // the locked rig stays locked within this cone
    private const float BeamWidth = 0.004f;        // metres at player scale 1
    private const float BeamWidthHover = 0.0065f;
    private const float MinAngularWidth = 0.0012f; // radians: beam never gets thinner than this on screen
    private const float TipRetrySeconds = 3f;
    private const float TipRefreshSeconds = 30f;
    private const int TipMaxFailures = 10;

    // Ribbon stations (metres from the origin); the last one is always clamped to the beam length.
    private static readonly float[] Stations = { 0f, 0.025f, 0.08f, 0.25f, 0.7f, 1.5f, 3f, 6f, 12f, 24f, 42f, MaxLength };

    // ---- state --------------------------------------------------------------------------------------------
    private bool _enabled = true;
    private bool _aiming;   // trigger pressed on the laser hand and not yet released
    private bool _laserLeft;
    private bool _visualsBuilt;
    private bool _visualsFailed;

    private GameObject? _root;
    private Transform? _rootT;
    private Mesh? _beamMesh;
    private MeshRenderer? _beamRenderer;
    private Material? _beamMat;
    private Material? _beamHoverMat;
    private Texture2D? _beamTex;
    private bool _vertexFade;           // fallback shader without texture slot → encode fade in vertex colours
    private Transform? _dotT;
    private MeshRenderer? _dotRenderer;
    private Transform? _haloT;
    private GameObject? _haloGo;
    private Material? _cursorMat;      // white, drawn over every UI band

    private Vector3[] _verts = Array.Empty<Vector3>();
    private Vector2[] _uvs = Array.Empty<Vector2>();
    private Color32[] _colors = Array.Empty<Color32>();

    // Cached OpenVR "tip" pose per hand (index 0 = right, 1 = left), relative to the controller transform.
    private readonly bool[] _tipValid = new bool[2];
    private readonly Vector3[] _tipPos = new Vector3[2];
    private readonly Quaternion[] _tipRot = { Quaternion.identity, Quaternion.identity };
    private readonly float[] _tipNextQuery = new float[2];
    private readonly int[] _tipFailures = new int[2];

    private void Awake()
    {
        Instance = this;
        GlassTheme.ThemeChanged += OnThemeChanged;
    }

    /// <summary>The beam materials are copies of <see cref="GlassTheme.Laser"/>; remake them in the new accent.</summary>
    private void OnThemeChanged()
    {
        if (_beamMat == null || _beamHoverMat == null)
            return;   // not built yet; BuildVisuals will pick up the current accent

        Material oldMat = _beamMat;
        Material oldHover = _beamHoverMat;
        _beamMat = MakeBeamMaterial("TwistyLaserBeam", 1f);
        _beamHoverMat = MakeBeamMaterial("TwistyLaserBeamHover", 1.7f);
        if (_beamRenderer != null)
            _beamRenderer.sharedMaterial = _beamRenderer.sharedMaterial == oldHover ? _beamHoverMat : _beamMat;
        Destroy(oldMat);
        Destroy(oldHover);
    }

    private void OnDestroy()
    {
        try
        {
            if (Instance == this)
                Instance = null;
            GlassTheme.ThemeChanged -= OnThemeChanged;
            SetHovered(null, tick: false);
            if (_root != null)
                Destroy(_root);
            if (_beamMesh != null)
                Destroy(_beamMesh);
            if (_beamMat != null)
                Destroy(_beamMat);
            if (_beamHoverMat != null)
                Destroy(_beamHoverMat);
            if (_beamTex != null)
                Destroy(_beamTex);
            if (_cursorMat != null)
                Destroy(_cursorMat);
        }
        catch (Exception ex)
        {
            Log.Once("LaserPointer.OnDestroy", ex);
        }
    }

    private void OnDisable()
    {
        EndDrag();
        EndUi();
        _aiming = false;
        if (_root != null)
            _root.SetActive(false);
    }

    private void LateUpdate()
    {
        try
        {
            Tick();
        }
        catch (Exception ex)
        {
            Log.Once("LaserPointer.LateUpdate", ex);
            if (_root != null)
                _root.SetActive(false);
        }
    }

    // ---- main loop ----------------------------------------------------------------------------------------

    /// <summary>A fingertip this close to the open camera is poking its buttons, so that hand's beam steps aside.</summary>
    private const float CameraPokeMargin = 0.08f;
    private const float MenuPokeMargin = 0.05f;

    // UI pointing, per hand (0 left, 1 right).
    private readonly bool[] _blocked = new bool[2];
    private readonly bool[] _uiHitOk = new bool[2];
    private readonly UiHit[] _uiHits = new UiHit[2];
    private readonly Vector3[] _uiOrigins = new Vector3[2];
    private int _uiHand = 1;
    private bool _uiShown;          // the beam rests on a UI surface this frame
    private UiHit _ui;              // what it rests on
    private GlassButton? _uiHover;
    private LaserSurface? _dragSurface;
    private int _dragHand;
    private float _clickFlash;

    /// <summary>Where the laser meets a UI surface under <paramref name="root"/> this frame, or null.</summary>
    internal Vector3? UiPointOn(Transform root)
    {
        if (!_uiShown || _ui.Surface == null || !_ui.Surface.transform.IsChildOf(root))
            return null;
        return _ui.Point;
    }

    /// <summary>The hand that last pointed at the UI is the left one.</summary>
    internal bool PointingLeft => _uiHand == 0;

    private void Tick()
    {
        HandInput.Poll();

        // A hand holding the camera uses its trigger as the shutter, and a fingertip at it pokes its buttons.
        // The same goes for a hand holding the menu, and for a fingertip at a handheld menu.
        HandCam.HandCamera? camera = HandCam.HandCamera.Instance;
        TabletController? menu = TabletController.Instance;
        bool heldMenu = menu != null && menu.InHand;
        for (int h = 0; h < 2; h++)
        {
            bool left = h == 0;
            bool blocked = heldMenu && menu!.InLeftHand == left;
            if (!blocked && heldMenu)
            {
                Vector3? tip = HandInput.FingerTip(left);
                blocked = tip.HasValue && menu!.IsNear(tip.Value, MenuPokeMargin);
            }
            if (!blocked && camera != null && camera.IsOpen)
            {
                Vector3? tip = HandInput.FingerTip(left);
                blocked = camera.IsHeldBy(left) || (tip.HasValue && camera.IsNear(tip.Value, CameraPokeMargin));
            }
            _blocked[h] = blocked;
        }

        bool cursor = menu != null && menu.Cursor is { } c && (c.Busy || (c.Active && !TakesOver(menu, c)));
        if (cursor)
        {
            // The thumbstick cursor has the menu: its hand shows no beam, and the other one's only picks players.
            _blocked[menu!.CursorLeft ? 0 : 1] = true;
            EndDrag();
        }
        if (_dragSurface != null)
        {
            DragTick();
            return;
        }
        if (!cursor && !_aiming && UiTick())
            return;
        EndUi();
        PlayerTick();
    }

    // ---- taking turns with the thumbstick cursor ----------------------------------------------------------

    private const float TurnToTakeOver = 14f;    // degrees a hand turns after the stick was let go
    private const float RestToTakeOver = 0.4f;   // seconds since the stick moved
    private const float DwellToTakeOver = 0.25f; // seconds the other hand's beam rests on the UI
    private readonly Vector3[] _cursorAim = new Vector3[2];   // each hand's aim when the stick last moved, in the turn frame
    private readonly float[] _dwell = new float[2];

    /// <summary>
    /// Whether a hand takes the menu back from the thumbstick cursor, which then goes away until its stick is moved: the
    /// cursor's own hand by turning well away from where it was, the other by coming to rest on the UI or by a trigger there.
    /// </summary>
    private bool TakesOver(TabletController menu, StickCursor cursor)
    {
        Transform? frame = TabletController.ReferenceFrame();
        Quaternion inv = frame != null ? Quaternion.Inverse(frame.rotation) : Quaternion.identity;
        for (int h = 0; h < 2; h++)
        {
            bool left = h == 0;
            if (_blocked[h] || !TryGetRay(left, out Vector3 origin, out Vector3 dir))
                continue;
            Vector3 aim = inv * dir;
            if (cursor.Idle <= 0f)
            {
                _cursorAim[h] = aim;
                _dwell[h] = 0f;
            }
            bool turned = cursor.Idle > RestToTakeOver && Vector3.Angle(aim, _cursorAim[h]) > TurnToTakeOver;
            if (left != menu.CursorLeft)
            {
                bool on = LaserUi.Raycast(origin, dir, out _);
                _dwell[h] = on ? _dwell[h] + UiMotion.Dt : 0f;
                turned = on && ((turned && _dwell[h] > DwellToTakeOver) || HandInput.TriggerDown(left));
            }
            if (!turned)
                continue;
            cursor.Hide();
            return true;
        }
        return false;
    }

    // ---- pointing at the menu, the portrait card and the camera -------------------------------------------

    /// <summary>
    /// Either hand's ray against the UI. The beam shows on whichever hand points at a surface (the one that clicked
    /// last wins when both do); a button under it lights up, and the trigger clicks it. Returns false when nothing is
    /// pointed at, or when a trigger went down on a hand aimed away from the UI, which starts picking a player.
    /// </summary>
    private bool UiTick()
    {
        if (LaserSurface.All.Count == 0)
            return false;   // nothing to point at
        for (int h = 0; h < 2; h++)
        {
            _uiHitOk[h] = !_blocked[h] && TryGetRay(h == 0, out _uiOrigins[h], out Vector3 dir) && LaserUi.Raycast(_uiOrigins[h], dir, out _uiHits[h]);
        }

        int pressed = -1;
        if (HandInput.TriggerDown(false) && _uiHitOk[1])
            pressed = 1;
        else if (HandInput.TriggerDown(true) && _uiHitOk[0])
            pressed = 0;

        if (pressed < 0 && _enabled
            && ((HandInput.TriggerDown(false) && !_uiHitOk[1] && !_blocked[1]) || (HandInput.TriggerDown(true) && !_uiHitOk[0] && !_blocked[0])))
            return false;   // a trigger aimed away from the UI: that's for picking a player

        if (pressed >= 0)
            _uiHand = pressed;
        else if (!_uiHitOk[_uiHand] && _uiHitOk[1 - _uiHand])
            _uiHand = 1 - _uiHand;
        if (!_uiHitOk[_uiHand])
            return false;

        bool left = _uiHand == 0;
        _ui = _uiHits[_uiHand];
        _uiShown = true;
        SetHovered(null, tick: false);
        SetUiHover(_ui.Button, left);
        if (pressed == _uiHand)
            Click(left);
        UpdateUiVisuals(_uiOrigins[_uiHand], _ui.Point, _ui.Normal, _ui.Button != null || _dragSurface != null, HandInput.PlayerScale);
        return true;
    }

    private void Click(bool left)
    {
        LaserSurface? surface = _ui.Surface;
        if (surface != null && !surface.Ready)
            return;
        _clickFlash = 1f;
        _dragHand = _uiHand;
        _dragSurface = LaserUi.Click(_ui, left);
    }

    /// <summary>Trigger held after pressing a draggable surface: follows the ray across its plane until let go.</summary>
    private void DragTick()
    {
        LaserSurface surface = _dragSurface!;
        bool left = _dragHand == 0;
        bool held = left ? HandInput.LeftTrigger : HandInput.RightTrigger;
        if (!held || surface == null || !surface.isActiveAndEnabled || _blocked[_dragHand] || !TryGetRay(left, out Vector3 origin, out Vector3 dir))
        {
            EndDrag();
            return;
        }
        if (!LaserSurface.RayPlane(surface.transform, origin, dir, out float dist, out Vector2 local) || dist > LaserUi.MaxDistance)
            return;   // pointing past its edge for a moment: hold the drag

        _ui.Surface = surface;
        _ui.Button = null;
        _ui.Distance = dist;
        _ui.Point = origin + dir * dist;
        _ui.Normal = -surface.transform.forward;
        _uiShown = true;
        surface.Drag(local);
        UpdateUiVisuals(origin, _ui.Point, _ui.Normal, true, HandInput.PlayerScale);
    }

    private void EndDrag()
    {
        LaserSurface? surface = _dragSurface;
        _dragSurface = null;
        if (surface != null)
            surface.Release();
    }

    private void EndUi()
    {
        if (!_uiShown && _uiHover == null)
            return;
        _uiShown = false;
        _ui = default;
        SetUiHover(null, false);
    }

    private void SetUiHover(GlassButton? button, bool left)
    {
        if (ReferenceEquals(button, _uiHover))
            return;
        try
        {
            if (_uiHover != null)
                _uiHover.SetHover(false);
            if (button != null)
            {
                button.SetHover(true);
                HandInput.Haptic(left, 0.05f, 0.01f);
                UiSound.Hover();
            }
        }
        catch (Exception ex)
        {
            Log.Once("LaserPointer.UiHover", ex);
        }
        _uiHover = button;
    }

    // ---- picking a player ---------------------------------------------------------------------------------

    /// <summary>
    /// Trigger pressed on a hand aimed away from the UI (and not busy with the camera): the beam locks onto the
    /// nearest player; letting go selects them. Off while <see cref="Enabled"/> is false.
    /// </summary>
    private void PlayerTick()
    {
        if (!_enabled)
        {
            _aiming = false;
            Hide();
            return;
        }

        if (!_aiming)
        {
            int start = -1;
            if (HandInput.TriggerDown(false) && !_blocked[1])
                start = 1;
            else if (HandInput.TriggerDown(true) && !_blocked[0])
                start = 0;
            if (start < 0)
            {
                Hide();
                return;
            }
            _aiming = true;
            _laserLeft = start == 0;
        }
        else if (_blocked[_laserLeft ? 0 : 1])
        {
            _aiming = false;
            Hide();
            return;
        }
        else if (!(_laserLeft ? HandInput.LeftTrigger : HandInput.RightTrigger))
        {
            _aiming = false;
            PlayerInfo? locked = Hovered;
            Hide();
            if (locked != null)
                Select(locked, _laserLeft);
            return;
        }

        bool laserLeft = _laserLeft;
        if (!TryGetRay(laserLeft, out Vector3 origin, out Vector3 dir))
        {
            Hide();
            return;
        }

        float scale = HandInput.PlayerScale;

        // World geometry stops the beam (and occludes players behind it).
        float wallDist = MaxLength;
        bool hitWall = false;
        int mask = LocomotionMask();
        if (Physics.Raycast(origin, dir, out RaycastHit hit, MaxLength, mask, QueryTriggerInteraction.Ignore))
        {
            wallDist = hit.distance;
            hitWall = true;
        }

        PlayerInfo? target = FindTarget(origin, dir, wallDist, mask, out Vector3 targetPoint);
        SetHovered(target, tick: true);

        // Locked: the beam bends from the hand straight to the player.
        bool hovering = target != null;
        float length = wallDist;
        if (hovering)
        {
            Vector3 to = targetPoint - origin;
            length = Mathf.Max(to.magnitude, 0.05f);
            dir = to / length;
        }
        bool showDot = hovering || hitWall;
        UpdateVisuals(origin, dir, length, showDot, hovering, scale);
    }

    private void Hide()
    {
        SetHovered(null, tick: false);
        if (_root != null && _root.activeSelf)
            _root.SetActive(false);
    }

    private void Select(PlayerInfo target, bool laserLeft)
    {
        PlayerTracker? tracker = PlayerTracker.Instance;
        if (tracker == null)
            return;
        tracker.Selected = target;
        InspectPage.LeaveMeTab();
        TabletController.Instance?.ShowPage(TabletController.Page.Inspect);
        HandInput.Haptic(laserLeft, 0.4f, 0.06f);
    }

    private void SetHovered(PlayerInfo? info, bool tick)
    {
        if (ReferenceEquals(Hovered, info))
            return;
        Hovered = info;
        try
        {
            NametagManager.Instance?.SetHighlighted(info);
        }
        catch (Exception ex)
        {
            Log.Once("LaserPointer.SetHighlighted", ex);
        }
        if (tick && info != null)
            HandInput.Haptic(_laserLeft, 0.1f, 0.02f);
    }

    /// <summary>The layers the player can climb on: what the laser, the hand camera and the inspect hologram ray-test.</summary>
    internal static int LocomotionMask()
    {
        GTPlayer? player = GTPlayer.Instance;
        return player != null ? player.locomotionEnabledLayers.value : GTPlayer.LocomotionEnabledLayers.value;
    }

    // ---- ray origin ---------------------------------------------------------------------------------------

    private bool TryGetRay(bool left, out Vector3 origin, out Vector3 dir)
    {
        origin = default;
        dir = Vector3.forward;
        Transform? controller = HandInput.Controller(left);
        if (controller == null)
            return false;

        int h = left ? 1 : 0;
        RefreshTipPose(left, h);

        Quaternion rot = controller.rotation;
        if (_tipValid[h])
        {
            origin = controller.TransformPoint(_tipPos[h]);
            dir = rot * (_tipRot[h] * Vector3.forward);
        }
        else
        {
            origin = controller.position;
            dir = rot * Vector3.forward;
        }

        float sq = dir.sqrMagnitude;
        if (sq < 1e-8f || float.IsNaN(sq))
            return false;
        dir /= Mathf.Sqrt(sq);
        return true;
    }

    /// <summary>
    /// The OpenVR render-model "tip" pose is what vanilla's hand ray uses. Querying it allocates a little
    /// (StringBuilder in the game's helper), so it is cached and only re-queried every few seconds.
    /// </summary>
    private void RefreshTipPose(bool left, int h)
    {
        float now = Time.unscaledTime;
        if (now < _tipNextQuery[h])
            return;
        if (!_tipValid[h] && _tipFailures[h] >= TipMaxFailures)
        {
            _tipNextQuery[h] = float.MaxValue; // OpenVR unavailable: controller forward it is
            return;
        }

        bool ok = false;
        Vector3 pos = default;
        Quaternion rot = Quaternion.identity;
        try
        {
            ok = HandRayController.TryGetSteamTipPose(left, out pos, out rot);
        }
        catch (Exception ex)
        {
            Log.Once("LaserPointer.TipPose", ex);
            _tipFailures[h] = TipMaxFailures;
        }

        // Reject nonsense (a tip more than 25 cm from the controller origin, or an invalid rotation).
        if (ok && pos.sqrMagnitude < 0.0625f && !float.IsNaN(rot.x) && Mathf.Abs(Quaternion.Dot(rot, rot) - 1f) < 0.01f)
        {
            _tipValid[h] = true;
            _tipPos[h] = pos;
            _tipRot[h] = rot;
            _tipNextQuery[h] = now + TipRefreshSeconds;
        }
        else
        {
            _tipFailures[h]++;
            _tipNextQuery[h] = now + TipRetrySeconds;
        }
    }

    // ---- targeting ----------------------------------------------------------------------------------------

    /// <summary>
    /// The player to lock onto: one the ray passes through, else the one nearest the aim within the lock cone (the
    /// locked one keeps priority), in line of sight. <paramref name="point"/> is where the beam should end on them.
    /// </summary>
    private PlayerInfo? FindTarget(Vector3 origin, Vector3 dir, float wallDist, int mask, out Vector3 point)
    {
        point = default;
        PlayerTracker? tracker = PlayerTracker.Instance;
        if (tracker == null)
            return null;
        IReadOnlyList<PlayerInfo> players = tracker.Shown;
        if (players == null || players.Count == 0)
            return null;

        PlayerInfo? direct = null;
        float directT = float.MaxValue;

        PlayerInfo? soft = null;
        float softRank = float.MaxValue;
        Vector3 softPoint = default;

        for (int i = 0; i < players.Count; i++)
        {
            PlayerInfo info = players[i];
            if (info == null || !PlayerBody.TryGet(info, out PlayerBody body))
                continue;

            float sf = body.Scale;
            bool sticky = ReferenceEquals(info, Hovered);
            float tolerance = sticky ? StickyDeg : LockDeg;

            for (int part = 0; part < 2; part++)
            {
                Vector3 center = part == 0 ? body.Head : body.Middle;
                float radius = (part == 0 ? HeadRadius : BodyRadius) * sf;

                Vector3 oc = center - origin;
                float distSq = oc.sqrMagnitude;
                if (distSq > (MaxLength + radius) * (MaxLength + radius))
                    continue;

                if (distSq <= radius * radius)
                {
                    // Laser origin inside the sphere: the player is right in our face.
                    if (0f < directT)
                    {
                        directT = 0f;
                        direct = info;
                        point = origin + dir * 0.05f;
                    }
                    continue;
                }

                float t = Vector3.Dot(oc, dir);
                if (t <= 0f)
                    continue;

                float perpSq = distSq - t * t;
                float rSq = radius * radius;
                if (perpSq <= rSq)
                {
                    float entry = Mathf.Max(t - Mathf.Sqrt(rSq - perpSq), 0f);
                    if (entry <= wallDist && entry < directT)
                    {
                        directT = entry;
                        direct = info;
                        point = origin + dir * Mathf.Max(entry, 0.05f);
                    }
                    continue;
                }

                if (direct != null)
                    continue; // a direct hit always wins

                // Angle between the ray and the nearest point of the sphere (beyond its angular radius).
                float dist = Mathf.Sqrt(distSq);
                float angle = Mathf.Acos(Mathf.Clamp(t / dist, -1f, 1f)) - Mathf.Asin(Mathf.Clamp01(radius / dist));
                float angleDeg = angle * Mathf.Rad2Deg;
                if (angleDeg > tolerance)
                    continue;

                // Prefer the locked target, then the smallest angle. Only a candidate that would win pays for the
                // line-of-sight check, so a player behind a wall never steals the lock.
                float rank = sticky ? angleDeg - 30f : angleDeg;
                if (rank >= softRank)
                    continue;
                float clear = dist - radius;
                if (clear > 0.01f && Physics.Raycast(origin, oc / dist, clear, mask, QueryTriggerInteraction.Ignore))
                    continue;
                softRank = rank;
                soft = info;
                softPoint = center - oc * (radius * 0.6f / dist);   // on the near side of the sphere
            }
        }

        if (direct != null)
            return direct;
        if (soft != null)
            point = softPoint;
        return soft;
    }

    internal static bool TryHeadPosition(VRRig rig, out Vector3 pos)
    {
        VRMap head = rig.head;
        if (head != null && head.rigTarget != null)
        {
            pos = head.rigTarget.position;
            return true;
        }
        if (rig.headMesh != null)
        {
            pos = rig.headMesh.transform.position;
            return true;
        }
        pos = default;
        return false;
    }

    internal static Vector3 BodyPosition(VRRig rig)
    {
        RigContainer container = rig.rigContainer;
        if (container != null)
        {
            CapsuleCollider body = container.BodyCollider;
            if (body != null)
                return body.transform.TransformPoint(body.center);
        }
        return rig.transform.position;
    }

    // ---- visuals ------------------------------------------------------------------------------------------

    private void UpdateVisuals(Vector3 origin, Vector3 dir, float length, bool showDot, bool hovering, float scale)
    {
        if (!EnsureVisuals() || _root == null || _rootT == null || _beamMesh == null)
            return;

        Transform? head = HandInput.Head;
        Vector3 camPos = head != null ? head.position : origin - dir;
        Vector3 camUp = head != null ? head.up : Vector3.up;

        if (!_root.activeSelf)
            _root.SetActive(true);
        _rootT.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        _rootT.localScale = Vector3.one;

        BuildBeam(origin, dir, length, camPos, camUp, (hovering ? BeamWidthHover : BeamWidth) * scale);

        if (_beamRenderer != null)
        {
            Material? mat = hovering ? _beamHoverMat : _beamMat;
            if (mat != null && _beamRenderer.sharedMaterial != mat)
                _beamRenderer.sharedMaterial = mat;
        }

        if (_dotT != null)
        {
            GameObject dotGo = _dotT.gameObject;
            if (showDot)
            {
                Vector3 end = origin + dir * length;
                Vector3 toCam = camPos - end;
                float camDist = toCam.magnitude;
                // Pull the dot slightly toward the viewer so it never sinks into the surface it lies on.
                Vector3 p = camDist > 1e-4f ? end + toCam * (Mathf.Min(0.012f, camDist * 0.05f) / camDist) : end;
                Quaternion face = camDist > 1e-4f ? Quaternion.LookRotation(-toCam, camUp) : Quaternion.identity;
                float size = Mathf.Clamp(camDist * 0.0085f, 0.006f * scale, 0.9f) * (hovering ? 1.35f : 1f);

                if (!dotGo.activeSelf)
                    dotGo.SetActive(true);
                _dotT.SetPositionAndRotation(p, face);
                _dotT.localScale = new Vector3(size, size, size);

                if (_dotRenderer != null)
                {
                    Material want = hovering ? CursorMaterial() : GlassTheme.Laser;
                    if (_dotRenderer.sharedMaterial != want)
                        _dotRenderer.sharedMaterial = want;
                }

                if (_haloT != null && _haloGo != null)
                {
                    if (_haloGo.activeSelf != hovering)
                        _haloGo.SetActive(hovering);
                    if (hovering)
                    {
                        // Gentle pulse so a locked target reads clearly without being noisy.
                        float pulse = 2.3f + 0.25f * Mathf.Sin(Time.unscaledTime * 9f);
                        float hs = size * pulse;
                        _haloT.SetPositionAndRotation(p + face * new Vector3(0f, 0f, 0.0005f), face);
                        _haloT.localScale = new Vector3(hs, hs, hs);
                    }
                }
            }
            else
            {
                if (dotGo.activeSelf)
                    dotGo.SetActive(false);
                if (_haloGo != null && _haloGo.activeSelf)
                    _haloGo.SetActive(false);
            }
        }
    }

    /// <summary>
    /// The UI pointer: a slimmer beam from the hand to the spot on the glass, and a cursor lying on the glass there (a
    /// white dot in a soft accent glow) that swells over a button and flashes on a click.
    /// </summary>
    private void UpdateUiVisuals(Vector3 origin, Vector3 point, Vector3 normal, bool overButton, float scale)
    {
        if (!EnsureVisuals() || _root == null || _rootT == null || _beamMesh == null)
            return;

        Transform? head = HandInput.Head;
        Vector3 to = point - origin;
        float length = Mathf.Max(to.magnitude, 0.01f);
        Vector3 dir = to / length;
        Vector3 camPos = head != null ? head.position : origin - dir;
        Vector3 camUp = head != null ? head.up : Vector3.up;

        if (!_root.activeSelf)
            _root.SetActive(true);
        _rootT.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        _rootT.localScale = Vector3.one;

        BuildBeam(origin, dir, length, camPos, camUp, BeamWidth * 0.8f * scale);
        if (_beamRenderer != null)
        {
            Material? mat = overButton ? _beamHoverMat : _beamMat;
            if (mat != null && _beamRenderer.sharedMaterial != mat)
                _beamRenderer.sharedMaterial = mat;
        }

        _clickFlash = Mathf.Max(0f, _clickFlash - UiMotion.Dt * 5f);
        float camDist = (point - camPos).magnitude;
        float size = Mathf.Clamp(camDist * 0.0072f, 0.0035f * scale, 0.05f);
        float flash = 1f + 0.7f * _clickFlash;
        Quaternion face = normal.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(-normal, camUp) : Quaternion.identity;
        Vector3 p = point + normal * (0.0025f * scale);

        if (_dotT != null)
        {
            GameObject dotGo = _dotT.gameObject;
            if (!dotGo.activeSelf)
                dotGo.SetActive(true);
            float ds = size * (overButton ? 0.85f : 0.6f) * flash;
            _dotT.SetPositionAndRotation(p, face);
            _dotT.localScale = new Vector3(ds, ds, ds);
            if (_dotRenderer != null)
            {
                Material want = CursorMaterial();
                if (_dotRenderer.sharedMaterial != want)
                    _dotRenderer.sharedMaterial = want;
            }
        }
        if (_haloT != null && _haloGo != null)
        {
            if (!_haloGo.activeSelf)
                _haloGo.SetActive(true);
            float pulse = overButton ? 2.6f + 0.18f * Mathf.Sin(Time.unscaledTime * 8f) : 1.9f;
            float hs = size * pulse * (1f + 0.9f * _clickFlash);
            _haloT.SetPositionAndRotation(p + normal * (-0.0004f * scale), face);
            _haloT.localScale = new Vector3(hs, hs, hs);
        }
    }

    /// <summary>White for the cursor and the locked dot, in a queue above every UI band (and the laser's glow).</summary>
    private Material CursorMaterial()
    {
        if (_cursorMat != null)
            return _cursorMat;
        _cursorMat = new Material(GlassTheme.Solid(GlassTheme.Text)) { name = "TwistyLaserCursor" };
        _cursorMat.renderQueue = GlassTheme.QueueLaser + 2;
        return _cursorMat;
    }

    /// <summary>
    /// Writes the ribbon vertices in world space. Each station's side vector is perpendicular to both the beam
    /// and the view ray to that station, so the ribbon always faces the camera (even when viewed almost
    /// end-on from the hand). UV.y / vertex colour carry the brightness fade.
    /// </summary>
    private void BuildBeam(Vector3 origin, Vector3 dir, float length, Vector3 camPos, Vector3 camUp, float baseWidth)
    {
        Mesh mesh = _beamMesh!;
        int n = Stations.Length;
        Vector3 min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 max = new Vector3(float.MinValue, float.MinValue, float.MinValue);

        for (int i = 0; i < n; i++)
        {
            float d = i == n - 1 ? length : Mathf.Min(Stations[i], length);
            Vector3 p = origin + dir * d;

            Vector3 view = p - camPos;
            float viewDist = view.magnitude;
            Vector3 side = Vector3.Cross(dir, view);
            float sideMag = side.magnitude;
            if (sideMag < 1e-5f * Mathf.Max(viewDist, 1e-3f))
            {
                side = Vector3.Cross(dir, camUp);
                sideMag = side.magnitude;
                if (sideMag < 1e-5f)
                {
                    side = Vector3.Cross(dir, Vector3.right);
                    sideMag = side.magnitude;
                }
            }

            float width = Mathf.Max(baseWidth, viewDist * MinAngularWidth);
            side *= 0.5f * width / Mathf.Max(sideMag, 1e-6f);

            // Brightness: soft fade-in over the first 2.5 cm, then a gentle falloff with distance.
            float fadeIn = Mathf.Clamp01(d / 0.025f);
            float falloff = 1f / (1f + Mathf.Max(0f, d - 1.5f) * 0.12f);
            float b = fadeIn * falloff;

            Vector3 a = p - side, c = p + side;
            _verts[2 * i] = a;
            _verts[2 * i + 1] = c;
            _uvs[2 * i] = new Vector2(0f, b);
            _uvs[2 * i + 1] = new Vector2(1f, b);
            if (_vertexFade)
            {
                byte v = (byte)(b * 255f);
                Color32 col = new Color32(v, v, v, v);
                _colors[2 * i] = col;
                _colors[2 * i + 1] = col;
            }

            min = Vector3.Min(min, Vector3.Min(a, c));
            max = Vector3.Max(max, Vector3.Max(a, c));
        }

        mesh.vertices = _verts;
        mesh.uv = _uvs;
        if (_vertexFade)
            mesh.colors32 = _colors;
        mesh.bounds = new Bounds((min + max) * 0.5f, max - min + new Vector3(0.01f, 0.01f, 0.01f));
    }

    private bool EnsureVisuals()
    {
        if (_visualsBuilt)
            return true;
        if (_visualsFailed || !GlassTheme.TryInit())
            return false;

        try
        {
            BuildVisuals();
            _visualsBuilt = true;
        }
        catch (Exception ex)
        {
            _visualsFailed = true;
            Log.Once("LaserPointer.BuildVisuals", ex);
        }
        return _visualsBuilt;
    }

    private void BuildVisuals()
    {
        _root = new GameObject("TwistyLaser");
        DontDestroyOnLoad(_root);
        _rootT = _root.transform;
        _root.SetActive(false);

        // Beam ribbon: two vertices per station, quads between consecutive stations.
        int n = Stations.Length;
        _verts = new Vector3[n * 2];
        _uvs = new Vector2[n * 2];
        _colors = new Color32[n * 2];
        for (int i = 0; i < _colors.Length; i++)
            _colors[i] = new Color32(255, 255, 255, 255);
        var tris = new int[(n - 1) * 6];
        for (int i = 0; i < n - 1; i++)
        {
            int v = i * 2, t = i * 6;
            tris[t] = v;
            tris[t + 1] = v + 2;
            tris[t + 2] = v + 1;
            tris[t + 3] = v + 1;
            tris[t + 4] = v + 2;
            tris[t + 5] = v + 3;
        }
        _beamMesh = new Mesh { name = "TwistyLaserBeam" };
        _beamMesh.MarkDynamic();
        _beamMesh.vertices = _verts;
        _beamMesh.uv = _uvs;
        _beamMesh.colors32 = _colors;
        _beamMesh.triangles = tris;

        _beamTex = BuildBeamTexture();
        _beamMat = MakeBeamMaterial("TwistyLaserBeam", 1f);
        _beamHoverMat = MakeBeamMaterial("TwistyLaserBeamHover", 1.7f);

        var beamGo = new GameObject("Beam");
        beamGo.transform.SetParent(_rootT, false);
        beamGo.AddComponent<MeshFilter>().sharedMesh = _beamMesh;
        _beamRenderer = beamGo.AddComponent<MeshRenderer>();
        GlassTheme.Configure(_beamRenderer);
        _beamRenderer.sharedMaterial = _beamMat;

        // Halo (only while locked on a player) behind the end dot.
        _haloGo = new GameObject("Halo");
        _haloT = _haloGo.transform;
        _haloT.SetParent(_rootT, false);
        _haloGo.AddComponent<MeshFilter>().sharedMesh = GlassTheme.Circle;
        var haloR = _haloGo.AddComponent<MeshRenderer>();
        GlassTheme.Configure(haloR);
        haloR.sharedMaterial = GlassTheme.Laser;
        _haloGo.SetActive(false);

        // End dot.
        var dotGo = new GameObject("Dot");
        _dotT = dotGo.transform;
        _dotT.SetParent(_rootT, false);
        dotGo.AddComponent<MeshFilter>().sharedMesh = GlassTheme.Circle;
        _dotRenderer = dotGo.AddComponent<MeshRenderer>();
        GlassTheme.Configure(_dotRenderer);
        _dotRenderer.sharedMaterial = GlassTheme.Laser;
        dotGo.SetActive(false);
    }

    private Material MakeBeamMaterial(string name, float boost)
    {
        var m = new Material(GlassTheme.Laser) { name = name };
        m.renderQueue = Mathf.Max(m.renderQueue, (int)RenderQueue.Transparent + 5);

        bool textured = false;
        if (m.HasProperty("_BaseMap"))
        {
            m.SetTexture("_BaseMap", _beamTex);
            textured = true;
        }
        if (m.HasProperty("_MainTex"))
        {
            m.SetTexture("_MainTex", _beamTex);
            textured = true;
        }
        _vertexFade = !textured;

        if (m.HasProperty("_Cull"))
            m.SetFloat("_Cull", (float)CullMode.Off);

        string colorProp = m.HasProperty("_BaseColor") ? "_BaseColor" : (m.HasProperty("_Color") ? "_Color" : "");
        if (colorProp.Length > 0 && boost != 1f)
        {
            Color c = m.GetColor(colorProp);
            m.SetColor(colorProp, new Color(Mathf.Min(1f, c.r * boost + 0.15f), Mathf.Min(1f, c.g * boost + 0.1f),
                Mathf.Min(1f, c.b * boost + 0.1f), Mathf.Min(1f, c.a * boost)));
        }
        return m;
    }

    /// <summary>
    /// 32×32 lookup: U runs across the beam (bright core, soft edges), V is the brightness ramp the mesh
    /// selects per vertex. RGB and A carry the same value, so it works for additive and alpha blending.
    /// </summary>
    private static Texture2D BuildBeamTexture()
    {
        const int size = 32;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, true)
        {
            name = "TwistyLaserRamp",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
        };
        var px = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            float v = y / (float)(size - 1);
            for (int x = 0; x < size; x++)
            {
                float u = Mathf.Abs((x + 0.5f) / size - 0.5f) * 2f; // 0 centre → 1 edge
                float glow = (1f - u * u) * (1f - u * u);
                float core = u < 0.3f ? 1f - u / 0.3f : 0f;
                float val = Mathf.Clamp01(glow * 0.7f + core * 0.3f) * v;
                byte b = (byte)(val * 255f);
                px[y * size + x] = new Color32(b, b, b, b);
            }
        }
        tex.SetPixels32(px);
        tex.Apply(true, true);
        return tex;
    }
}
