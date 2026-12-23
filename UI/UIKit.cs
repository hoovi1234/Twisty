using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// Factory for the glass UI primitives. All sizes are metres in the parent's local space; every visible face looks
/// toward local -Z (+X right, +Y up). Nothing created here has a collider.
/// <para>
/// <b>Text size convention.</b> <c>fontSize</c> passed to <see cref="Label"/> (and <see cref="GlassButton.Create"/>)
/// is in "centimetres of cap height": 1.0 ≈ 1 cm tall capital letters in parent space. This is achieved by giving
/// the label transform a uniform local scale of <see cref="TextScale"/> (≈ 0.14, derived from the font's cap line);
/// the TMP <c>fontSize</c> property holds the cm value directly, so <c>label.fontSize = 1.2f</c> later keeps working.
/// The label's RectTransform <c>sizeDelta</c> is therefore in metres / <see cref="TextScale"/>; use
/// <see cref="SetLabelRect"/> to resize a label in metres.
/// </para>
/// <para>
/// <b>Layering.</b> Glass panels draw in queue 3000 + depth where depth is the number of glass panels / buttons
/// among the parent chain at creation time, so a panel parented under another panel always draws over it. Use
/// <see cref="SetPanelTone"/> / <see cref="SetPanelSize"/> (not <c>sharedMaterial</c>) to change a panel later so
/// its depth is preserved.
/// </para>
/// </summary>
public static class UIKit
{
    /// <summary>Distance labels are placed in front (toward -Z) of the requested position.</summary>
    internal const float LabelLift = 0.0015f;

    /// <summary>Distance dots are placed in front (toward -Z) of the requested position.</summary>
    internal const float DotLift = 0.001f;

    /// <summary>Local scale of every label transform (fontSize 1.0 ≈ 1 cm cap height).</summary>
    internal static float TextScale => GlassTheme.TextUnitScale;

    /// <summary>Rounded glass panel (9-slice mesh, one draw). Returns a GameObject with MeshFilter/MeshRenderer, no collider.</summary>
    public static GameObject Panel(Transform parent, string name, Vector3 localPos, Vector2 size, GlassTone tone, float radius = 0.012f)
    {
        var go = new GameObject(name);
        Transform t = go.transform;
        t.SetParent(parent, false);
        t.localPosition = localPos;
        t.localRotation = Quaternion.identity;
        t.localScale = Vector3.one;

        GlassPanel panel = go.AddComponent<GlassPanel>();
        panel.Init(ComputeDepth(parent), ComputeBand(parent), tone, size, radius);
        return go;
    }

    /// <summary>
    /// World-space TextMeshPro label, centred on <paramref name="localPos"/> moved 1.5 mm toward -Z.
    /// <paramref name="rectSize"/> is the text box in metres; <paramref name="fontSize"/> is cm of cap height
    /// (see class remarks). Rich text is on (TMP default) and wrapping is off; change them on the returned
    /// component if needed (set <c>richText = false</c> for raw, unsanitized player names).
    /// </summary>
    public static TextMeshPro Label(Transform parent, string name, Vector3 localPos, Vector2 rectSize, float fontSize,
        TextAlignmentOptions align, Color color, string text = "")
    {
        bool themed = GlassTheme.TryInit();

        var go = new GameObject(name, typeof(RectTransform));   // TMP needs a RectTransform
        go.transform.SetParent(parent, false);
        go.layer = GlassTheme.Layer;

        TextMeshPro tmp = go.AddComponent<TextMeshPro>();
        if (themed && GlassTheme.Font != null)
        {
            tmp.font = GlassTheme.Font;
            Material? tm = GlassTheme.TextMaterialFor(ComputeBand(parent));
            if (tm != null)
                tmp.fontSharedMaterial = tm;
        }

        tmp.enableAutoSizing = false;
        tmp.textWrappingMode = TextWrappingModes.NoWrap;
        tmp.overflowMode = TextOverflowModes.Overflow;
        tmp.extraPadding = false;
        tmp.fontSize = fontSize;
        tmp.alignment = align;
        tmp.color = color;

        RectTransform rt = tmp.rectTransform;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.localRotation = Quaternion.identity;
        float s = TextScale;
        rt.localScale = new Vector3(s, s, s);
        rt.sizeDelta = rectSize / s;
        rt.localPosition = new Vector3(localPos.x, localPos.y, localPos.z - LabelLift);

        GlassTheme.Configure(tmp.renderer);
        tmp.text = text ?? string.Empty;
        return tmp;
    }

