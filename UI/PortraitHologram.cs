using System;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// The inspect card's 3D view: a small hologram of the inspected player's gorilla standing in the terrain around them,
/// floating in front of the card in the accent colour.
/// <para>
/// The terrain is a point cloud scanned with physics rays against the climbable layers (the same surfaces the laser
/// and the hand camera test): a grid of rays straight down around the player, and rays out in every direction from
/// their head, kept inside a cylinder of the chosen range. Rays are spread over frames (<see cref="RaysPerFrame"/>),
/// and a new scan starts only when the player has moved, the range changed, or a few seconds passed. Each hit becomes
/// three small crossed quads, so points read from any angle. The gorilla is their body mesh, baked from its skinned
/// renderer about 30 times a second. Nothing is sent anywhere, and nothing here allocates per frame.
/// </para>
/// </summary>
internal sealed class PortraitHologram
{
    // Diorama size in card-local metres (the card is about 0.12 m wide).
    private const float FloorRadius = 0.05f;
    private const float TiltDeg = 30f;          // the floor leans toward you, so you look down onto it

    // Scan.
    private const int GridN = 27;               // grid of downward rays across the floor's diameter
    private const int RadialCount = 900;        // rays out from the player's head
    private const int RingCount = 96;           // dots marking the floor's edge
    private const int RaysPerFrame = 140;
    private const float BelowFrac = 0.6f;       // the cylinder reaches this many radii below the player...
    private const float AboveFrac = 0.8f;       // ...and this many above
    private const float RescanAfter = 3f;       // seconds; moving things (doors, platforms) show up again
    private const float BakeFps = 30f;

    private const int VertsPerPoint = 12;       // three crossed quads
    private const int IndicesPerPoint = 18;

    private static Vector2[]? s_grid;
    private static Vector3[]? s_dirs;
    private static int[]? s_indices;
    private static int s_maxPoints;

    private readonly GameObject _root;
    private readonly Transform _rootT;
    private readonly Transform _worldT;
    private readonly Transform _terrainT;
    private readonly Transform _bodyT;
    private readonly Transform _beamT;
    private readonly MeshRenderer _bodyRenderer;
    private readonly MeshRenderer _beamRenderer;
    private readonly Mesh _terrain;
    private readonly Mesh _body;
    private readonly Material _pointsMat;
    private readonly Material _bodyMat;
    private Color _tintFor = new(-1f, 0f, 0f, 0f);

    // Points of the scan in progress, relative to its origin.
    private readonly Vector3[] _pts;
    private readonly Color32[] _ptColors;
    private int _ptCount;
    private readonly Vector3[] _verts;
    private readonly Color32[] _colors;

    private bool _scanning;
    private int _ray;
    private Vector3 _scanOrigin;
    private Vector3 _scanHead;
    private float _scanRange;
    private float _scanGround;

    // What the uploaded mesh shows.
    private bool _hasMesh;
    private Vector3 _meshOrigin;
    private float _meshRange;
    private float _meshTime;

    private float _nextBake;
    private bool _bodyShown;
    private int _bodySubMeshes = 1;

    public PortraitHologram(Transform parent, Vector3 localPos, int band)
    {
        EnsureStatics();

        _root = new GameObject("Hologram");
        _rootT = _root.transform;
        _rootT.SetParent(parent, false);
        _rootT.localPosition = localPos;
        _rootT.localRotation = Quaternion.Euler(-TiltDeg, 0f, 0f);

        var world = new GameObject("World");
        _worldT = world.transform;
        _worldT.SetParent(_rootT, false);

        _pointsMat = GlassTheme.CreateHologramMaterial(band, vertexColors: true);
        _bodyMat = GlassTheme.CreateHologramMaterial(band, vertexColors: false);

        _terrain = new Mesh { name = "Twisty_HoloTerrain", hideFlags = HideFlags.HideAndDontSave };
        _terrain.MarkDynamic();
        _terrainT = Part("Terrain", _terrain, _pointsMat, out _);

        _body = new Mesh { name = "Twisty_HoloBody", hideFlags = HideFlags.HideAndDontSave };
        _body.MarkDynamic();
        _bodyT = Part("Body", _body, _bodyMat, out _bodyRenderer);

        _beamT = Part("Beam", BuildBeam(), _pointsMat, out _beamRenderer);

        _pts = new Vector3[s_maxPoints];
        _ptColors = new Color32[s_maxPoints];
        _verts = new Vector3[s_maxPoints * VertsPerPoint];
        _colors = new Color32[s_maxPoints * VertsPerPoint];

        _root.SetActive(false);
    }

