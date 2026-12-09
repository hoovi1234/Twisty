using System;
using System.Collections.Generic;
using Twisty.Config;
using Twisty.Environment;
using Twisty.Players;
using TMPro;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// Layout grid of the tablet (tablet-local metres, origin at the centre, face toward -Z) plus small UI helpers
/// shared by the header and the pages. Every page draws inside the content rectangle
/// [<see cref="Left"/>, <see cref="Right"/>] × [<see cref="ContentBottom"/>, <see cref="ContentTop"/>].
/// </summary>
internal static class TabletLayout
{
    public const float Width = 0.30f;
    public const float Height = 0.21f;
    public const float OuterRadius = 0.016f;
    public const float Pad = 0.012f;
    public const float Gap = 0.004f;

    public const float Left = -Width * 0.5f + Pad;   // -0.138
    public const float Right = Width * 0.5f - Pad;   //  0.138
    public const float InnerWidth = Right - Left;    //  0.276
    public const float Top = Height * 0.5f - Pad;    //  0.093
    public const float Bottom = -Height * 0.5f + Pad; // -0.093

    public const float HeaderH = 0.030f;
    public const float HeaderY = Top - HeaderH * 0.5f;                     // 0.078
    public const float TabsH = 0.022f;
    public const float TabsY = Top - HeaderH - 0.006f - TabsH * 0.5f;      // 0.046
    public const float ContentTop = TabsY - TabsH * 0.5f - 0.008f;         // 0.027
    public const float ContentBottom = Bottom;                             // -0.093
    public const float ContentHeight = ContentTop - ContentBottom;         // 0.120

    /// <summary>Depth of panels/labels sitting on the background (toward the viewer).</summary>
    public const float ZContent = -0.002f;
    /// <summary>Depth of buttons sitting on the background.</summary>
    public const float ZButton = -0.003f;

    public const float ButtonFont = 0.65f;

    /// <summary>
    /// Minimum text-box height per unit of font size (fontSize 1 ≈ 1 cm cap height). TMP's Ellipsis/Truncate modes
    /// also clip *vertically*, so a box shorter than the font's full line height would hide the text entirely;
    /// boxes are therefore grown to at least this, centred on the requested position (nothing is clipped visually).
    /// </summary>
    private const float MinBoxPerFont = 0.024f;

    /// <summary>Single-line label whose rect starts at <paramref name="left"/> (tablet-local) and is vertically centred on <paramref name="y"/>.
    /// Text that does not fit horizontally is cut with an ellipsis (or truncated if the font lacks the glyph).</summary>
    public static TextMeshPro Text(Transform parent, string name, float left, float y, float width, float height, float font,
        TextAlignmentOptions align, Color color, string text = "")
    {
        float h = Mathf.Max(height, font * MinBoxPerFont);
        TextMeshPro t = UIKit.Label(parent, name, new Vector3(left + width * 0.5f, y, ZContent), new Vector2(width, h),
            font, align, color, text);
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.overflowMode = ClipMode(t);
        t.richText = false;
        return t;
    }

    /// <summary>Wrapping, centred paragraph (never clipped).</summary>
    public static TextMeshPro Paragraph(Transform parent, string name, float cx, float cy, float width, float height, float font,
        Color color, string text)
    {
        TextMeshPro t = UIKit.Label(parent, name, new Vector3(cx, cy, ZContent), new Vector2(width, height), font,
            TextAlignmentOptions.Center, color, text);
        t.textWrappingMode = TextWrappingModes.Normal;
        t.overflowMode = TextOverflowModes.Overflow;
        t.richText = false;
        return t;
    }

    private static TMP_FontAsset? _clipFont;
    private static TextOverflowModes _clipMode = TextOverflowModes.Truncate;

    /// <summary>Ellipsis when the font (or its fallbacks) has U+2026, otherwise plain truncation. Cached per font.</summary>
    internal static TextOverflowModes ClipModeFor(TextMeshPro t) => ClipMode(t);

    private static TextOverflowModes ClipMode(TextMeshPro t)
    {
        TMP_FontAsset? font = t.font;
        if (font == null)
            return TextOverflowModes.Truncate;
        if (!ReferenceEquals(font, _clipFont))
        {
            _clipFont = font;
            bool has;
            try
            {
                has = font.HasCharacter('\u2026', true);
            }
            catch
            {
                has = false;
            }
            _clipMode = has ? TextOverflowModes.Ellipsis : TextOverflowModes.Truncate;
        }
        return _clipMode;
    }

    public static GlassButton Button(Transform parent, string name, string label, float cx, float cy, float w, float h,
        Action onPress, float font = ButtonFont, GlassTone tone = GlassTone.Raised)
    {
        return GlassButton.Create(parent, name, label, new Vector3(cx, cy, ZButton), new Vector2(w, h), onPress, tone, font);
    }

    public static Renderer? DotRenderer(GameObject dot)
    {
        var r = dot.GetComponent<Renderer>();
        return r != null ? r : dot.GetComponentInChildren<Renderer>(true);
    }

    public static void SetDotColor(Renderer? r, Color c)
    {
        if (r == null)
            return;
        GlassTheme.TintDot(r, c);
    }

    public static void SetColor(TextMeshPro t, Color c)
    {
        if (t.color != c)
            t.color = c;
    }

