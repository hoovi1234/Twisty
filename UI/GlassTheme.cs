using System;
using System.Collections.Generic;
using GorillaLocomotion;
using GorillaNetworking;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Twisty.UI;

/// <summary>
/// Panel tints; each is one shared material per band and nesting depth (see <see cref="GlassTheme"/>). Scrim is plain
/// translucent black, for dimming what lies behind an overlay. The rest only differ outside <see cref="UiStyle.Twisty"/>:
/// Cell is a raised panel that isn't a button, Tile a page icon's button (both look like Raised under Twisty), and Chip a
/// dark patch that keeps status-coloured text readable on a coloured button (not drawn under Twisty). The Sign tones are
/// a nametag's body, in the colours of Accent, Danger and Warn: painted boards in Wood, where those are cube buttons.
/// </summary>
public enum GlassTone { Base, Raised, Accent, Pressed, Hover, Danger, Ok, Warn, Dark, Scrim, Cell, Tile, Chip, SignOn, SignDanger, SignWarn }

/// <summary>Look of the menu, the inspect card, the hand camera and the nametags (<c>Theme.Style</c>).</summary>
public enum UiStyle
{
    /// <summary>Liquid glass in the accent colour.</summary>
    Twisty = 0,
    /// <summary>Flat, nearly square dark panels, blue buttons, purple selections, pink page icons, the page's name along the bottom.</summary>
    Sakuraa = 1,
    /// <summary>Sakuraa's layout in wooden boards, with white cube buttons like the city's cosmetics shop that are red when on.</summary>
    Wood = 2,
}

/// <summary>A style and its accent: your own, or another Twisty user's (<see cref="RemoteLook"/>).</summary>
internal readonly struct ThemeLook
{
    public readonly UiStyle Style;

    /// <summary>The accent as picked, and with its brightest channel brought to 0.92, which the tones are mixed from.</summary>
    public readonly Color Accent, AccentN;

    public ThemeLook(UiStyle style, Color accent)
    {
        Style = style;
        Accent = accent;
        AccentN = GlassTheme.Normalise(accent);
    }
}

/// <summary>
/// The "liquid glass" look (red by default, any accent via <see cref="ApplyAccent"/>): palette, shared materials, shared meshes and the UI font.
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
/// <para>
/// <b>Styles.</b> <see cref="ApplyStyle"/> switches live between the glass, the flat Sakuraa look and Wood: the shared
/// materials of the tablet, overlay and nametag bands swap texture and colours in place, and every panel takes its mesh for
/// the style (<see cref="PanelMesh"/>: a nine-slice, or in Wood a board, a well or a cube from <see cref="WoodArt"/>).
/// Band 0 (Jarvis's caption, alerts) stays glass and only takes the accent.
/// </para>
/// </summary>
public static class GlassTheme
{
    // ------------------------------------------------------------------ palette (sRGB)

    /// <summary>The default accent of Wood and Twisty (red), #EB2B36.</summary>
    public static readonly Color DefaultAccent = new(235f / 255f, 43f / 255f, 54f / 255f, 1f);

    /// <summary>Sakuraa's default accent (purple), #B45CD6.</summary>
    private static readonly Color SakuraaDefaultAccent = new(180f / 255f, 92f / 255f, 214f / 255f, 1f);

    public static readonly Color Text = new(1f, 0.96f, 0.96f, 1f);

    /// <summary>Secondary text: white tinted a little toward the accent (tan in Wood). Follows <see cref="ApplyAccent"/>.</summary>
    public static Color TextDim => s_textDim;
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

    // Bands: band 0 = the Jarvis caption and alerts (3000..3008), band 1 = tablet (3020..3028), band 2 = overlays on the
    // tablet such as the text peek (3040..3048), so each draws over the one below (draw order is queue-only; nothing
    // writes depth, but for the opaque nametags). The laser draws over all of them. Nametags are a band of their own,
    // because they follow the style, in band 0's queues. The menu's solid backs are a band as well (3050..3058): they are
    // only drawn from behind, over everything on the front, and write depth so the laser's beam and cursor stay behind them.
    internal const int QueueGlass = 3000;     // + depth (+ band * QueueBandStep)
    internal const int MaxDepth = 4;
    internal const int QueueSolid = 3006;
    internal const int QueueText = 3008;
    internal const int QueueBandStep = 20;
    internal const int BandCount = 5;
    internal const int TagBand = 3;
    internal const int BackBand = 4;
    internal const int QueueLaser = 3060;
    private const int QueueBacks = 50;

    private static int QueueOffset(int band) => band switch
    {
        TagBand => 0,
        BackBand => QueueBacks,
        _ => Mathf.Clamp(band, 0, BandCount - 1) * QueueBandStep,
    };

    /// <summary>How thick Wood's boards are.</summary>
    private const float BoardDepth = 0.007f;

    /// <summary>
    /// How far behind a panel's face its solid back lies. In Wood the back is a thin board against the front one, so the two
    /// make up one with worn edges on both sides; the other styles are sheets, laid back to back.
    /// </summary>
    internal static float BackGap => BackGapOf(s_style);

    internal static float BackGapOf(UiStyle style) => style == UiStyle.Wood ? BoardDepth + BackDepth : 0.002f;

    private const float BackDepth = 0.0016f;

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

    private const int ToneCount = 16;
    private static readonly Material?[] s_panels = new Material?[BandCount * ToneCount * (MaxDepth + 1)];
    private static readonly Material?[] s_solidWhite = new Material?[BandCount];
    private static readonly Dictionary<int, Material> s_solids = new();
    private static readonly MaterialPropertyBlock s_tint = new();
    private static readonly Dictionary<(int w, int h, int r), Mesh> s_nineSlices = new();
    private static readonly Dictionary<(Build kind, bool tag, int w, int h), Mesh> s_woodMeshes = new();

    private static Shader? s_shader;
    private static ShaderKind s_shaderKind;
    private static bool s_shaderResolved;
    private static Texture2D? s_glassTex;
    private static Texture2D? s_solidGlassTex;
    private static Texture2D? s_flatTex;
    private static Texture2D? s_plankTex;
    private static System.Threading.Tasks.Task<Color32[]>? s_plankBake;
    private static Texture2D? s_rampTex;
    private static Texture2D? s_glowTex;
    private static readonly Dictionary<(int w, int h, int r), Mesh> s_glowMeshes = new();
    private static Material? s_laser;
    private static Mesh? s_quad;
    private static Mesh? s_circle;

    private static TMP_FontAsset? s_font;
    private static Material? s_textMaterial;
    private static Material? s_tabletTextMaterial;
    private static Material? s_overlayTextMaterial;
    private static Material? s_backTextMaterial;
    private static bool s_ready;
    private static float s_firstTryTime = -1f;
    private static bool s_searchedAllFonts;
    private static float s_nextTwinSearch;