    public bool Visible => _root.activeSelf;

    public void SetVisible(bool visible)
    {
        if (_root.activeSelf != visible)
            _root.SetActive(visible);
    }

    /// <summary>Drops the current scan (another player, or the range changed): the next update starts a new one.</summary>
    public void Invalidate()
    {
        _scanning = false;
        _hasMesh = false;
        _terrain.Clear();
        _body.Clear();
        _bodyShown = false;
        _bodyRenderer.enabled = false;
        _nextBake = 0f;
    }

    /// <summary>
    /// Places the hologram for this frame. <paramref name="center"/> is the player's body, <paramref name="head"/> their
    /// head, <paramref name="toViewer"/> the horizontal direction that should face you (the same orbit the 2D camera
    /// uses), and <paramref name="range"/> the floor's radius in world metres.
    /// </summary>
    public void Update(VRRig rig, Vector3 center, Vector3 head, Vector3 toViewer, float range, float scale)
    {
        if (!(range > 0.1f))
            range = 2.5f;
        if (_scanning ? !Mathf.Approximately(range, _scanRange) : _hasMesh && !Mathf.Approximately(range, _meshRange))
            Invalidate();

        Tint();
        Scan(center, head, range, scale);

        // The world node turns and shrinks the world so the player stands at the centre and toViewer faces -Z.
        Vector3 up = Vector3.up;
        Quaternion toLocal = Quaternion.Inverse(Quaternion.LookRotation(-toViewer, up));
        float s = FloorRadius / range;
        _worldT.localRotation = toLocal;
        _worldT.localScale = new Vector3(s, s, s);
        _worldT.localPosition = Vector3.zero;

        if (_hasMesh)
            _terrainT.localPosition = _meshOrigin - center;

        Body(rig, center);

        // A beam over the player, so they're easy to find when the range makes the gorilla tiny.
        bool beam = range >= 6f;
        if (_beamRenderer.enabled != beam)
            _beamRenderer.enabled = beam;
        if (beam)
        {
            _beamT.localPosition = head - center + up * (0.25f * scale);
            float w = range * 0.012f;
            _beamT.localScale = new Vector3(w, range * 0.45f, w);
        }
    }

    public void Destroy()
    {
        UnityEngine.Object.Destroy(_terrain);
        UnityEngine.Object.Destroy(_body);
        UnityEngine.Object.Destroy(_pointsMat);
        UnityEngine.Object.Destroy(_bodyMat);
        // On quit Unity may already have destroyed the beam.
        MeshFilter? beam = _beamT != null ? _beamT.GetComponent<MeshFilter>() : null;
        if (beam != null && beam.sharedMesh != null)
            UnityEngine.Object.Destroy(beam.sharedMesh);
        UnityEngine.Object.Destroy(_root);
    }

    // ------------------------------------------------------------------ colour

    private void Tint()
    {
        Color a = GlassTheme.Accent;
        if (a == _tintFor)
            return;
        _tintFor = a;
        Color bright = Color.Lerp(a, Color.white, 0.3f);
        GlassTheme.SetTint(_pointsMat, new Color(bright.r, bright.g, bright.b, 1f));
        GlassTheme.SetTint(_bodyMat, new Color(bright.r, bright.g, bright.b, 0.5f));
    }

    // ------------------------------------------------------------------ the gorilla

    private void Body(VRRig rig, Vector3 center)
    {
        float now = Time.unscaledTime;
        SkinnedMeshRenderer? skin = null;
        try
        {
            skin = rig.bodyRenderer != null ? rig.bodyRenderer.ActiveBody : null;
            if (skin == null)
                skin = rig.mainSkin;
        }
        catch (Exception ex)
        {
            Log.Once("PortraitHologram.Skin", ex);
        }

        bool show = skin != null && skin.gameObject.activeInHierarchy;
        if (show && now >= _nextBake)
        {
            _nextBake = Mathf.Max(_nextBake + 1f / BakeFps, now);
            try
            {
                skin!.BakeMesh(_body, true);
                _bodyShown = true;
                int parts = Mathf.Max(1, _body.subMeshCount);
                if (parts != _bodySubMeshes)
                {
                    // One copy of the material per part of the body mesh, or the extra parts don't draw. Rare: only when
                    // the body type changes.
                    _bodySubMeshes = parts;
                    var mats = new Material[parts];
                    for (int i = 0; i < parts; i++)
                        mats[i] = _bodyMat;
                    _bodyRenderer.sharedMaterials = mats;
                }
            }
            catch (Exception ex)
            {
                Log.Once("PortraitHologram.Bake", ex);
                _bodyShown = false;
            }
        }
        show &= _bodyShown;
        if (_bodyRenderer.enabled != show)
            _bodyRenderer.enabled = show;
        if (show)
        {
            Transform t = skin!.transform;
            _bodyT.localPosition = t.position - center;
            _bodyT.localRotation = t.rotation;
        }
    }

