using System;
using System.Collections.Generic;
using GorillaLocomotion;
using GorillaNetworking;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Twisty.UI;

/// <summary>Glass tints. Each tone is one shared material per nesting depth (see <see cref="GlassTheme"/>).</summary>
public enum GlassTone { Base, Raised, Accent, Pressed, Hover, Danger, Ok, Warn, Dark }

/// <summary>
/// The red "liquid glass" look: palette, shared materials, shared meshes and the UI font.
/// <para>
/// <b>Cost model.</b> One 128 px premultiplied texture is baked once (rounded rect + bright rim, stronger on the
/// top edge + glossy sheen arc on the top third + soft inner edge glow + inner shadow at the bottom). Every glass
/// panel is a 16-vertex 9-slice mesh (cached by size/radius) drawn with ONE shared URP/Unlit material per
/// (tone, depth), so a panel costs exactly one SRP-batcher-friendly draw. Tones only change <c>_BaseColor</c>.
/// </para>
/// <para>
/// <b>Draw order.</b> Nothing here writes depth (translucent glass must not occlude), so layering is done with
/// render queues: glass = 3000 + nesting depth (0..4, counted from glass ancestors by <see cref="UIKit"/>),
/// solid dots/swatches = 3006, text = 3008, laser = 3010. Text therefore always draws over the glass behind it.
/// </para>
/// <para>
/// <b>Orientation.</b> All generated meshes lie in the local XY plane, face local -Z (normals -Z, clockwise winding
/// seen from -Z) and are additionally rendered double-sided (cull off) as a safety net.
/// </para>
/// </summary>
public static class GlassTheme
{
    // ------------------------------------------------------------------ palette (sRGB)

    public static readonly Color Red = new(0.92f, 0.17f, 0.21f, 1f);
    public static readonly Color RedBright = new(1f, 0.45f, 0.48f, 1f);
    public static readonly Color RedDeep = new(0.38f, 0.03f, 0.06f, 1f);
    public static readonly Color Text = new(1f, 0.96f, 0.96f, 1f);
    public static readonly Color TextDim = new(1f, 0.78f, 0.79f, 0.85f);
    public static readonly Color Good = new(0.42f, 1f, 0.58f, 1f);
    public static readonly Color Warn = new(1f, 0.78f, 0.28f, 1f);
    public static readonly Color Bad = new(1f, 0.32f, 0.26f, 1f);
    public static readonly Color Info = new(0.56f, 0.82f, 1f, 1f);

    // ------------------------------------------------------------------ FPS colour thresholds

    /// <summary>FPS below this is red: at or below the bannable threshold (default 60 → red is 60 and under).</summary>
    internal static int FpsRedBelow => Mathf.Clamp((Twisty.Config.Settings.BannableFpsThreshold?.Value ?? 60) + 1, 1, 1000);

    /// <summary>FPS below this (and at or above <see cref="FpsRedBelow"/>) is amber; at or above is green.
    /// Follows the Low-FPS threshold setting (default 72).</summary>
    internal static int FpsAmberBelow => Mathf.Max(Twisty.Config.Settings.LowFpsThreshold?.Value ?? 72, FpsRedBelow);

    // ------------------------------------------------------------------ render queues

    // Two bands: band 0 = nametags (3000..3008), band 1 = tablet (3020..3028), so a tablet held in front of a
    // nametag always draws over it (draw order is queue-only; nothing writes depth). The laser draws over both.
    internal const int QueueGlass = 3000;     // + depth (+ band * QueueBandStep)
    internal const int MaxDepth = 4;
    internal const int QueueSolid = 3006;
    internal const int QueueText = 3008;
    internal const int QueueBandStep = 20;
    internal const int BandCount = 2;
    internal const int QueueLaser = 3040;

    // ------------------------------------------------------------------ texture layout (9-slice)

    private const int TexSize = 128;
    private const int CornerPx = 32;
    /// <summary>Fraction of the glass texture occupied by each corner cell (u and v).</summary>
    internal const float CornerUV = CornerPx / (float)TexSize;

    // ------------------------------------------------------------------ state

    private enum ShaderKind { None, Urp, Sprites, InternalColored }

