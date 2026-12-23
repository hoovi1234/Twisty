using System;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// The THEME page's theme picker: a card per <see cref="UiStyle"/> with a small picture of the menu in that look, the
/// current one in the middle and its neighbours smaller at the sides. The arrows, or a side card, turn it round by one
/// and it wraps at the ends; the name and a row of dots are underneath. It only shows and asks: the page applies the pick
/// and calls <see cref="Show"/>.
/// </summary>
internal sealed class ThemeCarousel : MonoBehaviour
{
    public const float CardW = 0.064f;
    public const float CardH = 0.040f;

    /// <summary>From the top of the cards to the bottom of the dots.</summary>
    public const float Height = CardH + 0.0145f;

    private const float ArrowW = 0.018f;
    private const float ArrowH = 0.030f;
    private const float Spacing = 0.083f;
    private const float SideScale = 0.76f;
    private const float Border = 0.0018f;
    private const int PictureW = 208, PictureH = 130;

    private static readonly string[] Names = { "TWISTY", "SAKURAA", "WOOD" };   // UiStyle order

    private readonly GlassButton[] _cards = new GlassButton[Names.Length];
    private readonly Material[] _pictures = new Material[Names.Length];
    private readonly Texture2D[] _textures = new Texture2D[Names.Length];
    private readonly Renderer[] _pictureR = new Renderer[Names.Length];
    private readonly Task<Color32[]>?[] _drawing = new Task<Color32[]>?[Names.Length];
    private readonly Color[] _accents = new Color[Names.Length];
    private readonly Renderer?[] _dots = new Renderer?[Names.Length];
    private TextMeshPro _name = null!;

    // Position on the ring in cards, unwrapped: the spring runs on past the last card to the first.
    private float _pos, _vel;
    private int _target;
    private bool _moving;
    private int _shown = -1;

    /// <summary>Builds the carousel, <paramref name="width"/> wide with its top edge at <paramref name="top"/>.</summary>
    public static ThemeCarousel Create(Transform parent, float top, float width, Action<UiStyle> pick)
    {
        var go = new GameObject("ThemeCarousel");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = new Vector3(0f, top - CardH * 0.5f, 0f);
        ThemeCarousel c = go.AddComponent<ThemeCarousel>();
        c.Build(width, pick);
        return c;
    }

    private void Build(float width, Action<UiStyle> pick)
    {
        Transform t = transform;
        for (int i = 0; i < _cards.Length; i++)
        {
            var style = (UiStyle)i;
            GlassButton card = TabletLayout.Button(t, "Card" + Names[i], "", 0f, 0f, CardW, CardH, () => pick(style), tone: GlassTone.Cell);
            UIKit.SetPanelSize(card.Content.gameObject, new Vector2(CardW, CardH), 0.0035f);   // corners the square picture fits inside
            _cards[i] = card;

            var tex = new Texture2D(PictureW, PictureH, TextureFormat.RGBA32, true, false)
            {
                name = "Twisty_ThemePreview",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4,
                hideFlags = HideFlags.HideAndDontSave,
            };
            _textures[i] = tex;
            _pictures[i] = GlassTheme.CreateScreenMaterial(tex, UIKit.ComputeBand(t));
            Paint(i, GlassTheme.SavedAccent(style));

            var picture = new GameObject("Picture");
            Transform pt = picture.transform;
            pt.SetParent(card.Content, false);
            pt.localPosition = new Vector3(0f, 0f, -0.0006f);
            pt.localScale = new Vector3(CardW - 2f * Border, CardH - 2f * Border, 1f);
            picture.AddComponent<MeshFilter>().sharedMesh = GlassTheme.Quad;
            MeshRenderer r = picture.AddComponent<MeshRenderer>();
            r.sharedMaterial = _pictures[i];
            GlassTheme.Configure(r);
            r.enabled = false;   // until it is drawn
            _pictureR[i] = r;
        }
        GlassTheme.PrepareWood();

        Arrow("Previous", -1);
        Arrow("Next", +1);

        void Arrow(string name, int dir)
        {
            float x = dir * (width - ArrowW) * 0.5f;
            GlassButton b = TabletLayout.Button(t, name, "", x, 0f, ArrowW, ArrowH,
                () => pick((UiStyle)Wrap(_target + dir, Names.Length)));
            var icon = new GameObject("Icon");
            Transform it = icon.transform;
            it.SetParent(b.Content, false);
            it.localPosition = new Vector3(0f, 0f, -UIKit.DotLift);
            it.localScale = new Vector3(dir * 0.011f, 0.011f, 1f);
            icon.AddComponent<MeshFilter>().sharedMesh = TabIcons.Arrow;
            MeshRenderer ir = icon.AddComponent<MeshRenderer>();
            ir.sharedMaterial = GlassTheme.SolidWhite(UIKit.ComputeBand(t));
            GlassTheme.Configure(ir);
            b.AddInk(ir);
        }

        float nameY = -CardH * 0.5f - 0.0064f;
        _name = TabletLayout.Text(t, "Name", -0.05f, nameY, 0.10f, 0.012f, 0.72f, TextAlignmentOptions.Center, GlassTheme.Text);
        const float dotGap = 0.006f;
        for (int i = 0; i < _dots.Length; i++)
        {
            float x = (i - (_dots.Length - 1) * 0.5f) * dotGap;
            _dots[i] = TabletLayout.DotRenderer(UIKit.Dot(t, "Dot" + i, new Vector3(x, nameY - 0.0071f, TabletLayout.ZContent), 0.0025f, Color.white));
        }
        Place();
    }