    private static int s_layer;
    private static bool s_layerLocked;

    // Theme state. s_accentN is the accent normalised so its brightest channel is 0.92 (the red default's value),
    // which keeps every tone equally bright whatever hue is picked.
    private static UiStyle s_style = UiStyle.Twisty;
    private static Color s_accent = DefaultAccent;
    private static Color s_accentN = Normalise(DefaultAccent);
    private static ThemeLook Own => new(s_style, s_accent);
    private static Color s_textDim = DimFor(Normalise(DefaultAccent));
    private static int s_textWeight = 1;

    /// <summary>Raised after <see cref="ApplyAccent"/> or <see cref="ApplyTextWeight"/> changed something.</summary>
    internal static event Action? ThemeChanged;

    /// <summary>Raised after <see cref="ApplyStyle"/> switched the look, for layout that differs between styles.</summary>
    internal static event Action? StyleChanged;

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

    /// <summary>Shared clone of the font material (queue 3008, LEqual ZTest, accent-tinted outline, text weight). Never the game's own material.</summary>
    public static Material? TextMaterial => s_textMaterial;

    /// <summary>Same as <see cref="TextMaterial"/> but in the tablet render-queue band (3028).</summary>
    internal static Material? TabletTextMaterial => s_tabletTextMaterial;

    /// <summary>
    /// A new opaque, unlit material showing <paramref name="texture"/> (a live camera picture) in a band's solid queue, so
    /// it draws over that band's glass and under its text. The caller owns and destroys it.
    /// </summary>
    internal static Material CreateScreenMaterial(Texture texture, int band) =>
        CreateTransparent("Twisty_Screen", BlendMode.One, BlendMode.Zero, QueueSolid + QueueOffset(band),
            Color.white, texture, false);

    /// <summary>The text material for a render-queue band (see <see cref="UIKit.ComputeBand"/>).</summary>
    internal static Material? TextMaterialFor(int band) => band switch
    {
        0 or TagBand => s_textMaterial,
        1 => s_tabletTextMaterial,
        BackBand => s_backTextMaterial,
        _ => s_overlayTextMaterial,
    };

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
            Twisty.Log.Info($"[GlassTheme] ready: font '{s_font.name}' ({(SupportsDilate ? "SDF, text weight available" : "raster, single weight")}), layer {Layer}, text scale {TextUnitScale:0.000}");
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

