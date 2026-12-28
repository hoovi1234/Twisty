using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// Another Twisty user's theme: the materials for drawing their menu and camera in it, whatever yours is, and the pieces they
/// are built from. The shapes are the same cached meshes your own panels use. Every order is a place in the drawing order of
/// one thing (<see cref="GlassTheme.CreateRemotePanel"/>): the body, what is on it, on that, marks, marks over those, text,
/// then the back and what is on that.
/// </summary>
internal sealed class RemoteLook
{
    internal const int Body = 1, On = 2, OnTop = 3, Marks = 4, MarksOver = 5, Text = 6, Back = 7, OnBack = 8, OverBack = 9;

    private readonly Dictionary<int, Material> _panels = new();
    private readonly List<(TextMeshPro Label, bool Title)> _tinted = new(16);
    private readonly Material?[] _marks = new Material?[OverBack + 1];
    private Material? _text, _backText;

    internal ThemeLook Theme { get; private set; }

    internal RemoteLook(ThemeLook theme) => Theme = theme;

    /// <summary>They picked another accent: recolours what is there. Another style needs a new look, as its shapes differ.</summary>
    internal void SetAccent(Color accent)
    {
        Theme = new ThemeLook(Theme.Style, accent);
        foreach (KeyValuePair<int, Material> pair in _panels)
            GlassTheme.TintRemotePanel(pair.Value, Theme, (GlassTone)(pair.Key >> 8), (pair.Key & 0xFF) >= Back);
        if (_text != null)
            GlassTheme.TintRemoteText(_text, Theme);
        if (_backText != null)
            GlassTheme.TintRemoteText(_backText, Theme);
        for (int i = _tinted.Count - 1; i >= 0; i--)
        {
            (TextMeshPro label, bool title) = _tinted[i];
            if (label == null)
                _tinted.RemoveAt(i);
            else
                label.color = title ? GlassTheme.TitleColorOf(Theme) : GlassTheme.TextDimOf(Theme);
        }
    }

    internal void Destroy()
    {
        foreach (Material m in _panels.Values)
            UnityEngine.Object.Destroy(m);
        _panels.Clear();
        _tinted.Clear();
        for (int i = 0; i < _marks.Length; i++)
        {
            if (_marks[i] != null)
                UnityEngine.Object.Destroy(_marks[i]);
            _marks[i] = null;
        }
        if (_text != null)
            UnityEngine.Object.Destroy(_text);
        if (_backText != null)
            UnityEngine.Object.Destroy(_backText);
    }

    // ------------------------------------------------------------------ pieces

    /// <summary>A panel, drawn on its own GameObject under <paramref name="parent"/>.</summary>
    internal MeshRenderer Panel(Transform parent, string name, GlassTone tone, Vector3 at, Vector2 size, float radius, int order)
    {
        MeshRenderer r = Drawn(parent, name, GlassTheme.PanelMesh(Theme.Style, tone, size, radius, order >= Back ? GlassTheme.BackBand : 1), PanelMaterial(tone, order));
        r.transform.localPosition = at;
        return r;
    }

    /// <summary>The solid back of a body, as on the real ones (<see cref="UIKit.Back"/>); returns its holder, which is turned round.</summary>
    internal Transform BackOf(Transform body, Vector2 size, float radius)
    {
        Transform t = new GameObject("Back").transform;
        t.SetParent(body, false);
        t.localPosition = new Vector3(0f, 0f, GlassTheme.BackGapOf(Theme.Style));
        t.localRotation = Quaternion.Euler(0f, 180f, 0f);
        Panel(t, "Board", GlassTone.Base, Vector3.zero, size, radius, Back).transform.localScale = new Vector3(-1f, 1f, 1f);
        return t;
    }