    /// <summary>Flat solid disc of <paramref name="diameter"/> metres (shared Circle mesh + Solid material), 1 mm toward -Z.</summary>
    public static GameObject Dot(Transform parent, string name, Vector3 localPos, float diameter, Color color)
    {
        var go = new GameObject(name);
        Transform t = go.transform;
        t.SetParent(parent, false);
        t.localPosition = new Vector3(localPos.x, localPos.y, localPos.z - DotLift);
        t.localRotation = Quaternion.identity;
        t.localScale = new Vector3(diameter, diameter, diameter);

        go.AddComponent<MeshFilter>().sharedMesh = GlassTheme.Circle;
        MeshRenderer r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = GlassTheme.SolidWhite(ComputeBand(parent));
        GlassTheme.TintDot(r, color);
        GlassTheme.Configure(r);
        return go;
    }

    /// <summary>
    /// Soft accent glow around a panel of <paramref name="panelSize"/> centred at <paramref name="localPos"/> under
    /// <paramref name="parent"/>, a hair behind it. It breathes gently; tune it through the returned component.
    /// </summary>
    internal static GlassHalo Halo(Transform parent, string name, Vector3 localPos, Vector2 panelSize, float panelRadius)
    {
        var go = new GameObject(name);
        Transform t = go.transform;
        t.SetParent(parent, false);
        t.localPosition = new Vector3(localPos.x, localPos.y, localPos.z + 0.0008f);
        t.localRotation = Quaternion.identity;
        t.localScale = Vector3.one;
        MeshFilter filter = go.AddComponent<MeshFilter>();
        MeshRenderer r = go.AddComponent<MeshRenderer>();
        GlassTheme.Configure(r);
        GlassHalo halo = go.AddComponent<GlassHalo>();
        int band = ComputeBand(parent);
        halo.Init(filter, r, GlassTheme.CreateGlowMaterial(band), band, panelSize, panelRadius);
        return halo;
    }

    /// <summary>
    /// A solid back for the panel <paramref name="face"/>, <paramref name="size"/> metres, in the current style: from behind it
    /// hides everything on the front, and from the front it isn't there. Returns its holder, which is turned round, so what
    /// is put under it reads from behind (+X right, -Z toward whoever stands there).
    /// </summary>
    internal static Transform Back(Transform face, Vector2 size, float radius)
    {
        var go = new GameObject("Back");
        Transform t = go.transform;
        t.SetParent(face, false);
        t.localRotation = Quaternion.Euler(0f, 180f, 0f);
        go.AddComponent<BackBand>().Fit();
        // Mirrored, so that Wood's uneven outline is the front's own, seen from the other side.
        Panel(t, "Board", Vector3.zero, size, GlassTone.Base, radius).transform.localScale = new Vector3(-1f, 1f, 1f);
        return t;
    }

    // ------------------------------------------------------------------ internal helpers (usable by other UI code)

    /// <summary>Changes a panel's tone, keeping its draw depth. No-op if unchanged or not a glass panel.</summary>
    internal static void SetPanelTone(GameObject panel, GlassTone tone)
    {
        if (panel != null && panel.TryGetComponent(out GlassPanel p))
            p.SetTone(tone);
    }

    /// <summary>Resizes a panel (swaps to a cached 9-slice mesh). Negative radius keeps the current radius.</summary>
    internal static void SetPanelSize(GameObject panel, Vector2 size, float radius = -1f)
    {
        if (panel != null && panel.TryGetComponent(out GlassPanel p))
            p.SetSize(size, radius < 0f ? p.Radius : radius);
    }

    /// <summary>Recolours a dot created by <see cref="Dot"/> (shared material per colour; no-op if unchanged).</summary>
    internal static void SetDotColor(GameObject dot, Color color)
    {
        if (dot != null && dot.TryGetComponent(out MeshRenderer r))
            GlassTheme.TintDot(r, color);
    }

    /// <summary>Resizes a label's text box to <paramref name="size"/> metres (accounts for <see cref="TextScale"/>).</summary>
    internal static void SetLabelRect(TextMeshPro label, Vector2 size)
    {
        if (label == null)
            return;
        float s = label.rectTransform.localScale.x;
        if (s <= 0f)
            s = TextScale;
        label.rectTransform.sizeDelta = size / s;
    }

