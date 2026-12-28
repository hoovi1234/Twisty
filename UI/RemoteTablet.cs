using System.Collections.Generic;
using TMPro;
using Twisty.Network;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// Another Twisty user's menu, in their theme: its body with the solid back, the header, their tabs with the open page lit,
/// and the page as <see cref="MenuSketch"/> has it. The header says whose it is where yours says what Twisty is.
/// </summary>
internal sealed class RemoteTablet : RemoteThing
{
    private const float LaserW = 0.068f, LaserH = TabletLayout.HeaderH - 0.004f;
    private const float IconSize = 0.0145f;
    private const float TabW = (TabletLayout.InnerWidth - TabletLayout.Gap * (ShareState.Pages - 1)) / ShareState.Pages;
    private const int PartsPerFrame = 10;        // a page is put together over a few frames

    private readonly bool _flat;
    private readonly MeshRenderer[] _tabs = new MeshRenderer[ShareState.Pages];
    private readonly MeshRenderer?[] _icons = new MeshRenderer?[ShareState.Pages];
    private readonly TextMeshPro?[] _tabLabels = new TextMeshPro?[ShareState.Pages];
    private readonly Transform? _mark;           // under the open tab (Twisty)
    private readonly MeshRenderer? _markR;
    private readonly TextMeshPro? _title;        // the open page's name (Sakuraa, Wood)
    private readonly TextMeshPro _owner;
    private string _ownerShown = "";
    private int _page = -1;
    private Color _accentShown;
    private float _repaintAt = float.PositiveInfinity;

    private readonly Transform _content;
    private readonly List<MenuSketch.Part> _parts = new(72);
    private readonly Pool _panels = new(), _marks = new();
    private readonly List<TextMeshPro> _labels = new(24);
    private readonly System.Func<MeshRenderer> _newPanel, _newMark;
    private int _labelsUsed, _next, _key = -1;

    /// <summary>Things on the page that are kept for the next one.</summary>
    private sealed class Pool
    {
        public readonly List<MeshRenderer> All = new(48);
        public readonly List<MeshFilter> Filters = new(48);
        public int Used;
    }

    internal RemoteTablet(RemoteLook look)
        : base("Twisty Remote Menu", look, new Vector2(TabletLayout.Width, TabletLayout.Height), TabletLayout.OuterRadius, 13f, 0.55f)
    {
        _flat = look.Theme.Style != UiStyle.Twisty;
        var size = new Vector2(TabletLayout.Width, TabletLayout.Height);
        Transform back = look.BackOf(BodyT, size, TabletLayout.OuterRadius);
        look.Label(back, Constants.Link, 0f, TabletLayout.Top - 0.004f, TabletLayout.InnerWidth, 0.8f, TextAlignmentOptions.Left, GlassTheme.Text, back: true);

        const float L = TabletLayout.Left, y = TabletLayout.HeaderY;
        look.Label(Details, "TWISTY", L + 0.05f, y + 0.004f, 0.10f, 1.35f, TextAlignmentOptions.Left, GlassTheme.Text);
        _owner = look.Tinted(look.Label(Details, "", L + 0.09f, y - 0.0095f, 0.18f, 0.5f, TextAlignmentOptions.Left, GlassTheme.Text), title: false);
        look.Button(Details, "LASER", TabletLayout.Right - LaserW * 0.5f, y, LaserW, LaserH, 0.8f);

        if (_flat)
        {
            var railSize = new Vector2(TabletLayout.RailW, TabletHeader.RailH);
            Transform rail = look.Panel(BodyT, "Rail", GlassTone.Base, new Vector3(TabletLayout.RailX, 0f, 0f), railSize, 0.010f, RemoteLook.Body).transform;
            look.BackOf(rail, railSize, 0.010f);
            for (int i = 0; i < _tabs.Length; i++)
            {
                float cy = TabletHeader.RailH * 0.5f - TabletHeader.RailPad - TabletHeader.RailTile * 0.5f - i * (TabletHeader.RailTile + TabletHeader.RailTileGap);
                Transform tile = look.Button(Details, "", TabletLayout.RailX, cy, TabletHeader.RailTile, TabletHeader.RailTile, 0f, GlassTone.Tile);
                _tabs[i] = tile.GetComponent<MeshRenderer>();
                MeshRenderer icon = look.Mark(tile, "Icon", TabIcons.Get((TabletController.Page)i), Color.white);
                icon.transform.localPosition = new Vector3(0f, 0f, -UIKit.DotLift);
                icon.transform.localScale = new Vector3(IconSize, IconSize, 1f);
                _icons[i] = icon;
            }
            _title = look.Tinted(look.Label(Details, "", 0f, TabletLayout.FlatTitleY, TabletLayout.InnerWidth, 1.25f, TextAlignmentOptions.Center, GlassTheme.Text), title: true);
            _title.characterSpacing = 8f;
        }
        else
        {
            for (int i = 0; i < _tabs.Length; i++)
            {
                Transform tab = look.Button(Details, MenuSketch.Titles[i], TabX(i), TabletLayout.TabsY, TabW, TabletLayout.TabsH, 0.52f);
                _tabs[i] = tab.GetComponent<MeshRenderer>();
                _tabLabels[i] = tab.GetComponentInChildren<TextMeshPro>();
            }
            _markR = look.Mark(Details, "TabMark", GlassTheme.Quad, Color.white);
            _mark = _markR.transform;
            _mark.localScale = new Vector3(TabW * 0.5f, TabletHeader.IndicatorH, 1f);
        }

        _content = new GameObject("Page").transform;
        _content.SetParent(Details, false);
        _content.localPosition = new Vector3(0f, _flat ? TabletLayout.FlatPageLift : 0f, 0f);
        _newPanel = () => look.Panel(_content, "Panel", GlassTone.Raised, Vector3.zero, new Vector2(0.01f, 0.01f), 0.002f, RemoteLook.On);
        _newMark = () => look.Mark(_content, "Mark", GlassTheme.Quad, Color.white);
        Built();
    }