    public static void SetActive(GameObject go, bool active)
    {
        if (go.activeSelf != active)
            go.SetActive(active);
    }

    /// <summary>Writes an integer, or "--" when unknown (negative). No allocations.</summary>
    public static void SetInt(TextMeshPro t, int value)
    {
        if (value < 0)
            t.SetText("--");
        else
            t.SetText("{0}", value);
    }

    public static Color FpsColor(int fps)
    {
        if (fps < 0)
            return GlassTheme.TextDim;
        if (fps >= GlassTheme.FpsAmberBelow)
            return GlassTheme.Good;
        return fps >= GlassTheme.FpsRedBelow ? GlassTheme.Warn : GlassTheme.Bad;
    }

    public static Color SeverityColor(Severity s) => s switch
    {
        Severity.Likely => GlassTheme.Bad,
        Severity.Suspicious => GlassTheme.Warn,
        Severity.Info => GlassTheme.Info,
        _ => GlassTheme.Good,
    };

    public static GlassTone SeverityTone(Severity s) => s switch
    {
        Severity.Likely => GlassTone.Danger,
        Severity.Suspicious => GlassTone.Warn,
        _ => GlassTone.Raised,
    };

    public static string SeverityLabel(Severity s) => s switch
    {
        Severity.Likely => "LIKELY CHEATING",
        Severity.Suspicious => "SUSPICIOUS",
        Severity.Info => "INFO ONLY",
        _ => "CLEAN",
    };

    public static Color Opaque(Color c) => new(c.r, c.g, c.b, 1f);
}

/// <summary>Base class for a tablet page: a root object toggled by the tab row and a cheap, cached refresh.</summary>
internal abstract class TabletPage
{
    protected readonly TabletController Owner;
    protected readonly GameObject Root;
    protected readonly Transform RootT;

    protected TabletPage(TabletController owner, Transform parent, string name)
    {
        Owner = owner;
        Root = new GameObject(name);
        RootT = Root.transform;
        RootT.SetParent(parent, false);
    }

    public void SetVisible(bool visible) => TabletLayout.SetActive(Root, visible);

    /// <summary>Update displayed values. <paramref name="force"/> = rewrite everything; otherwise only changed values.</summary>
    public abstract void Refresh(bool force);
}

// =============================================================================================================
// PLAYERS
// =============================================================================================================

/// <summary>Two columns × five rows of player buttons (room maximum is 10).</summary>
internal sealed class PlayersPage : TabletPage
{
    private const int Columns = 2;
    private const int RowsPerColumn = 5;
    private const int MaxRows = Columns * RowsPerColumn;
    private const float ColumnGap = 0.006f;

    private readonly Row[] _rows = new Row[MaxRows];
    private readonly TextMeshPro _empty;
    private int _emptyState = -1; // 0 hidden, 1 not in room, 2 alone

    public PlayersPage(TabletController owner, Transform parent) : base(owner, parent, "PlayersPage")
    {
        float colW = (TabletLayout.InnerWidth - ColumnGap) / Columns;
        float rowH = (TabletLayout.ContentHeight - TabletLayout.Gap * (RowsPerColumn - 1)) / RowsPerColumn;

        for (int i = 0; i < MaxRows; i++)
        {
            int col = i / RowsPerColumn;
            int line = i % RowsPerColumn;
            float cx = TabletLayout.Left + colW * 0.5f + col * (colW + ColumnGap);
            float cy = TabletLayout.ContentTop - rowH * 0.5f - line * (rowH + TabletLayout.Gap);
            _rows[i] = new Row(this, RootT, i, cx, cy, colW, rowH);
        }

        _empty = TabletLayout.Paragraph(RootT, "Empty", 0f, (TabletLayout.ContentTop + TabletLayout.ContentBottom) * 0.5f,
            0.22f, 0.03f, 0.8f, GlassTheme.TextDim, "");
        _empty.gameObject.SetActive(false);
    }

    public override void Refresh(bool force)
    {
        PlayerTracker? tracker = PlayerTracker.Instance;
        IReadOnlyList<PlayerInfo>? players = tracker?.Players;
        int count = players != null ? Mathf.Min(players.Count, MaxRows) : 0;
        PlayerInfo? selected = tracker?.Selected;

        for (int i = 0; i < MaxRows; i++)
            _rows[i].Bind(i < count ? players![i] : null, selected, force);

        int state = 0;
        if (count == 0)
        {
            bool inRoom = tracker != null && !string.IsNullOrEmpty(tracker.RoomCode);
            state = inRoom ? 2 : 1;
        }
        if (force || state != _emptyState)
        {
            _emptyState = state;
            TabletLayout.SetActive(_empty.gameObject, state != 0);
            if (state == 1)
                _empty.SetText("Not in a room");
            else if (state == 2)
                _empty.SetText("No other players");
        }
    }

    private void OnRowPressed(int index)
    {
        PlayerInfo? info = _rows[index].Bound;
        PlayerTracker? tracker = PlayerTracker.Instance;
        if (info == null || tracker == null)
            return;
        tracker.Selected = info;
        Owner.ShowPage(TabletController.Page.Inspect);
    }

    private sealed class Row
    {
        private readonly GlassButton _button;
        private readonly GameObject _go;
        private readonly Renderer? _swatch;
        private readonly TextMeshPro _name;
        private readonly TextMeshPro _platform;
        private readonly TextMeshPro _fps;
        private readonly GameObject _badge;
        private readonly Renderer? _badgeR;