    /// <summary>
    /// Render-queue band of everything under <paramref name="parent"/>: 2 under an <see cref="OverlayBand"/> marker,
    /// 1 under a <see cref="TabletBand"/> marker, <see cref="GlassTheme.TagBand"/> under a <see cref="NametagBand"/>,
    /// <see cref="GlassTheme.BackBand"/> under a <see cref="BackBand"/>, else 0.
    /// The nearest marker wins.
    /// </summary>
    internal static int ComputeBand(Transform? parent)
    {
        for (Transform? t = parent; t != null; t = t.parent)
        {
            if (t.TryGetComponent(out OverlayBand _))
                return 2;
            if (t.TryGetComponent(out TabletBand _))
                return 1;
            if (t.TryGetComponent(out NametagBand _))
                return GlassTheme.TagBand;
            if (t.TryGetComponent(out BackBand _))
                return GlassTheme.BackBand;
        }
        return 0;
    }

    /// <summary>Number of glass panels / glass buttons in the chain from <paramref name="parent"/> up to the root.</summary>
    internal static int ComputeDepth(Transform? parent)
    {
        int depth = 0;
        for (Transform? t = parent; t != null; t = t.parent)
        {
            if (t.TryGetComponent(out GlassPanel _) || t.TryGetComponent(out GlassButton _))
                depth++;
        }
        return Mathf.Min(depth, GlassTheme.MaxDepth);
    }
}

/// <summary>Marker on the tablet root: everything under it renders in the higher render-queue band.</summary>
internal sealed class TabletBand : MonoBehaviour
{
}

/// <summary>Marker on the nametags' container: they draw under the tablet, but follow the style as it does.</summary>
internal sealed class NametagBand : MonoBehaviour
{
}

/// <summary>Marker on the holder of a panel's solid back (<see cref="UIKit.Back"/>), which it keeps at the style's distance.</summary>
internal sealed class BackBand : MonoBehaviour
{
    internal void Fit() => transform.localPosition = new Vector3(0f, 0f, GlassTheme.BackGap);
}

/// <summary>Marker on an overlay root: everything under it renders above the whole tablet (band 2).</summary>
internal sealed class OverlayBand : MonoBehaviour
{
}

/// <summary>
/// The breathing glow behind a floating panel. Its colour is the accent unless <see cref="Override"/> is set (the
/// camera turns it red while recording); <see cref="Kick"/> flares it for a moment (a click). Owns its material. The
/// opaque styles (Sakuraa, Wood) have no resting accent glow, only the flares and an <see cref="Override"/>.
/// </summary>
internal sealed class GlassHalo : MonoBehaviour
{
    /// <summary>Resting brightness (0..1).</summary>
    public float Strength = 0.42f;

    /// <summary>How much it breathes, as a fraction of <see cref="Strength"/>.</summary>
    public float Breathe = 0.28f;

    /// <summary>Breaths per second times 2π.</summary>
    public float Speed = 1.6f;

    /// <summary>Colour instead of the accent, or alpha 0 for the accent.</summary>
    public Color Override;

    /// <summary>Extra multiplier set by the owner each frame (e.g. the open animation).</summary>
    public float Fade = 1f;

    private MeshFilter _filter = null!;
    private MeshRenderer _renderer = null!;
    private Material _mat = null!;
    private int _band;
    private Vector2 _size;
    private float _radius;
    private float _flare;
    private Color _shown = new(-1f, -1f, -1f, -1f);

    internal void Init(MeshFilter filter, MeshRenderer r, Material m, int band, Vector2 size, float radius)
    {
        _filter = filter;
        _renderer = r;
        _mat = m;
        _band = band;
        _size = size;
        _radius = radius;
        r.sharedMaterial = m;
        Restyle();
    }

    /// <summary>Fits the glow to the panel's corners in the current style.</summary>
    internal void Restyle()
    {
        if (_filter != null)
            _filter.sharedMesh = GlassTheme.GlowMesh(_size, GlassTheme.StyleRadius(_radius, _band), out _);
    }

    /// <summary>Flares the glow by <paramref name="amount"/>, fading out over a quarter second.</summary>
    public void Kick(float amount = 0.5f) => _flare = Mathf.Min(_flare + amount, 1.2f);