    private static float TabX(int i) => TabletLayout.Left + TabW * 0.5f + i * (TabW + TabletLayout.Gap);

    /// <summary>Per frame, after <see cref="RemoteThing.Place"/>. <paramref name="rows"/> is how many players their list has.</summary>
    internal void Show(int page, int rows, string owner)
    {
        Glow(0.42f, null);
        if (!Near)
            return;
        if (!ReferenceEquals(owner, _ownerShown))
        {
            _ownerShown = owner;
            _owner.SetText(owner + "'S MENU");
        }
        if (page != _page)
        {
            _page = page;
            for (int i = 0; i < _tabs.Length; i++)
            {
                GlassTone tone = i == page ? GlassTone.Accent : _flat ? GlassTone.Tile : GlassTone.Raised;
                _tabs[i].sharedMaterial = Look.PanelMaterial(tone, RemoteLook.On);
                Color ink = GlassTheme.ButtonInk(Look.Theme, tone, 1, false);
                if (_icons[i] != null)
                    GlassTheme.TintDot(_icons[i]!, ink);
                if (_tabLabels[i] != null)
                    _tabLabels[i]!.color = ink;
            }
            _title?.SetText(MenuSketch.Titles[page]);
            if (_mark != null)
                _mark.localPosition = new Vector3(TabX(page), TabletLayout.TabsY - TabletLayout.TabsH * 0.5f - 0.0036f, TabletLayout.ZContent);
        }
        Color accent = Look.Theme.Accent;
        if (accent != _accentShown)
        {
            _accentShown = accent;
            _repaintAt = Time.unscaledTime + 0.4f;   // the page's bars and captions, once they have settled on a colour
            if (_markR != null)
                GlassTheme.TintDot(_markR, new Color(Mathf.Lerp(accent.r, 1f, 0.35f), Mathf.Lerp(accent.g, 1f, 0.35f), Mathf.Lerp(accent.b, 1f, 0.35f), 0.95f));
        }
        if (Time.unscaledTime >= _repaintAt)
        {
            _repaintAt = float.PositiveInfinity;
            _key = -1;
        }
        Fill(page, page == 0 ? rows : 0);
    }

    // ------------------------------------------------------------------ the page