    private static readonly int IdBaseMap = Shader.PropertyToID("_BaseMap");
    private static readonly int IdBaseColor = Shader.PropertyToID("_BaseColor");
    private static readonly int IdColor = Shader.PropertyToID("_Color");
    private static readonly int IdSurface = Shader.PropertyToID("_Surface");
    private static readonly int IdBlend = Shader.PropertyToID("_Blend");
    private static readonly int IdAlphaClip = Shader.PropertyToID("_AlphaClip");
    private static readonly int IdSrcBlend = Shader.PropertyToID("_SrcBlend");
    private static readonly int IdDstBlend = Shader.PropertyToID("_DstBlend");
    private static readonly int IdSrcBlendAlpha = Shader.PropertyToID("_SrcBlendAlpha");
    private static readonly int IdDstBlendAlpha = Shader.PropertyToID("_DstBlendAlpha");
    private static readonly int IdZWrite = Shader.PropertyToID("_ZWrite");
    private static readonly int IdCull = Shader.PropertyToID("_Cull");
    private static readonly int IdGuiZTest = Shader.PropertyToID("unity_GUIZTestMode");

    private const int ToneCount = 9;
    private static readonly Material?[] s_panels = new Material?[BandCount * ToneCount * (MaxDepth + 1)];
    private static readonly Material?[] s_solidWhite = new Material?[BandCount];
    private static readonly Dictionary<int, Material> s_solids = new();
    private static readonly MaterialPropertyBlock s_tint = new();
    private static readonly Dictionary<(int w, int h, int r), Mesh> s_nineSlices = new();

    private static Shader? s_shader;
    private static ShaderKind s_shaderKind;
    private static bool s_shaderResolved;
    private static Texture2D? s_glassTex;
    private static Material? s_laser;
    private static Mesh? s_quad;
    private static Mesh? s_circle;

    private static TMP_FontAsset? s_font;
    private static Material? s_textMaterial;
    private static Material? s_tabletTextMaterial;
    private static bool s_ready;
    private static float s_firstTryTime = -1f;
    private static bool s_searchedAllFonts;

    private static int s_layer;
    private static bool s_layerLocked;

    // ------------------------------------------------------------------ public API

    /// <summary>
    /// Render layer for all mod UI. Chosen once, as soon as the main camera exists: 27 (NoMirror) if the main camera
    /// renders it, else 18 (GorillaInteractable), else 0. Returns 0 (without locking) while no camera exists.
    /// </summary>
    public static int Layer
    {
        get
        {
            if (!s_layerLocked)
                TryChooseLayer();
            return s_layer;
        }
    }

    /// <summary>UI font (local nametag font → computer monospace font → TMP default). Null until <see cref="TryInit"/> succeeds.</summary>
    public static TMP_FontAsset? Font => s_font;

    /// <summary>Shared clone of the font material (queue 3008, LEqual ZTest, thin dark-red outline). Never the game's own material.</summary>
    public static Material? TextMaterial => s_textMaterial;

    /// <summary>Same as <see cref="TextMaterial"/> but in the tablet render-queue band (3028).</summary>
    internal static Material? TabletTextMaterial => s_tabletTextMaterial;

    /// <summary>True once <see cref="TryInit"/> has succeeded.</summary>
    internal static bool Ready => s_ready;

    /// <summary>
    /// Local scale applied to every label so that TMP <c>fontSize</c> 1.0 equals ~1 cm cap height in parent space.
    /// Derived from the font's cap line in <see cref="TryInit"/>; 1/7 before that.
    /// </summary>
    internal static float TextUnitScale { get; private set; } = 1f / 7f;

    /// <summary>" · " when the UI font has U+00B7, otherwise " | ".</summary>
    internal static string Separator { get; private set; } = " | ";