    private void Update()
    {
        try
        {
            float dt = UiMotion.Dt;
            _flare = Mathf.Max(0f, _flare - dt * 4f);
            float breathe = 1f + Breathe * Mathf.Sin(Time.unscaledTime * Speed);
            float rest = GlassTheme.FlatBand(_band) && Override.a <= 0f ? 0f : Strength * breathe;
            float i = Mathf.Clamp01((rest + _flare) * Fade);
            Color c = Override.a > 0f ? Override : GlassTheme.Accent;
            var want = new Color(c.r, c.g, c.b, i);
            if (Mathf.Abs(want.a - _shown.a) > 0.002f || want.r != _shown.r || want.g != _shown.g || want.b != _shown.b)
            {
                _shown = want;
                GlassTheme.SetTint(_mat, want);
            }
            bool on = i > 0.003f;
            if (_renderer.enabled != on)
                _renderer.enabled = on;
        }
        catch (Exception ex)
        {
            enabled = false;
            Twisty.Log.Once("GlassHalo.Update", ex);
        }
    }

    private void OnDestroy()
    {
        if (_mat != null)
            Destroy(_mat);
    }
}

/// <summary>Glass panel bookkeeping (tone, size, depth). Has no Update; costs nothing per frame.</summary>
internal sealed class GlassPanel : MonoBehaviour
{
    internal MeshFilter Filter = null!;
    internal MeshRenderer Renderer = null!;
    internal int Depth;
    internal int Band;
    internal GlassTone Tone;
    internal Vector2 Size;
    internal float Radius;

    internal void Init(int depth, int band, GlassTone tone, Vector2 size, float radius)
    {
        Filter = gameObject.AddComponent<MeshFilter>();
        Renderer = gameObject.AddComponent<MeshRenderer>();
        GlassTheme.Configure(Renderer);
        Depth = depth;
        Band = band;
        Tone = tone;
        Renderer.sharedMaterial = GlassTheme.Panel(tone, depth, band);
        Size = new Vector2(-1f, -1f);
        SetSize(size, radius);
        ShowIfDrawn();
    }

    /// <summary>Takes the current style's shape (its colours come with the shared material).</summary>
    internal void Restyle()
    {
        if (Renderer == null)
            return;   // not set up yet
        Filter.sharedMesh = GlassTheme.PanelMesh(Tone, Size, Radius, Band);
        ShowIfDrawn();
        if (Band == GlassTheme.BackBand && transform.parent != null && transform.parent.TryGetComponent(out BackBand back))
            back.Fit();
    }

    /// <summary>A chip only exists in the opaque styles; don't draw an empty panel under Twisty.</summary>
    private void ShowIfDrawn()
    {
        bool on = Tone != GlassTone.Chip || GlassTheme.FlatBand(Band);
        if (Renderer.enabled != on)
            Renderer.enabled = on;
    }

    internal void SetTone(GlassTone tone)
    {
        if (tone == Tone && Renderer.sharedMaterial != null)
            return;
        Tone = tone;
        Renderer.sharedMaterial = GlassTheme.Panel(tone, Depth, Band);
        if (GlassTheme.Wooden)
            Filter.sharedMesh = GlassTheme.PanelMesh(tone, Size, Radius, Band);   // a board, a well or a cube
        ShowIfDrawn();
    }

    internal void SetSize(Vector2 size, float radius)
    {
        if (size == Size && Mathf.Approximately(radius, Radius) && Filter.sharedMesh != null)
            return;
        Size = size;
        Radius = radius;
        Filter.sharedMesh = GlassTheme.PanelMesh(Tone, size, radius, Band);
    }
}

/// <summary>
/// Touch button made of a glass panel and a centred label. Pressing is pure math (<see cref="HitTest"/>); there is
/// no collider. Visual states: tone (base / Toggled → Accent / hover → Hover / press pulse → Pressed /
/// not interactable → Dark + dim text) plus a small lift on hover and push-in on press.
/// <para>
/// Hierarchy: the root (this component, positioned by the caller) holds a child "Glass" visual which animates;
/// the label lives under the visual. Parent extra content to <see cref="Content"/> so it moves with the button
/// and so nested glass panels draw above the button glass, and hand its text and icons to <see cref="AddInk(TextMeshPro, bool)"/>
/// so they stay readable on the button in every style (Wood's buttons are white until they are on).
/// </para>
/// </summary>
public sealed class GlassButton : MonoBehaviour
{
    /// <summary>Press zone in front of the face (toward -Z), metres in button-local space.</summary>
    internal const float HitDepthFront = 0.006f;