    // ------------------------------------------------------------------ the terrain scan

    private void Scan(Vector3 center, Vector3 head, float range, float scale)
    {
        if (!_scanning)
        {
            Vector3 moved = center - _meshOrigin;
            moved.y *= 0.5f;
            bool due = !_hasMesh
                || moved.magnitude > Mathf.Max(0.35f * scale, range * 0.08f)
                || Time.unscaledTime - _meshTime > RescanAfter;
            if (!due)
                return;
            BeginScan(center, head, range, scale);
        }

        int mask = LaserPointer.LocomotionMask();
        int gridCount = s_grid!.Length;
        int total = gridCount + RadialCount;
        float r = _scanRange;
        float top = _scanHead.y + 0.25f;
        float downLength = top - (_scanOrigin.y - BelowFrac * r);
        int end = Mathf.Min(total, _ray + RaysPerFrame);
        for (; _ray < end; _ray++)
        {
            Vector3 origin, dir;
            float length;
            if (_ray < gridCount)
            {
                Vector2 g = s_grid[_ray];
                origin = new Vector3(_scanOrigin.x + g.x * r, top, _scanOrigin.z + g.y * r);
                dir = Vector3.down;
                length = downLength;
            }
            else
            {
                origin = _scanHead;
                dir = s_dirs![_ray - gridCount];
                length = r * 1.15f;
            }
            if (length > 0f && Physics.Raycast(origin, dir, out RaycastHit hit, length, mask, QueryTriggerInteraction.Ignore))
                AddPoint(hit.point);
        }
        if (_ray >= total)
            FinishScan();
    }

    private void BeginScan(Vector3 center, Vector3 head, float range, float scale)
    {
        _scanning = true;
        _ray = 0;
        _ptCount = 0;
        _scanOrigin = center;
        _scanHead = head;
        _scanRange = range;
        float drop = head.y - center.y + BelowFrac * range;
        _scanGround = Physics.Raycast(head, Vector3.down, out RaycastHit hit, drop, LaserPointer.LocomotionMask(), QueryTriggerInteraction.Ignore)
            ? hit.point.y
            : center.y - 0.45f * scale;
    }