    /// <summary>
    /// Resolves the font, the text material, the glass texture and the UI layer. Cheap after success; call every
    /// frame until it returns true. Waits up to ~3 s for the game's own fonts before falling back to TMP's default.
    /// </summary>
    public static bool TryInit()
    {
        if (s_ready)
            return true;

        try
        {
            TryChooseLayer();

            if (s_font == null)
            {
                s_font = ResolveFont(out Material? sourceMaterial);
                if (s_font == null)
                    return false;
                BuildTextMaterial(s_font, sourceMaterial);
                ComputeTextMetrics(s_font);
            }

            EnsureGlassTexture();
            s_ready = true;
            Twisty.Log.Info($"[GlassTheme] ready: font '{s_font.name}', layer {Layer}, shader {s_shaderKind}, text scale {TextUnitScale:0.000}");
            return true;
        }
        catch (Exception ex)
        {
            Twisty.Log.Once("GlassTheme.TryInit", ex);
            return false;
        }
    }

    /// <summary>Shared glass material for a tone at nesting depth 0 (queue 3000).</summary>
    public static Material Panel(GlassTone tone) => Panel(tone, 0, 0);

    /// <summary>Shared glass material for a tone at a nesting depth (queue 3000 + depth, depth clamped to 0..4).</summary>
    internal static Material Panel(GlassTone tone, int depth, int band)
    {
        int t = Mathf.Clamp((int)tone, 0, ToneCount - 1);
        int d = Mathf.Clamp(depth, 0, MaxDepth);
        int b = Mathf.Clamp(band, 0, BandCount - 1);
        int index = (b * ToneCount + t) * (MaxDepth + 1) + d;

        Material? m = s_panels[index];
        if (m != null)
            return m;

        Texture2D tex = EnsureGlassTexture();
        // Premultiplied: the baked texture already holds colour * coverage, plus additive highlights.
        m = CreateTransparent($"Twisty_Glass_{(GlassTone)t}_{d}_b{b}", BlendMode.One, BlendMode.OneMinusSrcAlpha,
            QueueGlass + d + b * QueueBandStep, ToneTint((GlassTone)t), tex, false);
        s_panels[index] = m;
        return m;
    }

    /// <summary>
    /// Shared white untextured alpha-blended material for dots (queue 3006 + band). Tint per renderer with
    /// <see cref="TintDot"/> so arbitrary (network-supplied) colours never create materials.
    /// </summary>
    internal static Material SolidWhite(int band)
    {
        int b = Mathf.Clamp(band, 0, BandCount - 1);
        Material? m = s_solidWhite[b];
        if (m != null)
            return m;
        m = CreateTransparent($"Twisty_SolidWhite_b{b}", BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha,
            QueueSolid + b * QueueBandStep, Color.white, null, false);
        s_solidWhite[b] = m;
        return m;
    }

    /// <summary>Tints a renderer using <see cref="SolidWhite"/> through a shared property block (no material allocation).</summary>
    internal static void TintDot(Renderer r, Color c)
    {
        if (r == null)
            return;
        s_tint.SetColor(IdBaseColor, c);
        s_tint.SetColor(IdColor, c);
        r.SetPropertyBlock(s_tint);
    }

    /// <summary>Shared untextured alpha-blended material (queue 3006, band 0), cached per 8-bit colour. Only for a few fixed theme colours.</summary>
    public static Material Solid(Color c)
    {
        Color32 c32 = c;
        int key = c32.r | (c32.g << 8) | (c32.b << 16) | (c32.a << 24);
        if (s_solids.TryGetValue(key, out Material? m) && m != null)
            return m;

        m = CreateTransparent("Twisty_Solid", BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha, QueueSolid, (Color)c32, null, false);
        s_solids[key] = m;
        return m;
    }

    /// <summary>
    /// Additive red (queue 3010, SrcAlpha/One). Uses URP Particles/Unlit when available, which multiplies vertex
    /// colours: fade a LineRenderer / strip mesh with vertex colour (alpha or RGB → 0). Untextured.
    /// </summary>
    public static Material Laser
    {
        get
        {
            if (s_laser != null)
                return s_laser;

            Shader? particles = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            s_laser = particles != null
                ? CreateTransparent("Twisty_Laser", BlendMode.SrcAlpha, BlendMode.One, QueueLaser, LaserColor, null, true, particles)
                : CreateTransparent("Twisty_Laser", BlendMode.SrcAlpha, BlendMode.One, QueueLaser, LaserColor, null, true);
            return s_laser;
        }
    }