    /// <summary>Press zone behind the face (toward +Z), metres in button-local space.</summary>
    internal const float HitDepthBack = 0.03f;

    private const float PulseDuration = 0.12f;
    /// <summary>Wood: a press shows red as long as it does on the game's own buttons.</summary>
    private const float WoodPulseDuration = 0.25f;
    private const float HoverLift = -0.0032f;
    private const float PressSink = 0.0016f;
    private const float HoverScale = 1.045f;
    private const float PressScale = 0.93f;
    // Jelly: a stiff, under-damped spring, so presses squish and bounce back and hovers float up with a little wobble.
    private const float SpringOmega = 34f;
    private const float SpringZeta = 0.42f;
    // Pop-in when a button appears (page shown, menu opened): it starts small and forward, and springs into place,
    // later the lower and further right it sits, so a page cascades in.
    private const float PopScale = 0.8f;
    private const float PopZ = -0.006f;
    private const float PopStagger = 0.13f;

    private static readonly List<GlassButton> s_all = new(64);

    /// <summary>All active and enabled buttons (registry maintained in OnEnable/OnDisable). Do not modify.</summary>
    public static IReadOnlyList<GlassButton> All => s_all;

    public System.Action? OnPress;

    /// <summary>Label component; null for buttons created with an empty label (they carry their own content).</summary>
    public TextMeshPro? Text { get; private set; }

    public Vector2 Size { get; private set; }

    /// <summary>Animated visual holding the glass and the label; parent extra content here.</summary>
    internal Transform Content => _visual;

    private Transform _visual = null!;
    private GlassPanel _panel = null!;
    private GlassTone _baseTone;
    private bool _toggled;
    private bool _interactable = true;
    private bool _hover;
    private float _pulse;
    private float _z;
    private float _zv;
    private float _scale = 1f;
    private float _sv;
    private float _delay;
    private bool _animating;
    private float _rest;   // local z the visual comes back to (Wood's cubes stand out)
    private List<Ink>? _ink;
    private LaserSurface? _surface;
    private bool _surfaceResolved;

    /// <summary>The laser surface this button sits on (null: the laser can't click it).</summary>
    internal LaserSurface? Surface
    {
        get
        {
            if (!_surfaceResolved)
            {
                _surfaceResolved = true;
                _surface = GetComponentInParent<LaserSurface>();
            }
            return _surface;
        }
    }
    private string _label = string.Empty;

    /// <summary>Text or an icon a page put on the button.</summary>
    private readonly struct Ink
    {
        public readonly TextMeshPro? Text;
        public readonly Renderer? Icon;
        public readonly bool Dim;

        public Ink(TextMeshPro? text, Renderer? icon, bool dim)
        {
            Text = text;
            Icon = icon;
            Dim = dim;
        }
    }

    public bool Toggled
    {
        get => _toggled;
        set
        {
            if (_toggled == value)
                return;
            _toggled = value;
            ApplyTone();
        }
    }

    public bool Interactable
    {
        get => _interactable;
        set
        {
            if (_interactable == value)
                return;
            _interactable = value;
            if (!value)
            {
                _hover = false;
                _pulse = 0f;
                _animating = true;
            }
            ApplyTone();
        }
    }

    public static GlassButton Create(Transform parent, string name, string label, Vector3 localPos, Vector2 size,
        System.Action onPress, GlassTone tone = GlassTone.Raised, float fontSize = 0.9f)
    {
        int depth = UIKit.ComputeDepth(parent);

        var root = new GameObject(name);
        Transform rt = root.transform;
        rt.SetParent(parent, false);
        rt.localPosition = localPos;
        rt.localRotation = Quaternion.identity;
        rt.localScale = Vector3.one;
        root.layer = GlassTheme.Layer;

        var visualGo = new GameObject("Glass");
        Transform vt = visualGo.transform;
        vt.SetParent(rt, false);
        vt.localPosition = Vector3.zero;
        vt.localRotation = Quaternion.identity;
        vt.localScale = Vector3.one;

        GlassPanel panel = visualGo.AddComponent<GlassPanel>();
        panel.Init(depth, UIKit.ComputeBand(parent), tone, size, Mathf.Min(0.012f, 0.5f * Mathf.Min(size.x, size.y)));

        Vector2 textBox = new(Mathf.Max(0.005f, size.x - 0.008f), Mathf.Max(0.005f, size.y - 0.004f));
        TextMeshPro? text = string.IsNullOrEmpty(label)
            ? null
            : UIKit.Label(vt, "Label", Vector3.zero, textBox, fontSize, TextAlignmentOptions.Center, GlassTheme.Text, label);

        GlassButton button = root.AddComponent<GlassButton>();
        button._visual = vt;
        button._panel = panel;
        button._baseTone = tone;
        button._label = label ?? string.Empty;
        button.Text = text;
        button.Size = size;
        button.OnPress = onPress;
        button.ApplyTone();
        button._z = button._rest;
        vt.localPosition = new Vector3(0f, 0f, button._rest);
        return button;
    }