    private void AddPoint(Vector3 p)
    {
        if (_ptCount >= _pts.Length)
            return;
        float r = _scanRange;
        Vector3 rel = p - _scanOrigin;
        if (rel.y < -BelowFrac * r || rel.y > AboveFrac * r)
            return;
        float horiz = Mathf.Sqrt(rel.x * rel.x + rel.z * rel.z);
        if (horiz > r)
            return;

        // Brighter higher up; fades out toward the edge of the floor.
        float bright = 0.45f + 0.55f * Mathf.Clamp01((rel.y + BelowFrac * r) / ((BelowFrac + AboveFrac) * r));
        float alpha = 0.2f + 0.8f * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.7f * r, r, horiz)));
        byte b = (byte)(bright * 255f);
        _pts[_ptCount] = rel;
        _ptColors[_ptCount] = new Color32(b, b, b, (byte)(alpha * 230f));
        _ptCount++;
    }

    private void FinishScan()
    {
        _scanning = false;

        // The floor's edge, as a dotted ring at the ground under the player.
        float r = _scanRange;
        float ground = _scanGround - _scanOrigin.y;
        for (int i = 0; i < RingCount && _ptCount < _pts.Length; i++)
        {
            float a = i * (Mathf.PI * 2f / RingCount);
            _pts[_ptCount] = new Vector3(Mathf.Cos(a) * r, ground, Mathf.Sin(a) * r);
            _ptColors[_ptCount] = new Color32(255, 255, 255, 140);
            _ptCount++;
        }

        // Three crossed quads per point.
        float h = r * 0.014f;
        int v = 0;
        for (int i = 0; i < _ptCount; i++)
        {
            Vector3 p = _pts[i];
            Color32 c = _ptColors[i];
            _verts[v + 0] = p + new Vector3(-h, -h, 0f);
            _verts[v + 1] = p + new Vector3(h, -h, 0f);
            _verts[v + 2] = p + new Vector3(h, h, 0f);
            _verts[v + 3] = p + new Vector3(-h, h, 0f);
            _verts[v + 4] = p + new Vector3(0f, -h, -h);
            _verts[v + 5] = p + new Vector3(0f, -h, h);
            _verts[v + 6] = p + new Vector3(0f, h, h);
            _verts[v + 7] = p + new Vector3(0f, h, -h);
            _verts[v + 8] = p + new Vector3(-h, 0f, -h);
            _verts[v + 9] = p + new Vector3(h, 0f, -h);
            _verts[v + 10] = p + new Vector3(h, 0f, h);
            _verts[v + 11] = p + new Vector3(-h, 0f, h);
            for (int k = 0; k < VertsPerPoint; k++)
                _colors[v + k] = c;
            v += VertsPerPoint;
        }

        try
        {
            _terrain.Clear();
            _terrain.SetVertices(_verts, 0, v);
            _terrain.SetColors(_colors, 0, v);
            _terrain.SetTriangles(s_indices!, 0, _ptCount * IndicesPerPoint, 0, false);
            float extent = r * 2.2f;
            _terrain.bounds = new Bounds(Vector3.zero, new Vector3(extent, extent, extent));
        }
        catch (Exception ex)
        {
            Log.Once("PortraitHologram.Upload", ex);
        }

        _hasMesh = true;
        _meshOrigin = _scanOrigin;
        _meshRange = _scanRange;
        _meshTime = Time.unscaledTime;
    }

    // ------------------------------------------------------------------ building blocks

    private Transform Part(string name, Mesh mesh, Material material, out MeshRenderer renderer)
    {
        var go = new GameObject(name);
        go.transform.SetParent(_worldT, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        renderer = go.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        GlassTheme.Configure(renderer);
        return go.transform;
    }

    /// <summary>Two crossed vertical quads, 1 wide and 1 tall from the origin up, fading toward the top.</summary>
    private static Mesh BuildBeam()
    {
        var mesh = new Mesh { name = "Twisty_HoloBeam", hideFlags = HideFlags.HideAndDontSave };
        var verts = new[]
        {
            new Vector3(-0.5f, 0f, 0f), new Vector3(0.5f, 0f, 0f), new Vector3(0.5f, 1f, 0f), new Vector3(-0.5f, 1f, 0f),
            new Vector3(0f, 0f, -0.5f), new Vector3(0f, 0f, 0.5f), new Vector3(0f, 1f, 0.5f), new Vector3(0f, 1f, -0.5f),
        };
        var bottom = new Color32(255, 255, 255, 220);
        var topC = new Color32(255, 255, 255, 0);
        var colors = new[] { bottom, bottom, topC, topC, bottom, bottom, topC, topC };
        mesh.vertices = verts;
        mesh.colors32 = colors;
        mesh.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
        mesh.RecalculateBounds();
        return mesh;
    }

    private static void EnsureStatics()
    {
        if (s_grid != null)
            return;

        // Grid points inside the unit disc.
        var grid = new System.Collections.Generic.List<Vector2>(GridN * GridN);
        for (int i = 0; i < GridN; i++)
        {
            for (int j = 0; j < GridN; j++)
            {
                var g = new Vector2((i + 0.5f) / GridN * 2f - 1f, (j + 0.5f) / GridN * 2f - 1f);
                if (g.sqrMagnitude <= 1f)
                    grid.Add(g);
            }
        }
        s_grid = grid.ToArray();

        // Evenly spread directions (a Fibonacci sphere).
        s_dirs = new Vector3[RadialCount];
        float golden = Mathf.PI * (3f - Mathf.Sqrt(5f));
        for (int i = 0; i < RadialCount; i++)
        {
            float y = 1f - (i + 0.5f) / RadialCount * 2f;
            float rad = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y));
            float a = golden * i;
            s_dirs[i] = new Vector3(Mathf.Cos(a) * rad, y, Mathf.Sin(a) * rad);
        }

        s_maxPoints = s_grid.Length + RadialCount + RingCount;
        s_indices = new int[s_maxPoints * IndicesPerPoint];
        for (int p = 0, n = 0; p < s_maxPoints; p++)
        {
            for (int q = 0; q < 3; q++)
            {
                int b = p * VertsPerPoint + q * 4;
                s_indices[n++] = b;
                s_indices[n++] = b + 1;
                s_indices[n++] = b + 2;
                s_indices[n++] = b;
                s_indices[n++] = b + 2;
                s_indices[n++] = b + 3;
            }
        }
    }
}