    private void Fill(int page, int rows)
    {
        int key = page | (rows << 4);
        if (key != _key)
        {
            _key = key;
            _next = 0;
            MenuSketch.Fill(page, (int)Look.Theme.Style, rows, _parts);
            Hide(_panels);
            Hide(_marks);
            for (int i = 0; i < _labelsUsed; i++)
                _labels[i].gameObject.SetActive(false);
            _labelsUsed = 0;
        }
        for (int i = 0; i < PartsPerFrame && _next < _parts.Count; i++)
            Put(_parts[_next++]);
    }

    private static void Hide(Pool pool)
    {
        for (int i = 0; i < pool.Used; i++)
            pool.All[i].gameObject.SetActive(false);
        pool.Used = 0;
    }

    private void Put(in MenuSketch.Part p)
    {
        UiStyle style = Look.Theme.Style;
        float onButton = TabletLayout.ZButton + GlassTheme.ButtonRest(style, GlassTone.Raised, 1);
        switch (p.Kind)
        {
            case MenuSketch.Kind.Panel:
            case MenuSketch.Kind.Button:
            {
                bool button = p.Kind == MenuSketch.Kind.Button;
                float z = button ? TabletLayout.ZButton + GlassTheme.ButtonRest(style, p.Tone, 1) : TabletLayout.ZContent;
                Mesh mesh = GlassTheme.PanelMesh(style, p.Tone, new Vector2(p.W, p.H), button ? RemoteLook.ButtonRadius(p.W, p.H) : 0.006f, 1);
                MeshRenderer r = Next(_panels, mesh, _newPanel);
                r.sharedMaterial = Look.PanelMaterial(p.Tone, RemoteLook.On);
                r.transform.localPosition = new Vector3(p.X, p.Y, z);
                if (p.Text.Length > 0)
                    Write(p.Text, p.X, p.Y, z, p.W - 0.006f, p.Font, TextAlignmentOptions.Center, GlassTheme.ButtonInk(Look.Theme, p.Tone, 1, false));
                break;
            }
            case MenuSketch.Kind.Bar:
            case MenuSketch.Kind.Dot:
            {
                MeshRenderer r = Next(_marks, p.Kind == MenuSketch.Kind.Dot ? GlassTheme.Circle : GlassTheme.Quad, _newMark);
                Color c = p.OnButton ? GlassTheme.ButtonInk(Look.Theme, GlassTone.Raised, 1, true) : GlassTheme.TextDimOf(Look.Theme);
                c.a = 0.45f;
                GlassTheme.TintDot(r, c);
                r.transform.localPosition = new Vector3(p.X, p.Y, (p.OnButton ? onButton : TabletLayout.ZContent) - UIKit.DotLift);
                r.transform.localScale = new Vector3(p.W, p.H, 1f);
                break;
            }
            default:
                Write(p.Text, p.X, p.Y, TabletLayout.ZContent, p.W, p.Font, TextAlignmentOptions.Left, GlassTheme.TextDimOf(Look.Theme));
                break;
        }
    }

    private static MeshRenderer Next(Pool pool, Mesh mesh, System.Func<MeshRenderer> make)
    {
        if (pool.Used == pool.All.Count)
        {
            MeshRenderer made = make();
            pool.All.Add(made);
            pool.Filters.Add(made.GetComponent<MeshFilter>());
        }
        MeshRenderer r = pool.All[pool.Used];
        pool.Filters[pool.Used++].sharedMesh = mesh;
        r.gameObject.SetActive(true);
        return r;
    }

    private void Write(string text, float x, float y, float z, float width, float font, TextAlignmentOptions align, Color color)
    {
        if (_labelsUsed == _labels.Count)
            _labels.Add(Look.Label(_content, "", 0f, 0f, 0.01f, font, align, color));
        TextMeshPro t = _labels[_labelsUsed++];
        t.gameObject.SetActive(true);
        t.rectTransform.localPosition = new Vector3(x, y, z - UIKit.LabelLift);
        UIKit.SetLabelRect(t, new Vector2(width, font * 0.024f));
        t.fontSizeMax = font;
        t.fontSizeMin = font * 0.5f;
        t.alignment = align;
        t.color = color;
        t.SetText(text);
    }
}