    /// <summary>Shared unit quad: 1×1, centred, in the XY plane, facing -Z, UV 0..1.</summary>
    public static Mesh Quad
    {
        get
        {
            if (s_quad != null)
                return s_quad;
            s_quad = BuildGrid("Twisty_Quad", new[] { -0.5f, 0.5f }, new[] { -0.5f, 0.5f }, new[] { 0f, 1f }, new[] { 0f, 1f });
            return s_quad;
        }
    }

    /// <summary>Shared unit disc: diameter 1, centred, facing -Z, planar UV 0..1.</summary>
    public static Mesh Circle
    {
        get
        {
            if (s_circle != null)
                return s_circle;
            s_circle = BuildCircle(48);
            return s_circle;
        }
    }

    /// <summary>No shadows, probes or motion vectors; moves the renderer's GameObject to <see cref="Layer"/>.</summary>
    public static void Configure(Renderer r)
    {
        if (r == null)
            return;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        r.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        r.gameObject.layer = Layer;
    }

    /// <summary>Destroys every material, texture and mesh created here. UI still using them will stop rendering.</summary>
    public static void Dispose()
    {
        for (int i = 0; i < s_panels.Length; i++)
        {
            DestroySafe(s_panels[i]);
            s_panels[i] = null;
        }

        for (int i = 0; i < s_solidWhite.Length; i++)
        {
            DestroySafe(s_solidWhite[i]);
            s_solidWhite[i] = null;
        }

        foreach (Material m in s_solids.Values)
            DestroySafe(m);
        s_solids.Clear();

        foreach (Mesh mesh in s_nineSlices.Values)
            DestroySafe(mesh);
        s_nineSlices.Clear();

        DestroySafe(s_laser);
        DestroySafe(s_quad);
        DestroySafe(s_circle);
        DestroySafe(s_glassTex);
        DestroySafe(s_textMaterial);
        DestroySafe(s_tabletTextMaterial);
        s_tabletTextMaterial = null;
        s_laser = null;
        s_quad = null;
        s_circle = null;
        s_glassTex = null;
        s_textMaterial = null;
        s_font = null;
        s_ready = false;
        s_firstTryTime = -1f;
    }

    // ------------------------------------------------------------------ internal helpers

    /// <summary>The player's VR camera (GTPlayer.mainCamera, falling back to Camera.main).</summary>
    internal static Camera? MainCamera()
    {
        GTPlayer? player = GTPlayer.Instance;
        if (player != null && player.mainCamera != null)
            return player.mainCamera;
        return Camera.main;
    }

    /// <summary>
    /// 9-slice glass mesh for a panel of <paramref name="size"/> metres with corner <paramref name="radius"/>
    /// (clamped to half the shorter side). Cached by size/radius at 0.1 mm resolution; shared, never modify.
    /// </summary>
    internal static Mesh NineSlice(Vector2 size, float radius)
    {
        float w = Mathf.Max(0.0005f, Mathf.Abs(size.x));
        float h = Mathf.Max(0.0005f, Mathf.Abs(size.y));
        float r = Mathf.Clamp(radius, 0.0002f, 0.5f * Mathf.Min(w, h));

        var key = (Mathf.RoundToInt(w * 10000f), Mathf.RoundToInt(h * 10000f), Mathf.RoundToInt(r * 10000f));
        if (s_nineSlices.TryGetValue(key, out Mesh? cached) && cached != null)
            return cached;

        float hw = w * 0.5f, hh = h * 0.5f;
        var xs = new[] { -hw, -hw + r, hw - r, hw };
        var ys = new[] { -hh, -hh + r, hh - r, hh };
        var uv = new[] { 0f, CornerUV, 1f - CornerUV, 1f };
        Mesh mesh = BuildGrid("Twisty_9Slice", xs, ys, uv, uv);
        s_nineSlices[key] = mesh;
        return mesh;
    }

    // ------------------------------------------------------------------ tones