    /// <summary>
    /// Keeps a label on the button (under <see cref="Content"/>) readable as the button changes; <paramref name="dim"/>
    /// for secondary text. Not for status-coloured text, which goes on a <see cref="GlassTone.Chip"/>.
    /// </summary>
    internal void AddInk(TextMeshPro text, bool dim = false)
    {
        (_ink ??= new List<Ink>(2)).Add(new Ink(text, null, dim));
        ApplyTone();
    }

    /// <summary>The same for an icon drawn with <see cref="GlassTheme.SolidWhite"/>.</summary>
    internal void AddInk(Renderer icon)
    {
        (_ink ??= new List<Ink>(2)).Add(new Ink(null, icon, false));
        ApplyTone();
    }

    /// <summary>Takes the current style's label colours and resting place.</summary>
    internal void Restyle()
    {
        if (_panel != null)
            ApplyTone();
    }

    /// <summary>Sets the label text; no-op when unchanged.</summary>
    public void SetLabel(string s)
    {
        s ??= string.Empty;
        if (string.Equals(_label, s, StringComparison.Ordinal))
            return;
        _label = s;
        if (Text != null)
            Text.text = s;
        else if (s.Length > 0)
            Text = UIKit.Label(_visual, "Label", Vector3.zero,
                new Vector2(Mathf.Max(0.005f, Size.x - 0.008f), Mathf.Max(0.005f, Size.y - 0.004f)),
                0.9f, TextAlignmentOptions.Center, GlassTheme.Text, s);
        ApplyTone();
    }

    /// <summary>Sets the resting tone (Toggled/hover/press states still override it).</summary>
    public void SetTone(GlassTone t)
    {
        if (_baseTone == t)
            return;
        _baseTone = t;
        ApplyTone();
    }

    /// <summary>
    /// True when <paramref name="worldPoint"/> is inside the press box in button-local space:
    /// |x| ≤ w/2 + margin, |y| ≤ h/2 + margin, z in [-0.006, +0.03] (front of the face is -Z).
    /// </summary>
    public bool HitTest(Vector3 worldPoint, float margin = 0.004f)
    {
        Vector3 p = transform.InverseTransformPoint(worldPoint);
        return Mathf.Abs(p.x) <= Size.x * 0.5f + margin
            && Mathf.Abs(p.y) <= Size.y * 0.5f + margin
            && p.z >= -HitDepthFront
            && p.z <= HitDepthBack;
    }

    /// <summary>
    /// True when <paramref name="worldPoint"/> is over the button and at most <paramref name="frontRange"/> metres in
    /// front of it (or inside the press box). Handy for hover feedback.
    /// </summary>
    internal bool HoverTest(Vector3 worldPoint, float frontRange = 0.025f, float margin = 0.004f)
    {
        Vector3 p = transform.InverseTransformPoint(worldPoint);
        return Mathf.Abs(p.x) <= Size.x * 0.5f + margin
            && Mathf.Abs(p.y) <= Size.y * 0.5f + margin
            && p.z >= -frontRange
            && p.z <= HitDepthBack;
    }

    public void SetHover(bool hover)
    {
        if (!_interactable)
            hover = false;
        if (_hover == hover)
            return;
        _hover = hover;
        _animating = true;
        if (hover)
            _zv -= 0.12f;   // a little lift-off kick
        ApplyTone();
    }

