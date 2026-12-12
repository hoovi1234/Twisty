using System;
using System.Collections.Generic;
using GorillaLocomotion;
using Twisty.Input;
using Twisty.Players;
using UnityEngine;
using UnityEngine.Rendering;

namespace Twisty.UI;

/// <summary>
/// Player-selection laser. Lives on the hand that is NOT holding the tablet (right hand when the tablet is
/// closed). On by default, but only shown while that hand's trigger is held: the beam locks onto the player nearest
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

    /// <summary>Laser on/off (on by default). Toggled by the tablet's LASER button.</summary>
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
        }
        catch (Exception ex)
        {
            Log.Once("LaserPointer.OnDestroy", ex);
        }
    }

    private void OnDisable()
    {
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

    private const float SuspendEnterMargin = 0.08f;   // tablet-local metres around the tablet box
    private const float SuspendExitMargin = 0.12f;    // hysteresis so the beam does not flicker at the boundary
    private bool _suspended;

    private void Tick()
    {
        if (!_enabled)
            return;

        HandInput.Poll();

        TabletController? tablet = TabletController.Instance;
        bool laserLeft = tablet != null && tablet.IsOpen && !tablet.InLeftHand;
        if (laserLeft != _laserLeft)
        {
            _laserLeft = laserLeft;
            _aiming = false;
            SetHovered(null, tick: false);
        }

        // The laser hand is also the hand that pokes tablet buttons: while its fingertip is at the tablet the beam
        // steps aside (no hover, no trigger-select) so a poke can never also select whatever the ray crosses.
        if (tablet != null && tablet.IsOpen)
        {
            Vector3? tip = HandInput.FingerTip(laserLeft);
            if (tip.HasValue)
                _suspended = tablet.IsNear(tip.Value, _suspended ? SuspendExitMargin : SuspendEnterMargin);
            else
                _suspended = false;
        }
        else
        {
            _suspended = false;
        }

        // A hand holding the camera uses its trigger as the shutter, and a fingertip near it pokes its buttons.
        HandCam.HandCamera? camera = HandCam.HandCamera.Instance;
        if (!_suspended && camera != null && camera.IsOpen)
        {
            Vector3? tip = HandInput.FingerTip(laserLeft);
            _suspended = camera.IsHeldBy(laserLeft) || (tip.HasValue && camera.IsNear(tip.Value, SuspendEnterMargin));
        }

        if (_suspended)
            _aiming = false;

        // Only while the trigger is held: a press starts aiming (a trigger already held for something else
        // doesn't), and letting go selects whoever is locked.
        if (!_aiming)
        {
            if (_suspended || !HandInput.TriggerDown(laserLeft))
            {
                Hide();
                return;
            }
            _aiming = true;
        }
        else if (!(laserLeft ? HandInput.LeftTrigger : HandInput.RightTrigger))
        {
            _aiming = false;
            PlayerInfo? locked = Hovered;
            Hide();
            if (locked != null)
                Select(locked, laserLeft);
            return;
        }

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

    private static int LocomotionMask()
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
        IReadOnlyList<PlayerInfo> players = tracker.Players;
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
            if (info == null)
                continue;
            VRRig rig = info.Rig;
            if (rig == null || rig.isOfflineVRRig || !rig.gameObject.activeInHierarchy)
                continue;

            float sf = rig.scaleFactor;
            if (!(sf > 0.01f))
                sf = 1f;
            bool sticky = ReferenceEquals(info, Hovered);
            float tolerance = sticky ? StickyDeg : LockDeg;

            for (int part = 0; part < 2; part++)
            {
                Vector3 center;
                float radius;
                if (part == 0)
                {
                    if (!TryHeadPosition(rig, out center))
                        continue;
                    radius = HeadRadius * sf;
                }
                else
                {
                    center = BodyPosition(rig);
                    radius = BodyRadius * sf;
                }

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

    private static bool TryHeadPosition(VRRig rig, out Vector3 pos)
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

    private static Vector3 BodyPosition(VRRig rig)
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
                    Material want = hovering ? GlassTheme.Solid(GlassTheme.Text) : GlassTheme.Laser;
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