        public PlayerInfo? Bound { get; private set; }
        private int _version = int.MinValue;
        private string? _nameShown;
        private string? _platformShown;
        private int _fpsShown = int.MinValue;
        private bool _selected;
        private Color _swatchColor = new(-1f, -1f, -1f, -1f);
        private Severity _severity = (Severity)(-1);

        public Row(PlayersPage page, Transform parent, int index, float cx, float cy, float w, float h)
        {
            _button = TabletLayout.Button(parent, "Row" + index, "", cx, cy, w, h, () => page.OnRowPressed(index));
            _go = _button.gameObject;
            Transform t = _button.Content != null ? _button.Content : _go.transform;

            // Row-local layout (x from -w/2 to +w/2):
            //   [swatch]  NAME                 FPS [badge]
            //             platform
            float l = -w * 0.5f;
            float r = w * 0.5f;
            const float swatchD = 0.009f;
            const float badgeD = 0.006f;
            const float fpsW = 0.024f;
            const float inset = 0.006f;

            var swatch = UIKit.Dot(t, "Swatch", new Vector3(l + inset + swatchD * 0.5f, 0f, TabletLayout.ZContent), swatchD, Color.white);
            _swatch = TabletLayout.DotRenderer(swatch);

            float badgeX = r - inset - badgeD * 0.5f;
            _badge = UIKit.Dot(t, "Badge", new Vector3(badgeX, 0f, TabletLayout.ZContent), badgeD, GlassTheme.Good);
            _badgeR = TabletLayout.DotRenderer(_badge);

            float fpsLeft = badgeX - badgeD * 0.5f - 0.004f - fpsW;
            float nameLeft = l + inset + swatchD + 0.005f;
            float nameW = fpsLeft - 0.004f - nameLeft;

            _name = TabletLayout.Text(t, "Name", nameLeft, h * 0.17f, nameW, h * 0.45f, 0.62f, TextAlignmentOptions.Left, GlassTheme.Text);
            _platform = TabletLayout.Text(t, "Platform", nameLeft, -h * 0.26f, nameW, h * 0.34f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim);
            _fps = TabletLayout.Text(t, "Fps", fpsLeft, 0f, fpsW, h * 0.8f, 0.8f, TextAlignmentOptions.Right, GlassTheme.TextDim);

            _go.SetActive(false);
        }

        public void Bind(PlayerInfo? info, PlayerInfo? selected, bool force)
        {
            if (info == null)
            {
                Bound = null;
                TabletLayout.SetActive(_go, false);
                return;
            }

            TabletLayout.SetActive(_go, true);
            bool rebind = force || !ReferenceEquals(info, Bound);
            if (rebind)
            {
                _nameShown = null;
                _platformShown = null;
                _fpsShown = int.MinValue;
            }
            Bound = info;

            if (rebind || info.Version != _version)
            {
                _version = info.Version;
                // Version also bumps for values this row does not show; only rewrite text that really changed.
                string name = info.DisplayName.Length > 0 ? info.DisplayName : "...";
                if (!string.Equals(name, _nameShown, StringComparison.Ordinal))
                {
                    _nameShown = name;
                    _name.SetText(name);
                }
                string platform = info.Platform.Short;
                if (!string.Equals(platform, _platformShown, StringComparison.Ordinal))
                {
                    _platformShown = platform;
                    _platform.SetText(platform);
                }

                int fps = info.HasPacket ? info.Fps : -1;
                if (fps != _fpsShown)
                {
                    _fpsShown = fps;
                    TabletLayout.SetInt(_fps, fps);
                }
                TabletLayout.SetColor(_fps, TabletLayout.FpsColor(fps));

                Color c = TabletLayout.Opaque(info.PlayerColor);
                if (rebind || c != _swatchColor)
                {
                    _swatchColor = c;
                    TabletLayout.SetDotColor(_swatch, c);
                }

                if (rebind || info.Level != _severity)
                {
                    _severity = info.Level;
                    bool flagged = info.Level != Severity.Clean;
                    TabletLayout.SetActive(_badge, flagged);
                    if (flagged)
                        TabletLayout.SetDotColor(_badgeR, TabletLayout.SeverityColor(info.Level));
                    _button.SetTone(TabletLayout.SeverityTone(info.Level));
                }
            }

            bool isSelected = ReferenceEquals(info, selected);
            if (rebind || isSelected != _selected)
            {
                _selected = isSelected;
                _button.Toggled = isSelected;
            }
        }
    }
}

// =============================================================================================================
// INSPECT
// =============================================================================================================

/// <summary>Details of <see cref="PlayerTracker.Selected"/>: identity, platform, frame stats and active flags.</summary>
internal sealed class InspectPage : TabletPage
{
    private const int FlagLines = 4;

    /// <summary>Flags in display order: most severe first.</summary>
    private static readonly Suspicion[] DisplayOrder =
    {
        Suspicion.BannableFps, Suspicion.ZeroFps, Suspicion.NonVanillaPacket, Suspicion.GameReport,
        Suspicion.LowFps, Suspicion.FpsMismatch, Suspicion.Teleport, Suspicion.Speed, Suspicion.LongArms, Suspicion.FarTag,
        Suspicion.ModProperties, Suspicion.BadName, Suspicion.NoUserId,
    };