    // sRGB tints multiplied with the baked (neutral, premultiplied) glass. Values above 1 brighten highlights.
    // Alpha scales how much of the background is covered; keep tint.a * 0.9 (max texel alpha) <= 1.
    private static Color ToneTint(GlassTone tone) => tone switch
    {
        GlassTone.Base => new Color(1.00f, 0.30f, 0.34f, 1.00f),
        GlassTone.Raised => new Color(1.12f, 0.40f, 0.44f, 1.00f),
        GlassTone.Hover => new Color(1.32f, 0.60f, 0.64f, 1.00f),
        GlassTone.Pressed => new Color(1.60f, 0.88f, 0.90f, 1.08f),
        GlassTone.Accent => new Color(1.45f, 0.30f, 0.34f, 1.06f),
        GlassTone.Danger => new Color(1.30f, 0.10f, 0.14f, 1.08f),
        GlassTone.Ok => new Color(0.40f, 1.15f, 0.62f, 1.00f),
        GlassTone.Warn => new Color(1.25f, 0.80f, 0.25f, 1.00f),
        GlassTone.Dark => new Color(0.55f, 0.10f, 0.13f, 1.10f),
        _ => new Color(1.00f, 0.30f, 0.34f, 1.00f),
    };

    private static readonly Color LaserColor = new(1f, 0.16f, 0.2f, 0.9f);

    // ------------------------------------------------------------------ shaders & materials

    private static Shader ResolveShader()
    {
        if (s_shaderResolved && s_shader != null)
            return s_shader;

        s_shaderResolved = true;
        s_shader = Shader.Find("Universal Render Pipeline/Unlit");
        s_shaderKind = ShaderKind.Urp;
        if (s_shader == null)
        {
            s_shader = Shader.Find("Sprites/Default");
            s_shaderKind = ShaderKind.Sprites;
        }
        if (s_shader == null)
        {
            s_shader = Shader.Find("Hidden/Internal-Colored");
            s_shaderKind = ShaderKind.InternalColored;
        }
        if (s_shader == null)
        {
            s_shaderKind = ShaderKind.None;
            throw new InvalidOperationException("No usable unlit shader found (URP/Unlit, Sprites/Default, Hidden/Internal-Colored)");
        }
        if (s_shaderKind != ShaderKind.Urp)
            Twisty.Log.Warn($"[GlassTheme] URP/Unlit not found, falling back to {s_shader.name}; glass will look flatter.");
        return s_shader;
    }