    /// <summary>A button that can't be pressed, at rest where the real one is; returns it, for what goes on it.</summary>
    internal Transform Button(Transform parent, string label, float x, float y, float w, float h, float font, GlassTone tone = GlassTone.Raised)
    {
        var at = new Vector3(x, y, TabletLayout.ZButton + GlassTheme.ButtonRest(Theme.Style, tone, 1));
        Transform t = Panel(parent, label.Length > 0 ? label : "Button", tone, at, new Vector2(w, h), ButtonRadius(w, h), On).transform;
        if (label.Length > 0)
            Label(t, label, 0f, 0f, w - 0.006f, font, TextAlignmentOptions.Center, GlassTheme.ButtonInk(Theme, tone, 1, false));
        return t;
    }

    internal static float ButtonRadius(float w, float h) => Mathf.Min(0.012f, 0.5f * Mathf.Min(w, h));

    internal MeshRenderer Dot(Transform parent, string name, Vector3 at, float diameter, Color color, int order = Marks)
    {
        MeshRenderer r = Mark(parent, name, GlassTheme.Circle, color, order);
        r.transform.localPosition = at;
        r.transform.localScale = new Vector3(diameter, diameter, 1f);
        return r;
    }

    /// <summary>A mesh in one colour.</summary>
    internal MeshRenderer Mark(Transform parent, string name, Mesh mesh, Color color, int order = Marks)
    {
        ref Material? mine = ref _marks[order];
        if (mine == null)
            mine = GlassTheme.CreateRemoteSolid(order);
        MeshRenderer r = Drawn(parent, name, mesh, mine);
        GlassTheme.TintDot(r, color);
        return r;
    }

    /// <summary>One line, centred on (<paramref name="x"/>, <paramref name="y"/>) in a box <paramref name="width"/> wide; it shrinks to fit.</summary>
    internal TextMeshPro Label(Transform parent, string text, float x, float y, float width, float font, TextAlignmentOptions align, Color color, bool back = false)
    {
        TextMeshPro t = UIKit.Label(parent, "Label", new Vector3(x, y, 0f), new Vector2(width, font * 0.024f), font, align, color, text);
        ref Material? mine = ref back ? ref _backText : ref _text;
        if (mine == null)
            mine = GlassTheme.CreateRemoteText(Theme, back ? OnBack : Text, back);
        if (mine != null)
            t.fontSharedMaterial = mine;
        t.richText = false;
        t.fontSizeMax = font;
        t.fontSizeMin = font * 0.5f;
        t.enableAutoSizing = true;
        return t;
    }

    /// <summary>A label in the look's title or dim colour, which follows their accent.</summary>
    internal TextMeshPro Tinted(TextMeshPro label, bool title)
    {
        label.color = title ? GlassTheme.TitleColorOf(Theme) : GlassTheme.TextDimOf(Theme);
        _tinted.Add((label, title));
        return label;
    }

    internal Material PanelMaterial(GlassTone tone, int order)
    {
        int key = ((int)tone << 8) | order;
        if (!_panels.TryGetValue(key, out Material? m) || m == null)
        {
            m = GlassTheme.CreateRemotePanel(Theme, tone, order, body: order is Body or Back, back: order >= Back);
            _panels[key] = m;
        }
        return m;
    }

    private static MeshRenderer Drawn(Transform parent, string name, Mesh mesh, Material material)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        GlassTheme.Configure(r);
        return r;
    }
}

/// <summary>
/// A menu or camera another Twisty user has out: springs open and shut like the real one and goes where it is told
/// (<see cref="Place"/>). It can't be pointed at or pressed.
/// </summary>
internal abstract class RemoteThing
{
    private const float DetailsAt = 6f, HiddenAt = 25f;      // metres from your head, for one at its normal size

    private readonly GameObject _root;
    private readonly Transform _rootT;
    private readonly MeshRenderer _glow;
    private readonly Material _glowMat;
    private readonly float _omega, _zeta;
    private float _open, _openV;
    private bool _shown, _near;
    private Color _glowShown;

    protected readonly RemoteLook Look;
    /// <summary>What the opening spring scales.</summary>
    protected readonly Transform BodyT;
    /// <summary>What is too small to see from far away.</summary>
    protected readonly Transform Details;