    /// <summary>Turns to <paramref name="style"/>, the short way round, and marks it as the one in use.</summary>
    public void Show(UiStyle style)
    {
        int index = Mathf.Clamp((int)style, 0, Names.Length - 1);
        if (_shown != index)
        {
            int step = Wrap(index - _target, Names.Length);
            if (step > Names.Length / 2)
                step -= Names.Length;
            _target += step;
            _moving = true;
            if (_shown < 0)
                Snap();   // first time: no spin
            _shown = index;
            _name.SetText(Names[index]);
            for (int i = 0; i < _cards.Length; i++)
            {
                _cards[i].Toggled = i == index;
                TabletLayout.SetDotColor(_dots[i], new Color(1f, 1f, 1f, i == index ? 0.95f : 0.35f));
            }
        }

        // Each picture has its theme's own accent, which only changes for the theme in use.
        Color accent = GlassTheme.Accent;
        if (accent != _accents[index])
            Paint(index, accent);
    }

    private void OnEnable() => Snap();

    private void Snap()
    {
        _pos = _target;
        _vel = 0f;
        if (_name != null)
            Place();
    }

    private void Update()
    {
        for (int i = 0; i < _drawing.Length; i++)
        {
            if (_drawing[i] is { IsCompleted: true } done)
            {
                _drawing[i] = null;
                Finish(i, done);
            }
        }
        if (!_moving)
            return;
        try
        {
            UiMotion.Spring(ref _pos, ref _vel, _target, 13f, 0.78f, UiMotion.Dt);
            if (UiMotion.Settled(_pos, _vel, _target, 0.0008f))
            {
                // Keep the numbers small however often it is turned.
                _target = Wrap(_target, Names.Length);
                _pos = _target;
                _vel = 0f;
                _moving = false;
            }
            Place();
        }
        catch (Exception ex)
        {
            _moving = false;
            Twisty.Log.Once("ThemeCarousel.Update", ex);
        }
    }

    /// <summary>
    /// Puts every card where it is on the ring. A card half a ring away shrinks to nothing there, which is where it jumps
    /// from one side to the other.
    /// </summary>
    private void Place()
    {
        float half = Names.Length * 0.5f;
        for (int i = 0; i < _cards.Length; i++)
        {
            float d = Mathf.Repeat(i - _pos + half, Names.Length) - half;   // cards from the middle
            float a = Mathf.Abs(d);
            float near = Mathf.Clamp01(a), gone = Mathf.Clamp01((a - 1f) * 2f);
            float scale = Mathf.Lerp(1f, SideScale, near) * (1f - gone);
            Transform t = _cards[i].transform;
            t.localPosition = new Vector3(Mathf.Sign(d) * Spacing * (near + gone * 0.12f), 0f, TabletLayout.ZButton * (2f - near));
            // Never quite zero: the laser and fingertip tests divide by it.
            t.localScale = new Vector3(Mathf.Max(scale, 0.01f), Mathf.Max(scale, 0.01f), 1f);
            float light = Mathf.Lerp(1f, 0.55f, near);
            GlassTheme.SetTint(_pictures[i], new Color(light, light, light, 1f));
        }
    }

    /// <summary>Draws a card's picture in the background; <see cref="Update"/> puts it up when it is ready.</summary>
    private void Paint(int index, Color accent)
    {
        _accents[index] = accent;
        _drawing[index] = Task.Run(() => ThemePreview.Bake((UiStyle)index, accent, PictureW, PictureH));
    }