    private static Material CreateTransparent(string name, BlendMode src, BlendMode dst, int queue, Color color,
        Texture? texture, bool additive, Shader? shaderOverride = null)
    {
        Shader shader = shaderOverride != null ? shaderOverride : ResolveShader();
        var m = new Material(shader) { name = name, hideFlags = HideFlags.HideAndDontSave };

        if (m.HasProperty(IdSurface))
        {
            // URP Unlit / Particles Unlit (mirrors SynthesisColumns.cs, plus explicit blend state).
            m.SetFloat(IdSurface, 1f);
            if (m.HasProperty(IdBlend))
                m.SetFloat(IdBlend, additive ? 2f : src == BlendMode.One ? 1f : 0f);
            if (m.HasProperty(IdAlphaClip))
                m.SetFloat(IdAlphaClip, 0f);
            m.SetFloat(IdSrcBlend, (float)src);
            m.SetFloat(IdDstBlend, (float)dst);
            if (m.HasProperty(IdSrcBlendAlpha))
                m.SetFloat(IdSrcBlendAlpha, (float)BlendMode.One);
            if (m.HasProperty(IdDstBlendAlpha))
                m.SetFloat(IdDstBlendAlpha, (float)(additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            m.SetFloat(IdZWrite, 0f);
            if (m.HasProperty(IdCull))
                m.SetFloat(IdCull, (float)CullMode.Off);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.DisableKeyword("_SURFACE_TYPE_OPAQUE");
            m.DisableKeyword("_ALPHATEST_ON");
            m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            m.DisableKeyword("_ALPHAMODULATE_ON");
            m.SetOverrideTag("RenderType", "Transparent");
            m.SetShaderPassEnabled("DepthOnly", false);
            m.SetShaderPassEnabled("DepthNormalsOnly", false);
            m.SetShaderPassEnabled("ShadowCaster", false);
            m.SetShaderPassEnabled("MotionVectors", false);
            m.SetShaderPassEnabled("XRMotionVectors", false);
            if (m.HasProperty(IdBaseColor))
                m.SetColor(IdBaseColor, color);
            if (texture != null && m.HasProperty(IdBaseMap))
                m.SetTexture(IdBaseMap, texture);
        }
        else if (m.HasProperty(IdSrcBlend))
        {
            // Hidden/Internal-Colored: no texture support, flat tint.
            m.SetInt(IdSrcBlend, (int)src);
            m.SetInt(IdDstBlend, (int)dst);
            m.SetInt(IdZWrite, 0);
            if (m.HasProperty(IdCull))
                m.SetInt(IdCull, (int)CullMode.Off);
            m.SetColor(IdColor, texture != null ? FlatGlassColor(color) : color);
        }
        else
        {
            // Sprites/Default: always alpha blended, cull off.
            if (texture != null)
                m.mainTexture = texture;
            if (m.HasProperty(IdColor))
                m.SetColor(IdColor, color);
        }

        m.renderQueue = queue;
        return m;
    }

    // Approximation of the glass body for fallback shaders that cannot sample the baked texture.
    private static Color FlatGlassColor(Color tint) =>
        new(Mathf.Clamp01(tint.r * 0.55f), Mathf.Clamp01(tint.g * 0.55f), Mathf.Clamp01(tint.b * 0.55f), 0.55f);

    // ------------------------------------------------------------------ glass texture

    private static Texture2D EnsureGlassTexture()
    {
        if (s_glassTex != null)
            return s_glassTex;
        s_glassTex = BakeGlassTexture();
        return s_glassTex;
    }

    /// <summary>
    /// Bakes the neutral premultiplied glass (RGB = light contributed, A = background coverage). One-time cost
    /// (~16k pixels); the CPU copy is released after upload. Corner cells are <see cref="CornerPx"/> px.
    /// </summary>
    private static Texture2D BakeGlassTexture()
    {
        bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
        var tex = new Texture2D(TexSize, TexSize, TextureFormat.RGBA32, true, true)
        {
            name = "Twisty_GlassTex",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear,
            anisoLevel = 4,
            hideFlags = HideFlags.HideAndDontSave,
        };

        var px = new Color32[TexSize * TexSize];
        const float half = TexSize * 0.5f;
        const float inner = half - CornerPx;

        for (int y = 0; y < TexSize; y++)
        {
            float cy = y + 0.5f;
            float v = cy / TexSize;
            for (int x = 0; x < TexSize; x++)
            {
                float cx = x + 0.5f;
                float u = cx / TexSize;

                // Signed distance (px) to the rounded-rect border; < 0 inside.
                float qx = Mathf.Abs(cx - half) - inner;
                float qy = Mathf.Abs(cy - half) - inner;
                float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
                float d = Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - CornerPx;

                float cover = Mathf.Clamp01(0.5f - d);
                if (cover <= 0f)
                {
                    px[y * TexSize + x] = default;
                    continue;
                }

                float depth = -d;                                   // px inside the border
                float top = SmoothStep(0.30f, 0.92f, v);            // 0 at the bottom .. 1 at the top
                float shade = 1f - SmoothStep(0.02f, 0.36f, v);     // inner shadow near the bottom

                // Body: translucent, slightly darker and denser towards the bottom.
                float a = 0.58f + 0.14f * shade;
                float l = a * (0.50f - 0.30f * shade);

                // Soft inner edge glow (fake refraction of the bevel).
                float glow = 1f - SmoothStep(0f, 11f, depth);
                glow *= glow;
                l += glow * (0.06f + 0.10f * top);
                a += glow * 0.05f;

                // Liquid sheen: glossy band over the top third with a gently curved lower edge.
                float k = 2f * u - 1f;
                float edge = 0.62f + 0.07f * k * k;
                float sheen = SmoothStep(edge - 0.05f, edge + 0.06f, v) * (0.55f + 0.45f * SmoothStep(edge, 0.97f, v));
                sheen *= SmoothStep(1.5f, 6f, depth);
                l += sheen * 0.30f;
                a += sheen * 0.04f;

                // Rim: thin bright line, strongest along the top edge.
                float rim = 1f - SmoothStep(0.8f, 2.8f, depth);
                l = Mathf.Lerp(l, 0.95f, rim * (0.30f + 0.70f * top));
                a = Mathf.Lerp(a, 0.90f, rim * (0.45f + 0.45f * top));

                a = Mathf.Min(a, 0.9f) * cover;
                l = Mathf.Min(l, 1f) * cover;
                if (!linear)
                    l = Mathf.LinearToGammaSpace(l);

                byte lb = (byte)Mathf.RoundToInt(Mathf.Clamp01(l) * 255f);
                px[y * TexSize + x] = new Color32(lb, lb, lb, (byte)Mathf.RoundToInt(a * 255f));
            }
        }

        tex.SetPixels32(px);
        tex.Apply(true, true);
        return tex;
    }

    private static float SmoothStep(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / (b - a));
        return t * t * (3f - 2f * t);
    }

    // ------------------------------------------------------------------ meshes

    /// <summary>Grid mesh (xs.Length × ys.Length vertices) in the XY plane facing -Z.</summary>
    private static Mesh BuildGrid(string name, float[] xs, float[] ys, float[] us, float[] vs)
    {
        int nx = xs.Length, ny = ys.Length;
        var verts = new Vector3[nx * ny];
        var uvs = new Vector2[nx * ny];
        var normals = new Vector3[nx * ny];
        for (int j = 0; j < ny; j++)
        {
            for (int i = 0; i < nx; i++)
            {
                int idx = j * nx + i;
                verts[idx] = new Vector3(xs[i], ys[j], 0f);
                uvs[idx] = new Vector2(us[i], vs[j]);
                normals[idx] = Vector3.back;
            }
        }

        var tris = new int[(nx - 1) * (ny - 1) * 6];
        int t = 0;
        for (int j = 0; j < ny - 1; j++)
        {
            for (int i = 0; i < nx - 1; i++)
            {
                int bl = j * nx + i, br = bl + 1, tl = bl + nx, tr = tl + 1;
                // Clockwise as seen from -Z (Unity front face): bl → tl → tr, bl → tr → br.
                tris[t++] = bl; tris[t++] = tl; tris[t++] = tr;
                tris[t++] = bl; tris[t++] = tr; tris[t++] = br;
            }
        }

        var mesh = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave };
        mesh.vertices = verts;
        mesh.uv = uvs;
        mesh.normals = normals;
        mesh.triangles = tris;
        mesh.RecalculateBounds();
        mesh.UploadMeshData(true);
        return mesh;
    }