    protected RemoteThing(string name, RemoteLook look, Vector2 size, float radius, float omega, float zeta)
    {
        Look = look;
        _omega = omega;
        _zeta = zeta;
        _root = new GameObject(name);
        UnityEngine.Object.DontDestroyOnLoad(_root);
        _rootT = _root.transform;
        BodyT = new GameObject("Body").transform;
        BodyT.SetParent(_rootT, false);

        var glow = new GameObject("Glow");
        glow.transform.SetParent(BodyT, false);
        glow.transform.localPosition = new Vector3(0f, 0f, 0.0008f);
        glow.AddComponent<MeshFilter>().sharedMesh = GlassTheme.RemoteGlowMesh(look.Theme.Style, size, radius);
        _glow = glow.AddComponent<MeshRenderer>();
        _glowMat = GlassTheme.CreateRemoteGlow();
        _glow.sharedMaterial = _glowMat;
        GlassTheme.Configure(_glow);

        look.Panel(BodyT, "Shell", GlassTone.Base, Vector3.zero, size, radius, RemoteLook.Body);
        Details = new GameObject("Details").transform;
        Details.SetParent(BodyT, false);
        // Left active, as TMP needs that of what it is put under: the one who made it calls Built once it is.
    }

    /// <summary>Everything is in place: hides it until <see cref="Place"/> shows it.</summary>
    protected void Built() => _root.SetActive(false);

    /// <summary>Close enough to see what is on it.</summary>
    protected bool Near => _shown && _near;

    internal void Destroy()
    {
        UnityEngine.Object.Destroy(_root);
        UnityEngine.Object.Destroy(_glowMat);
    }

    /// <summary>Shut and put away.</summary>
    internal bool Closed => _open <= 0f;

    /// <summary>Per frame: opens or shuts it, and puts it at a place in the world.</summary>
    internal void Place(bool open, Vector3 pos, Quaternion rot, float scale, Vector3 viewer, float dt)
    {
        if (open)
            UiMotion.Spring(ref _open, ref _openV, 1f, _omega, _zeta, dt);
        else
            UiMotion.Spring(ref _open, ref _openV, 0f, 25f, 1f, dt);
        if (!open && _open < 0.05f)
        {
            _open = _openV = 0f;
            Show(false);
            return;
        }

        float away = (pos - viewer).magnitude / Mathf.Max(scale, 0.2f);
        Show(away < (_shown ? HiddenAt : HiddenAt - 1f));
        if (!_shown)
            return;
        bool near = away < (_near ? DetailsAt : DetailsAt - 0.5f);
        if (near != _near)
        {
            _near = near;
            Details.gameObject.SetActive(near);
        }
        _rootT.SetPositionAndRotation(pos, rot);
        _rootT.localScale = new Vector3(scale, scale, scale);
        float k = Mathf.Max(_open, 0f), s = Mathf.Max(0.001f, Mathf.Lerp(0.3f, 1f, Mathf.Min(k, 1.15f)));
        BodyT.localScale = new Vector3(s, s, s);
    }

    private void Show(bool on)
    {
        if (on == _shown)
            return;
        _shown = on;
        _near = Details.gameObject.activeSelf;
        _root.SetActive(on);
    }

    /// <summary>The glow around it, as on the real one: breathing in the accent (glass only), or in <paramref name="alarm"/>'s colour.</summary>
    protected void Glow(float strength, Color? alarm)
    {
        if (!_shown)
            return;
        Color c = alarm ?? Look.Theme.Accent;
        c.a = Look.Theme.Style != UiStyle.Twisty && alarm == null ? 0f
            : strength * Mathf.Clamp01(_open) * (1f + (alarm != null ? 0.55f : 0.28f) * Mathf.Sin(Time.unscaledTime * (alarm != null ? 4.2f : 1.6f)));
        if (Mathf.Abs(c.a - _glowShown.a) < 0.004f && c.r == _glowShown.r && c.g == _glowShown.g && c.b == _glowShown.b)
            return;
        _glowShown = c;
        GlassTheme.SetTint(_glowMat, c);
        bool on = c.a > 0.003f;
        if (_glow.enabled != on)
            _glow.enabled = on;
    }
}