    private void Finish(int index, Task<Color32[]> done)
    {
        try
        {
            _textures[index].SetPixels32(done.Result);
            _textures[index].Apply(true, false);
            _pictureR[index].enabled = true;
        }
        catch (Exception ex)
        {
            Twisty.Log.Once("ThemeCarousel.Picture", ex);
        }
    }

    private static int Wrap(int i, int count) => (i % count + count) % count;

    private void OnDestroy()
    {
        for (int i = 0; i < _pictures.Length; i++)
        {
            if (_pictures[i] != null)
                Destroy(_pictures[i]);
            if (_textures[i] != null)
                Destroy(_textures[i]);
        }
    }
}

/// <summary>
/// The carousel's pictures: a small drawing of the Players page in each style. Pure maths like <see cref="WoodArt"/>, in
/// the menu's own metres, so the proportions are the real ones.
/// </summary>
internal static class ThemePreview
{
    /// <summary>Draws <paramref name="style"/> with <paramref name="accent"/> (as picked) into sRGB pixels, bottom row first.</summary>
    public static Color32[] Bake(UiStyle style, Color accent, int w, int h)
    {
        var px = new Color32[w * h];
        // The menu, plus the icon strip in the styles that have one, with a margin round both.
        float reach = style == UiStyle.Twisty ? 0f : TabletLayout.RailReach;
        float scale = (TabletLayout.Height + 0.030f) / h;
        float cx = reach * 0.5f;
        Vector3 accentLight = Light(accent);
        Parallel.For(0, h, row =>
        {
            for (int col = 0; col < w; col++)
            {
                Vector3 sum = Vector3.zero;
                for (int s = 0; s < 4; s++)
                {
                    float x = (col + 0.25f + 0.5f * (s & 1) - w * 0.5f) * scale + cx;
                    float y = (row + 0.25f + 0.5f * (s >> 1) - h * 0.5f) * scale;
                    sum += Sample(style, accentLight, x, y);
                }
                sum *= 0.25f;
                px[row * w + col] = new Color32(Srgb(sum.x), Srgb(sum.y), Srgb(sum.z), 255);
            }
        });
        return px;
    }

    // Colours below are sRGB hex, turned into light once.
    private static readonly Vector3 Backdrop = Hex(0x141015);
    private static readonly Vector3 White = Hex(0xFFFFFF);
    private static readonly Vector3 SakuraaBody = Hex(0x21151A), SakuraaButton = Hex(0x5F6FD6), SakuraaIcon = Hex(0xE06984);
    private static readonly Vector3 WoodTint = Hex(0x9C6A40), CubeWhite = Hex(0xE9E5DC), Cream = Hex(0xFFEBCB);