    private static Mesh BuildCircle(int segments)
    {
        var verts = new Vector3[segments + 1];
        var uvs = new Vector2[segments + 1];
        var normals = new Vector3[segments + 1];
        verts[0] = Vector3.zero;
        uvs[0] = new Vector2(0.5f, 0.5f);
        normals[0] = Vector3.back;
        for (int i = 0; i < segments; i++)
        {
            float ang = i * (Mathf.PI * 2f / segments);
            float c = Mathf.Cos(ang), s = Mathf.Sin(ang);
            verts[i + 1] = new Vector3(0.5f * c, 0.5f * s, 0f);
            uvs[i + 1] = new Vector2(0.5f + 0.5f * c, 0.5f + 0.5f * s);
            normals[i + 1] = Vector3.back;
        }

        var tris = new int[segments * 3];
        for (int i = 0; i < segments; i++)
        {
            int a = i + 1, b = (i + 1) % segments + 1;
            // Rim angles increase counter-clockwise; centre → next → current is clockwise seen from -Z.
            tris[i * 3] = 0;
            tris[i * 3 + 1] = b;
            tris[i * 3 + 2] = a;
        }

        var mesh = new Mesh { name = "Twisty_Circle", hideFlags = HideFlags.HideAndDontSave };
        mesh.vertices = verts;
        mesh.uv = uvs;
        mesh.normals = normals;
        mesh.triangles = tris;
        mesh.RecalculateBounds();
        mesh.UploadMeshData(true);
        return mesh;
    }

    // ------------------------------------------------------------------ font & text