    private readonly GameObject _filled;
    private readonly GameObject _emptyGroup;

    private readonly Renderer? _swatch;
    private readonly TextMeshPro _name;
    private readonly TextMeshPro _master;
    private readonly GlassButton _laser;
    private readonly GlassButton _emptyLaser;

    private readonly TextMeshPro _platform;
    private readonly TextMeshPro _fpsNow;
    private readonly TextMeshPro _fpsAvg;
    private readonly TextMeshPro _fpsMin;
    private readonly TextMeshPro _ping;
    private readonly TextMeshPro _source;

    private readonly TextMeshPro _severity;
    private readonly TextMeshPro _score;
    private readonly TextMeshPro _flagCount;

    private readonly GameObject[] _lineGo = new GameObject[FlagLines];
    private readonly Renderer?[] _lineDot = new Renderer?[FlagLines];
    private readonly TextMeshPro[] _lineName = new TextMeshPro[FlagLines];
    private readonly TextMeshPro[] _lineReason = new TextMeshPro[FlagLines];

    private PlayerInfo? _bound;
    private int _version = int.MinValue;
    private int _mode = -1; // 0 empty, 1 filled
    private bool _laserShown;

    public InspectPage(TabletController owner, Transform parent) : base(owner, parent, "InspectPage")
    {
        const float L = TabletLayout.Left;
        const float R = TabletLayout.Right;
        const float G = TabletLayout.Gap;

        // ---- filled state ----
        _filled = new GameObject("Filled");
        Transform f = _filled.transform;
        f.SetParent(RootT, false);

        // Name row.
        const float nameH = 0.020f;
        float nameY = TabletLayout.ContentTop - nameH * 0.5f;
        var swatch = UIKit.Dot(f, "Swatch", new Vector3(L + 0.007f, nameY, TabletLayout.ZContent), 0.012f, Color.white);
        _swatch = TabletLayout.DotRenderer(swatch);

        const float btnW = 0.046f;
        const float btnH = 0.018f;
        float laserX = R - btnW * 0.5f;
        float clearX = laserX - btnW - G;
        _laser = TabletLayout.Button(f, "Laser", "LASER", laserX, nameY, btnW, btnH, TabletController.ToggleLaser, 0.6f);
        TabletLayout.Button(f, "Clear", "CLEAR", clearX, nameY, btnW, btnH, OnClear, 0.6f);

        float masterRight = clearX - btnW * 0.5f - 0.005f;
        const float masterW = 0.036f;
        _master = TabletLayout.Text(f, "Master", masterRight - masterW, nameY, masterW, 0.010f, 0.5f,
            TextAlignmentOptions.Right, GlassTheme.Info, "MASTER");
        float nameLeft = L + 0.017f;
        _name = TabletLayout.Text(f, "Name", nameLeft, nameY, masterRight - masterW - 0.004f - nameLeft, nameH, 0.95f,
            TextAlignmentOptions.Left, GlassTheme.Text);

        // Stat cells.
        const float cellH = 0.026f;
        float cellY = nameY - nameH * 0.5f - G - cellH * 0.5f;
        const float platW = 0.090f;
        float statW = (TabletLayout.InnerWidth - platW - G * 4f) / 4f;
        float x = L;
        _platform = StatCell(f, "Platform", "PLATFORM", x, cellY, platW, cellH);
        x += platW + G;
        _fpsNow = StatCell(f, "FpsNow", "FPS NOW", x, cellY, statW, cellH);
        x += statW + G;
        _fpsAvg = StatCell(f, "FpsAvg", "FPS AVG", x, cellY, statW, cellH);
        x += statW + G;
        _fpsMin = StatCell(f, "FpsMin", "MIN 10S", x, cellY, statW, cellH);
        x += statW + G;
        _ping = StatCell(f, "Ping", "PING MS", x, cellY, statW, cellH);

        // Platform source.
        float sourceY = cellY - cellH * 0.5f - 0.007f;
        const float captionW = 0.05f;
        TabletLayout.Text(f, "SourceCaption", L, sourceY, captionW, 0.008f, 0.5f, TextAlignmentOptions.Left,
            GlassTheme.TextDim, "DETECTED VIA");
        _source = TabletLayout.Text(f, "Source", L + captionW + 0.002f, sourceY, TabletLayout.InnerWidth - captionW - 0.002f,
            0.008f, 0.5f, TextAlignmentOptions.Left, GlassTheme.Text);

        // Severity summary.
        float sevY = sourceY - 0.012f;
        _severity = TabletLayout.Text(f, "Severity", L, sevY, 0.09f, 0.010f, 0.58f, TextAlignmentOptions.Left, GlassTheme.Good);
        _score = TabletLayout.Text(f, "Score", L + 0.092f, sevY, 0.06f, 0.010f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim);
        _flagCount = TabletLayout.Text(f, "FlagCount", R - 0.08f, sevY, 0.08f, 0.010f, 0.5f, TextAlignmentOptions.Right, GlassTheme.TextDim);

        // Flag lines.
        float lineTop = sevY - 0.010f;
        float pitch = (lineTop - TabletLayout.ContentBottom - 0.002f) / FlagLines;
        const float lineNameW = 0.066f;
        for (int i = 0; i < FlagLines; i++)
        {
            float ly = lineTop - pitch * (i + 0.5f);
            var go = new GameObject("Flag" + i);
            go.transform.SetParent(f, false);
            _lineGo[i] = go;
            Transform lt = go.transform;
            var dot = UIKit.Dot(lt, "Dot", new Vector3(L + 0.0035f, ly, TabletLayout.ZContent), 0.005f, GlassTheme.Warn);
            _lineDot[i] = TabletLayout.DotRenderer(dot);
            _lineName[i] = TabletLayout.Text(lt, "Name", L + 0.009f, ly, lineNameW, pitch, 0.55f, TextAlignmentOptions.Left, GlassTheme.Warn);
            _lineReason[i] = TabletLayout.Text(lt, "Reason", L + 0.009f + lineNameW + 0.003f, ly,
                TabletLayout.InnerWidth - 0.012f - lineNameW, pitch, 0.55f, TextAlignmentOptions.Left, GlassTheme.Text);
        }

        // ---- empty state ----
        _emptyGroup = new GameObject("Empty");
        Transform e = _emptyGroup.transform;
        e.SetParent(RootT, false);
        float midY = (TabletLayout.ContentTop + TabletLayout.ContentBottom) * 0.5f;
        TabletLayout.Paragraph(e, "Message", 0f, midY + 0.014f, 0.23f, 0.04f, 0.68f, GlassTheme.TextDim,
            "Aim the laser at a player and pull the trigger, or pick one from PLAYERS.");
        _emptyLaser = TabletLayout.Button(e, "Laser", "LASER", 0f, midY - 0.026f, 0.09f, 0.022f, TabletController.ToggleLaser, 0.75f);

        _filled.SetActive(false);
        _emptyGroup.SetActive(true);
    }