    private static Vector3 Sample(UiStyle style, Vector3 accent, float x, float y)
    {
        const float halfW = TabletLayout.Width * 0.5f, halfH = TabletLayout.Height * 0.5f;
        bool strip = style != UiStyle.Twisty;
        float corner = style switch { UiStyle.Twisty => 0.016f, UiStyle.Sakuraa => 0.009f, _ => 0.001f };

        const float railHalfH = 0.08125f;
        bool wood = style == UiStyle.Wood;
        bool onBody = wood ? WoodArt.OnBoard(x, y, TabletLayout.Width, TabletLayout.Height) : Inside(x, y, 0f, 0f, halfW, halfH, corner);
        bool onRail = wood
            ? WoodArt.OnBoard(x - TabletLayout.RailX, y, TabletLayout.RailW, railHalfH * 2f)
            : strip && Inside(x, y, TabletLayout.RailX, 0f, TabletLayout.RailW * 0.5f, railHalfH, corner * 0.6f);
        if (!onBody && !onRail)
            return Backdrop;

        // The strip's six page buttons; the first page is open.
        if (onRail)
        {
            const float tile = 0.022f, pitch = 0.0265f;
            float fromTop = railHalfH - 0.004f - y;
            int i = Mathf.FloorToInt(fromTop / pitch);
            float ty = tile * 0.5f - (fromTop - i * pitch);
            bool onTile = i is >= 0 and < 6 && Mathf.Abs(x - TabletLayout.RailX) < tile * 0.5f && Mathf.Abs(ty) < tile * 0.5f;
            return onTile ? Button(style, accent, ty / tile, i == 0, true) : Body(style, accent, x, y);
        }

        // Wordmark, LASER, and the page's name along the bottom or the tab row.
        if (Inside(x, y, -0.108f, 0.080f, 0.030f, 0.006f, 0f))
            return White;
        if (Inside(x, y, 0.104f, 0.078f, 0.034f, 0.012f, corner * 0.5f))
            return Button(style, accent, (y - 0.078f) / 0.024f, false, false);
        float lift = strip ? TabletLayout.FlatPageLift : 0f;
        if (strip)
        {
            if (Inside(x, y, 0f, TabletLayout.FlatTitleY, 0.044f, 0.0055f, 0f))
                return style == UiStyle.Wood ? Cream : Vector3.Lerp(accent, White, 0.4f);
        }
        else if (Mathf.Abs(y - TabletLayout.TabsY) < TabletLayout.TabsH * 0.5f && Mathf.Abs(x) < TabletLayout.Right)
        {
            const float pitch = (TabletLayout.InnerWidth + TabletLayout.Gap) / 6f;
            int i = Mathf.FloorToInt((x - TabletLayout.Left) / pitch);
            float tx = x - TabletLayout.Left - (i + 0.5f) * pitch;
            if (Inside(tx, y, 0f, TabletLayout.TabsY, (pitch - TabletLayout.Gap) * 0.5f, TabletLayout.TabsH * 0.5f, 0.007f))
                return Button(style, accent, (y - TabletLayout.TabsY) / TabletLayout.TabsH, i == 0, false);
        }

        // Two columns of players, one of them picked.
        float py = TabletLayout.ContentTop + lift - y;
        const float rowPitch = (TabletLayout.ContentHeight + TabletLayout.Gap) / 5f;
        int line = Mathf.FloorToInt(py / rowPitch);
        if (line is >= 0 and < 5)
        {
            const float rowH = rowPitch - TabletLayout.Gap, colHalf = (TabletLayout.InnerWidth - 0.006f) * 0.25f;
            int column = x < 0f ? 0 : 1;
            float rx = x - (column == 0 ? -1f : 1f) * (colHalf + 0.003f);
            float ry = rowH * 0.5f - (py - line * rowPitch);
            if (Inside(rx, ry, 0f, 0f, colHalf, rowH * 0.5f, style == UiStyle.Twisty ? 0.009f : 0.001f))
                return Button(style, accent, ry / rowH, column == 0 && line == 1, false);
        }
        return Body(style, accent, x, y);
    }

    private static Vector3 Body(UiStyle style, Vector3 accent, float x, float y)
    {
        if (style == UiStyle.Sakuraa)
            return SakuraaBody;
        if (style == UiStyle.Wood)
            return Vector3.Scale(WoodArt.Wood(x + 0.16f, y + TabletLayout.Height * 0.5f), WoodTint);
        // Glass: brighter toward the top, with the sheen over the top third.
        float v = y / TabletLayout.Height + 0.5f;
        return accent * (0.16f + 0.16f * v) + White * (v > 0.64f ? 0.05f : 0.01f);
    }

    /// <summary>A button <paramref name="v"/> of the way up from its middle (-0.5 bottom, 0.5 top).</summary>
    private static Vector3 Button(UiStyle style, Vector3 accent, float v, bool on, bool icon)
    {
        if (style == UiStyle.Twisty)
            return on ? accent * 0.95f + White * (v > 0.1f ? 0.16f : 0.05f) : accent * 0.42f + White * (v > 0.1f ? 0.10f : 0.03f);
        if (style == UiStyle.Sakuraa)
            return on ? accent * 0.85f : icon ? SakuraaIcon : SakuraaButton;
        float light = v < -0.36f ? 0.42f : v > 0.42f ? 1.1f : 0.95f;
        return (on ? accent : CubeWhite) * light;
    }

    private static bool Inside(float x, float y, float cx, float cy, float halfW, float halfH, float radius)
    {
        float qx = Mathf.Abs(x - cx) - halfW + radius, qy = Mathf.Abs(y - cy) - halfH + radius;
        if (qx <= 0f || qy <= 0f)
            return Mathf.Max(qx, qy) <= radius;
        return qx * qx + qy * qy <= radius * radius;
    }

    private static Vector3 Hex(int rgb) => Light(new Color((rgb >> 16) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f));

    private static Vector3 Light(Color c) => new(Mathf.Pow(c.r, 2.2f), Mathf.Pow(c.g, 2.2f), Mathf.Pow(c.b, 2.2f));

    private static byte Srgb(float v) => (byte)(Mathf.Pow(Mathf.Clamp01(v), 1f / 2.2f) * 255f + 0.5f);
}
