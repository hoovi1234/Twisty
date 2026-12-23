using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// The Wood style's shapes and pixels: rough-cut boards from one baked plank texture, dark wells, and the white cube buttons of
/// the game's cosmetics shop. Pure maths, no engine calls, so it can be drawn and checked outside the game (do that when
/// changing it); <see cref="GlassTheme"/> turns the results into meshes and textures.
/// <para>
/// Nothing in the menu writes depth, so a box draws its own faces in order: back, sides, bevels, front. With back faces
/// culled that is right from every side.
/// </para>
/// </summary>
internal static class WoodArt
{
    // ------------------------------------------------------------------ plank texture

    public const int TexW = 512;
    public const int TexH = 1024;

    /// <summary>Metres the texture covers along the grain, where it repeats.</summary>
    public const float TileW = 0.32f;

    /// <summary>A plank's height; the menu is five of them.</summary>
    public const float PlankH = 0.042f;
    private const int Planks = 6;
    private const float FrontH = PlankH * Planks;

    // The planks fill the lower rows; above them are strips of light, shaded and dark wood for edges and sides.
    private const int FrontRows = 832;
    private const int LightRow = 872, ShadeRow = 928, DarkRow = 992;
    private const int LightEnd = 900, ShadeEnd = 960;

    // Brightest channel of the planks: boards are tinted, and an edge has to be able to go brighter than the face.
    private const float FaceLevel = 0.66f;

    /// <summary>Bakes the planks as light reflected (linear, or gamma when <paramref name="linear"/> is false).</summary>
    public static Color32[] BakePlanks(bool linear)
    {
        var px = new Color32[TexW * TexH];
        Parallel.For(0, TexH, row =>
        {
            float y, gain;
            if (row < FrontRows)
            {
                y = (row + 0.5f) / FrontRows * FrontH;
                gain = FaceLevel;
            }
            else
            {
                // Edges: grain from the middle of a plank, so no seam runs along them.
                y = PlankH * 0.35f + (row - FrontRows) * 0.00005f;
                gain = row < LightEnd ? 1.05f : row < ShadeEnd ? 0.40f : 0.19f;
            }
            for (int x = 0; x < TexW; x++)
            {
                Vector3 c = Wood((x + 0.5f) / TexW * TileW, y) * gain;
                px[row * TexW + x] = new Color32(Byte(c.x, linear), Byte(c.y, linear), Byte(c.z, linear), 255);
            }
        });
        return px;
    }

    private static byte Byte(float v, bool linear)
    {
        v = Mathf.Clamp01(v);
        if (!linear)
            v = Mathf.Pow(v, 1f / 2.2f);
        return (byte)(v * 255f + 0.5f);
    }

    /// <summary>
    /// Colour of the wood at a point, 0..1 per channel: <paramref name="x"/> metres along the grain (repeats every
    /// <see cref="TileW"/>), <paramref name="y"/> across it. Dark grain is redder than the wood around it.
    /// </summary>
    public static Vector3 Wood(float x, float y)
    {
        int plank = Mathf.FloorToInt(y / PlankH);
        float py = y - plank * PlankH;
        int seed = (plank % Planks + Planks) % Planks * 17 + 3;
        float u = x / TileW + Hash(seed, 1);

        // Growth rings: bands along the plank that wander slowly, bent around a knot on some planks.
        float wander = Noise(u * 3f, 3, py / 0.020f, seed) * 2.6f + Noise(u * 9f, 9, py / 0.011f, seed + 1) * 0.7f;
        float knot = 0f;
        if (seed % 2 == 1 && Hash(seed, 5) > 0.35f)
        {
            float kx = Hash(seed, 6), ky = PlankH * (0.3f + 0.4f * Hash(seed, 7));
            float dx = Mathf.Repeat(u - kx + 0.5f, 1f) - 0.5f;
            dx *= TileW / 0.013f;
            float dy = (py - ky) / 0.0050f;
            knot = Mathf.Exp(-(dx * dx + dy * dy));
        }
        float ring = 0.5f + 0.5f * Mathf.Sin((py / 0.0052f + wander + knot * 2.2f) * Mathf.PI * 2f);
        ring = ring * ring * ring;

        float broad = Noise(u * 4f, 4, py / 0.016f, seed + 2);
        float fibre = Noise(u * 26f, 26, py / 0.00075f, seed + 3);
        float pore = Smooth(0.74f, 0.92f, Noise(u * 44f, 44, py / 0.00050f, seed + 4));

        float v = 0.80f + 0.16f * (Hash(seed, 2) - 0.5f) + 0.14f * (broad - 0.5f) + 0.13f * (fibre - 0.5f);
        v -= 0.17f * ring + 0.12f * pore + 0.42f * knot * knot;

        // The seam between two planks: a dark gap, with the edge above it catching the light.
        float edge = Mathf.Min(py, PlankH - py);
        v *= 1f - 0.72f * (1f - Smooth(0.0002f, 0.0010f, edge));
        v += 0.07f * (1f - Smooth(0.0010f, 0.0022f, PlankH - py)) * Smooth(0.0005f, 0.0010f, PlankH - py);
        v = Mathf.Clamp01(v);

        float dark = 1f - v;
        return new Vector3(v, v * (1f - 0.16f * dark), v * (1f - 0.34f * dark));
    }