    private static TMP_FontAsset? ResolveFont(out Material? sourceMaterial)
    {
        sourceMaterial = null;
        float now = Time.realtimeSinceStartup;
        if (s_firstTryTime < 0f)
            s_firstTryTime = now;

        // 1. The font of the game's own nametags (matches the game's look).
        VRRig? local = VRRig.LocalRig;
        if (local == null && GorillaTagger.Instance != null)
            local = GorillaTagger.Instance.offlineVRRig;
        TextMeshPro? nameText = local != null ? local.playerText1 : null;
        if (nameText != null && nameText.font != null)
        {
            sourceMaterial = nameText.fontSharedMaterial;
            return nameText.font;
        }

        // 2. The computer's monospace screen font.
        if (GorillaComputer.hasInstance)
        {
            GorillaComputer? computer = GorillaComputer.instance;
            if (computer != null && computer.monospaceScreenFont != null)
                return computer.monospaceScreenFont;
        }

        // Give the game a moment to spawn its rig before settling for a generic font.
        if (now - s_firstTryTime < 3f)
            return null;

        // 3. TMP default font asset.
        TMP_FontAsset? fallback = TMP_Settings.defaultFontAsset;
        if (fallback != null)
            return fallback;

        // 4. Last resort (slow, done once): any loaded font asset.
        if (!s_searchedAllFonts && now - s_firstTryTime > 6f)
        {
            s_searchedAllFonts = true;
            TMP_FontAsset[] all = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i].material != null)
                    return all[i];
            }
        }
        return null;
    }

    private static void BuildTextMaterial(TMP_FontAsset font, Material? sourceMaterial)
    {
        // Only reuse the nametag's preset if it is really built for this font's atlas.
        Material? src = sourceMaterial;
        if (src == null || font.atlasTexture == null || src.mainTexture != font.atlasTexture)
            src = font.material;
        if (src == null)
            throw new InvalidOperationException($"Font '{font.name}' has no material");

        s_textMaterial = CloneTextMaterial(src, "Twisty_Text", QueueText);
        s_tabletTextMaterial = CloneTextMaterial(src, "Twisty_TabletText", QueueText + QueueBandStep);
    }

    private static Material CloneTextMaterial(Material src, string name, int queue)
    {
        var m = new Material(src) { name = name, hideFlags = HideFlags.HideAndDontSave };
        m.renderQueue = queue;
        // TMP shaders read ZTest from unity_GUIZTestMode; pin it to LessEqual so walls still hide text.
        m.SetFloat(IdGuiZTest, (float)CompareFunction.LessEqual);

        // A thin dark-red outline keeps text legible over bright scenery behind the glass.
        if (m.HasProperty(ShaderUtilities.ID_OutlineWidth))
        {
            m.SetFloat(ShaderUtilities.ID_OutlineWidth, 0.12f);
            m.SetColor(ShaderUtilities.ID_OutlineColor, new Color(0.16f, 0f, 0.02f, 0.85f));
            m.EnableKeyword(ShaderUtilities.Keyword_Outline);
            ShaderUtilities.UpdateShaderRatios(m);
        }

        return m;
    }


    private static void ComputeTextMetrics(TMP_FontAsset font)
    {
        // TMP (3D): cap height in local units = fontSize * 0.1 * capLine / pointSize * faceScale.
        // We want fontSize 1.0 == 1 cm cap height, so scale the label transform by 0.1 / capRatio.
        float capRatio = 0.7f;
        var face = font.faceInfo;
        if (face.pointSize > 0f && face.capLine > 0f)
        {
            float scale = face.scale > 0f ? face.scale : 1f;
            capRatio = face.capLine / face.pointSize * scale;
        }
        capRatio = Mathf.Clamp(capRatio, 0.45f, 1.0f);
        TextUnitScale = 0.1f / capRatio;

        try
        {
            Separator = font.HasCharacter('·', true, true) ? " · " : " | ";
        }
        catch
        {
            Separator = " | ";
        }
    }

    // ------------------------------------------------------------------ layer

    private static void TryChooseLayer()
    {
        if (s_layerLocked)
            return;
        Camera? cam = MainCamera();
        if (cam == null)
            return;

        int mask = cam.cullingMask;
        if ((mask & (1 << 27)) != 0)
            s_layer = 27;       // NoMirror
        else if ((mask & (1 << 18)) != 0)
            s_layer = 18;       // GorillaInteractable
        else
            s_layer = 0;
        s_layerLocked = true;
    }

    private static void DestroySafe(Object? o)
    {
        if (o != null)
            Object.Destroy(o);
    }
}