    private static TextMeshPro StatCell(Transform parent, string name, string caption, float left, float cy, float w, float h)
    {
        var cell = UIKit.Panel(parent, name, new Vector3(left + w * 0.5f, cy, TabletLayout.ZContent), new Vector2(w, h),
            GlassTone.Raised, 0.006f);
        Transform t = cell.transform;
        // Children are relative to the cell centre; keep them just in front of it.
        TabletLayout.Text(t, "Caption", -w * 0.5f + 0.004f, h * 0.5f - 0.0065f, w - 0.008f, 0.007f, 0.5f,
            TextAlignmentOptions.Left, GlassTheme.TextDim, caption);
        return TabletLayout.Text(t, "Value", -w * 0.5f + 0.004f, -0.0035f, w - 0.008f, 0.013f, 0.78f,
            TextAlignmentOptions.Left, GlassTheme.Text);
    }

    private void OnClear()
    {
        PlayerTracker? tracker = PlayerTracker.Instance;
        if (tracker != null)
            tracker.Selected = null;
        Owner.RefreshNow(force: true);
    }

    public override void Refresh(bool force)
    {
        bool laser = TabletController.LaserEnabled;
        if (force || laser != _laserShown)
        {
            _laserShown = laser;
            _laser.Toggled = laser;
            _emptyLaser.Toggled = laser;
        }

        PlayerInfo? info = PlayerTracker.Instance?.Selected;
        int mode = info != null ? 1 : 0;
        if (force || mode != _mode)
        {
            _mode = mode;
            TabletLayout.SetActive(_filled, mode == 1);
            TabletLayout.SetActive(_emptyGroup, mode == 0);
            force = true;
        }
        if (info == null)
        {
            _bound = null;
            return;
        }

        if (!force && ReferenceEquals(info, _bound) && info.Version == _version)
            return;
        _bound = info;
        _version = info.Version;

        TabletLayout.SetDotColor(_swatch, TabletLayout.Opaque(info.PlayerColor));
        _name.SetText(info.DisplayName.Length > 0 ? info.DisplayName : "...");
        TabletLayout.SetActive(_master.gameObject, info.IsMaster);

        _platform.SetText(info.Platform.Short);
        string src = info.Platform.Source;
        _source.SetText(string.IsNullOrEmpty(src) ? "pending" : src);

        int fps = info.HasPacket ? info.Fps : -1;
        SetFps(_fpsNow, fps);
        SetFps(_fpsAvg, info.HasPacket ? info.AvgFps : -1);
        SetFps(_fpsMin, info.HasPacket ? info.MinFps : -1);
        TabletLayout.SetInt(_ping, info.HasPacket ? info.Ping : -1);

        Severity level = info.Level;
        _severity.SetText(TabletLayout.SeverityLabel(level));
        TabletLayout.SetColor(_severity, TabletLayout.SeverityColor(level));
        _score.SetText("SCORE {0}", info.Score);

        int total = 0;
        int line = 0;
        Suspicion flags = info.Flags;
        for (int i = 0; i < DisplayOrder.Length; i++)
        {
            Suspicion flag = DisplayOrder[i];
            if ((flags & flag) == 0)
                continue;
            total++;
            if (line >= FlagLines)
                continue;
            Color c = TabletLayout.SeverityColor(SuspicionInfo.SeverityOf(flag));
            TabletLayout.SetActive(_lineGo[line], true);
            TabletLayout.SetDotColor(_lineDot[line], c);
            _lineName[line].SetText(SuspicionInfo.Label(flag));
            TabletLayout.SetColor(_lineName[line], c);
            string reason = info.GetReason(flag);
            _lineReason[line].SetText(string.IsNullOrEmpty(reason) ? "-" : reason);
            TabletLayout.SetColor(_lineReason[line], GlassTheme.Text);
            line++;
        }

        if (total == 0)
        {
            TabletLayout.SetActive(_lineGo[0], true);
            TabletLayout.SetDotColor(_lineDot[0], GlassTheme.Good);
            _lineName[0].SetText("ALL CLEAR");
            TabletLayout.SetColor(_lineName[0], GlassTheme.Good);
            _lineReason[0].SetText(info.HasPacket ? "No suspicious signals so far." : "Waiting for data from this player.");
            TabletLayout.SetColor(_lineReason[0], GlassTheme.TextDim);
            line = 1;
        }
        for (int i = line; i < FlagLines; i++)
            TabletLayout.SetActive(_lineGo[i], false);

        if (total == 0)
            _flagCount.SetText("NO FLAGS");
        else if (total == 1)
            _flagCount.SetText("1 FLAG");
        else if (total > FlagLines)
            _flagCount.SetText("{0} FLAGS ({1} SHOWN)", total, FlagLines);
        else
            _flagCount.SetText("{0} FLAGS", total);
    }