    /// <summary>Pressed pulse (~0.12 s) and invokes <see cref="OnPress"/>. Ignored when not interactable.</summary>
    public void Press()
    {
        if (!_interactable)
            return;

        _pulse = GlassTheme.Wooden ? WoodPulseDuration : PulseDuration;
        _animating = true;
        _delay = 0f;
        _sv -= 2.2f;    // squish
        _zv += 0.25f;
        ApplyTone();

        try
        {
            OnPress?.Invoke();
        }
        catch (Exception ex)
        {
            Twisty.Log.Once("GlassButton.OnPress:" + name, ex);
        }
    }

    private void OnEnable()
    {
        if (!s_all.Contains(this))
            s_all.Add(this);

        // Pop in, staggered by position (top-left first), so a page or the menu cascades into place.
        if (_visual != null)
        {
            Vector3 p = transform.localPosition;
            _delay = PopStagger * (0.75f * Mathf.Clamp01((0.1f - p.y) / 0.2f) + 0.25f * Mathf.Clamp01((p.x + 0.15f) / 0.3f));
            _scale = PopScale;
            _z = _rest + PopZ;
            _sv = 0f;
            _zv = 0f;
            _animating = true;
            _visual.localPosition = new Vector3(0f, 0f, _z);
            _visual.localScale = new Vector3(_scale, _scale, 1f);
        }
    }

    private void OnDisable()
    {
        s_all.Remove(this);
        // Reset transient state so a re-shown page does not come back hovered / mid-pulse.
        _hover = false;
        _pulse = 0f;
        if (_panel != null)
            ApplyTone();
        _z = _rest;
        _zv = 0f;
        _scale = 1f;
        _sv = 0f;
        _delay = 0f;
        _animating = false;
        if (_visual != null)
        {
            _visual.localPosition = new Vector3(0f, 0f, _rest);
            _visual.localScale = Vector3.one;
        }
    }

    private void Update()
    {
        if (!_animating)
            return;

        try
        {
            float dt = UiMotion.Dt;
            if (_delay > 0f)
            {
                _delay -= dt;
                return;
            }
            if (_pulse > 0f)
            {
                _pulse -= dt;
                if (_pulse <= 0f)
                {
                    _pulse = 0f;
                    ApplyTone();
                }
            }

            bool hover = _hover && _interactable;
            float targetZ = _rest + (_pulse > 0f ? PressSink : hover ? HoverLift : 0f);
            float targetS = _pulse > 0f ? PressScale : hover ? HoverScale : 1f;
            UiMotion.Spring(ref _z, ref _zv, targetZ, SpringOmega, SpringZeta, dt);
            UiMotion.Spring(ref _scale, ref _sv, targetS, SpringOmega, SpringZeta, dt);

            if (_pulse <= 0f && UiMotion.Settled(_z, _zv, targetZ, 0.00002f) && UiMotion.Settled(_scale, _sv, targetS, 0.0005f))
            {
                _z = targetZ;
                _scale = targetS;
                _zv = 0f;
                _sv = 0f;
                _animating = false;
            }

            _visual.localPosition = new Vector3(0f, 0f, _z);
            _visual.localScale = new Vector3(_scale, _scale, 1f);
        }
        catch (Exception ex)
        {
            _animating = false;
            Twisty.Log.Once("GlassButton.Update", ex);
        }
    }

    private void ApplyTone()
    {
        if (_panel == null)
            return;

        GlassTone tone;
        if (!_interactable)
            tone = GlassTone.Dark;
        else if (_pulse > 0f)
            tone = GlassTone.Pressed;
        else if (_toggled)
            tone = GlassTone.Accent;
        else if (_hover)
            tone = GlassTone.Hover;
        else
            tone = _baseTone;

        _panel.SetTone(tone);

        float rest = GlassTheme.ButtonRest(tone, _panel.Band);
        if (rest != _rest)
        {
            _rest = rest;
            _animating = true;
        }

        Color ink = GlassTheme.ButtonInk(tone, _panel.Band, dim: false);
        if (Text != null)
        {
            Color c = ink;
            if (!_interactable)
                c.a *= 0.45f;
            if (Text.color != c)
                Text.color = c;
        }
        if (_ink == null)
            return;
        Color dimInk = GlassTheme.ButtonInk(tone, _panel.Band, dim: true);
        for (int i = 0; i < _ink.Count; i++)
        {
            Ink item = _ink[i];
            Color c = item.Dim ? dimInk : ink;
            if (item.Text != null && item.Text.color != c)
                item.Text.color = c;
            if (item.Icon != null)
                GlassTheme.TintDot(item.Icon, c);
        }
    }
}