        Texture2D tex = PanelTexture(s_style, (GlassTone)t, b);
        // Premultiplied: the baked texture already holds colour * coverage, plus additive highlights.
        m = CreateTransparent($"Twisty_Glass_{(GlassTone)t}_{d}_b{b}", BlendMode.One, BlendMode.OneMinusSrcAlpha,
            QueueGlass + d + QueueOffset(b), ToneTint(Own, (GlassTone)t, b), tex, false);
        SetPanelState(m, s_style, (GlassTone)t, b);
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
            QueueSolid + QueueOffset(b), Color.white, null, false);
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
    /// Additive accent colour (queue 3010, SrcAlpha/One). Uses URP Particles/Unlit when available, which multiplies vertex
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

    /// <summary>
    /// A new flat colour for a pointer, drawn over the laser and every UI band; <paramref name="layer"/> stacks its parts.
    /// The caller owns and destroys it.
    /// </summary>
    internal static Material CreatePointerMaterial(Color c, int layer) =>
        CreateTransparent("Twisty_Pointer", BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha, QueueLaser + 3 + layer, c, null, false);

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
        foreach (Mesh mesh in s_woodMeshes.Values)
            DestroySafe(mesh);
        s_woodMeshes.Clear();
        foreach (Mesh mesh in s_glowMeshes.Values)
            DestroySafe(mesh);
        s_glowMeshes.Clear();
        DestroySafe(s_glowTex);
        s_glowTex = null;

        DestroySafe(s_laser);
        DestroySafe(s_quad);
        DestroySafe(s_circle);
        DestroySafe(s_glassTex);
        DestroySafe(s_solidGlassTex);
        s_solidGlassTex = null;
        DestroySafe(s_flatTex);
        s_flatTex = null;
        DestroySafe(s_plankTex);
        s_plankTex = null;
        DestroySafe(s_rampTex);
        s_rampTex = null;
        DestroySafe(s_textMaterial);
        DestroySafe(s_tabletTextMaterial);
        s_tabletTextMaterial = null;
        DestroySafe(s_overlayTextMaterial);
        s_overlayTextMaterial = null;
        DestroySafe(s_backTextMaterial);
        s_backTextMaterial = null;
        s_laser = null;
        s_quad = null;
        s_circle = null;
        s_glassTex = null;
        s_textMaterial = null;
        s_font = null;
        s_ready = false;
        s_firstTryTime = -1f;
    }

    // ------------------------------------------------------------------ theme

    /// <summary>Current accent colour, as picked (not normalised).</summary>
    public static Color Accent => s_accent;

    /// <summary>Current text weight: 0 normal, 1 bold, 2 heavy.</summary>
    internal static int TextWeight => s_textWeight;

    /// <summary>Current look (<see cref="ApplyStyle"/>).</summary>
    internal static UiStyle Style => s_style;

    /// <summary>True in the opaque looks (Sakuraa and Wood), which share a layout: icon strip beside the menu, page name below.</summary>
    internal static bool Flat => s_style != UiStyle.Twisty;

    /// <summary>True in the Wood look.</summary>
    internal static bool Wooden => s_style == UiStyle.Wood;

    /// <summary>The current style's own default accent, for RESET.</summary>
    internal static Color StyleAccent => DefaultAccentOf(s_style);

    private static Color DefaultAccentOf(UiStyle style) => style switch
    {
        UiStyle.Sakuraa => SakuraaDefaultAccent,
        _ => DefaultAccent,
    };

    /// <summary>Page titles and tab marks: the accent, washed toward white (cream on wood).</summary>
    internal static Color TitleColor => TitleColorOf(Own);

    internal static Color TitleColorOf(in ThemeLook look)
    {
        Color a = look.AccentN;
        return look.Style == UiStyle.Wood
            ? new Color(1f, 0.92f, 0.79f, 1f)
            : new Color(Mathf.Lerp(a.r, 1f, 0.45f), Mathf.Lerp(a.g, 1f, 0.45f), Mathf.Lerp(a.b, 1f, 0.45f), 1f);
    }

    /// <summary>Whether panels in a band take the current style's opaque look (band 0 is always glass).</summary>
    internal static bool FlatBand(int band) => FlatBand(s_style, band);

    private static bool FlatBand(UiStyle style, int band) => style != UiStyle.Twisty && band > 0;

    private static bool WoodBand(UiStyle style, int band) => style == UiStyle.Wood && band > 0;

    /// <summary>
    /// A panel's corner radius in the current style. Sakuraa squares buttons and small panels off and halves the big
    /// bodies' corners; panels keep the radius they were made with, so switching back restores it. Nametags are pills in
    /// glass, so theirs goes down to a sliver.
    /// </summary>
    internal static float StyleRadius(float radius, int band) => StyleRadius(s_style, radius, band);

    private static float StyleRadius(UiStyle style, float radius, int band)
    {
        if (!FlatBand(style, band))
            return radius;
        if (band == TagBand)
            return radius * 0.16f;
        return radius < 0.013f ? Mathf.Min(radius, 0.0025f) : radius * 0.55f;
    }

    /// <summary>
    /// Colour of text and icons on a button of <paramref name="tone"/>. Wood's cubes are white until they are on, so what
    /// is on them is dark, and red on a danger button; everywhere else it is the usual text colour.
    /// </summary>
    internal static Color ButtonInk(GlassTone tone, int band, bool dim) => ButtonInk(Own, tone, band, dim);

    internal static Color ButtonInk(in ThemeLook look, GlassTone tone, int band, bool dim)
    {
        if (!WoodBand(look.Style, band) || KindOf(tone) != Build.Cube || tone is GlassTone.Accent or GlassTone.Pressed)
            return dim ? TextDimOf(look) : Text;
        if (tone == GlassTone.Danger)
            return dim ? new Color(0.55f, 0.20f, 0.18f, 1f) : new Color(0.56f, 0.03f, 0.05f, 1f);
        return dim ? new Color(0.36f, 0.30f, 0.25f, 1f) : new Color(0.13f, 0.10f, 0.08f, 1f);
    }

    /// <summary>How far (local z) a button of <paramref name="tone"/> rests from its place: Wood's cubes stand out of the board.</summary>
    internal static float ButtonRest(GlassTone tone, int band) => ButtonRest(s_style, tone, band);

    internal static float ButtonRest(UiStyle style, GlassTone tone, int band) =>
        WoodBand(style, band) && KindOf(tone) == Build.Cube ? -WoodArt.CubeLift : 0f;

    /// <summary>Each style keeps its own accent, so switching never loses the others'.</summary>
    private static BepInEx.Configuration.ConfigEntry<string>? AccentSettingOf(UiStyle style) => style switch
    {
        UiStyle.Sakuraa => Twisty.Config.Settings.SakuraaAccent,
        UiStyle.Wood => Twisty.Config.Settings.WoodAccent,
        _ => Twisty.Config.Settings.AccentColor,
    };

    /// <summary>The accent picked in a style, or its default.</summary>
    internal static Color SavedAccent(UiStyle style) =>
        TryParseHex(AccentSettingOf(style)?.Value, out Color parsed) ? parsed : DefaultAccentOf(style);

    /// <summary>Reads the style, accent and text weight from the config. Creates nothing; safe before <see cref="TryInit"/>.</summary>
    internal static void LoadThemeSettings()
    {
        s_style = Twisty.Config.Settings.ThemeStyle?.Value switch
        {
            (int)UiStyle.Sakuraa => UiStyle.Sakuraa,
            (int)UiStyle.Wood => UiStyle.Wood,
            _ => UiStyle.Twisty,
        };
        int weight = Twisty.Config.Settings.TextWeight != null ? Twisty.Config.Settings.TextWeight.Value : 1;
        ApplyAccent(SavedAccent(s_style), save: false);
        ApplyTextWeight(weight, save: false);
    }

    /// <summary>
    /// Switches the look, live, and takes that style's saved accent. Nothing is rebuilt: shared materials change in
    /// place and panels swap to the style's meshes; <see cref="StyleChanged"/> lets the menu rearrange its tabs.
    /// </summary>
    internal static void ApplyStyle(UiStyle style)
    {
        if (style == s_style)
            return;
        s_style = style;
        if (Twisty.Config.Settings.ThemeStyle != null)
            Twisty.Config.Settings.ThemeStyle.Value = (int)style;

        for (int i = 0; i < s_panels.Length; i++)
        {
            Material? m = s_panels[i];
            if (m == null)
                continue;
            Texture2D tex = PanelTexture(s_style, ToneOf(i), BandOf(i));
            if (m.HasProperty(IdBaseMap))
                m.SetTexture(IdBaseMap, tex);
            else if (!m.HasProperty(IdSrcBlend))
                m.mainTexture = tex;
            SetPanelState(m, s_style, ToneOf(i), BandOf(i));
        }
        ApplyAccent(SavedAccent(s_style), save: false);   // re-tints every panel material too

        GlassPanel[] panels = Resources.FindObjectsOfTypeAll<GlassPanel>();
        for (int i = 0; i < panels.Length; i++)
            panels[i].Restyle();
        GlassButton[] buttons = Resources.FindObjectsOfTypeAll<GlassButton>();
        for (int i = 0; i < buttons.Length; i++)
            buttons[i].Restyle();
        GlassHalo[] halos = Resources.FindObjectsOfTypeAll<GlassHalo>();
        for (int i = 0; i < halos.Length; i++)
            halos[i].Restyle();

        try
        {
            StyleChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Twisty.Log.Once("GlassTheme.StyleChanged", ex);
        }
    }

    // Layout of s_panels: band, then tone, then depth (see Panel).
    private static int BandOf(int index) => index / ((MaxDepth + 1) * ToneCount);
    private static GlassTone ToneOf(int index) => (GlassTone)(index / (MaxDepth + 1) % ToneCount);

    /// <summary>
    /// Re-tints every glass tone, the laser and the text outline to <paramref name="accent"/>, live: the shared
    /// materials are updated in place, so existing panels change without being rebuilt. Secondary text already on
    /// screen is recoloured too. Status colours (danger / ok / warn, FPS colours) do not change.
    /// </summary>
    internal static void ApplyAccent(Color accent, bool save = true)
    {
        accent.a = 1f;
        Color oldDim = s_textDim;

        s_textDim = TextDimOf(new ThemeLook(s_style, accent));
        bool changed = !ApproxEqual(accent, s_accent) || !ApproxEqual(oldDim, s_textDim);
        s_accent = accent;
        s_accentN = Normalise(accent);
        ThemeLook own = Own;

        if (save && AccentSettingOf(s_style) is { } setting)
            setting.Value = ToHex(accent);

        for (int i = 0; i < s_panels.Length; i++)
        {
            Material? m = s_panels[i];
            if (m != null)
                SetMaterialColor(m, ToneTint(own, ToneOf(i), BandOf(i)), true);
        }
        if (s_laser != null)
            SetMaterialColor(s_laser, LaserColor, false);
        if (s_textMaterial != null)
            ApplyTextStyle(s_textMaterial, Own);
        if (s_tabletTextMaterial != null)
            ApplyTextStyle(s_tabletTextMaterial, Own);
        if (s_overlayTextMaterial != null)
            ApplyTextStyle(s_overlayTextMaterial, Own);
        if (s_backTextMaterial != null)
            ApplyTextStyle(s_backTextMaterial, Own);

        if (changed && s_ready)
        {
            ForEachLabel(t =>
            {
                if (ApproxEqual(t.color, oldDim))
                    t.color = s_textDim;
            });
            RaiseThemeChanged();
        }
    }

    /// <summary>Sets the text weight (0 normal, 1 bold, 2 heavy) on the shared text materials and re-meshes labels.</summary>
    internal static void ApplyTextWeight(int weight, bool save = true)
    {
        weight = Mathf.Clamp(weight, 0, 2);
        bool changed = weight != s_textWeight;
        s_textWeight = weight;
        if (save && Twisty.Config.Settings.TextWeight != null)
            Twisty.Config.Settings.TextWeight.Value = weight;

        if (!changed || !s_ready)
            return;

        if (s_textMaterial != null)
            ApplyTextStyle(s_textMaterial, Own);
        if (s_tabletTextMaterial != null)
            ApplyTextStyle(s_tabletTextMaterial, Own);
        if (s_overlayTextMaterial != null)
            ApplyTextStyle(s_overlayTextMaterial, Own);
        if (s_backTextMaterial != null)
            ApplyTextStyle(s_backTextMaterial, Own);

        // Thicker faces need more mesh padding; rebuild every label that uses our materials.
        ForEachLabel(t =>
        {
            t.havePropertiesChanged = true;
            t.ForceMeshUpdate(true);
        });
        RaiseThemeChanged();
    }

    /// <summary>True when the UI font can change weight (an SDF font). Raster fonts always draw at one weight.</summary>
    internal static bool SupportsDilate => s_textMaterial != null && s_textMaterial.HasProperty(ShaderUtilities.ID_FaceDilate);

    /// <summary>Parses "#RRGGBB" or "RRGGBB" (case-insensitive).</summary>
    internal static bool TryParseHex(string? hex, out Color color)
    {
        color = DefaultAccent;
        if (string.IsNullOrEmpty(hex))
            return false;
        string h = hex!.Trim();
        if (h.StartsWith("#", StringComparison.Ordinal))
            h = h.Substring(1);
        if (h.Length != 6)
            return false;
        if (!int.TryParse(h, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int v))
            return false;
        color = new Color32((byte)(v >> 16), (byte)(v >> 8), (byte)v, 255);
        return true;
    }

    /// <summary>"#RRGGBB" (upper case).</summary>
    internal static string ToHex(Color c)
    {
        Color32 c32 = c;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return "#" + c32.r.ToString("X2", inv) + c32.g.ToString("X2", inv) + c32.b.ToString("X2", inv);
    }

    internal static Color Normalise(Color c)
    {
        float max = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
        if (max < 0.05f)
            return new Color(0.92f, 0.92f, 0.92f, 1f);
        float k = 0.92f / max;
        return new Color(c.r * k, c.g * k, c.b * k, 1f);
    }

    /// <summary>Secondary text on a look's panels.</summary>
    internal static Color TextDimOf(in ThemeLook look) => look.Style == UiStyle.Wood ? new Color(0.90f, 0.80f, 0.66f, 0.92f) : DimFor(look.AccentN);

    private static Color DimFor(Color accentN) =>
        new(Mathf.Lerp(1f, accentN.r, 0.24f), Mathf.Lerp(1f, accentN.g, 0.24f), Mathf.Lerp(1f, accentN.b, 0.24f), 0.85f);

    private static bool ApproxEqual(Color a, Color b) =>
        Mathf.Abs(a.r - b.r) < 0.004f && Mathf.Abs(a.g - b.g) < 0.004f && Mathf.Abs(a.b - b.b) < 0.004f && Mathf.Abs(a.a - b.a) < 0.004f;

    private static void SetMaterialColor(Material m, Color color, bool textured)
    {
        if (m.HasProperty(IdSurface))
        {
            if (m.HasProperty(IdBaseColor))
                m.SetColor(IdBaseColor, color);
        }
        else if (m.HasProperty(IdSrcBlend))
        {
            m.SetColor(IdColor, textured ? FlatGlassColor(color) : color);
        }
        else if (m.HasProperty(IdColor))
        {
            m.SetColor(IdColor, color);
        }
    }

    /// <summary>Calls <paramref name="action"/> for every label (active or not) drawn with one of our text materials.</summary>
    private static void ForEachLabel(Action<TextMeshPro> action)
    {
        if (s_textMaterial == null && s_tabletTextMaterial == null && s_overlayTextMaterial == null)
            return;
        TextMeshPro[] all = Resources.FindObjectsOfTypeAll<TextMeshPro>();
        for (int i = 0; i < all.Length; i++)
        {
            TextMeshPro t = all[i];
            if (t == null)
                continue;
            Material shared = t.fontSharedMaterial;
            if (shared == null || (shared != s_textMaterial && shared != s_tabletTextMaterial && shared != s_overlayTextMaterial
                && shared != s_backTextMaterial))
                continue;
            try
            {
                action(t);
            }
            catch (Exception ex)
            {
                Twisty.Log.Once("GlassTheme.ForEachLabel", ex);
            }
        }
    }

    private static void RaiseThemeChanged()
    {
        try
        {
            ThemeChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Twisty.Log.Once("GlassTheme.ThemeChanged", ex);
        }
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

    /// <summary>What a panel is made of in the Wood look.</summary>
    private enum Build { Plain, Shadow, Board, Cell, Well, Cube, Back }

    private static Build KindOf(GlassTone tone) => tone switch
    {
        GlassTone.Base or GlassTone.SignOn or GlassTone.SignDanger or GlassTone.SignWarn => Build.Board,
        GlassTone.Cell => Build.Cell,
        GlassTone.Dark => Build.Well,
        GlassTone.Scrim => Build.Shadow,
        GlassTone.Chip => Build.Plain,
        _ => Build.Cube,
    };

    /// <summary>
    /// A panel's mesh in the current style, by size, corner radius (as it was made) and, in Wood, tone. Cached; shared,
    /// never modify.
    /// </summary>
    internal static Mesh PanelMesh(GlassTone tone, Vector2 size, float radius, int band) => PanelMesh(s_style, tone, size, radius, band);

    internal static Mesh PanelMesh(UiStyle style, GlassTone tone, Vector2 size, float radius, int band)
    {
        Build kind = WoodBand(style, band) ? KindOf(tone) : Build.Plain;
        if (kind == Build.Plain)
            return NineSlice(size, StyleRadius(style, radius, band));
        if (kind == Build.Board && band == BackBand)
            kind = Build.Back;

        float w = Mathf.Max(0.0005f, Mathf.Abs(size.x));
        float h = Mathf.Max(0.0005f, Mathf.Abs(size.y));
        bool tag = band == TagBand;
        var key = (kind, tag, Mathf.RoundToInt(w * 10000f), Mathf.RoundToInt(h * 10000f));
        if (s_woodMeshes.TryGetValue(key, out Mesh? cached) && cached != null)
            return cached;

        WoodArt.Shape shape = kind switch
        {
            Build.Board when tag => WoodArt.Sign(w, h),
            Build.Cube when tag => WoodArt.SignCube(w, h),
            Build.Board => WoodArt.Board(w, h, 0.0016f, BoardDepth),
            Build.Back => WoodArt.Board(w, h, 0.0016f, BackDepth, closed: false),
            Build.Cell => WoodArt.Board(w, h, 0.0009f, 0.003f),
            Build.Well => WoodArt.Well(w, h),
            Build.Shadow => WoodArt.Shadow(w, h),
            _ => WoodArt.Cube(w, h),
        };
        var mesh = new Mesh { name = "Twisty_Wood" + kind, hideFlags = HideFlags.HideAndDontSave };
        mesh.SetVertices(shape.Verts);
        mesh.SetUVs(0, shape.Uvs);
        mesh.SetTriangles(shape.Tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        mesh.UploadMeshData(true);
        s_woodMeshes[key] = mesh;
        return mesh;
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

    // ------------------------------------------------------------------ glow halo

    /// <summary>A panel's corner radius over its glow's corner radius: the glow reaches out 1.5 corner radii.</summary>
    internal const float GlowCornerRatio = 0.4f;

    /// <summary>
    /// A new additive material for a soft glow around a panel (see <see cref="GlowMesh"/>), one queue below the band's
    /// glass so the glass draws over it. The caller owns it, tints it per frame (<see cref="SetTint"/>) and destroys it.
    /// </summary>
    internal static Material CreateGlowMaterial(int band)
    {
        Texture2D tex = EnsureGlowTexture();
        int queue = QueueGlass + QueueOffset(band) - 1;
        Shader? particles = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        return particles != null
            ? CreateTransparent("Twisty_Glow", BlendMode.SrcAlpha, BlendMode.One, queue, Color.black, tex, true, particles)
            : CreateTransparent("Twisty_Glow", BlendMode.SrcAlpha, BlendMode.One, queue, Color.black, tex, true);
    }

    /// <summary>
    /// A new additive, untextured material for the inspect card's hologram, drawn after the band's text so it floats over the
    /// card. With <paramref name="vertexColors"/> it uses URP Particles/Unlit (vertex colour times tint; a point cloud fades
    /// with vertex alpha) when available. The caller owns it, tints it (<see cref="SetTint"/>) and destroys it.
    /// </summary>
    internal static Material CreateHologramMaterial(int band, bool vertexColors)
    {
        int queue = QueueText + QueueOffset(band) + 1;
        Shader? particles = vertexColors ? Shader.Find("Universal Render Pipeline/Particles/Unlit") : null;
        return particles != null
            ? CreateTransparent("Twisty_Hologram", BlendMode.SrcAlpha, BlendMode.One, queue, Color.white, null, true, particles)
            : CreateTransparent("Twisty_Hologram", BlendMode.SrcAlpha, BlendMode.One, queue, Color.white, null, true);
    }

    /// <summary>Sets the colour of a material made here (glow, laser copies), whatever shader it fell back to.</summary>
    internal static void SetTint(Material m, Color c) => SetMaterialColor(m, c, false);

    /// <summary>
    /// The glow ring around a panel of <paramref name="panelSize"/> with corner <paramref name="panelRadius"/>: a 9-slice
    /// grid reaching <paramref name="spread"/> metres past the panel's edge, brightest at the edge. Cached; shared.
    /// </summary>
    internal static Mesh GlowMesh(Vector2 panelSize, float panelRadius, out float spread)
    {
        float w = Mathf.Max(0.001f, Mathf.Abs(panelSize.x));
        float h = Mathf.Max(0.001f, Mathf.Abs(panelSize.y));
        float pr = Mathf.Clamp(panelRadius, 0.001f, 0.5f * Mathf.Min(w, h));
        float r = pr / GlowCornerRatio;
        spread = r - pr;

        var key = (Mathf.RoundToInt(w * 10000f), Mathf.RoundToInt(h * 10000f), Mathf.RoundToInt(pr * 10000f));
        if (s_glowMeshes.TryGetValue(key, out Mesh? cached) && cached != null)
            return cached;

        float hw = w * 0.5f + spread, hh = h * 0.5f + spread;
        var xs = new[] { -hw, -hw + r, hw - r, hw };
        var ys = new[] { -hh, -hh + r, hh - r, hh };
        var uv = new[] { 0f, 0.5f, 0.5f, 1f };
        Mesh mesh = BuildGrid("Twisty_Glow", xs, ys, uv, uv);
        s_glowMeshes[key] = mesh;
        return mesh;
    }

    private static Texture2D EnsureGlowTexture()
    {
        if (s_glowTex != null)
            return s_glowTex;

        // Each quarter of the texture is one corner of the ring: the panel's corner arc sits at GlowCornerRatio of
        // the way out from the texture centre, the light falls off from there to nothing at the edge, and inside it
        // there is only a faint rim (the glass covers the rest).
        const int size = 64;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
        {
            name = "Twisty_GlowTex",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave,
        };
        var px = new Color32[size * size];
        const float k = GlowCornerRatio;
        for (int y = 0; y < size; y++)
        {
            float dy = Mathf.Abs((y + 0.5f) / size - 0.5f) * 2f;
            for (int x = 0; x < size; x++)
            {
                float dx = Mathf.Abs((x + 0.5f) / size - 0.5f) * 2f;
                float rho = Mathf.Sqrt(dx * dx + dy * dy);
                float val;
                if (rho < k)
                {
                    val = 0.5f * SmoothStep(k - 0.07f, k, rho);
                }
                else
                {
                    float t = Mathf.Clamp01((rho - k) / (1f - k));
                    val = Mathf.Pow(1f - t, 2.4f);
                }
                px[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(val) * 255f));
            }
        }
        tex.SetPixels32(px);
        tex.Apply(false, true);
        s_glowTex = tex;
        return tex;
    }

    // ------------------------------------------------------------------ tones

    // sRGB tints multiplied with the baked (neutral, premultiplied) glass. Values above 1 brighten highlights.
    // Alpha scales how much of the background is covered; keep tint.a * 0.9 (max texel alpha) <= 1.
    // The accent tones are the normalised accent washed toward white by w and scaled by k; with the default red
    // they reproduce the original hand-tuned values. Danger / Ok / Warn are status colours and stay fixed.
    private static Color ToneTint(in ThemeLook look, GlassTone tone, int band) => WoodBand(look.Style, band) ? WoodTint(look.AccentN, tone)
        : FlatBand(look.Style, band) ? FlatTint(look.AccentN, tone) : GlassTint(look.AccentN, tone);

    private static Color GlassTint(Color accentN, GlassTone tone) => tone switch
    {
        GlassTone.Base => AccentMix(accentN, 0.15f, 1.07f, 1.00f),
        GlassTone.Raised or GlassTone.Cell or GlassTone.Tile => AccentMix(accentN, 0.25f, 1.20f, 1.00f),
        GlassTone.Hover => AccentMix(accentN, 0.38f, 1.39f, 1.00f),
        GlassTone.Pressed => AccentMix(accentN, 0.55f, 1.66f, 1.08f),
        GlassTone.Accent or GlassTone.SignOn => AccentMix(accentN, 0.10f, 1.55f, 1.06f),
        GlassTone.Danger or GlassTone.SignDanger => new Color(1.30f, 0.10f, 0.14f, 1.08f),
        GlassTone.Ok => new Color(0.40f, 1.15f, 0.62f, 1.00f),
        GlassTone.Warn or GlassTone.SignWarn => new Color(1.25f, 0.80f, 0.25f, 1.00f),
        GlassTone.Dark => AccentMix(accentN, 0.05f, 0.60f, 1.10f),
        GlassTone.Scrim => new Color(0f, 0f, 0f, 0.78f),
        GlassTone.Chip => default,   // not drawn under Twisty (GlassPanel.Restyle)
        _ => AccentMix(accentN, 0.15f, 1.07f, 1.00f),
    };

    // Sakuraa: opaque, flat colours. Only the selected / pressed tones follow the accent; the blue buttons, pink icons
    // and status colours are the theme's own.
    private static Color FlatTint(Color accentN, GlassTone tone) => tone switch
    {
        GlassTone.Raised => new Color(0.373f, 0.435f, 0.839f, 1f),    // #5F6FD6
        GlassTone.Hover => new Color(0.518f, 0.573f, 0.918f, 1f),     // #8492EA
        GlassTone.Accent or GlassTone.SignOn => FlatAccent(accentN, 0f),
        GlassTone.Pressed => FlatAccent(accentN, 0.35f),
        GlassTone.Danger or GlassTone.SignDanger => new Color(0.816f, 0.216f, 0.290f, 1f),    // #D0374A
        GlassTone.Ok => new Color(0.165f, 0.557f, 0.353f, 1f),        // #2A8E5A
        GlassTone.Warn or GlassTone.SignWarn => new Color(0.722f, 0.451f, 0.118f, 1f),      // #B8731E
        GlassTone.Dark => new Color(0.071f, 0.039f, 0.055f, 1f),      // #120A0E
        GlassTone.Cell => new Color(0.216f, 0.137f, 0.180f, 1f),      // #37232E
        GlassTone.Tile => new Color(0.878f, 0.412f, 0.518f, 1f),      // #E06984
        GlassTone.Chip => new Color(0.071f, 0.039f, 0.055f, 0.82f),
        GlassTone.Scrim => new Color(0f, 0f, 0f, 0.78f),
        _ => new Color(0.129f, 0.082f, 0.102f, 1f),                   // #21151A
    };

    // Wood: the planks and the cube's light are in the textures, whose faces are about two thirds and three quarters bright,
    // so these run above 1. A cube is white until it is on, then the accent (full red by default). Danger and Warn buttons
    // rest on a pale tint, so only a button that is on is ever solid red. The Sign tones are paint on the planks.
    private static Color WoodTint(Color accentN, GlassTone tone) => tone switch
    {
        GlassTone.Raised or GlassTone.Tile => new Color(1.02f, 1.00f, 0.96f, 1f),
        GlassTone.Hover => new Color(1.16f, 1.15f, 1.12f, 1f),
        GlassTone.Accent => WoodAccent(accentN, 0f),
        GlassTone.Pressed => WoodAccent(accentN, 0.12f),
        GlassTone.Danger => new Color(1.08f, 0.76f, 0.72f, 1f),
        GlassTone.Ok => new Color(0.74f, 1.02f, 0.78f, 1f),
        GlassTone.Warn => new Color(1.09f, 0.92f, 0.58f, 1f),
        GlassTone.SignOn => WoodAccent(accentN, 0.03f),
        GlassTone.SignDanger => new Color(0.86f, 0.17f, 0.14f, 1f),
        GlassTone.SignWarn => new Color(0.98f, 0.60f, 0.14f, 1f),
        GlassTone.Cell => new Color(0.66f, 0.44f, 0.27f, 1f),
        GlassTone.Dark => new Color(0.36f, 0.225f, 0.135f, 1f),
        GlassTone.Chip => new Color(0.11f, 0.075f, 0.05f, 1f),
        GlassTone.Scrim => new Color(0f, 0f, 0f, 0.78f),
        _ => new Color(0.57f, 0.365f, 0.215f, 1f),
    };

    /// <summary>The accent at full strength, held back only where a light one would drown the white label on it.</summary>
    private static Color WoodAccent(Color a, float towardWhite)
    {
        float lum = 0.2126f * a.r + 0.7152f * a.g + 0.0722f * a.b;
        float k = Mathf.Min(1.2f, 0.56f / Mathf.Max(lum, 0.01f));
        return new Color(Mathf.Lerp(a.r * k, 1f, towardWhite), Mathf.Lerp(a.g * k, 1f, towardWhite), Mathf.Lerp(a.b * k, 1f, towardWhite), 1f);
    }

    /// <summary>The accent as a flat fill, held dark enough (yellow, lime) that the white labels on it stay readable.</summary>
    private static Color FlatAccent(Color a, float towardWhite)
    {
        float lum = 0.2126f * a.r + 0.7152f * a.g + 0.0722f * a.b;
        float k = Mathf.Min(0.92f, 0.5f / Mathf.Max(lum, 0.01f));
        return new Color(Mathf.Lerp(a.r * k, 1f, towardWhite), Mathf.Lerp(a.g * k, 1f, towardWhite), Mathf.Lerp(a.b * k, 1f, towardWhite), 1f);
    }

    private static Color AccentMix(Color a, float towardWhite, float scale, float alpha) => new(
        Mathf.Lerp(a.r, 1f, towardWhite) * scale,
        Mathf.Lerp(a.g, 1f, towardWhite) * scale,
        Mathf.Lerp(a.b, 1f, towardWhite) * scale,
        alpha);

    private static Color LaserColor =>
        new(Mathf.Min(1f, s_accentN.r * 1.087f), Mathf.Min(1f, s_accentN.g * 1.087f), Mathf.Min(1f, s_accentN.b * 1.087f), 0.9f);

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

    private static Texture2D PanelTexture(UiStyle style, GlassTone tone, int band)
    {
        if (!FlatBand(style, band))
            return band == BackBand ? EnsureSolidGlassTexture() : EnsureGlassTexture();
        return (style == UiStyle.Wood ? KindOf(tone) : Build.Plain) switch
        {
            Build.Plain or Build.Shadow => EnsureFlatTexture(),
            Build.Cube => EnsureRampTexture(),
            _ => EnsurePlankTexture(),
        };
    }

    /// <summary>
    /// Wood's boxes hide their far sides; flat panels show from both sides. An opaque nametag's body is the one panel that
    /// writes depth: tags overlap, and the text and dot of a far one would otherwise show on the near one. The menu's solid
    /// backs do too, and are only drawn from behind.
    /// </summary>
    private static void SetPanelState(Material m, UiStyle style, GlassTone tone, int band)
    {
        if (m.HasProperty(IdCull))
            m.SetFloat(IdCull, (float)(band == BackBand || (WoodBand(style, band) && KindOf(tone) != Build.Plain) ? CullMode.Back : CullMode.Off));
        if (band == TagBand && m.HasProperty(IdZWrite))
            m.SetFloat(IdZWrite, style != UiStyle.Twisty && KindOf(tone) == Build.Board ? 1f : 0f);
        if (band == BackBand && m.HasProperty(IdZWrite))
            m.SetFloat(IdZWrite, 1f);
    }

    /// <summary>The planks every board and well is cut from (<see cref="WoodArt.BakePlanks"/>); baked when Wood is first used.</summary>
    private static Texture2D EnsurePlankTexture()
    {
        if (s_plankTex != null)
            return s_plankTex;
        var tex = new Texture2D(WoodArt.TexW, WoodArt.TexH, TextureFormat.RGBA32, true, true)
        {
            name = "Twisty_PlankTex",
            wrapModeU = TextureWrapMode.Repeat,
            wrapModeV = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear,
            anisoLevel = 4,
            hideFlags = HideFlags.HideAndDontSave,
        };
        PrepareWood();
        tex.SetPixels32(s_plankBake!.Result);   // waits only if Wood was picked before it was done
        s_plankBake = null;
        tex.Apply(true, true);
        s_plankTex = tex;
        return tex;
    }

    /// <summary>Starts baking the planks in the background, so the first switch to Wood doesn't stall a frame.</summary>
    internal static void PrepareWood()
    {
        if (s_plankTex != null || s_plankBake != null)
            return;
        bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
        s_plankBake = System.Threading.Tasks.Task.Run(() => WoodArt.BakePlanks(linear));
    }

    /// <summary>The greys a cube's faces are lit with (<see cref="WoodArt.BakeRamp"/>).</summary>
    private static Texture2D EnsureRampTexture()
    {
        if (s_rampTex != null)
            return s_rampTex;
        var tex = new Texture2D(WoodArt.RampW, 1, TextureFormat.RGBA32, false, true)
        {
            name = "Twisty_RampTex",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave,
        };
        tex.SetPixels32(WoodArt.BakeRamp(QualitySettings.activeColorSpace == ColorSpace.Linear));
        tex.Apply(false, true);
        s_rampTex = tex;
        return tex;
    }

    /// <summary>Sakuraa's panel: a plain white rounded rect with an antialiased edge, laid out like the glass one.</summary>
    private static Texture2D EnsureFlatTexture()
    {
        if (s_flatTex != null)
            return s_flatTex;
        var tex = new Texture2D(TexSize, TexSize, TextureFormat.RGBA32, true, true)
        {
            name = "Twisty_FlatTex",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear,
            anisoLevel = 4,
            hideFlags = HideFlags.HideAndDontSave,
        };
        var px = new Color32[TexSize * TexSize];
        for (int y = 0; y < TexSize; y++)
        {
            for (int x = 0; x < TexSize; x++)
            {
                byte c = (byte)Mathf.RoundToInt(Mathf.Clamp01(0.5f - RoundedRectDistance(x + 0.5f, y + 0.5f)) * 255f);
                px[y * TexSize + x] = new Color32(c, c, c, c);   // premultiplied
            }
        }
        tex.SetPixels32(px);
        tex.Apply(true, true);
        s_flatTex = tex;
        return tex;
    }

    /// <summary>Signed distance (px) from a texel to the panel textures' rounded-rect border; negative inside.</summary>
    private static float RoundedRectDistance(float cx, float cy)
    {
        const float half = TexSize * 0.5f;
        const float inner = half - CornerPx;
        float qx = Mathf.Abs(cx - half) - inner;
        float qy = Mathf.Abs(cy - half) - inner;
        float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
        return Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - CornerPx;
    }

    private static Texture2D EnsureGlassTexture()
    {
        if (s_glassTex != null)
            return s_glassTex;
        s_glassTex = BakeGlassTexture(solid: false);
        return s_glassTex;
    }

    /// <summary>The same glass with nothing showing through it, for the menu's back.</summary>
    private static Texture2D EnsureSolidGlassTexture()
    {
        if (s_solidGlassTex != null)
            return s_solidGlassTex;
        s_solidGlassTex = BakeGlassTexture(solid: true);
        return s_solidGlassTex;
    }

    /// <summary>
    /// Bakes the neutral premultiplied glass (RGB = light contributed, A = background coverage). One-time cost
    /// (~16k pixels); the CPU copy is released after upload. Corner cells are <see cref="CornerPx"/> px.
    /// <paramref name="solid"/> covers the background completely, in a darker body.
    /// </summary>
    private static Texture2D BakeGlassTexture(bool solid)
    {
        bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
        var tex = new Texture2D(TexSize, TexSize, TextureFormat.RGBA32, true, true)
        {
            name = solid ? "Twisty_SolidGlassTex" : "Twisty_GlassTex",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Trilinear,
            anisoLevel = 4,
            hideFlags = HideFlags.HideAndDontSave,
        };

        var px = new Color32[TexSize * TexSize];

        for (int y = 0; y < TexSize; y++)
        {
            float cy = y + 0.5f;
            float v = cy / TexSize;
            for (int x = 0; x < TexSize; x++)
            {
                float cx = x + 0.5f;
                float u = cx / TexSize;

                float d = RoundedRectDistance(cx, cy);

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
                float l = solid ? 0.105f - 0.045f * shade : a * (0.50f - 0.30f * shade);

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
                l += sheen * (solid ? 0.05f : 0.30f);
                a += sheen * 0.04f;

                // Rim: thin bright line, strongest along the top edge.
                float rim = 1f - SmoothStep(0.8f, 2.8f, depth);
                l = Mathf.Lerp(l, 0.95f, rim * (0.30f + 0.70f * top));
                a = Mathf.Lerp(a, 0.90f, rim * (0.45f + 0.45f * top));

                a = solid ? cover : Mathf.Min(a, 0.9f) * cover;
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

    // ------------------------------------------------------------------ another Twisty user's menu and camera

    // They are things in the world, several of them in several looks, so what hides what comes from depth: their bodies write
    // it, and the queues only order the parts of one. They draw before everything of your own.
    private const int QueueRemote = 2960;

    /// <summary>
    /// A new panel material in someone else's look, <paramref name="order"/> places after their glow; <paramref name="body"/>
    /// hides what is behind it. The caller owns it.
    /// </summary>
    internal static Material CreateRemotePanel(in ThemeLook look, GlassTone tone, int order, bool body, bool back)
    {
        int band = back ? BackBand : 1;
        Material m = CreateTransparent("Twisty_Remote" + tone, BlendMode.One, BlendMode.OneMinusSrcAlpha, QueueRemote + order,
            ToneTint(look, tone, band), PanelTexture(look.Style, tone, band), false);
        SetPanelState(m, look.Style, tone, band);
        if (m.HasProperty(IdZWrite))
            m.SetFloat(IdZWrite, body ? 1f : 0f);
        return m;
    }

    /// <summary>Their accent changed.</summary>
    internal static void TintRemotePanel(Material m, in ThemeLook look, GlassTone tone, bool back) =>
        SetMaterialColor(m, ToneTint(look, tone, back ? BackBand : 1), true);

    /// <summary>A new plain white material for dots, bars and icons in someone else's look (tint with <see cref="TintDot"/>).</summary>
    internal static Material CreateRemoteSolid(int order) =>
        CreateTransparent("Twisty_RemoteSolid", BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha, QueueRemote + order, Color.white, null, false);

    /// <summary>A new text material in someone else's look, or null before the font is there.</summary>
    internal static Material? CreateRemoteText(in ThemeLook look, int order, bool back)
    {
        if (s_textMaterial == null)
            return null;
        var m = new Material(s_textMaterial) { name = "Twisty_RemoteText", hideFlags = HideFlags.HideAndDontSave, renderQueue = QueueRemote + order };
        ApplyTextStyle(m, look);
        if (back)
            HideFromBehind(m);
        return m;
    }

    /// <summary>Their accent changed.</summary>
    internal static void TintRemoteText(Material m, in ThemeLook look) => ApplyTextStyle(m, look);

    /// <summary>A new glow material that draws before the rest of someone else's things (see <see cref="CreateGlowMaterial"/>).</summary>
    internal static Material CreateRemoteGlow()
    {
        Material m = CreateGlowMaterial(1);
        m.renderQueue = QueueRemote;
        return m;
    }

    /// <summary>The glow's shape around a panel in someone else's look.</summary>
    internal static Mesh RemoteGlowMesh(UiStyle style, Vector2 size, float radius) => GlowMesh(size, StyleRadius(style, radius, 1), out _);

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
            // The nametag font is a raster (bitmap) font, which cannot be made bold. The game also ships the
            // same face as an SDF font; use that when it is loaded so text weight works and the look stays.
            if (IsSdf(nameText.fontSharedMaterial))
            {
                sourceMaterial = nameText.fontSharedMaterial;
                return nameText.font;
            }
            if (now >= s_nextTwinSearch)
            {
                s_nextTwinSearch = now + 1f;
                TMP_FontAsset? twin = FindSdfTwin();
                if (twin != null)
                    return twin;   // sourceMaterial stays null: use the twin's own material
            }
            // Give the twin a few seconds to load before settling for the raster font.
            if (now - s_firstTryTime < 6f)
                return null;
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

    private static bool IsSdf(Material? m) => m != null && m.HasProperty(ShaderUtilities.ID_FaceDilate);

    /// <summary>The game's "UtopiumPixel SDF" font asset (not the outlined variant), if loaded. Slow; call rarely.</summary>
    private static TMP_FontAsset? FindSdfTwin()
    {
        TMP_FontAsset[] all = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
        TMP_FontAsset? outlined = null;
        for (int i = 0; i < all.Length; i++)
        {
            TMP_FontAsset f = all[i];
            if (f == null || f.material == null || !IsSdf(f.material) || f.name.IndexOf("UtopiumPixel SDF", StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            if (f.name.IndexOf("Outlined", StringComparison.OrdinalIgnoreCase) < 0)
                return f;
            outlined ??= f;
        }
        return outlined;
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
        s_overlayTextMaterial = CloneTextMaterial(src, "Twisty_OverlayText", QueueText + QueueOffset(2));
        s_backTextMaterial = CloneTextMaterial(src, "Twisty_BackText", QueueText + QueueOffset(BackBand));
        HideFromBehind(s_backTextMaterial);
    }

    /// <summary>Only drawn from its own side: text on a back is not mirrored through the front.</summary>
    private static void HideFromBehind(Material m)
    {
        if (m.HasProperty(ShaderUtilities.ShaderTag_CullMode))
            m.SetFloat(ShaderUtilities.ShaderTag_CullMode, (float)CullMode.Back);
    }

    private static Material CloneTextMaterial(Material src, string name, int queue)
    {
        var m = new Material(src) { name = name, hideFlags = HideFlags.HideAndDontSave };
        m.renderQueue = queue;
        // TMP shaders read ZTest from unity_GUIZTestMode; pin it to LessEqual so walls still hide text.
        m.SetFloat(IdGuiZTest, (float)CompareFunction.LessEqual);

        ApplyTextStyle(m, Own);
        return m;
    }

    // Face dilation per text weight (normal / bold / heavy). SDF only; the outline is added on top.
    private static readonly float[] WeightDilate = { 0f, 0.22f, 0.40f };

    /// <summary>Weight (face dilation) and a thin dark outline in the accent hue, for legibility over bright scenery.</summary>
    private static void ApplyTextStyle(Material m, in ThemeLook look)
    {
        if (m.HasProperty(ShaderUtilities.ID_FaceDilate))
            m.SetFloat(ShaderUtilities.ID_FaceDilate, WeightDilate[Mathf.Clamp(s_textWeight, 0, 2)]);

        if (m.HasProperty(ShaderUtilities.ID_OutlineWidth))
        {
            Color a = look.AccentN;
            m.SetFloat(ShaderUtilities.ID_OutlineWidth, 0.12f);
            m.SetColor(ShaderUtilities.ID_OutlineColor, look.Style == UiStyle.Wood
                ? new Color(0.10f, 0.06f, 0.035f, 0.85f)
                : new Color(a.r * 0.17f, a.g * 0.17f, a.b * 0.17f, 0.85f));
            m.EnableKeyword(ShaderUtilities.Keyword_Outline);
        }
        ShaderUtilities.UpdateShaderRatios(m);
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