    private static void SetFps(TextMeshPro t, int fps)
    {
        TabletLayout.SetInt(t, fps);
        TabletLayout.SetColor(t, TabletLayout.FpsColor(fps));
    }
}

// =============================================================================================================
// WORLD
// =============================================================================================================

/// <summary>Client-side time of day and weather overrides.</summary>
internal sealed class WorldPage : TabletPage
{
    private readonly TextMeshPro _timeValue;
    private readonly GlassButton _forceTime;
    private readonly GlassButton _clear;
    private readonly GlassButton _rain;
    private readonly GlassButton _forceWeather;
    private readonly TextMeshPro _nowTime;
    private readonly TextMeshPro _nowWeather;

    private int _shownIndex = int.MinValue;
    private int _shownFlags = -1;
    private string? _shownNowTime;
    private string? _shownNowWeather;
    private int _shownAvailable = -1;

    public WorldPage(TabletController owner, Transform parent) : base(owner, parent, "WorldPage")
    {
        const float L = TabletLayout.Left;
        const float R = TabletLayout.Right;
        const float G = TabletLayout.Gap;
        const float rowH = 0.022f;
        const float toggleW = 0.090f;
        const float arrowW = 0.026f;
        float groupRight = R - toggleW - 0.010f; // left control group ends here; toggles sit on the right
        float toggleX = R - toggleW * 0.5f;

        // TIME OF DAY
        float capY = TabletLayout.ContentTop - 0.005f;
        TabletLayout.Text(RootT, "TimeCaption", L, capY, 0.12f, 0.010f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim, "TIME OF DAY");
        float timeY = capY - 0.005f - rowH * 0.5f - 0.002f;
        TabletLayout.Button(RootT, "Prev", "<", L + arrowW * 0.5f, timeY, arrowW, rowH, () => StepTime(-1), 0.9f);
        TabletLayout.Button(RootT, "Next", ">", groupRight - arrowW * 0.5f, timeY, arrowW, rowH, () => StepTime(+1), 0.9f);
        float valueLeft = L + arrowW + G;
        float valueW = groupRight - arrowW - G - valueLeft;
        var valuePanel = UIKit.Panel(RootT, "TimeValue", new Vector3(valueLeft + valueW * 0.5f, timeY, TabletLayout.ZContent),
            new Vector2(valueW, rowH), GlassTone.Dark, 0.008f);
        _timeValue = TabletLayout.Text(valuePanel.transform, "Label", -valueW * 0.5f + 0.004f, 0f, valueW - 0.008f, rowH, 0.75f,
            TextAlignmentOptions.Center, GlassTheme.Text);
        _forceTime = TabletLayout.Button(RootT, "ForceTime", "FORCE TIME", toggleX, timeY, toggleW, rowH, ToggleForceTime, 0.6f);

        // WEATHER
        float wCapY = timeY - rowH * 0.5f - 0.009f;
        TabletLayout.Text(RootT, "WeatherCaption", L, wCapY, 0.12f, 0.010f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim, "WEATHER");
        float weatherY = wCapY - 0.005f - rowH * 0.5f - 0.002f;
        const float segGap = 0.002f;
        float segW = (groupRight - L - segGap) * 0.5f;
        _clear = TabletLayout.Button(RootT, "Clear", "CLEAR", L + segW * 0.5f, weatherY, segW, rowH, () => SetRain(false), 0.65f);
        _rain = TabletLayout.Button(RootT, "Rain", "RAIN", groupRight - segW * 0.5f, weatherY, segW, rowH, () => SetRain(true), 0.65f);
        _forceWeather = TabletLayout.Button(RootT, "ForceWeather", "FORCE WEATHER", toggleX, weatherY, toggleW, rowH, ToggleForceWeather, 0.6f);

        // Status strip: what the game is showing right now.
        const float stripH = 0.022f;
        float stripY = TabletLayout.ContentBottom + stripH * 0.5f + 0.004f;
        var strip = UIKit.Panel(RootT, "Status", new Vector3(0f, stripY, TabletLayout.ZContent),
            new Vector2(TabletLayout.InnerWidth, stripH), GlassTone.Dark, 0.008f);
        Transform s = strip.transform;
        float half = TabletLayout.InnerWidth * 0.5f;
        TabletLayout.Text(s, "NowCaption", -half + 0.008f, 0f, 0.028f, 0.010f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim, "NOW");
        _nowTime = TabletLayout.Text(s, "NowTime", -half + 0.038f, 0f, 0.095f, stripH, 0.65f, TextAlignmentOptions.Left, GlassTheme.Text);
        TabletLayout.Text(s, "SkyCaption", 0.004f, 0f, 0.028f, 0.010f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim, "SKY");
        _nowWeather = TabletLayout.Text(s, "NowWeather", 0.034f, 0f, half - 0.042f, stripH, 0.65f, TextAlignmentOptions.Left, GlassTheme.Text);
    }

