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
    /// 1 under a <see cref="TabletBand"/> marker, else 0. The nearest marker wins.
    /// </summary>
    internal static int ComputeBand(Transform? parent)
    {
        for (Transform? t = parent; t != null; t = t.parent)
        {
            if (t.TryGetComponent(out OverlayBand _))
                return 2;
            if (t.TryGetComponent(out TabletBand _))
                return 1;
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

/// <summary>Marker on an overlay root: everything under it renders above the whole tablet (band 2).</summary>
internal sealed class OverlayBand : MonoBehaviour
{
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
    }

    internal void SetTone(GlassTone tone)
    {
        if (tone == Tone && Renderer.sharedMaterial != null)
            return;
        Tone = tone;
        Renderer.sharedMaterial = GlassTheme.Panel(tone, Depth, Band);
    }

    internal void SetSize(Vector2 size, float radius)
    {
        if (size == Size && Mathf.Approximately(radius, Radius) && Filter.sharedMesh != null)
            return;
        Size = size;
        Radius = radius;
        Filter.sharedMesh = GlassTheme.NineSlice(size, radius);
    }
}

/// <summary>
/// Touch button made of a glass panel and a centred label. Pressing is pure math (<see cref="HitTest"/>); there is
/// no collider. Visual states: tone (base / Toggled → Accent / hover → Hover / press pulse → Pressed /
/// not interactable → Dark + dim text) plus a small lift on hover and push-in on press.
/// <para>
/// Hierarchy: the root (this component, positioned by the caller) holds a child "Glass" visual which animates;
/// the label lives under the visual. Parent extra content to <see cref="Content"/> so it moves with the button
/// and so nested glass panels draw above the button glass.
/// </para>
/// </summary>
public sealed class GlassButton : MonoBehaviour
{
    /// <summary>Press zone in front of the face (toward -Z), metres in button-local space.</summary>
    internal const float HitDepthFront = 0.006f;

    /// <summary>Press zone behind the face (toward +Z), metres in button-local space.</summary>
    internal const float HitDepthBack = 0.03f;

    private const float PulseDuration = 0.12f;
    private const float HoverLift = -0.0018f;
    private const float PressSink = 0.0012f;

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
    private float _scale = 1f;
    private bool _animating;
    private string _label = string.Empty;
    private Color _textColor;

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
            if (Text != null)
                Text.color = value ? _textColor : new Color(_textColor.r, _textColor.g, _textColor.b, _textColor.a * 0.45f);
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
        button._textColor = GlassTheme.Text;
        button.Text = text;
        button.Size = size;
        button.OnPress = onPress;
        button.ApplyTone();
        return button;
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
        ApplyTone();
    }

    /// <summary>Pressed pulse (~0.12 s) and invokes <see cref="OnPress"/>. Ignored when not interactable.</summary>
    public void Press()
    {
        if (!_interactable)
            return;

        _pulse = PulseDuration;
        _animating = true;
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
    }

    private void OnDisable()
    {
        s_all.Remove(this);
        // Reset transient state so a re-shown page does not come back hovered / mid-pulse.
        _hover = false;
        _pulse = 0f;
        _z = 0f;
        _scale = 1f;
        _animating = false;
        if (_visual != null)
        {
            _visual.localPosition = Vector3.zero;
            _visual.localScale = Vector3.one;
        }
        if (_panel != null)
            ApplyTone();
    }

    private void Update()
    {
        if (!_animating)
            return;

        try
        {
            float dt = Time.unscaledDeltaTime;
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
            float targetZ = _pulse > 0f ? PressSink : hover ? HoverLift : 0f;
            float targetS = _pulse > 0f ? 0.965f : hover ? 1.025f : 1f;
            float k = 1f - Mathf.Exp(-dt * 32f);
            _z = Mathf.Lerp(_z, targetZ, k);
            _scale = Mathf.Lerp(_scale, targetS, k);

            if (_pulse <= 0f && Mathf.Abs(_z - targetZ) < 0.00002f && Mathf.Abs(_scale - targetS) < 0.0005f)
            {
                _z = targetZ;
                _scale = targetS;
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
    }
}