    /// <summary>Value noise, 0..1, repeating every <paramref name="period"/> cells of <paramref name="x"/>.</summary>
    private static float Noise(float x, int period, float y, int seed)
    {
        int xi = Mathf.FloorToInt(x), yi = Mathf.FloorToInt(y);
        float fx = x - xi, fy = y - yi;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        int x0 = (xi % period + period) % period;
        int x1 = (x0 + 1) % period;
        int s = seed * 131;
        float a = Hash(x0 + s, yi), b = Hash(x1 + s, yi), c = Hash(x0 + s, yi + 1), d = Hash(x1 + s, yi + 1);
        return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
    }

    private static float Hash(int a, int b)
    {
        unchecked
        {
            uint h = (uint)a * 374761393u + (uint)b * 668265263u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / 16777216f;
        }
    }

    private static float Smooth(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / (b - a));
        return t * t * (3f - 2f * t);
    }

    // ------------------------------------------------------------------ shade ramp (cubes)

    public const int RampW = 64;

    /// <summary>One row of plain greys from black to white; a cube's faces pick their light from it.</summary>
    public static Color32[] BakeRamp(bool linear)
    {
        var px = new Color32[RampW];
        for (int x = 0; x < RampW; x++)
        {
            byte c = Byte(x / (RampW - 1f), linear);
            px[x] = new Color32(c, c, c, 255);
        }
        return px;
    }

    private static Vector2 Shade(float light) => new((light * (RampW - 1) + 0.5f) / RampW, 0.5f);

    // ------------------------------------------------------------------ boxes

    /// <summary>Vertices, UVs and triangles of a generated shape.</summary>
    public sealed class Shape
    {
        public readonly List<Vector3> Verts = new(40);
        public readonly List<Vector2> Uvs = new(40);
        public readonly List<int> Tris = new(60);
    }

    private enum Face { Back, TopSide, BottomSide, LeftSide, RightSide, TopEdge, BottomEdge, LeftEdge, RightEdge, Front }

    /// <summary>How far a cube button stands out from where its panel would be.</summary>
    public const float CubeLift = 0.0045f;
    private const float CubeDepth = CubeLift + 0.003f;   // down to the board the button sits on (TabletLayout.ZButton)

    /// <summary>A shop button: a white cube lit from above, tinted by its material.</summary>
    public static Shape Cube(float w, float h)
    {
        float bevel = Mathf.Min(0.0011f, 0.2f * Mathf.Min(w, h));
        return Box(w, h, bevel, bevel * 0.8f, CubeDepth, (face, p) => Shade(face switch
        {
            Face.Front => Mathf.Lerp(0.73f, 0.80f, p.y / h + 0.5f),
            Face.TopEdge => 1f,
            Face.LeftEdge => 0.90f,
            Face.RightEdge => 0.60f,
            Face.BottomEdge => 0.46f,
            // The sides darken toward the board.
            Face.TopSide => p.z > CubeDepth * 0.5f ? 0.40f : 0.66f,
            Face.LeftSide => p.z > CubeDepth * 0.5f ? 0.26f : 0.50f,
            Face.RightSide => p.z > CubeDepth * 0.5f ? 0.20f : 0.40f,
            Face.BottomSide => p.z > CubeDepth * 0.5f ? 0.12f : 0.28f,
            _ => 0.2f,
        }));
    }

    /// <summary>
    /// A raised board <paramref name="depth"/> metres thick, of rough-cut planks: each ends a little further in or out than
    /// the next, the ends are ragged, the top and bottom wander, and the worn edge is wider in some places than others.
    /// The outline stays within <see cref="Reach"/> of the rectangle, which is what the laser and the layout go by.
    /// <paramref name="closed"/> false leaves out the side away from you, for the menu's back: from the front that side would
    /// be drawn over the menu.
    /// </summary>
    public static Shape Board(float w, float h, float bevel, float depth, bool closed = true)
    {
        bevel = Mathf.Min(bevel, 0.2f * Mathf.Min(w, h));
        float chamfer = bevel * 0.75f;
        Vector2 cut = Cut(w, h);
        var s = new Shape();
        Outline(w, h, bevel, out List<Vector2> rim, out List<Vector2> face, out List<int> plankOf);

        // Back, sides, worn edges, then the planks' faces.
        for (int i = 0; closed && i < rim.Count; i++)
        {
            Vector2 a = rim[i], b = rim[(i + 1) % rim.Count];
            Tri(s, new(0f, 0f, depth), new(b.x, b.y, depth), new(a.x, a.y, depth), Strip(0f, cut, DarkRow), Strip(b.x, cut, DarkRow), Strip(a.x, cut, DarkRow));
        }
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < rim.Count; i++)
            {
                int j = (i + 1) % rim.Count;
                Vector2 a = rim[i], b = rim[j], along = b - a;
                // Clockwise round the board, so outside is to the left; lit from the top left.
                bool lit = along.y + along.x > 0f;
                bool upright = Mathf.Abs(along.y) > Mathf.Abs(along.x);
                float ua = upright ? a.y : a.x, ub = upright ? b.y : b.x;
                if (pass == 0)
                {
                    int row = lit ? ShadeRow : DarkRow;
                    Quad(s, new(a.x, a.y, chamfer), new(a.x, a.y, depth), new(b.x, b.y, depth), new(b.x, b.y, chamfer),
                        Strip(ua, cut, row), Strip(ua, cut, row), Strip(ub, cut, row), Strip(ub, cut, row));
                }
                else
                {
                    int row = lit ? LightRow : ShadeRow;
                    Vector2 ia = face[i], ib = face[j];
                    Quad(s, new(ia.x, ia.y, 0f), new(a.x, a.y, chamfer), new(b.x, b.y, chamfer), new(ib.x, ib.y, 0f),
                        Strip(ua, cut, row), Strip(ua, cut, row), Strip(ub, cut, row), Strip(ub, cut, row));
                }
            }
        }
        Faces(s, face, plankOf, h, p => Plank(p, w, h, cut));
        return s;
    }

    /// <summary>A nametag's board: one plank for a line of text, two for two, cut from larger wood, as it is seen from further away.</summary>
    public static Shape Sign(float w, float h)
    {
        float k = h / (PlankH * (h > 0.06f ? 2 : 1));
        return Scaled(Board(w / k, h / k, 0.0030f / k, 0.013f / k), k);
    }

    /// <summary>The count on a nametag: a shop button to the <see cref="Sign"/>'s scale.</summary>
    public static Shape SignCube(float w, float h) => Scaled(Cube(w / SignCubeScale, h / SignCubeScale), SignCubeScale);

    private const float SignCubeScale = 2f;

    /// <summary>How far a <see cref="SignCube"/> stands out of its board.</summary>
    public const float SignCubeLift = CubeLift * SignCubeScale;

    private static Shape Scaled(Shape s, float k)
    {
        for (int i = 0; i < s.Verts.Count; i++)
            s.Verts[i] *= k;
        return s;
    }

    /// <summary>Just the outline of the <see cref="Board"/> of this size, filled, for dimming one without dimming the air beside it.</summary>
    public static Shape Shadow(float w, float h)
    {
        var s = new Shape();
        Outline(w, h, 0f, out List<Vector2> rim, out _, out List<int> plankOf);
        Faces(s, rim, plankOf, h, _ => new Vector2(0.5f, 0.5f));
        return s;
    }

    /// <summary>Whether a point (from the board's middle) is on the <see cref="Board"/> of this size.</summary>
    public static bool OnBoard(float x, float y, float w, float h)
    {
        float amp = Roughness(w, h), sure = amp * Reach;
        if (Mathf.Abs(x) < w * 0.5f - sure && Mathf.Abs(y) < h * 0.5f - sure)
            return true;
        int key = Key(w, h);
        int plank = Mathf.Clamp(Mathf.FloorToInt((y + h * 0.5f) / PlankH), 0, PlanksIn(h) - 1);
        return Mathf.Abs(x) <= w * 0.5f + End(key, x > 0f, plank, y + h * 0.5f, amp)
            && Mathf.Abs(y) <= h * 0.5f + Wander(key, y > 0f, x, amp);
    }

    /// <summary>The furthest a board's outline strays from its rectangle, in or out, as a multiple of <see cref="Roughness"/>.</summary>
    public const float Reach = 1.45f;

    /// <summary>How uneven a board this size is, in metres: gentle on small ones, so what sits near their edge still fits.</summary>
    private static float Roughness(float w, float h) => Mathf.Min(0.0022f, 0.04f * Mathf.Min(w, h));

    private static int PlanksIn(float h) => Mathf.Max(1, Mathf.CeilToInt(h / PlankH - 0.01f));

    /// <summary>How far past the side a plank reaches, <paramref name="y"/> metres up the board: its own length, plus a ragged cut.</summary>
    private static float End(int key, bool right, int plank, float y, float amp)
    {
        int seed = key + (right ? 5003 : 1009);
        float length = Hash(seed + plank * 7, 21) * 2f - 1f;
        float ragged = (Line(y / 0.0085f, seed + 1) - 0.5f) * 0.5f + (Line(y / 0.0034f, seed + 2) - 0.5f) * 0.4f;
        return (length + ragged) * amp;
    }

    /// <summary>How far past the top or bottom the board reaches at <paramref name="x"/>: a slow wave, with the odd bite out of it.</summary>
    private static float Wander(int key, bool top, float x, float amp)
    {
        int seed = key + (top ? 7001 : 3001);
        float wave = (Line(x / 0.042f, seed) - 0.5f) * 1.0f + (Line(x / 0.013f, seed + 1) - 0.5f) * 0.6f;
        return (wave - 0.6f * Smooth(0.72f, 0.92f, Line(x / 0.017f, seed + 2))) * amp;
    }

    private static float Line(float x, int seed)
    {
        int i = Mathf.FloorToInt(x);
        float f = x - i;
        return Mathf.Lerp(Hash(i, seed), Hash(i + 1, seed), f * f * (3f - 2f * f));
    }

    /// <summary>
    /// Walks round a board clockwise from its bottom left corner: the outer <paramref name="rim"/>, the edge of its flat
    /// <paramref name="face"/> beside each point, and which plank the point ends (-1: along the top, -2: the bottom).
    /// </summary>
    private static void Outline(float w, float h, float bevel, out List<Vector2> rim, out List<Vector2> face, out List<int> plankOf)
    {
        const float endStep = 0.0035f, topStep = 0.007f;
        int key = Key(w, h);
        float amp = Roughness(w, h), hw = w * 0.5f, hh = h * 0.5f;
        int planks = PlanksIn(h);
        int across = Mathf.Max(2, Mathf.CeilToInt(w / topStep));
        var outer = new List<Vector2>(256);
        var inner = new List<Vector2>(256);
        var owner = new List<int>(256);

        for (int p = 0; p < planks; p++)
            Side(p, right: false);
        for (int i = 1; i < across; i++)
            Along(i, top: true);
        for (int p = planks - 1; p >= 0; p--)
            Side(p, right: true);
        for (int i = across - 1; i > 0; i--)
            Along(i, top: false);
        rim = outer;
        face = inner;
        plankOf = owner;

        void Side(int p, bool right)
        {
            float y0 = p * PlankH, y1 = Mathf.Min(h, y0 + PlankH);
            int steps = Mathf.Max(2, Mathf.CeilToInt((y1 - y0) / endStep));
            float sign = right ? 1f : -1f;
            for (int k = 0; k <= steps; k++)
            {
                int j = right ? steps - k : k;
                float up = Mathf.Lerp(y0, y1, (float)j / steps);
                float x = hw + End(key, right, p, up, amp), y = up - hh;
                bool bottom = p == 0 && j == 0, top = p == planks - 1 && j == steps;
                float inset = 0f;
                if (bottom || top)
                {
                    // A corner: it follows the top or bottom edge too.
                    y = (top ? 1f : -1f) * (hh + Wander(key, top, sign * hw, amp));
                    inset = top ? -bevel : bevel;
                }
                float worn = bottom || top ? bevel : bevel * Worn(outer.Count);
                outer.Add(new Vector2(sign * x, y));
                inner.Add(new Vector2(sign * (x - worn), y + inset));
                owner.Add(p);
            }
        }

        void Along(int i, bool top)
        {
            float x = Mathf.Lerp(-hw, hw, (float)i / across);
            float y = hh + Wander(key, top, x, amp);
            float sign = top ? 1f : -1f;
            float worn = bevel * Worn(outer.Count);
            outer.Add(new Vector2(x, sign * y));
            inner.Add(new Vector2(x, sign * (y - worn)));
            owner.Add(top ? -1 : -2);
        }

        float Worn(int i) => 0.55f + 0.75f * Hash(key + i, 31);
    }

    /// <summary>
    /// The flat faces, plank by plank, so ends of different lengths meet along straight seams. Each plank is filled from its
    /// middle line: the ends as fans from a point near them, the long edges straight down to it, which follows every bite.
    /// </summary>
    private static void Faces(Shape s, List<Vector2> edge, List<int> plankOf, float h, Func<Vector3, Vector2> uv)
    {
        int planks = PlanksIn(h);
        var ring = new List<Vector2>(96);
        float halfW = 0f;
        for (int i = 0; i < edge.Count; i++)
            halfW = Mathf.Max(halfW, edge[i].x);
        for (int p = 0; p < planks; p++)
        {
            ring.Clear();
            float seam = Mathf.Min(h, (p + 1) * PlankH) - h * 0.5f;
            for (int i = 0; i < edge.Count; i++)
            {
                int o = plankOf[i];
                if (o != p && !(o == -1 && p == planks - 1) && !(o == -2 && p == 0))
                    continue;
                Vector2 v = edge[i];
                // Lap each plank a hair over the next, or pixels between two of different lengths could show through.
                if (o == p && p < planks - 1 && v.y > seam - 0.00001f)
                    v.y += 0.00015f;
                ring.Add(v);
            }
            float low = p * PlankH - h * 0.5f, middle = (low + seam) * 0.5f;
            float reach = halfW - Mathf.Min((seam - low) * 0.5f + 0.003f, halfW * 0.6f);
            for (int i = 0; i < ring.Count; i++)
            {
                Vector3 a = ring[i], b = ring[(i + 1) % ring.Count];
                var ma = new Vector3(Mathf.Clamp(a.x, -reach, reach), middle, 0f);
                var mb = new Vector3(Mathf.Clamp(b.x, -reach, reach), middle, 0f);
                Tri(s, ma, a, b, uv(ma), uv(a), uv(b));
                if (ma.x != mb.x)
                    Tri(s, ma, b, mb, uv(ma), uv(b), uv(mb));
            }
        }
    }

    /// <summary>A flat well cut into the board: shadow along its top and left, light on the lower lip.</summary>
    public static Shape Well(float w, float h)
    {
        float lip = Mathf.Min(0.0011f, 0.2f * Mathf.Min(w, h));
        Vector2 cut = Cut(w, h);
        return Box(w, h, lip, 0f, 0f, (face, p) => face switch
        {
            Face.Front => Plank(p, w, h, cut),
            Face.TopEdge => Strip(p.x, cut, DarkRow),
            Face.LeftEdge => Strip(p.y, cut, DarkRow),
            Face.RightEdge => Strip(p.y, cut, ShadeRow),
            _ => Strip(p.x, cut, LightRow),
        });
    }

    /// <summary>
    /// Where in the planks a panel of this size is cut from: tall panels start on a seam, so the menu is whole planks;
    /// ones that fit in a plank come from the middle of one.
    /// </summary>
    private static Vector2 Cut(float w, float h)
    {
        int key = Key(w, h);
        float x = Hash(key, 11) * TileW;
        if (h < PlankH * 0.9f)
            return new Vector2(x, (int)(Hash(key, 12) * Planks) * PlankH + (PlankH - h) * 0.5f);
        int spare = Mathf.Max(0, Planks - Mathf.CeilToInt(h / PlankH - 0.01f));
        return new Vector2(x, (int)(Hash(key, 12) * (spare + 1)) * PlankH);
    }

    /// <summary>Same size, same board: its cut and its outline.</summary>
    private static int Key(float w, float h) => Mathf.RoundToInt(w * 10000f) * 31 + Mathf.RoundToInt(h * 10000f);

    private static Vector2 Plank(Vector3 p, float w, float h, Vector2 cut)
    {
        // Where the outline strays past the top or bottom, stay on the last plank instead of showing the seam after it.
        float up = Mathf.Clamp(p.y + h * 0.5f, 0.0012f, h - 0.0012f);
        return new Vector2((cut.x + p.x + w * 0.5f) / TileW, (cut.y + up) / FrontH * FrontRows / TexH);
    }

    private static Vector2 Strip(float along, Vector2 cut, int row) => new((cut.x + along) / TileW, (row + 0.5f) / TexH);

    /// <summary>
    /// A box facing -Z with its front at z = 0: the front is inset by <paramref name="bevel"/>, whose outer edge sits
    /// <paramref name="chamfer"/> back, and the sides reach <paramref name="depth"/> (0: no sides or back).
    /// </summary>
    private static Shape Box(float w, float h, float bevel, float chamfer, float depth, Func<Face, Vector3, Vector2> uv)
    {
        var s = new Shape();
        float x = w * 0.5f, y = h * 0.5f, ix = x - bevel, iy = y - bevel, c = chamfer, d = depth;

        // Corners go bottom left, top left, top right, bottom right as seen from outside the face (clockwise: Unity's front).
        void Side(Face face, Vector3 bl, Vector3 tl, Vector3 tr, Vector3 br) =>
            Quad(s, bl, tl, tr, br, uv(face, bl), uv(face, tl), uv(face, tr), uv(face, br));

        if (d > 0f)
        {
            Side(Face.Back, new(x, -y, d), new(x, y, d), new(-x, y, d), new(-x, -y, d));
            Side(Face.TopSide, new(-x, y, c), new(-x, y, d), new(x, y, d), new(x, y, c));
            Side(Face.BottomSide, new(-x, -y, d), new(-x, -y, c), new(x, -y, c), new(x, -y, d));
            Side(Face.LeftSide, new(-x, -y, d), new(-x, y, d), new(-x, y, c), new(-x, -y, c));
            Side(Face.RightSide, new(x, -y, c), new(x, y, c), new(x, y, d), new(x, -y, d));
        }
        Side(Face.TopEdge, new(-ix, iy, 0f), new(-x, y, c), new(x, y, c), new(ix, iy, 0f));
        Side(Face.BottomEdge, new(-x, -y, c), new(-ix, -iy, 0f), new(ix, -iy, 0f), new(x, -y, c));
        Side(Face.LeftEdge, new(-x, -y, c), new(-x, y, c), new(-ix, iy, 0f), new(-ix, -iy, 0f));
        Side(Face.RightEdge, new(ix, -iy, 0f), new(ix, iy, 0f), new(x, y, c), new(x, -y, c));
        Side(Face.Front, new(-ix, -iy, 0f), new(-ix, iy, 0f), new(ix, iy, 0f), new(ix, -iy, 0f));
        return s;
    }

    private static void Quad(Shape s, Vector3 bl, Vector3 tl, Vector3 tr, Vector3 br, Vector2 uBl, Vector2 uTl, Vector2 uTr, Vector2 uBr)
    {
        int i = s.Verts.Count;
        s.Verts.Add(bl); s.Verts.Add(tl); s.Verts.Add(tr); s.Verts.Add(br);
        s.Uvs.Add(uBl); s.Uvs.Add(uTl); s.Uvs.Add(uTr); s.Uvs.Add(uBr);
        s.Tris.Add(i); s.Tris.Add(i + 1); s.Tris.Add(i + 2);
        s.Tris.Add(i); s.Tris.Add(i + 2); s.Tris.Add(i + 3);
    }

    private static void Tri(Shape s, Vector3 a, Vector3 b, Vector3 c, Vector2 ua, Vector2 ub, Vector2 uc)
    {
        int i = s.Verts.Count;
        s.Verts.Add(a); s.Verts.Add(b); s.Verts.Add(c);
        s.Uvs.Add(ua); s.Uvs.Add(ub); s.Uvs.Add(uc);
        s.Tris.Add(i); s.Tris.Add(i + 1); s.Tris.Add(i + 2);
    }
}