    private void StepTime(int delta)
    {
        int count = Mathf.Max(1, EnvironmentController.TimeSlotCount);
        int next = ((EnvironmentController.TimeIndex + delta) % count + count) % count;
        EnvironmentController.TimeIndex = next;
        // Choosing a time implies wanting it applied.
        if (!EnvironmentController.ForceTime)
            EnvironmentController.ForceTime = true;
        Owner.RefreshNow(force: false);
    }

    private void ToggleForceTime()
    {
        EnvironmentController.ForceTime = !EnvironmentController.ForceTime;
        Owner.RefreshNow(force: false);
    }

    private void SetRain(bool rain)
    {
        EnvironmentController.Rain = rain;
        if (!EnvironmentController.ForceWeather)
            EnvironmentController.ForceWeather = true;
        Owner.RefreshNow(force: false);
    }

    private void ToggleForceWeather()
    {
        EnvironmentController.ForceWeather = !EnvironmentController.ForceWeather;
        Owner.RefreshNow(force: false);
    }

    public override void Refresh(bool force)
    {
        int index = EnvironmentController.TimeIndex;
        if (force || index != _shownIndex)
        {
            _shownIndex = index;
            _timeValue.SetText(EnvironmentController.TimeSlotName(index));
        }

        bool forceTime = EnvironmentController.ForceTime;
        bool forceWeather = EnvironmentController.ForceWeather;
        bool rain = EnvironmentController.Rain;
        int flags = (forceTime ? 1 : 0) | (forceWeather ? 2 : 0) | (rain ? 4 : 0);
        if (force || flags != _shownFlags)
        {
            _shownFlags = flags;
            _forceTime.Toggled = forceTime;
            _forceWeather.Toggled = forceWeather;
            _clear.Toggled = !rain;
            _rain.Toggled = rain;
            TabletLayout.SetColor(_timeValue, forceTime ? GlassTheme.Text : GlassTheme.TextDim);
        }

        bool available = EnvironmentController.Available;
        int avail = available ? 1 : 0;
        if (!available)
        {
            if (force || avail != _shownAvailable)
            {
                _shownAvailable = avail;
                _shownNowTime = null;
                _shownNowWeather = null;
                _nowTime.SetText("Not available here");
                TabletLayout.SetColor(_nowTime, GlassTheme.TextDim);
                _nowWeather.SetText("--");
            }
            return;
        }

        if (avail != _shownAvailable)
        {
            _shownAvailable = avail;
            TabletLayout.SetColor(_nowTime, GlassTheme.Text);
            force = true;
        }

        string now = EnvironmentController.CurrentTimeLabel;
        if (force || !string.Equals(now, _shownNowTime, StringComparison.Ordinal))
        {
            _shownNowTime = now;
            _nowTime.SetText(now);
        }

        string sky = EnvironmentController.CurrentWeatherLabel;
        if (force || !string.Equals(sky, _shownNowWeather, StringComparison.Ordinal))
        {
            _shownNowWeather = sky;
            _nowWeather.SetText(sky);
        }
    }
}

// =============================================================================================================
// SETTINGS
// =============================================================================================================

/// <summary>Persisted preferences (BepInEx config, saved on change).</summary>
internal sealed class SettingsPage : TabletPage
{
    private const int FpsMin = 32, FpsMax = 120, FpsStep = 4;
    private const float SizeMin = 0.8f, SizeMax = 1.5f, SizeStep = 0.1f;

    private readonly Toggle[] _toggles;
    private readonly TextMeshPro _fpsValue;
    private readonly TextMeshPro _sizeValue;
    private int _shownFps = int.MinValue;
    private float _shownSize = float.NaN;

