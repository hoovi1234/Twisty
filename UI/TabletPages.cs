using System;
using System.Collections.Generic;
using Twisty.Ai;
using Twisty.Config;
using Twisty.Environment;
using Twisty.Media;
using Twisty.Network;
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

    // Sakuraa and Wood: the tabs move to a strip of icons beside the menu, the pages move up into the tab row's place, and the
    // page's name goes along the bottom.
    public const float RailGap = 0.006f;
    public const float RailW = 0.030f;
    public const float RailX = Width * 0.5f + RailGap + RailW * 0.5f;
    /// <summary>How far the strip reaches past the menu's right edge.</summary>
    public const float RailReach = RailGap + RailW;
    public const float FlatPageLift = 0.028f;
    public const float FlatTitleY = -0.084f;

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

    /// <summary>
    /// Lets a button's label shrink to fit its width, down to <paramref name="min"/> (TMP auto-size, which only works
    /// when the text changes). For labels that may not fit at the size asked for, e.g. game mode names.
    /// </summary>
    public static GlassButton Fit(GlassButton button, float min = 0.35f)
    {
        TextMeshPro? t = button.Text;
        if (t != null)
        {
            t.fontSizeMax = t.fontSize;
            t.fontSizeMin = Mathf.Min(min, t.fontSize);
            t.enableAutoSizing = true;
        }
        return button;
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

    /// <summary>The page root, which the menu slides and scales when the page comes in.</summary>
    public Transform Transform => RootT;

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
        IReadOnlyList<PlayerInfo>? players = tracker?.Shown;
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
        InspectPage.LeaveMeTab();
        Owner.ShowPage(TabletController.Page.Inspect);
    }

    private sealed class Row
    {
        private readonly GlassButton _button;
        private readonly GameObject _go;
        private readonly Renderer? _swatch;
        private readonly GameObject _swatchRim;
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
            // A white gorilla's dot would vanish on Wood's white button.
            _swatchRim = UIKit.Dot(t, "SwatchRim", new Vector3(l + inset + swatchD * 0.5f, 0f, TabletLayout.ZContent + 0.0006f), swatchD + 0.0016f,
                new Color(0.13f, 0.10f, 0.08f, 1f));

            float badgeX = r - inset - badgeD * 0.5f;
            _badge = UIKit.Dot(t, "Badge", new Vector3(badgeX, 0f, TabletLayout.ZContent), badgeD, GlassTheme.Good);
            _badgeR = TabletLayout.DotRenderer(_badge);

            float fpsLeft = badgeX - badgeD * 0.5f - 0.004f - fpsW;
            float nameLeft = l + inset + swatchD + 0.005f;
            float nameW = fpsLeft - 0.004f - nameLeft;

            // Under Sakuraa and Wood the button is a solid colour; the frame rate's own colour needs a dark patch to read.
            float chipL = fpsLeft - 0.002f, chipR = r - 0.003f;
            UIKit.Panel(t, "Chip", new Vector3((chipL + chipR) * 0.5f, 0f, TabletLayout.ZContent * 0.5f), new Vector2(chipR - chipL, h - 0.006f), GlassTone.Chip, 0.004f);

            _name = TabletLayout.Text(t, "Name", nameLeft, h * 0.17f, nameW, h * 0.45f, 0.62f, TextAlignmentOptions.Left, GlassTheme.Text);
            _platform = TabletLayout.Text(t, "Platform", nameLeft, -h * 0.26f, nameW, h * 0.34f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim);
            _fps = TabletLayout.Text(t, "Fps", fpsLeft, 0f, fpsW, h * 0.8f, 0.8f, TextAlignmentOptions.Right, GlassTheme.TextDim);
            _button.AddInk(_name);
            _button.AddInk(_platform, dim: true);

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
                TabletLayout.SetActive(_swatchRim, GlassTheme.Wooden);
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

/// <summary>
/// Details of <see cref="PlayerTracker.Selected"/>, in three tabs. PLAYER: identity, platform, account creation date,
/// frame stats and active flags, plus MUTE and REPORT (through the game's own scoreboard code, see
/// <see cref="Moderation"/>). LIVE: the player's speed and reach now and over 10 s, and which buttons they hold (read
/// from the finger poses the game syncs). ME: your own FPS, ping, speed and buttons. Everything is read locally.
/// </summary>
internal sealed class InspectPage : TabletPage
{
    private const int FlagLines = 4;

    /// <summary>Flags in display order: most severe first.</summary>
    private static readonly Suspicion[] DisplayOrder =
    {
        Suspicion.Attack, Suspicion.DestroyExploit, Suspicion.PropertyHack, Suspicion.SoundExploit, Suspicion.MenuEvent, Suspicion.CheatMenu, Suspicion.ModSpoof,
        Suspicion.BannableFps, Suspicion.ZeroFps, Suspicion.NonVanillaPacket, Suspicion.GameReport,
        Suspicion.LowFps, Suspicion.FpsMismatch, Suspicion.Teleport, Suspicion.Flying, Suspicion.Speed, Suspicion.LongArms, Suspicion.FarTag,
        Suspicion.RpcSpam, Suspicion.TagSpam, Suspicion.NameSpam, Suspicion.ColorSpam, Suspicion.CosmeticMod,
        Suspicion.ModProperties, Suspicion.RareCosmetic, Suspicion.BadName, Suspicion.NoUserId,
    };

    private readonly GameObject _filled;
    private readonly GameObject _emptyGroup;

    // ---- tabs: 0 PLAYER, 1 LIVE, 2 ME ----
    private const int TabPlayer = 0;
    private const int TabLive = 1;
    private const int TabMe = 2;
    private static readonly string[] TabLabels = { "PLAYER", "LIVE", "ME" };
    private readonly GlassButton[] _tabButtons = new GlassButton[3];
    private readonly GameObject _overview;
    private int _tab;
    private int _tabShown = -1;
    private PlayerInfo? _lastSelected;
    private static bool s_leaveMe;

    // LIVE: speed and reach (shown in tenths; -1 = unknown) and the buttons a remote player holds.
    private const float HeldThreshold = 0.5f;   // finger flex (0 open .. 1 closed) that counts as held
    private const float LiveLabelW = 0.036f;
    private static readonly string[] RemoteButtonLabels = { "GRIP", "TRIGGER", "THUMB", "GRIP", "TRIGGER", "THUMB" };
    private readonly GameObject _live;
    private readonly TextMeshPro _liveSpeed;
    private readonly TextMeshPro _liveSpeedPeak;
    private readonly TextMeshPro _liveReach;
    private readonly TextMeshPro _liveReachPeak;
    private readonly GameObject[] _liveChips = new GameObject[6];      // left GRIP, TRIGGER, THUMB, then right
    private readonly TextMeshPro[] _liveChipText = new TextMeshPro[6];
    private int _liveSpeedShown = int.MinValue;
    private int _liveSpeedPeakShown = int.MinValue;
    private int _liveReachShown = int.MinValue;
    private int _liveReachPeakShown = int.MinValue;
    private int _liveHeldShown = -1;

    // ME: your own stats.
    private static readonly string[] LocalButtonLabels = { "X", "Y", "GRIP", "TRIGGER", "STICK", "A", "B", "GRIP", "TRIGGER", "STICK" };
    private readonly GameObject _me;
    private readonly Renderer? _meSwatch;
    private readonly TextMeshPro _meName;
    private readonly TextMeshPro _meFps;
    private readonly TextMeshPro _meFpsMin;
    private readonly TextMeshPro _mePing;
    private readonly TextMeshPro _meSpeed;
    private readonly TextMeshPro _meSpeedPeak;
    private readonly GameObject[] _meChips = new GameObject[10];       // left X, Y, GRIP, TRIGGER, STICK, then right A, B, ...
    private readonly TextMeshPro[] _meChipText = new TextMeshPro[10];
    private readonly PeakWindow _meSpeedPeakWindow = new();
    private readonly PeakWindow _meFpsLowWindow = new();               // holds FpsCeiling - fps: its peak is the lowest FPS
    private const int FpsCeiling = 1000;
    private int _meFrame = -1;
    private float _meTime;
    private string? _meNameShown;
    private Color _meColorShown = new(-1f, -1f, -1f, -1f);
    private int _meFpsShown = int.MinValue;
    private int _meFpsMinShown = int.MinValue;
    private int _mePingShown = int.MinValue;
    private int _meSpeedShown = int.MinValue;
    private int _meSpeedPeakShown = int.MinValue;
    private int _meHeldShown = -1;

    private static readonly ReportReason[] ReportOrder = { ReportReason.Cheating, ReportReason.Toxicity, ReportReason.HateSpeech };
    private static readonly string[] ReportLabels = { "CHEATING", "TOXICITY", "HATE SPEECH" };
    private static readonly string[] ReportSentLabels = { "CHEATING SENT", "TOXICITY SENT", "HATE SPEECH SENT" };

    private readonly Renderer? _swatch;
    private readonly TextMeshPro _name;
    private readonly TextMeshPro _master;
    private readonly GlassButton _mute;
    private readonly GlassButton _report;
    private readonly GlassButton _emptyLaser;

    private readonly TextMeshPro _platform;
    private readonly TextMeshPro _fpsNow;
    private readonly TextMeshPro _fpsAvg;
    private readonly TextMeshPro _fpsMin;
    private readonly TextMeshPro _ping;
    private readonly TextMeshPro _source;
    private readonly TextMeshPro _joined;

    private readonly TextMeshPro _severity;
    private readonly TextMeshPro _score;
    private readonly TextMeshPro _flagCount;

    private readonly GameObject[] _lineGo = new GameObject[FlagLines];
    private readonly Renderer?[] _lineDot = new Renderer?[FlagLines];
    private readonly TextMeshPro[] _lineName = new TextMeshPro[FlagLines];
    private readonly TextMeshPro[] _lineReason = new TextMeshPro[FlagLines];
    private readonly GameObject _flagsGroup;
    private readonly GameObject _sourceRow;   // hidden while a menu covers it

    private readonly GlassButton _details;
    private readonly GameObject _detailMenu;
    private readonly TextMeshPro _detailName;
    private readonly TextMeshPro _detailSeverity;
    private readonly TextMeshPro _detailReason;
    private readonly TextMeshPro _detailWhat;
    private readonly TextMeshPro _detailPage;
    // DETAILS pages: one per active flag, except MOD PROPERTIES, which gets one per mod (index into PropMods; -1 none).
    private readonly List<Suspicion> _pageFlag = new(48);
    private readonly List<int> _pageMod = new(48);
    private int _detailIndex;
    private bool _detailsOpen;
    private PlayerInfo? _detailFor;
    private int _detailVersion = int.MinValue;
    private int _detailShownIndex = -1;

    private readonly GlassButton _askAi;
    private readonly GameObject _aiMenu;
    private readonly TextMeshPro _aiTitle;
    private readonly TextMeshPro _aiBody;
    private readonly TextMeshPro _aiPage;
    private readonly List<string> _aiPages = new();
    private bool _aiOpen;
    private int _aiPageIndex;
    private int _aiShownStamp = -1;
    private int _aiShownPage = -1;
    private PlayerInfo? _aiFor;
    private const int AiPageChars = 220;

    private readonly GameObject _reportMenu;
    private readonly TextMeshPro _reportCaption;
    private readonly GlassButton[] _reportButtons = new GlassButton[3];

    private PlayerInfo? _bound;
    private int _version = int.MinValue;
    private int _mode = -1; // 0 empty, 1 filled, 2 ME
    private bool _laserShown;

    private bool _reportOpen;
    private int _muteShown = -1;      // 0 unavailable, 1 unmuted, 2 muted
    private int _reportShown = -1;    // bit 0..2 = sent per ReportOrder, bit 3 = available, bit 4 = menu open
    private int _modStamp = -1;
    private string? _joinedFor;
    private AccountAge.State _joinedState = (AccountAge.State)(-1);
    private int _joinedDay = -1;

    public InspectPage(TabletController owner, Transform parent) : base(owner, parent, "InspectPage")
    {
        const float L = TabletLayout.Left;
        const float R = TabletLayout.Right;
        const float G = TabletLayout.Gap;

        // ---- tab row (PLAYER / LIVE / ME), always shown ----
        const float tabH = 0.012f;
        float tabY = TabletLayout.ContentTop - tabH * 0.5f;
        float tabW = (TabletLayout.InnerWidth - G * 2f) / 3f;
        for (int i = 0; i < _tabButtons.Length; i++)
        {
            int tab = i;
            _tabButtons[i] = TabletLayout.Button(RootT, "Tab" + TabLabels[i], TabLabels[i], L + tabW * 0.5f + i * (tabW + G),
                tabY, tabW, tabH, () => SetTab(tab), 0.5f);
        }
        float top = TabletLayout.ContentTop - tabH - G;

        // ---- filled state ----
        _filled = new GameObject("Filled");
        Transform f = _filled.transform;
        f.SetParent(RootT, false);

        // Name row (shared by PLAYER and LIVE).
        const float nameH = 0.016f;
        float nameY = top - nameH * 0.5f;
        var swatch = UIKit.Dot(f, "Swatch", new Vector3(L + 0.007f, nameY, TabletLayout.ZContent), 0.012f, Color.white);
        _swatch = TabletLayout.DotRenderer(swatch);

        // MUTE / REPORT / CLEAR (the header already has the LASER toggle).
        const float btnW = 0.040f;
        const float btnH = 0.015f;
        float clearX = R - btnW * 0.5f;
        float reportX = clearX - btnW - G;
        float muteX = reportX - btnW - G;
        _mute = TabletLayout.Button(f, "Mute", "MUTE", muteX, nameY, btnW, btnH, OnMute, 0.6f);
        _report = TabletLayout.Button(f, "Report", "REPORT", reportX, nameY, btnW, btnH, ToggleReportMenu, 0.6f);
        TabletLayout.Button(f, "Clear", "CLEAR", clearX, nameY, btnW, btnH, OnClear, 0.6f);

        float masterRight = muteX - btnW * 0.5f - 0.005f;
        const float masterW = 0.036f;
        _master = TabletLayout.Text(f, "Master", masterRight - masterW, nameY, masterW, 0.010f, 0.5f,
            TextAlignmentOptions.Right, GlassTheme.Info, "MASTER");
        float nameLeft = L + 0.017f;
        _name = TabletLayout.Text(f, "Name", nameLeft, nameY, masterRight - masterW - 0.004f - nameLeft, nameH, 0.95f,
            TextAlignmentOptions.Left, GlassTheme.Text);

        // ---- PLAYER tab: everything below the name row ----
        _overview = new GameObject("Overview");
        Transform o = _overview.transform;
        o.SetParent(f, false);

        // Stat cells.
        const float cellH = 0.024f;
        float cellY = nameY - nameH * 0.5f - G - cellH * 0.5f;
        const float platW = 0.090f;
        float statW = (TabletLayout.InnerWidth - platW - G * 4f) / 4f;
        float x = L;
        _platform = StatCell(o, "Platform", "PLATFORM", x, cellY, platW, cellH);
        x += platW + G;
        _fpsNow = StatCell(o, "FpsNow", "FPS NOW", x, cellY, statW, cellH);
        x += statW + G;
        _fpsAvg = StatCell(o, "FpsAvg", "FPS AVG", x, cellY, statW, cellH);
        x += statW + G;
        _fpsMin = StatCell(o, "FpsMin", "MIN 10S", x, cellY, statW, cellH);
        x += statW + G;
        _ping = StatCell(o, "Ping", "PING MS", x, cellY, statW, cellH);

        // Platform source (left) and account creation date (right).
        float sourceY = cellY - cellH * 0.5f - 0.006f;
        const float captionW = 0.05f;
        const float joinedBlockW = 0.105f;
        const float joinedCaptionW = 0.03f;
        float joinedLeft = R - joinedBlockW;
        float sourceLeft = L + captionW + 0.002f;
        _sourceRow = new GameObject("SourceRow");
        Transform sr = _sourceRow.transform;
        sr.SetParent(o, false);
        TabletLayout.Text(sr, "SourceCaption", L, sourceY, captionW, 0.008f, 0.5f, TextAlignmentOptions.Left,
            GlassTheme.TextDim, "DETECTED VIA");
        _source = TabletLayout.Text(sr, "Source", sourceLeft, sourceY, joinedLeft - 0.004f - sourceLeft,
            0.008f, 0.5f, TextAlignmentOptions.Left, GlassTheme.Text);
        TabletLayout.Text(sr, "JoinedCaption", joinedLeft, sourceY, joinedCaptionW, 0.008f, 0.5f, TextAlignmentOptions.Left,
            GlassTheme.TextDim, "JOINED");
        _joined = TabletLayout.Text(sr, "Joined", joinedLeft + joinedCaptionW, sourceY, joinedBlockW - joinedCaptionW,
            0.008f, 0.5f, TextAlignmentOptions.Right, GlassTheme.TextDim);

        // Severity summary + flag lines, hidden while the report menu covers them.
        _flagsGroup = new GameObject("Flags");
        _flagsGroup.transform.SetParent(o, false);
        Transform fg = _flagsGroup.transform;
        float sevY = sourceY - 0.011f;
        _severity = TabletLayout.Text(fg, "Severity", L, sevY, 0.09f, 0.010f, 0.58f, TextAlignmentOptions.Left, GlassTheme.Good);
        _score = TabletLayout.Text(fg, "Score", L + 0.092f, sevY, 0.06f, 0.010f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim);
        _flagCount = TabletLayout.Text(fg, "FlagCount", R - 0.046f, sevY, 0.046f, 0.010f, 0.5f, TextAlignmentOptions.Right, GlassTheme.TextDim);
        // DETAILS: every active flag, one at a time, with its full reason and what it means.
        float detailsLeft = L + 0.156f;
        const float detailsW = 0.036f;
        _details = TabletLayout.Button(fg, "Details", "DETAILS", detailsLeft + detailsW * 0.5f, sevY,
            detailsW, 0.012f, OpenDetails, 0.5f);
        // ASK AI: verdict from the configured OpenAI-compatible endpoint.
        float askLeft = detailsLeft + detailsW + G;
        float askW = R - 0.046f - 0.004f - askLeft;
        _askAi = TabletLayout.Button(fg, "AskAi", "ASK AI", askLeft + askW * 0.5f, sevY, askW, 0.012f, OpenAi, 0.5f);

        // Flag lines.
        float lineTop = sevY - 0.009f;
        float pitch = (lineTop - TabletLayout.ContentBottom - 0.002f) / FlagLines;
        const float lineNameW = 0.066f;
        for (int i = 0; i < FlagLines; i++)
        {
            float ly = lineTop - pitch * (i + 0.5f);
            var go = new GameObject("Flag" + i);
            go.transform.SetParent(fg, false);
            _lineGo[i] = go;
            Transform lt = go.transform;
            var dot = UIKit.Dot(lt, "Dot", new Vector3(L + 0.0035f, ly, TabletLayout.ZContent), 0.005f, GlassTheme.Warn);
            _lineDot[i] = TabletLayout.DotRenderer(dot);
            _lineName[i] = TabletLayout.Text(lt, "Name", L + 0.009f, ly, lineNameW, pitch, 0.5f, TextAlignmentOptions.Left, GlassTheme.Warn);
            _lineReason[i] = TabletLayout.Text(lt, "Reason", L + 0.009f + lineNameW + 0.003f, ly,
                TabletLayout.InnerWidth - 0.012f - lineNameW, pitch, 0.5f, TextAlignmentOptions.Left, GlassTheme.Text);
        }

        // ---- report menu (covers the flags area and the source row above it) ----
        float menuTop = sourceY + 0.006f;
        float menuBottom = TabletLayout.ContentBottom;
        float menuH = menuTop - menuBottom;
        float menuW = TabletLayout.InnerWidth;
        _reportMenu = UIKit.Panel(o, "ReportMenu", new Vector3(0f, (menuTop + menuBottom) * 0.5f, TabletLayout.ZContent),
            new Vector2(menuW, menuH), GlassTone.Dark, 0.008f);
        Transform rm = _reportMenu.transform;
        float mL = -menuW * 0.5f + 0.006f;
        float mInner = menuW - 0.012f;
        float capLocalY = menuH * 0.5f - 0.008f;
        _reportCaption = TabletLayout.Text(rm, "Caption", mL, capLocalY, mInner, 0.010f, 0.55f, TextAlignmentOptions.Left,
            GlassTheme.Text, "REPORT FOR");
        const float reasonH = 0.020f;
        float reasonY = capLocalY - 0.006f - reasonH * 0.5f;
        float reasonW = (mInner - G * 2f) / 3f;
        for (int i = 0; i < ReportOrder.Length; i++)
        {
            ReportReason reason = ReportOrder[i];
            float cx = mL + reasonW * 0.5f + i * (reasonW + G);
            _reportButtons[i] = TabletLayout.Button(rm, "Report" + reason, ReportLabels[i], cx, reasonY, reasonW, reasonH,
                () => OnReport(reason), 0.6f, GlassTone.Danger);
        }
        const float closeW = 0.05f;
        const float closeH = 0.015f;
        float closeY = -menuH * 0.5f + 0.004f + closeH * 0.5f;
        TabletLayout.Button(rm, "Close", "CLOSE", mL + mInner - closeW * 0.5f, closeY, closeW, closeH, CloseReportMenu, 0.55f);
        TabletLayout.Text(rm, "Note", mL, closeY, mInner - closeW - 0.006f, 0.008f, 0.45f, TextAlignmentOptions.Left,
            GlassTheme.TextDim, "Sends the game's own report, once per category.");
        _reportMenu.SetActive(false);

        // ---- flag details (same area as the report menu) ----
        _detailMenu = UIKit.Panel(o, "DetailMenu", new Vector3(0f, (menuTop + menuBottom) * 0.5f, TabletLayout.ZContent),
            new Vector2(menuW, menuH), GlassTone.Dark, 0.008f);
        Transform dm = _detailMenu.transform;
        const float navH = 0.013f;
        const float navCloseW = 0.04f;
        const float arrowW = 0.016f;
        const float pageW = 0.024f;
        float navRight = mL + mInner;
        TabletLayout.Button(dm, "Close", "CLOSE", navRight - navCloseW * 0.5f, capLocalY, navCloseW, navH, CloseOverlay, 0.5f);
        float nextX = navRight - navCloseW - G - arrowW * 0.5f;
        TabletLayout.Button(dm, "Next", ">", nextX, capLocalY, arrowW, navH, () => StepDetail(+1), 0.7f);
        float pageLeft = nextX - arrowW * 0.5f - pageW;
        _detailPage = TabletLayout.Text(dm, "Page", pageLeft, capLocalY, pageW, navH, 0.5f, TextAlignmentOptions.Center, GlassTheme.TextDim);
        float prevX = pageLeft - arrowW * 0.5f;
        TabletLayout.Button(dm, "Prev", "<", prevX, capLocalY, arrowW, navH, () => StepDetail(-1), 0.7f);
        float titleW = prevX - arrowW * 0.5f - 0.004f - mL;
        _detailName = TabletLayout.Text(dm, "Name", mL, capLocalY, titleW, navH, 0.62f, TextAlignmentOptions.Left, GlassTheme.Text);
        float sevLocalY = capLocalY - 0.011f;
        _detailSeverity = TabletLayout.Text(dm, "Severity", mL, sevLocalY, mInner, 0.008f, 0.45f, TextAlignmentOptions.Left, GlassTheme.TextDim);
        _detailReason = TabletLayout.Paragraph(dm, "Reason", 0f, sevLocalY - 0.011f, mInner, 0.014f, 0.55f, GlassTheme.Text, "");
        _detailReason.alignment = TextAlignmentOptions.Left;
        _detailWhat = TabletLayout.Paragraph(dm, "What", 0f, sevLocalY - 0.028f, mInner, 0.018f, 0.45f, GlassTheme.TextDim, "");
        _detailWhat.alignment = TextAlignmentOptions.Left;
        _detailMenu.SetActive(false);

        // ---- AI answer (same area) ----
        _aiMenu = UIKit.Panel(o, "AiMenu", new Vector3(0f, (menuTop + menuBottom) * 0.5f, TabletLayout.ZContent),
            new Vector2(menuW, menuH), GlassTone.Dark, 0.008f);
        Transform am = _aiMenu.transform;
        const float againW = 0.036f;
        TabletLayout.Button(am, "Close", "CLOSE", navRight - navCloseW * 0.5f, capLocalY, navCloseW, navH, CloseOverlay, 0.5f);
        float aNextX = navRight - navCloseW - G - arrowW * 0.5f;
        TabletLayout.Button(am, "Next", ">", aNextX, capLocalY, arrowW, navH, () => StepAiPage(+1), 0.7f);
        float aPageLeft = aNextX - arrowW * 0.5f - pageW;
        _aiPage = TabletLayout.Text(am, "Page", aPageLeft, capLocalY, pageW, navH, 0.5f, TextAlignmentOptions.Center, GlassTheme.TextDim);
        float aPrevX = aPageLeft - arrowW * 0.5f;
        TabletLayout.Button(am, "Prev", "<", aPrevX, capLocalY, arrowW, navH, () => StepAiPage(-1), 0.7f);
        float againX = aPrevX - arrowW * 0.5f - G - againW * 0.5f;
        TabletLayout.Button(am, "Again", "ASK AGAIN", againX, capLocalY, againW, navH, AskAiNow, 0.45f);
        _aiTitle = TabletLayout.Text(am, "Title", mL, capLocalY, againX - againW * 0.5f - 0.004f - mL, navH, 0.55f,
            TextAlignmentOptions.Left, GlassTheme.Text, "AI");
        const float bodyH = 0.036f;
        float bodyTop = capLocalY - navH * 0.5f - 0.003f;
        _aiBody = TabletLayout.Paragraph(am, "Body", 0f, bodyTop - bodyH * 0.5f, mInner, bodyH, 0.45f, GlassTheme.Text, "");
        _aiBody.alignment = TextAlignmentOptions.TopLeft;
        _aiMenu.SetActive(false);

        // ---- LIVE tab (below the shared name row) ----
        _live = new GameObject("Live");
        Transform lv = _live.transform;
        lv.SetParent(f, false);
        float liveW = (TabletLayout.InnerWidth - G * 3f) / 4f;
        x = L;
        _liveSpeed = StatCell(lv, "Speed", "SPEED M/S", x, cellY, liveW, cellH);
        x += liveW + G;
        _liveSpeedPeak = StatCell(lv, "SpeedPeak", "PEAK 10S", x, cellY, liveW, cellH);
        x += liveW + G;
        _liveReach = StatCell(lv, "Reach", "REACH M", x, cellY, liveW, cellH);
        x += liveW + G;
        _liveReachPeak = StatCell(lv, "ReachPeak", "REACH 10S", x, cellY, liveW, cellH);
        TabletLayout.Text(lv, "HeldCaption", L, sourceY, 0.06f, 0.008f, 0.5f, TextAlignmentOptions.Left,
            GlassTheme.TextDim, "BUTTONS HELD");
        TabletLayout.Text(lv, "HeldSource", L + 0.064f, sourceY, TabletLayout.InnerWidth - 0.064f, 0.008f, 0.45f,
            TextAlignmentOptions.Right, GlassTheme.TextDim, "from their finger poses, as the game syncs them");
        const float chipH = 0.014f;
        float row1Y = sourceY - 0.006f - G - chipH * 0.5f;
        float row2Y = row1Y - chipH - G;
        HandRow(lv, "Left", "LEFT", row1Y, chipH, RemoteButtonLabels, _liveChips, _liveChipText, 0);
        HandRow(lv, "Right", "RIGHT", row2Y, chipH, RemoteButtonLabels, _liveChips, _liveChipText, 3);
        TabletLayout.Text(lv, "Note", L, TabletLayout.ContentBottom + 0.005f, TabletLayout.InnerWidth, 0.008f, 0.45f,
            TextAlignmentOptions.Left, GlassTheme.TextDim, "Speed and reach are scaled to normal player size.");
        _live.SetActive(false);

        // ---- ME tab ----
        _me = new GameObject("Me");
        Transform me = _me.transform;
        me.SetParent(RootT, false);
        var meSwatch = UIKit.Dot(me, "Swatch", new Vector3(L + 0.007f, nameY, TabletLayout.ZContent), 0.012f, Color.white);
        _meSwatch = TabletLayout.DotRenderer(meSwatch);
        const float youW = 0.05f;
        _meName = TabletLayout.Text(me, "Name", L + 0.017f, nameY, TabletLayout.InnerWidth - 0.017f - youW - 0.004f, nameH,
            0.95f, TextAlignmentOptions.Left, GlassTheme.Text);
        TabletLayout.Text(me, "You", R - youW, nameY, youW, 0.010f, 0.5f, TextAlignmentOptions.Right, GlassTheme.Info, "YOU");
        float meW = (TabletLayout.InnerWidth - G * 4f) / 5f;
        x = L;
        _meFps = StatCell(me, "Fps", "FPS NOW", x, cellY, meW, cellH);
        x += meW + G;
        _meFpsMin = StatCell(me, "FpsMin", "MIN 10S", x, cellY, meW, cellH);
        x += meW + G;
        _mePing = StatCell(me, "Ping", "PING MS", x, cellY, meW, cellH);
        x += meW + G;
        _meSpeed = StatCell(me, "Speed", "SPEED M/S", x, cellY, meW, cellH);
        x += meW + G;
        _meSpeedPeak = StatCell(me, "SpeedPeak", "PEAK 10S", x, cellY, meW, cellH);
        TabletLayout.Text(me, "HeldCaption", L, sourceY, 0.06f, 0.008f, 0.5f, TextAlignmentOptions.Left,
            GlassTheme.TextDim, "BUTTONS HELD");
        HandRow(me, "Left", "LEFT", row1Y, chipH, LocalButtonLabels, _meChips, _meChipText, 0, 5);
        HandRow(me, "Right", "RIGHT", row2Y, chipH, LocalButtonLabels, _meChips, _meChipText, 5, 5);
        TabletLayout.Text(me, "Note", L, TabletLayout.ContentBottom + 0.005f, TabletLayout.InnerWidth, 0.008f, 0.45f,
            TextAlignmentOptions.Left, GlassTheme.TextDim, "Your own stats, measured on this PC. Speed is scaled to normal size.");
        _me.SetActive(false);

        // ---- empty state ----
        _emptyGroup = new GameObject("Empty");
        Transform e = _emptyGroup.transform;
        e.SetParent(RootT, false);
        float midY = (top + TabletLayout.ContentBottom) * 0.5f;
        TabletLayout.Paragraph(e, "Message", 0f, midY + 0.014f, 0.23f, 0.04f, 0.68f, GlassTheme.TextDim,
            "Aim away from the menu, hold the trigger on a player and let go, or pick one from PLAYERS.");
        _emptyLaser = TabletLayout.Button(e, "Laser", "LASER", 0f, midY - 0.026f, 0.09f, 0.022f, TabletController.ToggleLaser, 0.75f);

        _filled.SetActive(false);
        _emptyGroup.SetActive(true);
    }

    private static TextMeshPro StatCell(Transform parent, string name, string caption, float left, float cy, float w, float h)
    {
        var cell = UIKit.Panel(parent, name, new Vector3(left + w * 0.5f, cy, TabletLayout.ZContent), new Vector2(w, h),
            GlassTone.Cell, 0.006f);
        Transform t = cell.transform;
        // Children are relative to the cell centre; keep them just in front of it.
        TabletLayout.Text(t, "Caption", -w * 0.5f + 0.004f, h * 0.5f - 0.0065f, w - 0.008f, 0.007f, 0.5f,
            TextAlignmentOptions.Left, GlassTheme.TextDim, caption);
        return TabletLayout.Text(t, "Value", -w * 0.5f + 0.004f, -0.0035f, w - 0.008f, 0.013f, 0.78f,
            TextAlignmentOptions.Left, GlassTheme.Text);
    }

    /// <summary>
    /// A hand's label and a row of <paramref name="count"/> button chips. <paramref name="labels"/>,
    /// <paramref name="chips"/> and <paramref name="texts"/> are parallel; this row uses indices from <paramref name="first"/>.
    /// </summary>
    private static void HandRow(Transform parent, string name, string label, float cy, float h, string[] labels,
        GameObject[] chips, TextMeshPro[] texts, int first, int count = 3)
    {
        const float L = TabletLayout.Left;
        const float G = TabletLayout.Gap;
        TabletLayout.Text(parent, name + "Label", L, cy, LiveLabelW, h, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim, label);
        float left = L + LiveLabelW + G;
        float w = (TabletLayout.Right - left - G * (count - 1)) / count;
        for (int i = 0; i < count; i++)
        {
            float cx = left + w * 0.5f + i * (w + G);
            GameObject chip = UIKit.Panel(parent, name + i, new Vector3(cx, cy, TabletLayout.ZContent), new Vector2(w, h),
                GlassTone.Cell, 0.005f);
            chips[first + i] = chip;
            texts[first + i] = TabletLayout.Text(chip.transform, "Label", -w * 0.5f, 0f, w, h, 0.5f,
                TextAlignmentOptions.Center, GlassTheme.TextDim, labels[first + i]);
        }
    }

    /// <summary>A player was just picked (laser, PLAYERS page): if Inspect is on ME, it shows PLAYER instead.</summary>
    internal static void LeaveMeTab() => s_leaveMe = true;

    /// <summary>True while the page shows another player (PLAYER or LIVE), so the portrait card goes with it.</summary>
    internal bool ShowsPlayer => _tab != TabMe;

    private void SetTab(int tab)
    {
        _tab = tab;
        Owner.RefreshNow(force: true);
    }

    private void OnClear()
    {
        PlayerTracker? tracker = PlayerTracker.Instance;
        if (tracker != null)
            tracker.Selected = null;
        Owner.RefreshNow(force: true);
    }

    private void OnMute()
    {
        PlayerInfo? info = PlayerTracker.Instance?.Selected;
        if (info == null)
            return;
        Moderation.SetMuted(info, !Moderation.IsMuted(info));
        Owner.RefreshNow(force: false);
    }

    private void ToggleReportMenu()
    {
        // The report menu lives on the PLAYER tab; REPORT on LIVE opens it there.
        bool open = !_reportOpen || _tab != TabPlayer;
        _tab = TabPlayer;
        SetOverlay(open ? 1 : 0, refresh: false);
        Owner.RefreshNow(force: true);
    }

    private void CloseReportMenu() => SetOverlay(0, refresh: true);

    private void CloseOverlay() => SetOverlay(0, refresh: true);

    private void OpenDetails()
    {
        _detailIndex = 0;
        SetOverlay(_detailsOpen ? 0 : 2, refresh: true);
    }

    private void StepDetail(int dir)
    {
        _detailIndex += dir;
        Owner.RefreshNow(force: false);
    }

    private void OpenAi()
    {
        SetOverlay(3, refresh: false);
        PlayerInfo? info = PlayerTracker.Instance?.Selected;
        // Ask on open unless a fresh answer (under a minute old) is already there.
        AiClient.Answer? existing = info != null ? AiClient.Get(AiClient.KeyFor(info)) : null;
        if (info != null && (existing == null || existing.State == AiClient.State.Failed || Time.unscaledTime - existing.AskedAt > 60f))
            AiClient.AskAboutPlayer(info, null);
        Owner.RefreshNow(force: false);
    }

    private void AskAiNow()
    {
        PlayerInfo? info = PlayerTracker.Instance?.Selected;
        if (info != null)
            AiClient.AskAboutPlayer(info, null);
        Owner.RefreshNow(force: false);
    }

    private void StepAiPage(int dir)
    {
        _aiPageIndex += dir;
        Owner.RefreshNow(force: false);
    }

    /// <summary>0 = flags, 1 = report menu, 2 = flag details, 3 = AI answer. Pass refresh=false when called from Refresh.</summary>
    private void SetOverlay(int mode, bool refresh)
    {
        _reportOpen = mode == 1;
        _detailsOpen = mode == 2;
        _aiOpen = mode == 3;
        _aiPageIndex = 0;
        _aiShownStamp = -1;
        TabletLayout.SetActive(_aiMenu, _aiOpen);
        TabletLayout.SetActive(_reportMenu, _reportOpen);
        TabletLayout.SetActive(_detailMenu, _detailsOpen);
        TabletLayout.SetActive(_flagsGroup, mode == 0);
        TabletLayout.SetActive(_sourceRow, mode == 0);
        _reportShown = -1;
        _detailShownIndex = -1;
        _details.Toggled = _detailsOpen;
        if (refresh)
            Owner.RefreshNow(force: false);
    }

    private void OnReport(ReportReason reason)
    {
        PlayerInfo? info = PlayerTracker.Instance?.Selected;
        if (info == null)
            return;
        Moderation.Report(info, reason);
        Owner.RefreshNow(force: false);
    }

    public override void Refresh(bool force)
    {
        bool laser = TabletController.LaserEnabled;
        if (force || laser != _laserShown)
        {
            _laserShown = laser;
            _emptyLaser.Toggled = laser;
        }

        PlayerInfo? info = PlayerTracker.Instance?.Selected;
        // Picking a player (laser, PLAYERS page, desktop window) while on ME shows them.
        if (info != null && _tab == TabMe && (s_leaveMe || !ReferenceEquals(info, _lastSelected)))
            _tab = TabPlayer;
        s_leaveMe = false;
        _lastSelected = info;

        if (force || _tab != _tabShown)
        {
            _tabShown = _tab;
            for (int i = 0; i < _tabButtons.Length; i++)
                _tabButtons[i].Toggled = i == _tab;
            TabletLayout.SetActive(_overview, _tab == TabPlayer);
            TabletLayout.SetActive(_live, _tab == TabLive);
            force = true;
        }

        // 0 empty, 1 filled, 2 ME.
        int mode = _tab == TabMe ? 2 : info != null ? 1 : 0;
        if (force || mode != _mode)
        {
            _mode = mode;
            TabletLayout.SetActive(_filled, mode == 1);
            TabletLayout.SetActive(_emptyGroup, mode == 0);
            TabletLayout.SetActive(_me, mode == 2);
            force = true;
        }
        if (mode == 2)
        {
            RefreshMe(force);
            return;
        }
        if (info == null)
        {
            _bound = null;
            if (_reportOpen || _detailsOpen || _aiOpen)
                SetOverlay(0, refresh: false);
            return;
        }

        bool rebind = force || !ReferenceEquals(info, _bound);
        if (rebind && !ReferenceEquals(info, _bound) && (_reportOpen || _detailsOpen || _aiOpen))
            SetOverlay(0, refresh: false);   // a menu never carries over to another player

        RefreshModeration(info, rebind);
        RefreshJoined(info, rebind);
        RefreshDetails(info, rebind);
        RefreshAi(info, rebind);
        if (_tab == TabLive)
            RefreshLive(info, rebind);

        if (!rebind && info.Version == _version)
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

        TabletLayout.SetActive(_details.gameObject, total > 0);

        if (total == 0)
            _flagCount.SetText("NO FLAGS");
        else if (total == 1)
            _flagCount.SetText("1 FLAG");
        else if (total > FlagLines)
            _flagCount.SetText("{0} FLAGS", total);
        else
            _flagCount.SetText("{0} FLAGS", total);
    }

    /// <summary>LIVE tab: the selected player's speed, reach and held buttons. Text only changes with the value.</summary>
    private void RefreshLive(PlayerInfo info, bool force)
    {
        float now = Time.time;
        bool data = info.HasPacket;
        SetTenths(_liveSpeed, data ? info.SpeedNow : -1f, ref _liveSpeedShown, force);
        SetTenths(_liveSpeedPeak, data ? info.SpeedPeak.Get(now) : -1f, ref _liveSpeedPeakShown, force);
        SetTenths(_liveReach, data ? info.ReachNow : -1f, ref _liveReachShown, force);
        SetTenths(_liveReachPeak, data ? info.ReachPeak.Get(now) : -1f, ref _liveReachPeakShown, force);

        int held = 0;
        VRRig rig = info.Rig;
        if (info.Bot != null)
        {
            held = info.Bot.Held;
        }
        else if (data && rig != null)
        {
            held = Flexed(rig.leftMiddle, 0) | Flexed(rig.leftIndex, 1) | Flexed(rig.leftThumb, 2)
                | Flexed(rig.rightMiddle, 3) | Flexed(rig.rightIndex, 4) | Flexed(rig.rightThumb, 5);
        }
        SetChips(_liveChips, _liveChipText, held, ref _liveHeldShown, force);
    }

    /// <summary>Bit <paramref name="bit"/> when the synced finger is closed past <see cref="HeldThreshold"/>.</summary>
    private static int Flexed(VRMap? finger, int bit)
    {
        if (finger == null)
            return 0;
        float t = finger switch
        {
            VRMapIndex index => index.calcT,
            VRMapMiddle middle => middle.calcT,
            VRMapThumb thumb => thumb.calcT,
            _ => 0f,
        };
        return t >= HeldThreshold ? 1 << bit : 0;
    }

    /// <summary>ME tab: your own FPS (frames counted between refreshes), ping, speed and buttons.</summary>
    private void RefreshMe(bool force)
    {
        float now = Time.time;
        int frame = Time.frameCount;
        float clock = Time.unscaledTime;
        // FPS = frames since the last sample / time since it. Samples at least 0.15 s apart (a forced refresh right
        // after a button press keeps the last value); after a gap of 2 s or more (tab hidden) start over.
        float dt = clock - _meTime;
        int fps;
        if (_meFrame < 0 || dt >= 2f)
        {
            _meFrame = frame;
            _meTime = clock;
            fps = -1;
        }
        else if (dt >= 0.15f)
        {
            fps = Mathf.Clamp(Mathf.RoundToInt((frame - _meFrame) / dt), 0, FpsCeiling);
            _meFrame = frame;
            _meTime = clock;
            _meFpsLowWindow.Add(FpsCeiling - fps, now);
        }
        else
        {
            fps = _meFpsShown >= 0 ? _meFpsShown : -1;
        }
        float low = _meFpsLowWindow.Get(now);
        int fpsMin = low >= 0f ? FpsCeiling - Mathf.RoundToInt(low) : -1;
        SetFpsCached(_meFps, fps, ref _meFpsShown, force);
        SetFpsCached(_meFpsMin, fpsMin, ref _meFpsMinShown, force);

        int ping = -1;
        try
        {
            if (Photon.Pun.PhotonNetwork.IsConnected)
                ping = Photon.Pun.PhotonNetwork.GetPing();
        }
        catch (Exception ex)
        {
            Log.Once("Inspect.MePing", ex);
        }
        if (force || ping != _mePingShown)
        {
            _mePingShown = ping;
            TabletLayout.SetInt(_mePing, ping);
        }

        float speed = -1f;
        GorillaLocomotion.GTPlayer? player = GorillaLocomotion.GTPlayer.Instance;
        if (player != null && player.playerRigidBody != null)
        {
            speed = player.playerRigidBody.linearVelocity.magnitude / Input.HandInput.PlayerScale;
            if (float.IsNaN(speed) || float.IsInfinity(speed))
                speed = -1f;
            else
                _meSpeedPeakWindow.Add(speed, now);
        }
        SetTenths(_meSpeed, speed, ref _meSpeedShown, force);
        SetTenths(_meSpeedPeak, speed >= 0f ? _meSpeedPeakWindow.Get(now) : -1f, ref _meSpeedPeakShown, force);

        VRRig? self = GorillaTagger.Instance != null ? GorillaTagger.Instance.offlineVRRig : null;
        string name = Photon.Pun.PhotonNetwork.LocalPlayer?.NickName ?? "";
        if (name.Length == 0)
            name = "YOU";
        if (force || !string.Equals(name, _meNameShown, StringComparison.Ordinal))
        {
            _meNameShown = name;
            _meName.SetText(name);
        }
        Color color = self != null ? TabletLayout.Opaque(self.playerColor) : Color.white;
        if (force || color != _meColorShown)
        {
            _meColorShown = color;
            TabletLayout.SetDotColor(_meSwatch, color);
        }

        int held = 0;
        ControllerInputPoller? poller = ControllerInputPoller.instance;
        if (poller != null)
        {
            Input.HandInput.Poll();
            if (poller.leftControllerPrimaryButton) held |= 1 << 0;
            if (poller.leftControllerSecondaryButton) held |= 1 << 1;
            if (poller.leftGrab) held |= 1 << 2;
            if (Input.HandInput.LeftTrigger) held |= 1 << 3;
            if (Input.HandInput.StickHeld(left: true)) held |= 1 << 4;
            if (poller.rightControllerPrimaryButton) held |= 1 << 5;
            if (poller.rightControllerSecondaryButton) held |= 1 << 6;
            if (poller.rightGrab) held |= 1 << 7;
            if (Input.HandInput.RightTrigger) held |= 1 << 8;
            if (Input.HandInput.StickHeld(left: false)) held |= 1 << 9;
        }
        SetChips(_meChips, _meChipText, held, ref _meHeldShown, force);
    }

    /// <summary>Lights the chips whose bit is set in <paramref name="held"/>; only touches chips that changed.</summary>
    private static void SetChips(GameObject[] chips, TextMeshPro[] texts, int held, ref int shown, bool force)
    {
        if (!force && held == shown)
            return;
        for (int i = 0; i < chips.Length; i++)
        {
            int bit = 1 << i;
            bool on = (held & bit) != 0;
            if (!force && shown >= 0 && ((shown & bit) != 0) == on)
                continue;
            UIKit.SetPanelTone(chips[i], on ? GlassTone.Accent : GlassTone.Cell);
            TabletLayout.SetColor(texts[i], on ? GlassTheme.Text : GlassTheme.TextDim);
        }
        shown = held;
    }

    /// <summary>A value with one decimal ("12.3"), or "--" when negative. Rewritten only when the tenths change.</summary>
    private static void SetTenths(TextMeshPro t, float value, ref int shown, bool force)
    {
        int tenths = value >= 0f ? Mathf.RoundToInt(value * 10f) : -1;
        if (!force && tenths == shown)
            return;
        shown = tenths;
        if (tenths < 0)
            t.SetText("--");
        else
            t.SetText("{0:1}", tenths / 10f);
    }

    private static void SetFpsCached(TextMeshPro t, int fps, ref int shown, bool force)
    {
        if (!force && fps == shown)
            return;
        shown = fps;
        SetFps(t, fps);
    }

    private static void SetFps(TextMeshPro t, int fps)
    {
        TabletLayout.SetInt(t, fps);
        TabletLayout.SetColor(t, TabletLayout.FpsColor(fps));
    }

    /// <summary>MUTE / REPORT button states and the report menu's per-category buttons.</summary>
    private void RefreshModeration(PlayerInfo info, bool force)
    {
        bool can = Moderation.CanModerate(info);
        if (!can && _reportOpen)
            SetOverlay(0, refresh: false);

        // Mute can also change from a stump scoreboard, so it is checked every refresh (a short list scan).
        bool muted = can && Moderation.IsMuted(info);
        int muteState = !can ? 0 : muted ? 2 : 1;
        if (force || muteState != _muteShown)
        {
            _muteShown = muteState;
            _mute.Interactable = can;
            _mute.Toggled = muted;
            _mute.SetLabel(muted ? "MUTED" : "MUTE");
        }

        int state = (can ? 8 : 0) | (_reportOpen ? 16 : 0);
        if (_reportOpen)
        {
            for (int i = 0; i < ReportOrder.Length; i++)
            {
                if (Moderation.IsReported(info, ReportOrder[i]))
                    state |= 1 << i;
            }
        }
        if (force || state != _reportShown || Moderation.Stamp != _modStamp)
        {
            _reportShown = state;
            _modStamp = Moderation.Stamp;
            _report.Interactable = can;
            _report.Toggled = _reportOpen;
            if (_reportOpen)
            {
                string name = info.DisplayName.Length > 0 ? info.DisplayName : "PLAYER";
                _reportCaption.SetText("REPORT " + name + " FOR");
                for (int i = 0; i < ReportOrder.Length; i++)
                {
                    bool sent = (state & (1 << i)) != 0;
                    _reportButtons[i].SetLabel(sent ? ReportSentLabels[i] : ReportLabels[i]);
                    _reportButtons[i].Interactable = !sent;
                }
            }
        }
    }

    /// <summary>AI answer view: the cached answer for the selected player, split into pages that fit the panel.</summary>
    private void RefreshAi(PlayerInfo info, bool force)
    {
        if (!_aiOpen)
            return;
        if (!force && ReferenceEquals(info, _aiFor) && AiClient.Stamp == _aiShownStamp && _aiPageIndex == _aiShownPage
            && AiClient.Get(AiClient.KeyFor(info))?.State != AiClient.State.Asking)
            return;

        bool contentChanged = force || !ReferenceEquals(info, _aiFor) || AiClient.Stamp != _aiShownStamp;
        _aiFor = info;
        _aiShownStamp = AiClient.Stamp;

        AiClient.Answer? answer = AiClient.Get(AiClient.KeyFor(info));
        string name = info.DisplayName.Length > 0 ? info.DisplayName : "PLAYER";
        if (answer == null || answer.State == AiClient.State.Asking)
        {
            int secs = answer != null ? (int)(Time.unscaledTime - answer.AskedAt) : 0;
            _aiTitle.SetText("AI ON " + name);
            _aiBody.SetText("Asking the AI... " + secs + "s");
            TabletLayout.SetColor(_aiBody, GlassTheme.TextDim);
            _aiPage.SetText("");
            _aiShownPage = _aiPageIndex;
            return;
        }

        if (contentChanged)
        {
            _aiPages.Clear();
            SplitPages(answer.Text, AiPageChars, _aiPages);
            _aiTitle.SetText("AI ON " + name);
            TabletLayout.SetColor(_aiBody, answer.State == AiClient.State.Failed ? GlassTheme.Warn : GlassTheme.Text);
        }
        int count = Mathf.Max(1, _aiPages.Count);
        _aiPageIndex = (_aiPageIndex % count + count) % count;
        _aiShownPage = _aiPageIndex;
        _aiBody.SetText(_aiPages.Count > 0 ? _aiPages[_aiPageIndex] : "-");
        _aiPage.SetText("{0}/{1}", _aiPageIndex + 1, count);
    }

    /// <summary>Splits <paramref name="text"/> into pages of at most <paramref name="max"/> characters at word breaks.</summary>
    private static void SplitPages(string text, int max, List<string> pages)
    {
        text = (text ?? "").Replace("\r", "").Trim();
        int start = 0;
        while (start < text.Length)
        {
            int len = Math.Min(max, text.Length - start);
            if (start + len < text.Length)
            {
                int cut = text.LastIndexOf(' ', start + len, len);
                if (cut > start + max / 2)
                    len = cut - start;
            }
            pages.Add(text.Substring(start, len).Trim());
            start += len;
        }
    }

    /// <summary>
    /// Flag details view: one active flag at a time with its full (wrapped) reason and explanation. MOD PROPERTIES
    /// gets a page per mod instead, with the mod's full name and keys.
    /// </summary>
    private void RefreshDetails(PlayerInfo info, bool force)
    {
        if (!_detailsOpen)
            return;
        if (!force && ReferenceEquals(info, _detailFor) && info.Version == _detailVersion && _detailIndex == _detailShownIndex)
            return;
        _detailFor = info;
        _detailVersion = info.Version;

        _pageFlag.Clear();
        _pageMod.Clear();
        PropMod[] mods = info.PropMods;
        for (int i = 0; i < DisplayOrder.Length; i++)
        {
            Suspicion f = DisplayOrder[i];
            if (!info.HasFlag(f))
                continue;
            if (f == Suspicion.ModProperties && mods.Length > 0)
            {
                for (int m = 0; m < mods.Length; m++)
                {
                    _pageFlag.Add(f);
                    _pageMod.Add(m);
                }
                continue;
            }
            _pageFlag.Add(f);
            _pageMod.Add(-1);
        }
        int count = _pageFlag.Count;
        if (count == 0)
        {
            SetOverlay(0, refresh: false);
            return;
        }

        _detailIndex = (_detailIndex % count + count) % count;
        _detailShownIndex = _detailIndex;
        Suspicion flag = _pageFlag[_detailIndex];
        int mod = _pageMod[_detailIndex];
        Severity sev = SuspicionInfo.SeverityOf(flag);
        Color c = TabletLayout.SeverityColor(sev);

        _detailName.SetText(SuspicionInfo.Label(flag));
        TabletLayout.SetColor(_detailName, c);
        TabletLayout.SetColor(_detailSeverity, c);
        if (mod >= 0)
        {
            // One mod per page, its full name, and the keys it set.
            PropMod pm = mods[mod];
            _detailSeverity.SetText(TabletLayout.SeverityLabel(sev) + " \u00b7 MOD " + (mod + 1) + " OF " + mods.Length);
            _detailReason.SetText(pm.Name.Length > 0 ? pm.Name : "-");
            _detailWhat.SetText(pm.Known
                ? (pm.CheatMenu ? "A cheat menu. " : "A known mod. ") + "Key: " + pm.Keys + ". A key alone can be faked."
                : "A key the normal game never uses, from a mod Twisty doesn't know. Usually harmless.");
        }
        else
        {
            _detailSeverity.SetText(TabletLayout.SeverityLabel(sev));
            string reason = info.GetReason(flag);
            _detailReason.SetText(string.IsNullOrEmpty(reason) ? "-" : reason);
            _detailWhat.SetText(SuspicionInfo.Describe(flag));
        }
        _detailPage.SetText("{0}/{1}", _detailIndex + 1, count);
    }

    /// <summary>"JOINED" = PlayFab account creation date, with a short age so fresh accounts stand out.</summary>
    private void RefreshJoined(PlayerInfo info, bool force)
    {
        AccountAge.State st = AccountAge.Get(info.UserId, out DateTime created);
        int day = st == AccountAge.State.Ready ? (int)(created.Ticks / TimeSpan.TicksPerDay) : -1;
        if (!force && st == _joinedState && day == _joinedDay && string.Equals(info.UserId, _joinedFor, StringComparison.Ordinal))
            return;
        _joinedState = st;
        _joinedDay = day;
        _joinedFor = info.UserId;

        switch (st)
        {
            case AccountAge.State.Ready:
                _joined.SetText(created.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + " (" + AgeLabel(created) + ")");
                TabletLayout.SetColor(_joined, GlassTheme.Text);
                break;
            case AccountAge.State.Failed:
                _joined.SetText("UNAVAILABLE");
                TabletLayout.SetColor(_joined, GlassTheme.TextDim);
                break;
            default:
                _joined.SetText("LOOKING UP");
                TabletLayout.SetColor(_joined, GlassTheme.TextDim);
                break;
        }
    }

    private static string AgeLabel(DateTime createdUtc)
    {
        double days = (DateTime.UtcNow - createdUtc).TotalDays;
        if (days < 1)
            return "TODAY";
        if (days < 60)
            return (int)days + "D";
        if (days < 730)
            return (int)(days / 30.44) + "MO";
        return (int)(days / 365.25) + "Y";
    }
}

// =============================================================================================================
// WORLD
// =============================================================================================================

/// <summary>
/// Client-side time of day and weather overrides, media controls, and the hand camera (take out / put away). One row
/// each, captioned on the left, above a status strip of what the game shows now and the way to the BOTS view
/// (<see cref="BotsView"/>), which takes the page's place. (Hop and disconnect are on the LOBBY page.)
/// </summary>
internal sealed class WorldPage : TabletPage
{
    private readonly Transform _main;      // everything but the BOTS view
    private readonly GlassButton _botsButton;
    private BotsView? _bots;                // built the first time it is opened
    private bool _botsOpen;
    private int _shownBots = -1;
    private readonly TextMeshPro _timeValue;
    private readonly GlassButton _forceTime;
    private readonly GlassButton _clear;
    private readonly GlassButton _rain;
    private readonly GlassButton _forceWeather;
    private readonly TextMeshPro _nowTime;
    private readonly TextMeshPro _nowWeather;
    private readonly GlassButton _prev;
    private readonly GlassButton _playPause;
    private readonly GlassButton _next;
    private readonly TextMeshPro _mediaLine;
    private readonly GlassButton _camera;
    private readonly TextMeshPro _cameraState;

    private int _shownIndex = int.MinValue;
    private int _shownCamera = int.MinValue;   // see RefreshCamera: state, plus 1 << 20 while the camera is out
    private int _shownFlags = -1;
    private string? _shownNowTime;
    private string? _shownNowWeather;
    private int _shownAvailable = -1;
    private MediaState? _shownMedia;

    public WorldPage(TabletController owner, Transform parent) : base(owner, parent, "WorldPage")
    {
        _main = new GameObject("Main").transform;
        _main.SetParent(RootT, false);

        const float L = TabletLayout.Left;
        const float R = TabletLayout.Right;
        const float G = TabletLayout.Gap;
        const float rowH = 0.019f;
        const float rowStep = rowH + 0.005f;
        const float capW = 0.040f;
        const float toggleW = 0.090f;
        const float arrowW = 0.026f;
        const float segGap = 0.002f;
        const float groupLeft = L + capW;
        float groupRight = R - toggleW - 0.008f; // left control group ends here; toggles sit on the right
        float toggleX = R - toggleW * 0.5f;
        float segW = (groupRight - groupLeft - segGap) * 0.5f;
        float rowY = TabletLayout.ContentTop - 0.002f - rowH * 0.5f;

        // TIME OF DAY
        Caption("TimeCaption", rowY, "TIME");
        TabletLayout.Button(_main, "Prev", "<", groupLeft + arrowW * 0.5f, rowY, arrowW, rowH, () => StepTime(-1), 0.9f);
        TabletLayout.Button(_main, "Next", ">", groupRight - arrowW * 0.5f, rowY, arrowW, rowH, () => StepTime(+1), 0.9f);
        float valueLeft = groupLeft + arrowW + G;
        float valueW = groupRight - arrowW - G - valueLeft;
        _timeValue = ValueBox("TimeValue", valueLeft, rowY, valueW, rowH, 0.75f);
        _forceTime = TabletLayout.Button(_main, "ForceTime", "FORCE TIME", toggleX, rowY, toggleW, rowH, ToggleForceTime, 0.6f);

        // WEATHER
        rowY -= rowStep;
        Caption("WeatherCaption", rowY, "WEATHER");
        _clear = TabletLayout.Button(_main, "Clear", "CLEAR", groupLeft + segW * 0.5f, rowY, segW, rowH, () => SetRain(false), 0.65f);
        _rain = TabletLayout.Button(_main, "Rain", "RAIN", groupRight - segW * 0.5f, rowY, segW, rowH, () => SetRain(true), 0.65f);
        _forceWeather = TabletLayout.Button(_main, "ForceWeather", "FORCE WEATHER", toggleX, rowY, toggleW, rowH, ToggleForceWeather, 0.6f);

        // MEDIA: previous / play-pause / next for the desktop's media player, then what is playing.
        rowY -= rowStep;
        Caption("MediaCaption", rowY, "MEDIA");
        const float playW = 0.050f;
        _prev = TabletLayout.Button(_main, "MediaPrev", "<<", groupLeft + arrowW * 0.5f, rowY, arrowW, rowH,
            () => SendMedia(MediaCommand.Previous), 0.7f);
        float playX = groupLeft + arrowW + G + playW * 0.5f;
        _playPause = TabletLayout.Button(_main, "MediaPlay", "PLAY", playX, rowY, playW, rowH,
            () => SendMedia(MediaCommand.PlayPause), 0.55f);
        float nextX = playX + playW * 0.5f + G + arrowW * 0.5f;
        _next = TabletLayout.Button(_main, "MediaNext", ">>", nextX, rowY, arrowW, rowH, () => SendMedia(MediaCommand.Next), 0.7f);
        float lineLeft = nextX + arrowW * 0.5f + G;
        _mediaLine = ValueBox("MediaLine", lineLeft, rowY, R - lineLeft, rowH, 0.55f, TextAlignmentOptions.Left);

        // CAMERA: takes the hand camera out in front of you or puts it away (a recording goes on), and its state.
        rowY -= rowStep;
        Caption("CameraCaption", rowY, "CAMERA");
        _camera = TabletLayout.Button(_main, "Camera", "TAKE OUT", groupLeft + (groupRight - groupLeft) * 0.5f, rowY,
            groupRight - groupLeft, rowH, ToggleCamera, 0.65f);
        _cameraState = ValueBox("CameraState", R - toggleW, rowY, toggleW, rowH, 0.6f);

        // Status strip: what the game is showing right now. Beside it, the demonstration bots.
        rowY -= rowStep;
        float stripW = groupRight - L;
        var strip = UIKit.Panel(_main, "Status", new Vector3(L + stripW * 0.5f, rowY, TabletLayout.ZContent),
            new Vector2(stripW, rowH), GlassTone.Dark, 0.008f);
        Transform s = strip.transform;
        float edge = stripW * 0.5f - 0.006f;
        TabletLayout.Text(s, "NowCaption", -edge, 0f, 0.020f, 0.010f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim, "NOW");
        _nowTime = TabletLayout.Text(s, "NowTime", -edge + 0.022f, 0f, 0.068f, rowH, 0.55f, TextAlignmentOptions.Left, GlassTheme.Text);
        TabletLayout.Text(s, "SkyCaption", 0.010f, 0f, 0.020f, 0.010f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim, "SKY");
        _nowWeather = TabletLayout.Text(s, "NowWeather", 0.032f, 0f, edge - 0.032f, rowH, 0.55f, TextAlignmentOptions.Left, GlassTheme.Text);
        _botsButton = TabletLayout.Button(_main, "Bots", "BOTS", toggleX, rowY, toggleW, rowH, () => ShowBots(true), 0.6f);
    }

    private void ShowBots(bool open)
    {
        _botsOpen = open;
        if (open && _bots == null)
        {
            _bots = new BotsView(Owner, RootT, () => ShowBots(false));
            Owner.PageGrew();
        }
        TabletLayout.SetActive(_main.gameObject, !open);
        _bots?.SetVisible(open);
        Owner.RefreshNow(force: true);
    }

    private void Caption(string name, float y, string text) =>
        TabletLayout.Text(_main, name, TabletLayout.Left, y, 0.038f, 0.010f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim, text);

    /// <summary>A dark read-only box starting at <paramref name="left"/>, with one line of text.</summary>
    private TextMeshPro ValueBox(string name, float left, float y, float w, float h, float font,
        TextAlignmentOptions align = TextAlignmentOptions.Center)
    {
        var panel = UIKit.Panel(_main, name, new Vector3(left + w * 0.5f, y, TabletLayout.ZContent), new Vector2(w, h), GlassTone.Dark, 0.008f);
        return TabletLayout.Text(panel.transform, "Label", -w * 0.5f + 0.004f, 0f, w - 0.008f, h, font, align, GlassTheme.Text);
    }

    private void ToggleCamera()
    {
        HandCam.HandCamera.Instance?.ToggleFromMenu();
        Owner.RefreshNow(force: false);
    }

    private void SendMedia(MediaCommand command)
    {
        MediaControl.Send(command);
        Owner.RefreshNow(force: false);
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
        if (_botsOpen)
        {
            _bots!.Refresh(force);
            return;
        }
        int bots = Bots.BotManager.Instance != null ? Bots.BotManager.Instance.Bots.Count : 0;
        if (force || bots != _shownBots)
        {
            _shownBots = bots;
            _botsButton.SetLabel(bots == 0 ? "BOTS" : "BOTS (" + bots.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")");
        }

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

        RefreshMedia(force);
        RefreshCamera(force);

        bool available = EnvironmentController.Available;
        int avail = available ? 1 : 0;
        if (!available)
        {
            if (force || avail != _shownAvailable)
            {
                _shownAvailable = avail;
                _shownNowTime = null;
                _shownNowWeather = null;
                _nowTime.SetText("Unavailable");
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

    /// <summary>The CAMERA row: TAKE OUT or PUT AWAY, and PUT AWAY / the mode / REC m:ss beside it.</summary>
    private void RefreshCamera(bool force)
    {
        HandCam.HandCamera? cam = HandCam.HandCamera.Instance;
        Recording.Recorder? rec = Recording.Recorder.Instance;
        bool open = cam != null && cam.IsOpen;
        bool recording = rec != null && rec.RecordingFromCamera;
        int state = cam == null ? -2
            : recording ? 1000 + (int)(Time.unscaledTime - rec!.StartedAt)
            : open ? (int)cam.CurrentMode
            : -1;
        int shown = state + (open ? 1 << 20 : 0);
        if (!force && shown == _shownCamera)
            return;
        _shownCamera = shown;
        _camera.Toggled = open;
        _camera.SetLabel(open ? "PUT AWAY" : "TAKE OUT");
        if (recording)
        {
            int secs = state - 1000;
            _cameraState.SetText("REC {0}:{1:00}", secs / 60, secs % 60);
            TabletLayout.SetColor(_cameraState, GlassTheme.Bad);
            return;
        }
        _cameraState.SetText(cam == null ? "--" : open ? cam.ModeLabel : "AWAY");
        TabletLayout.SetColor(_cameraState, open ? GlassTheme.Text : GlassTheme.TextDim);
    }

    private void RefreshMedia(bool force)
    {
        MediaControl.Ensure();
        MediaState media = MediaControl.State;
        if (!force && ReferenceEquals(media, _shownMedia))
            return;
        _shownMedia = media;
        _mediaLine.SetText(media.Line);
        TabletLayout.SetColor(_mediaLine, media.CanControl && media.Known ? GlassTheme.Text : GlassTheme.TextDim);
        _playPause.SetLabel(!media.Known ? "PLAY/PAUSE" : media.Playing ? "PAUSE" : "PLAY");
        _prev.Interactable = media.CanControl;
        _playPause.Interactable = media.CanControl;
        _next.Interactable = media.CanControl;
    }
}

// =============================================================================================================
// LOBBY
// =============================================================================================================

/// <summary>
/// The room: the queue and game mode your next join asks for (through the game's computer, as its QUEUE screen and a
/// map's mode buttons do; <see cref="Lobby"/>), hop / disconnect, and what the room you're in is playing. A new
/// choice applies on the next join, so HOP lights up while it differs from the room.
/// </summary>
internal sealed class LobbyPage : TabletPage
{
    private const int ModeColumns = 4, ModeRows = 3, ModeSlots = ModeColumns * ModeRows;
    // Room value codes for _shownRoom; zero and up are the room's player count.
    private const int RoomHopping = -1, RoomJoining = -2, RoomSolo = -3;

    private readonly GlassButton[] _queues = new GlassButton[3];
    private readonly GlassButton[] _modes = new GlassButton[ModeSlots];
    private readonly GlassButton _hop;
    private readonly GlassButton _disconnect;
    private readonly TextMeshPro _roomValue;
    private readonly TextMeshPro _now;
    private readonly TextMeshPro _hint;

    private int _superSlot = -1;     // the slot showing the SUPER switch, or -1
    private int _shownModes = -1;    // Lobby.ModesVersion
    private int _shownPicks = -1;
    private int _shownRoom = int.MinValue;
    private string? _shownNow;
    private int _shownDiffers = -1;

    public LobbyPage(TabletController owner, Transform parent) : base(owner, parent, "LobbyPage")
    {
        const float L = TabletLayout.Left;
        const float R = TabletLayout.Right;
        const float G = 0.002f;
        const float capW = 0.040f;
        const float rowH = 0.019f, gridH = 0.017f, stripH = 0.017f;
        const float groupGap = 0.003f;
        const float left = L + capW;
        const float w = R - left;

        // QUEUE: DEFAULT, MINIGAMES, COMPETITIVE.
        float y = TabletLayout.ContentTop - 0.0005f - rowH * 0.5f;
        Caption("QueueCaption", y, "QUEUE");
        float queueW = (w - 2f * G) / 3f;
        for (int i = 0; i < _queues.Length; i++)
        {
            int q = i;
            _queues[i] = TabletLayout.Fit(TabletLayout.Button(RootT, "Queue" + Lobby.Queues[i], Lobby.Queues[i],
                left + queueW * 0.5f + i * (queueW + G), y, queueW, rowH, () => PickQueue(q), 0.6f));
        }

        // MODE: the map's game modes, four to a row, then the SUPER switch where the map has one.
        y -= rowH * 0.5f + groupGap + gridH * 0.5f;
        Caption("ModeCaption", y, "MODE");
        float modeW = (w - (ModeColumns - 1) * G) / ModeColumns;
        for (int i = 0; i < ModeSlots; i++)
        {
            int slot = i;
            float cx = left + modeW * 0.5f + i % ModeColumns * (modeW + G);
            float cy = y - i / ModeColumns * (gridH + G);
            _modes[i] = TabletLayout.Fit(TabletLayout.Button(RootT, "Mode" + i, "MODE", cx, cy, modeW, gridH, () => PressMode(slot), 0.55f));
            _modes[i].gameObject.SetActive(false);
        }

        // ROOM: hop to another public room (with the new choices) or leave; then the room's state.
        y -= (ModeRows - 1) * (gridH + G) + gridH * 0.5f + groupGap + rowH * 0.5f;
        Caption("RoomCaption", y, "ROOM");
        const float valueW = 0.080f;
        float segW = (w - valueW - 2f * G) * 0.5f;
        _hop = TabletLayout.Button(RootT, "Hop", "HOP", left + segW * 0.5f, y, segW, rowH, Hop, 0.65f);
        _disconnect = TabletLayout.Fit(TabletLayout.Button(RootT, "Disconnect", "DISCONNECT", left + segW * 1.5f + G, y, segW, rowH, Disconnect, 0.6f));
        var box = UIKit.Panel(RootT, "RoomValue", new Vector3(R - valueW * 0.5f, y, TabletLayout.ZContent), new Vector2(valueW, rowH), GlassTone.Dark, 0.008f);
        _roomValue = TabletLayout.Text(box.transform, "Label", -valueW * 0.5f + 0.004f, 0f, valueW - 0.008f, rowH, 0.6f, TextAlignmentOptions.Center, GlassTheme.Text);

        // Status strip: what the room you're in plays, and a nudge when HOP would switch it.
        y -= rowH * 0.5f + groupGap + stripH * 0.5f;
        var strip = UIKit.Panel(RootT, "Status", new Vector3(0f, y, TabletLayout.ZContent),
            new Vector2(TabletLayout.InnerWidth, stripH), GlassTone.Dark, 0.008f);
        Transform st = strip.transform;
        float half = TabletLayout.InnerWidth * 0.5f;
        const float hintW = 0.082f;
        TabletLayout.Text(st, "NowCaption", -half + 0.008f, 0f, 0.028f, 0.010f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim, "NOW");
        _now = TabletLayout.Text(st, "Now", -half + 0.038f, 0f, 2f * half - 0.046f - hintW, stripH, 0.6f, TextAlignmentOptions.Left, GlassTheme.Text);
        _hint = TabletLayout.Text(st, "Hint", half - 0.008f - hintW, 0f, hintW, stripH, 0.5f, TextAlignmentOptions.Right, GlassTheme.Warn);
    }

    private void Caption(string name, float y, string text) =>
        TabletLayout.Text(RootT, name, TabletLayout.Left, y, 0.038f, 0.010f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim, text);

    private void PickQueue(int q)
    {
        Lobby.SetQueue(q);
        Owner.RefreshNow(force: false);
    }

    private void PressMode(int slot)
    {
        if (slot == _superSlot)
            Lobby.ToggleSuper();
        else
            Lobby.PickMode(slot);
        Owner.RefreshNow(force: false);
    }

    private void Hop()
    {
        Lobby.Hop();
        Owner.RefreshNow(force: false);
    }

    private void Disconnect()
    {
        Lobby.Disconnect();
        Owner.RefreshNow(force: false);
    }

    public override void Refresh(bool force)
    {
        RefreshModes(force);
        RefreshPicks(force);
        RefreshRoom(force);
    }

    private void RefreshModes(bool force)
    {
        Lobby.UpdateModes();
        int version = Lobby.ModesVersion;
        if (!force && version == _shownModes)
            return;
        _shownModes = version;
        _shownPicks = -1;
        int n = Mathf.Min(Lobby.ModeCount, ModeSlots);
        for (int i = 0; i < n; i++)
            _modes[i].SetLabel(Lobby.ModeName(i));
        _superSlot = Lobby.HasSuper && n < ModeSlots ? n : -1;
        if (_superSlot >= 0)
            _modes[_superSlot].SetLabel("SUPER");
        for (int i = 0; i < ModeSlots; i++)
            TabletLayout.SetActive(_modes[i].gameObject, i < n || i == _superSlot);
    }

    private void RefreshPicks(bool force)
    {
        // One bit per mode slot (picked), then per queue: picked, and pickable.
        int picks = 0;
        int n = Mathf.Min(Lobby.ModeCount, ModeSlots);
        for (int i = 0; i < n; i++)
        {
            if (Lobby.ModePicked(i))
                picks |= 1 << i;
        }
        if (_superSlot >= 0 && Lobby.SuperOn)
            picks |= 1 << _superSlot;
        string queue = Lobby.Queue;
        for (int q = 0; q < _queues.Length; q++)
        {
            if (string.Equals(queue, Lobby.Queues[q], StringComparison.OrdinalIgnoreCase))
                picks |= 1 << (16 + q);
            if (Lobby.CanPickQueue(q))
                picks |= 1 << (20 + q);
        }
        if (!force && picks == _shownPicks)
            return;
        _shownPicks = picks;
        for (int i = 0; i < ModeSlots; i++)
            _modes[i].Toggled = (picks & (1 << i)) != 0;
        for (int q = 0; q < _queues.Length; q++)
        {
            _queues[q].Toggled = (picks & (1 << (16 + q))) != 0;
            _queues[q].Interactable = (picks & (1 << (20 + q))) != 0;
        }
    }

    private void RefreshRoom(bool force)
    {
        NetworkSystem? ns = NetworkSystem.Instance;
        bool inRoom = ns != null && ns.InRoom;
        int code = Lobby.Hopping ? RoomHopping
            : inRoom ? ns!.RoomPlayerCount
            : ns != null && ns.netState == NetSystemState.Connecting ? RoomJoining
            : RoomSolo;
        if (force || code != _shownRoom)
        {
            _shownRoom = code;
            switch (code)
            {
                case RoomHopping: _roomValue.SetText("HOPPING..."); break;
                case RoomJoining: _roomValue.SetText("JOINING..."); break;
                case RoomSolo: _roomValue.SetText("NOT IN ROOM"); break;
                default: _roomValue.SetText(code == 1 ? "1 PLAYER" : "{0} PLAYERS", code); break;
            }
            TabletLayout.SetColor(_roomValue, code >= 0 ? GlassTheme.Text : GlassTheme.TextDim);
            _hop.Interactable = code != RoomHopping;
            _disconnect.Interactable = inRoom;
        }

        string now = Lobby.RoomMode;
        if (force || !ReferenceEquals(now, _shownNow))
        {
            _shownNow = now;
            _now.SetText(now.Length > 0 ? now : "NOT IN A ROOM");
            TabletLayout.SetColor(_now, now.Length > 0 ? GlassTheme.Text : GlassTheme.TextDim);
        }

        int differs = Lobby.NextJoinDiffers ? 1 : 0;
        if (force || differs != _shownDiffers)
        {
            _shownDiffers = differs;
            _hint.SetText(differs == 1 ? "HOP TO SWITCH" : "");
            // Lit while it has something to do; in Wood a solid accent button means "on", so amber there, like the hint.
            _hop.SetTone(differs == 0 ? GlassTone.Raised : GlassTheme.Wooden ? GlassTone.Warn : GlassTone.Accent);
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
        const int cols = 4;
        const float btnH = 0.022f;
        const float toggleH = 0.0165f, toggleGap = 0.003f;
        float btnW = (TabletLayout.InnerWidth - G * (cols - 1)) / cols;

        _toggles = new[]
        {
            new Toggle("NAMETAGS", () => Settings.NametagsEnabled),
            new Toggle("SHOW FPS", () => Settings.NametagShowFps),
            new Toggle("SHOW PLATFORM", () => Settings.NametagShowPlatform),
            new Toggle("SHOW FLAGS", () => Settings.NametagShowFlags),
            new Toggle("HAPTICS", () => Settings.HapticsEnabled),
            new Toggle("MOD-PROPS FLAG", () => Settings.FlagUnknownProperties),
            new Toggle("JARVIS", () => Settings.JarvisEnabled),
            new Toggle("JARVIS IN MIC", () => Settings.JarvisSpeakInMic),
            new Toggle("UI SOUNDS", () => Settings.UiSounds),
            new Toggle("FOLLOW VIEW", () => Settings.MenuFollow),
            new Toggle("STICK CURSOR", () => Settings.StickCursor),
            new Toggle("SHARING", () => Settings.ShareEnabled),
        };

        const float top = TabletLayout.ContentTop - toggleH * 0.5f;
        for (int i = 0; i < _toggles.Length; i++)
        {
            int col = i % cols;
            int row = i / cols;
            float cx = L + btnW * 0.5f + col * (btnW + G);
            float cy = top - row * (toggleH + toggleGap);
            Toggle toggle = _toggles[i];
            toggle.Button = TabletLayout.Fit(TabletLayout.Button(RootT, "Toggle" + i, toggle.Label, cx, cy, btnW, toggleH, () =>
            {
                ConfigEntryFlip(toggle);
                Owner.RefreshNow(force: false);
            }, 0.5f), 0.34f);
        }

        // Steppers.
        const float capY = top - 2f * (toggleH + toggleGap) - toggleH * 0.5f - 0.0115f;
        float stepY = capY - 0.005f - btnH * 0.5f - 0.002f;
        float halfW = (TabletLayout.InnerWidth - 0.010f) * 0.5f;
        _fpsValue = Stepper(RootT, "LowFps", "LOW-FPS THRESHOLD", L, capY, stepY, halfW, btnH, () => StepFps(-1), () => StepFps(+1));
        _sizeValue = Stepper(RootT, "Size", "MENU SIZE", L + halfW + 0.010f, capY, stepY, halfW, btnH, () => StepSize(-1), () => StepSize(+1));

        // Recording: controller button binding (left half) and a REC toggle (right half).
        float recY = TabletLayout.ContentBottom + btnH * 0.5f + 0.002f;
        const float arrowW = 0.026f;
        TabletLayout.Button(RootT, "RecBtnMinus", "-", L + arrowW * 0.5f, recY, arrowW, btnH, () => StepRecordButton(-1), 1.0f);
        TabletLayout.Button(RootT, "RecBtnPlus", "+", L + halfW - arrowW * 0.5f, recY, arrowW, btnH, () => StepRecordButton(+1), 1.0f);
        float recValueW = halfW - 2f * (arrowW + G);
        var recPanel = UIKit.Panel(RootT, "RecBtnValue", new Vector3(L + halfW * 0.5f, recY, TabletLayout.ZContent),
            new Vector2(recValueW, btnH), GlassTone.Dark, 0.008f);
        _recButtonValue = TabletLayout.Text(recPanel.transform, "Label", -recValueW * 0.5f + 0.004f, 0f, recValueW - 0.008f, btnH, 0.6f,
            TextAlignmentOptions.Center, GlassTheme.Text);
        _rec = TabletLayout.Button(RootT, "Rec", "REC", L + halfW + 0.010f + halfW * 0.5f, recY, halfW, btnH, ToggleRecording, 0.65f);
    }

    private readonly TextMeshPro _recButtonValue;
    private readonly GlassButton _rec;
    private int _shownRecButton = -1;
    private int _shownRecSecs = -2;

    private void StepRecordButton(int dir)
    {
        var entry = Settings.RecordButton;
        if (entry == null)
            return;
        entry.Value = ((entry.Value + dir) % 5 + 5) % 5;
        Owner.RefreshNow(force: false);
    }

    private void ToggleRecording()
    {
        Recording.Recorder.Instance?.Toggle();
        Owner.RefreshNow(force: false);
    }

    internal static TextMeshPro Stepper(Transform parent, string name, string caption, float left, float capY, float y, float w, float h,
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

        int recButton = Settings.RecordButton != null ? Settings.RecordButton.Value : 0;
        if (force || recButton != _shownRecButton)
        {
            _shownRecButton = recButton;
            _recButtonValue.SetText("REC BUTTON: " + Recording.Recorder.ButtonName(recButton));
        }

        Recording.Recorder? rec = Recording.Recorder.Instance;
        int secs = rec != null && rec.IsRecording ? (int)(Time.unscaledTime - rec.StartedAt) : -1;
        if (force || secs != _shownRecSecs)
        {
            _shownRecSecs = secs;
            _rec.Toggled = secs >= 0;
            _rec.SetLabel(secs >= 0 ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "STOP REC {0}:{1:00}", secs / 60, secs % 60) : "REC");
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

// =============================================================================================================
// THEME
// =============================================================================================================

/// <summary>
/// The look (<see cref="ThemeCarousel"/>), accent colour picker (preset swatches + fine hue steps), text weight, and
/// floating or handheld menu. Changes apply live and persist; each theme keeps its own accent.
/// </summary>
internal sealed class ThemePage : TabletPage
{
    private static readonly string[] Presets =
    {
        "#EB2B36", "#FF7A1A", "#FFC629", "#8CE62E", "#26D96A", "#1AD9BF",
        "#26B3FF", "#3366FF", "#7A4DFF", "#BF40F2", "#FF59B3", "#C8CDD6",
    };
    private static readonly string[] WeightNames = { "NORMAL", "BOLD", "HEAVY" };

    private const float HueStep = 1f / 24f;   // 15 degrees

    private readonly GlassButton[] _swatches = new GlassButton[Presets.Length];
    private readonly Color[] _presetColors = new Color[Presets.Length];
    private readonly TextMeshPro _hueValue;
    private readonly TextMeshPro _weightValue;
    private readonly ThemeCarousel _themes;
    private readonly GlassButton _floating;
    private readonly GlassButton _handheld;
    private readonly GlassButton _handLock;

    private int _shownHeld = -1;   // 0 floating, 1 handheld; +2 with hand lock on
    private string? _shownHex;
    private int _shownWeight = -1;

    public ThemePage(TabletController owner, Transform parent) : base(owner, parent, "ThemePage")
    {
        const float L = TabletLayout.Left;
        const float R = TabletLayout.Right;
        const float G = TabletLayout.Gap;

        // THEME: turn the carousel; the theme in the middle is the one in use.
        _themes = ThemeCarousel.Create(RootT, TabletLayout.ContentTop, TabletLayout.InnerWidth, PickStyle);

        // ACCENT COLOUR: a row of swatches, its caption level with the carousel's dots.
        float capY = TabletLayout.ContentTop - ThemeCarousel.Height;
        TabletLayout.Text(RootT, "AccentCaption", L, capY, 0.10f, 0.010f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim, "ACCENT COLOUR");
        const float swatchH = 0.0135f;
        float swatchW = (TabletLayout.InnerWidth - G * (Presets.Length - 1)) / Presets.Length;
        float swatchY = capY - 0.0055f - swatchH * 0.5f;
        for (int i = 0; i < Presets.Length; i++)
        {
            _ = GlassTheme.TryParseHex(Presets[i], out Color c);   // constant, always valid
            _presetColors[i] = c;
            Color pick = c;
            GlassButton b = TabletLayout.Button(RootT, "Swatch" + i, "", L + swatchW * 0.5f + i * (swatchW + G), swatchY, swatchW, swatchH,
                () => PickColor(pick), tone: GlassTone.Cell);
            UIKit.Dot(b.Content, "Colour", new Vector3(0f, 0f, TabletLayout.ZContent), 0.009f, c);
            _swatches[i] = b;
        }

        // HUE (fine adjust) and TEXT WEIGHT steppers.
        const float btnH = 0.015f;
        float halfW = (TabletLayout.InnerWidth - 0.010f) * 0.5f;
        const float rightL = L + (TabletLayout.InnerWidth + 0.010f) * 0.5f;
        float stepCapY = swatchY - swatchH * 0.5f - 0.0065f;
        float stepY = stepCapY - 0.0055f - btnH * 0.5f;
        _hueValue = SettingsPage.Stepper(RootT, "Hue", "FINE HUE", L, stepCapY, stepY, halfW, btnH, () => StepHue(-1), () => StepHue(+1));
        _weightValue = SettingsPage.Stepper(RootT, "Weight", "TEXT WEIGHT", rightL, stepCapY, stepY, halfW, btnH,
            () => StepWeight(-1), () => StepWeight(+1));

        // Footer: MENU floating or handheld, HAND LOCK (handheld only), and RESET.
        const float footH = 0.014f, menuCapW = 0.030f, pickW = 0.058f, resetW = 0.056f;
        float footY = TabletLayout.ContentBottom + footH * 0.5f;
        TabletLayout.Text(RootT, "MenuCaption", L, footY, menuCapW, 0.010f, 0.5f, TextAlignmentOptions.Left, GlassTheme.TextDim, "MENU");
        _floating = Pick("Floating", "FLOATING", L + menuCapW, () => PickHeld(false));
        _handheld = Pick("Handheld", "HANDHELD", L + menuCapW + pickW + G, () => PickHeld(true));
        _handLock = Pick("HandLock", "HAND LOCK", L + menuCapW + 2f * (pickW + G), ToggleHandLock);
        TabletLayout.Button(RootT, "Reset", "RESET", R - resetW * 0.5f, footY, resetW, footH, Reset, 0.55f);

        GlassButton Pick(string name, string label, float left, Action onPress) =>
            TabletLayout.Fit(TabletLayout.Button(RootT, name, label, left + pickW * 0.5f, footY, pickW, footH, onPress, 0.55f));
    }

    private void PickStyle(UiStyle style)
    {
        GlassTheme.ApplyStyle(style);
        UiSound.Open();   // each theme has its own sounds: this is what the new one's are like
        Owner.RefreshNow(force: true);
    }

    /// <summary>The menu itself moves on the next frame (<see cref="TabletController"/> watches the setting).</summary>
    private void PickHeld(bool held)
    {
        Settings.MenuHandheld.Value = held;
        Owner.RefreshNow(force: false);
    }

    /// <summary>Fixes the held menu to the hand, or lets it face you again (<see cref="TabletController"/> watches this too).</summary>
    private void ToggleHandLock()
    {
        Settings.MenuHandLock.Value = !Settings.MenuHandLock.Value;
        Owner.RefreshNow(force: false);
    }

    private void PickColor(Color c)
    {
        GlassTheme.ApplyAccent(c);
        Owner.RefreshNow(force: true);
    }

    private void StepHue(int dir)
    {
        Color.RGBToHSV(GlassTheme.Accent, out float h, out float sat, out float v);
        if (sat < 0.05f)
        {
            // Grey has no hue to turn; give it colour first.
            sat = 0.8f;
            v = Mathf.Max(v, 0.9f);
        }
        h = Mathf.Repeat(h + dir * HueStep, 1f);
        PickColor(Color.HSVToRGB(h, sat, v));
    }

    private void StepWeight(int dir)
    {
        GlassTheme.ApplyTextWeight(GlassTheme.TextWeight + dir);
        Owner.RefreshNow(force: false);
    }

    private void Reset()
    {
        GlassTheme.ApplyTextWeight(1);
        PickColor(GlassTheme.StyleAccent);
    }

    public override void Refresh(bool force)
    {
        _themes.Show(GlassTheme.Style);
        bool inHand = Settings.MenuHandheld.Value, locked = Settings.MenuHandLock.Value;
        int held = (inHand ? 1 : 0) + (locked ? 2 : 0);
        if (force || held != _shownHeld)
        {
            _shownHeld = held;
            _floating.Toggled = !inHand;
            _handheld.Toggled = inHand;
            _handLock.Toggled = locked;
            _handLock.Interactable = inHand;
        }

        Color accent = GlassTheme.Accent;
        string hex = GlassTheme.ToHex(accent);
        if (force || !string.Equals(hex, _shownHex, StringComparison.Ordinal))
        {
            _shownHex = hex;
            _hueValue.SetText(hex);
            for (int i = 0; i < _swatches.Length; i++)
                _swatches[i].Toggled = string.Equals(GlassTheme.ToHex(_presetColors[i]), hex, StringComparison.Ordinal);
        }

        int weight = GlassTheme.TextWeight;
        if (force || weight != _shownWeight)
        {
            _shownWeight = weight;
            // A raster font has a single weight; say so instead of pretending the stepper works.
            _weightValue.SetText(GlassTheme.SupportsDilate ? WeightNames[Mathf.Clamp(weight, 0, WeightNames.Length - 1)] : "PIXEL FONT");
        }
    }
}