    public SettingsPage(TabletController owner, Transform parent) : base(owner, parent, "SettingsPage")
    {
        const float L = TabletLayout.Left;
        const float G = TabletLayout.Gap;
        const int cols = 3;
        const float btnH = 0.022f;
        float btnW = (TabletLayout.InnerWidth - G * (cols - 1)) / cols;

        _toggles = new[]
        {
            new Toggle("NAMETAGS", () => Settings.NametagsEnabled),
            new Toggle("SHOW FPS", () => Settings.NametagShowFps),
            new Toggle("SHOW PLATFORM", () => Settings.NametagShowPlatform),
            new Toggle("SHOW FLAGS", () => Settings.NametagShowFlags),
            new Toggle("HAPTICS", () => Settings.HapticsEnabled),
            new Toggle("MOD-PROPS FLAG", () => Settings.FlagUnknownProperties),
        };

        float top = TabletLayout.ContentTop - btnH * 0.5f;
        for (int i = 0; i < _toggles.Length; i++)
        {
            int col = i % cols;
            int row = i / cols;
            float cx = L + btnW * 0.5f + col * (btnW + G);
            float cy = top - row * (btnH + G);
            Toggle toggle = _toggles[i];
            toggle.Button = TabletLayout.Button(RootT, "Toggle" + i, toggle.Label, cx, cy, btnW, btnH, () =>
            {
                ConfigEntryFlip(toggle);
                Owner.RefreshNow(force: false);
            }, 0.6f);
        }

        // Steppers.
        float capY = top - 2f * (btnH + G) - 0.004f;
        float stepY = capY - 0.005f - btnH * 0.5f - 0.002f;
        float halfW = (TabletLayout.InnerWidth - 0.010f) * 0.5f;
        _fpsValue = Stepper(RootT, "LowFps", "LOW-FPS THRESHOLD", L, capY, stepY, halfW, btnH, () => StepFps(-1), () => StepFps(+1));
        _sizeValue = Stepper(RootT, "Size", "TABLET SIZE", L + halfW + 0.010f, capY, stepY, halfW, btnH, () => StepSize(-1), () => StepSize(+1));

        // Controls hint.
        TabletLayout.Text(RootT, "Hint", L, TabletLayout.ContentBottom + 0.006f, TabletLayout.InnerWidth, 0.010f, 0.5f,
            TextAlignmentOptions.Center, GlassTheme.TextDim, "Y / B: open or close tablet     |     laser + trigger: select player");
    }

    private static TextMeshPro Stepper(Transform parent, string name, string caption, float left, float capY, float y, float w, float h,
        Action minus, Action plus)
    {
        const float btnW = 0.026f;
        const float g = TabletLayout.Gap;
        TabletLayout.Text(parent, name + "Caption", left, capY, w, 0.010f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim, caption);
        TabletLayout.Button(parent, name + "Minus", "-", left + btnW * 0.5f, y, btnW, h, minus, 1.0f);
        TabletLayout.Button(parent, name + "Plus", "+", left + w - btnW * 0.5f, y, btnW, h, plus, 1.0f);
        float valueW = w - 2f * (btnW + g);
        var panel = UIKit.Panel(parent, name + "Value", new Vector3(left + w * 0.5f, y, TabletLayout.ZContent), new Vector2(valueW, h),
            GlassTone.Dark, 0.008f);
        return TabletLayout.Text(panel.transform, "Label", -valueW * 0.5f + 0.004f, 0f, valueW - 0.008f, h, 0.8f,
            TextAlignmentOptions.Center, GlassTheme.Text);
    }

    private static void ConfigEntryFlip(Toggle toggle)
    {
        var entry = toggle.Entry();
        if (entry != null)
            entry.Value = !entry.Value;
    }

    private void StepFps(int dir)
    {
        var entry = Settings.LowFpsThreshold;
        if (entry == null)
            return;
        int v = entry.Value;
        // Snap to the step grid first so odd hand-edited values land on clean numbers.
        int snapped = dir > 0 ? (v / FpsStep + 1) * FpsStep : ((v + FpsStep - 1) / FpsStep - 1) * FpsStep;
        entry.Value = Mathf.Clamp(snapped, FpsMin, FpsMax);
        Owner.RefreshNow(force: false);
    }

    private void StepSize(int dir)
    {
        var entry = Settings.TabletScale;
        if (entry == null)
            return;
        float v = Mathf.Round(entry.Value / SizeStep) * SizeStep + dir * SizeStep;
        entry.Value = Mathf.Clamp(Mathf.Round(v * 10f) / 10f, SizeMin, SizeMax);
        Owner.RefreshNow(force: false);
    }

    public override void Refresh(bool force)
    {
        for (int i = 0; i < _toggles.Length; i++)
            _toggles[i].Refresh(force);

        int fps = Settings.LowFpsThreshold != null ? Settings.LowFpsThreshold.Value : -1;
        if (force || fps != _shownFps)
        {
            _shownFps = fps;
            if (fps < 0)
                _fpsValue.SetText("--");
            else
                _fpsValue.SetText("< {0} FPS", fps);
        }

        float size = Settings.TabletScale != null ? Settings.TabletScale.Value : 1f;
        if (force || !Mathf.Approximately(size, _shownSize))
        {
            _shownSize = size;
            _sizeValue.SetText("{0}%", Mathf.Round(size * 100f));
        }
    }

    private sealed class Toggle
    {
        public readonly string Label;
        public readonly Func<BepInEx.Configuration.ConfigEntry<bool>?> Entry;
        public GlassButton? Button;
        private int _shown = -1;

        public Toggle(string label, Func<BepInEx.Configuration.ConfigEntry<bool>?> entry)
        {
            Label = label;
            Entry = entry;
        }

        public void Refresh(bool force)
        {
            if (Button == null)
                return;
            var entry = Entry();
            int v = entry != null && entry.Value ? 1 : 0;
            if (force || v != _shown)
            {
                _shown = v;
                Button.Toggled = v == 1;
            }
        }
    }
}
