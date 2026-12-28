using System;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using TMPro;
using Twisty.Config;
using Twisty.Players;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// Nametags above every remote player: colour swatch, NAME, "PLATFORM · 72 FPS" and a suspicion badge. They take the menu's
/// style (<see cref="UiStyle"/>): glass pills, Sakuraa's flat dark cards, or wooden signs with the badge as a shop button.
/// Tags are pooled, billboarded to the main camera every LateUpdate and rebuilt (text + layout) only when the
/// player's <see cref="PlayerInfo.Version"/> or the nametag settings change, at most 5 times per second per tag.
/// </summary>
public sealed class NametagManager : MonoBehaviour
{
    public static NametagManager? Instance { get; private set; }

    private const int MaskPlatform = 1, MaskFps = 2, MaskFlags = 4, MaskHz = 8, MaskStyleShift = 4;

    private readonly Dictionary<PlayerInfo, Nametag> _tags = new(16);
    private readonly List<Nametag> _active = new(16);
    private readonly Stack<Nametag> _pool = new(16);
    private readonly StringBuilder _sb = new(64);

    private Transform? _container;
    private PlayerInfo? _highlighted;
    private int _frame;

    private const int MaxBuildsPerFrame = 2;   // nametag construction (3 TMP + 2 panels) is spread over frames
    private const int PrewarmTags = 10;        // pooled up front, one per frame, so room entry finds tags ready

    /// <summary>Highlights one player's tag (Accent tone, slightly bigger), e.g. the laser's hover target. Null clears.</summary>
    public void SetHighlighted(PlayerInfo? info) => _highlighted = info;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(this);
            return;
        }
        Instance = this;
    }

    private void OnDisable()
    {
        try
        {
            ReleaseAll();
        }
        catch (Exception ex)
        {
            Twisty.Log.Once("Nametags.OnDisable", ex);
        }
    }

    private void OnDestroy()
    {
        if (Instance == this)
            Instance = null;

        _tags.Clear();
        _active.Clear();
        _pool.Clear();
        if (_container != null)
            Destroy(_container.gameObject);
        _container = null;
    }

    private void LateUpdate()
    {
        try
        {
            Tick();
        }
        catch (Exception ex)
        {
            Twisty.Log.Once("Nametags.LateUpdate", ex);
        }
    }

    private void Tick()
    {
        PlayerTracker? tracker = PlayerTracker.Instance;
        if (tracker == null || !Get(Settings.NametagsEnabled, true))
        {
            if (_active.Count > 0)
                ReleaseAll();
            return;
        }

        if (!GlassTheme.TryInit())
            return;

        Camera? cam = GlassTheme.MainCamera();
        if (cam == null)
            return;

        Vector3 camPos = cam.transform.position;
        int mask = (Get(Settings.NametagShowPlatform, true) ? MaskPlatform : 0)
                 | (Get(Settings.NametagShowFps, true) ? MaskFps : 0)
                 | (Get(Settings.NametagShowFlags, true) ? MaskFlags : 0)
                 | (Get(Settings.NametagShowHz, false) ? MaskHz : 0)
                 | ((int)GlassTheme.Style << MaskStyleShift)
                 | (GlassTheme.FpsRedBelow << 8)     // threshold changes recolour the FPS text
                 | (GlassTheme.FpsAmberBelow << 18);
        float maxDist = Mathf.Max(1f, Get(Settings.NametagMaxDistance, 40f));
        float userScale = Mathf.Clamp(Get(Settings.NametagScale, 1f), 0.1f, 10f);
        PlayerInfo? selected = tracker.Selected;
        float now = Time.unscaledTime;

        // Mark: bind a tag to every tracked remote player (and demonstration bot).
        _frame++;
        int built = 0;
        IReadOnlyList<PlayerInfo> players = tracker.Shown;
        for (int i = 0; i < players.Count; i++)
        {
            PlayerInfo info = players[i];
            if (info == null)
                continue;
            if (!_tags.TryGetValue(info, out Nametag? tag))
            {
                if (_pool.Count == 0)
                {
                    if (built >= MaxBuildsPerFrame)
                        continue;   // gets a tag on a later frame
                    built++;
                }
                tag = Acquire(info);
            }
            tag.SeenFrame = _frame;
        }

        if (built == 0 && _pool.Count + _active.Count < PrewarmTags)
            _pool.Push(new Nametag(EnsureContainer()));

        // Sweep + update.
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            Nametag tag = _active[i];
            if (tag.SeenFrame != _frame || tag.Info == null)
            {
                ReleaseAt(i);
                continue;
            }

            PlayerInfo info = tag.Info;
            bool highlighted = ReferenceEquals(info, _highlighted) || ReferenceEquals(info, selected);
            try
            {
                tag.Tick(camPos, maxDist, userScale, mask, highlighted, now, _sb);
            }
            catch (Exception ex)
            {
                tag.SetVisible(false);
                Twisty.Log.Once("Nametags.Tag", ex);
            }
        }
    }

    private Transform EnsureContainer()
    {
        if (_container == null)
        {
            var go = new GameObject("Twisty Nametags");
            go.AddComponent<NametagBand>();
            _container = go.transform;
            _container.SetParent(transform, false);
            _container.localPosition = Vector3.zero;
            _container.localRotation = Quaternion.identity;
            _container.localScale = Vector3.one;
        }
        return _container;
    }

    private Nametag Acquire(PlayerInfo info)
    {
        Nametag tag = _pool.Count > 0 ? _pool.Pop() : new Nametag(EnsureContainer());
        tag.Bind(info);
        _tags[info] = tag;
        _active.Add(tag);
        return tag;
    }

    private void ReleaseAt(int index)
    {
        Nametag tag = _active[index];
        int last = _active.Count - 1;
        _active[index] = _active[last];
        _active.RemoveAt(last);

        if (tag.Info != null)
            _tags.Remove(tag.Info);
        tag.Unbind();
        _pool.Push(tag);
    }

    private void ReleaseAll()
    {
        for (int i = _active.Count - 1; i >= 0; i--)
            ReleaseAt(i);
        _tags.Clear();
    }

    private static bool Get(ConfigEntry<bool>? e, bool fallback) => e != null ? e.Value : fallback;

    private static float Get(ConfigEntry<float>? e, float fallback) => e != null ? e.Value : fallback;

    // ====================================================================== one tag

    private sealed class Nametag
    {
        // Layout (metres, tag-local, before distance/user scaling).
        private const float Pad = 0.014f;
        private const float Gap = 0.011f;
        private const float DotSize = 0.026f;
        private const float HeightTwoLines = 0.074f;
        private const float HeightOneLine = 0.05f;
        private const float NameY = 0.0135f;
        private const float DetailY = -0.0185f;
        private const float BadgeHeight = 0.034f;
        private const float TextBoxWidth = 0.6f;
        private const float MinTextWidth = 0.04f;
        private const float MaxTextWidth = 0.42f;

        // The opaque styles: a dark patch behind the detail line, so its FPS colours read on any body, and what sits on the
        // body stands further out, as the body writes depth.
        private const float PatchHeight = 0.025f;
        private const float PatchPad = 0.005f;
        private const float PatchLift = 0.002f;
        private const float FlatLift = 0.004f;
        private const float RimWidth = 0.002f;

        // Placement.
        private const float HeadOffset = 0.42f;      // above rig.head.rigTarget, × rig.scaleFactor
        private const float NearDistance = 3f;       // natural size up to here
        private const float MaxGrowth = 5.5f;        // grows with distance (to ~16 m) so name/platform/FPS stay readable at 10-15 m
        private const float HighlightScale = 1.12f;
        private const float RefreshInterval = 0.2f;  // ≤ 5 Hz text/layout rebuilds

        private static readonly string FpsGoodOpen = "<color=#" + ColorUtility.ToHtmlStringRGB(GlassTheme.Good) + ">";
        private static readonly string FpsWarnOpen = "<color=#" + ColorUtility.ToHtmlStringRGB(GlassTheme.Warn) + ">";
        private static readonly string FpsBadOpen = "<color=#" + ColorUtility.ToHtmlStringRGB(GlassTheme.Bad) + ">";
        private const float BoxSlack = 0.004f;
        private const string FpsClose = " FPS</color>";
        private const string FpsUnknown = "-- FPS";

        internal PlayerInfo? Info;
        internal int SeenFrame;

        private readonly GameObject _root;
        private readonly Transform _rootT;
        private readonly GlassPanel _pill;
        private readonly GameObject _dot;
        private readonly GameObject _dotRim;
        private readonly GlassPanel _patch;
        private readonly TextMeshPro _name;
        private readonly TextMeshPro _detail;
        private readonly GameObject _badge;
        private readonly GlassPanel _badgePanel;
        private readonly TextMeshPro _badgeText;

        private bool _visible;
        private bool _detailShown;
        private bool _badgeShown;
        private int _version = int.MinValue;
        private int _mask = -1;
        private float _nextRefresh;
        private bool _highlighted;
        private Color _color = new(-1f, -1f, -1f, -1f);
        private string? _lastName;
        private int _badgeCount = -1;
        private float _height = HeightTwoLines;
        private string? _lastPlatform;
        private int _lastFps = int.MinValue;
        private int _lastFpsClass = -1;
        private int _lastHz = -1;
        private Severity _level;
        private float _nameW = -1f;
        private float _detailW = -1f;
        private float _boxW = -1f;
        private float _woodW;   // Wood: the sign's width, which only grows until something other than the FPS changes

        internal Nametag(Transform container)
        {
            _root = new GameObject("Nametag");
            _rootT = _root.transform;
            _rootT.SetParent(container, false);
            _root.layer = GlassTheme.Layer;

            GameObject pillGo = UIKit.Panel(_rootT, "Pill", Vector3.zero, new Vector2(0.2f, HeightTwoLines), GlassTone.Base, HeightTwoLines * 0.5f);
            _pill = pillGo.GetComponent<GlassPanel>();
            Transform pillT = pillGo.transform;

            _dot = UIKit.Dot(pillT, "Swatch", Vector3.zero, DotSize, Color.white);
            // A brown gorilla's dot would vanish on Wood.
            _dotRim = UIKit.Dot(pillT, "SwatchRim", Vector3.zero, DotSize + 2f * RimWidth, new Color(0.13f, 0.10f, 0.08f, 1f));
            _patch = UIKit.Panel(pillT, "Patch", Vector3.zero, new Vector2(0.1f, PatchHeight), GlassTone.Chip, PatchHeight * 0.5f).GetComponent<GlassPanel>();

            // Boxes are at least 0.024 m per unit of font size tall: Ellipsis/Truncate also clip vertically.
            Vector2 nameBox = new(TextBoxWidth, 0.05f);
            _name = UIKit.Label(pillT, "Name", Vector3.zero, nameBox, 2.0f, TextAlignmentOptions.Left, GlassTheme.Text);
            _name.fontStyle = FontStyles.Bold;
            _name.richText = false;   // names come from the network
            _name.overflowMode = TabletLayout.ClipModeFor(_name);
            _name.rectTransform.pivot = new Vector2(0f, 0.5f);

            Vector2 detailBox = new(TextBoxWidth, 0.042f);
            _detail = UIKit.Label(pillT, "Detail", Vector3.zero, detailBox, 1.7f, TextAlignmentOptions.Left, GlassTheme.TextDim);
            _detail.richText = true;  // only our own colour tags + constant platform labels
            _detail.overflowMode = TabletLayout.ClipModeFor(_detail);
            _detail.rectTransform.pivot = new Vector2(0f, 0.5f);

            _badge = UIKit.Panel(pillT, "Badge", Vector3.zero, new Vector2(0.046f, BadgeHeight), GlassTone.Danger, BadgeHeight * 0.5f);
            _badgePanel = _badge.GetComponent<GlassPanel>();
            _badgeText = UIKit.Label(_badge.transform, "Count", Vector3.zero, new Vector2(0.06f, 0.03f), 1.5f, TextAlignmentOptions.Center, GlassTheme.Text);
            _badgeText.fontStyle = FontStyles.Bold;
            _badgeText.richText = false;
            _badge.SetActive(false);
            _badgeShown = false;
            _detailShown = true;

            _root.SetActive(false);
        }

        internal void Bind(PlayerInfo info)
        {
            Info = info;
            _version = int.MinValue;
            _mask = -1;
            _nextRefresh = 0f;
            _lastName = null;
            _badgeCount = -1;
            _lastPlatform = null;
            _lastFps = int.MinValue;
            _lastFpsClass = -1;
            _level = default;
            _nameW = -1f;
            _detailW = -1f;
            _color = new Color(-1f, -1f, -1f, -1f);
            _highlighted = false;
            _visible = false;
            _root.SetActive(false);
        }

        internal void Unbind()
        {
            Info = null;
            SetVisible(false);
        }

        internal void SetVisible(bool visible)
        {
            if (_visible == visible)
                return;
            _visible = visible;
            _root.SetActive(visible);
        }

        internal void Tick(Vector3 camPos, float maxDist, float userScale, int mask, bool highlighted, float now, StringBuilder sb)
        {
            PlayerInfo? info = Info;
            if (info == null || !PlayerBody.TryGet(info, out PlayerBody body))
            {
                SetVisible(false);
                return;
            }

            // Respect the game's own hiding (invisibility, hidden player meshes).
            GameObject? anchor = info.Bot == null ? info.Rig.nameTagAnchor : null;
            if (anchor != null && !anchor.activeInHierarchy)
            {
                SetVisible(false);
                return;
            }

            float sf = body.Scale;
            Vector3 pos = body.Head;
            pos.y += HeadOffset * sf;

            Vector3 toTag = pos - camPos;
            float dist = toTag.magnitude;
            // Hysteresis: a tag hovering at the distance limit must not flip its hierarchy active state every frame.
            float limit = _visible ? maxDist : maxDist - Mathf.Min(1f, maxDist * 0.1f);
            if (dist > limit || dist < 0.05f)
            {
                SetVisible(false);
                return;
            }

            SetVisible(true);

            // Content: rebuild only on change, throttled.
            bool needsRefresh = info.Version != _version || mask != _mask;
            if (needsRefresh && now >= _nextRefresh)
            {
                _nextRefresh = now + RefreshInterval;
                Refresh(info, mask, sb);
            }

            if (highlighted != _highlighted)
            {
                _highlighted = highlighted;
                ApplyTones();
            }

            // Placement: billboard, grow with distance so far tags stay legible, keep the bottom above the head.
            float growth = Mathf.Clamp(dist / NearDistance, 1f, MaxGrowth);
            float s = userScale * sf * growth * (highlighted ? HighlightScale : 1f);
            pos.y += Mathf.Max(0f, s - sf) * _height * 0.5f;

            Vector3 forward = pos - camPos;
            Quaternion rot = forward.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(forward, Vector3.up) : _rootT.rotation;
            _rootT.SetPositionAndRotation(pos, rot);
            _rootT.localScale = new Vector3(s, s, s);
        }

        private void Refresh(PlayerInfo info, int mask, StringBuilder sb)
        {
            // Version also bumps for ping / average / minimum FPS and flag-reason text, none of which the tag shows,
            // so every step below compares what is actually displayed and only touches TMP / layout on a real change.
            _version = info.Version;
            bool layoutDirty = mask != _mask;
            if (layoutDirty)
                _woodW = 0f;
            _mask = mask;

            bool showPlatform = (mask & MaskPlatform) != 0;
            bool showFps = (mask & MaskFps) != 0;
            bool showFlags = (mask & MaskFlags) != 0;

            // Name.
            string displayName = string.IsNullOrEmpty(info.DisplayName) ? "?" : info.DisplayName;
            if (!string.Equals(displayName, _lastName, StringComparison.Ordinal))
            {
                _lastName = displayName;
                _name.text = displayName;
                _nameW = -1f;
                _woodW = 0f;
                layoutDirty = true;
            }

            // Swatch colour.
            Color c = info.PlayerColor;
            c.a = 1f;
            if (c != _color)
            {
                _color = c;
                UIKit.SetDotColor(_dot, c);
            }

            // Detail line: "STEAM · 72 FPS", or "QUEST · 88/90 FPS" with the headset's refresh rate.
            bool detail = showPlatform || showFps;
            if (detail != _detailShown)
            {
                _detailShown = detail;
                _detail.gameObject.SetActive(detail);
                layoutDirty = true;
            }
            if (detail)
            {
                string? platform = showPlatform ? info.Platform.Short : null;
                int fps = showFps ? DisplayFps(info) : int.MinValue;
                int fpsClass = showFps ? FpsClass(fps) : -1;
                int hz = showFps && (mask & MaskHz) != 0 ? info.HeadsetHz : -1;
                if (layoutDirty || fps != _lastFps || fpsClass != _lastFpsClass || hz != _lastHz
                    || !string.Equals(platform, _lastPlatform, StringComparison.Ordinal))
                {
                    _lastPlatform = platform;
                    _lastFps = fps;
                    _lastFpsClass = fpsClass;
                    _lastHz = hz;

                    sb.Clear();
                    if (platform != null)
                        sb.Append(platform);
                    if (showPlatform && showFps)
                        sb.Append(GlassTheme.Separator);
                    if (showFps)
                        AppendFps(sb, fps, fpsClass, hz);
                    _detail.SetText(sb);
                    _detailW = -1f;
                    layoutDirty = true;
                }
            }

            // Badge: "!3" coloured by severity.
            int count = showFlags ? CountBits((int)info.Flags) : 0;
            bool badge = count > 0;
            if (badge != _badgeShown)
            {
                _badgeShown = badge;
                _badge.SetActive(badge);
                _woodW = 0f;
                layoutDirty = true;
            }
            if (badge)
            {
                if (count != _badgeCount)
                {
                    _badgeCount = count;
                    _badgeText.SetText("!{0}", count);
                    layoutDirty = true;
                }
            }

            _level = info.Level;
            ApplyTones();

            if (layoutDirty)
                Layout(detail, badge, count);
        }

        /// <summary>Body and badge colours for the severity, the highlight and the style. Does nothing when they are already right.</summary>
        private void ApplyTones()
        {
            (GlassTone body, GlassTone badge) = _level switch
            {
                Severity.Likely => (GlassTone.SignDanger, GlassTone.Danger),
                Severity.Suspicious => (GlassTone.SignWarn, GlassTone.Warn),
                _ => (GlassTone.Base, GlassTone.Dark),
            };
            // Sakuraa's flat colours: a badge in the body's own colour wouldn't show.
            if (GlassTheme.Style == UiStyle.Sakuraa && !_highlighted)
                badge = GlassTone.Dark;
            _pill.SetTone(_highlighted ? GlassTone.SignOn : body);
            _badgePanel.SetTone(badge);
            _badgeText.color = GlassTheme.ButtonInk(badge, GlassTheme.TagBand, dim: false);
        }

        private void Layout(bool detail, bool badge, int count)
        {
            // Preferred widths are a full TMP layout pass each: recompute only after the text changed.
            float textScale = _name.rectTransform.localScale.x;
            if (_nameW < 0f)
                _nameW = _name.GetPreferredValues().x * textScale;
            if (detail && _detailW < 0f)
                _detailW = _detail.GetPreferredValues().x * _detail.rectTransform.localScale.x;
            float nameW = _nameW;
            float detailW = detail ? _detailW : 0f;
            float textW = Mathf.Clamp(Mathf.Max(nameW, detailW), MinTextWidth, MaxTextWidth);

            // Clip long text to the pill (ellipsis) instead of letting it run under the badge.
            if (!Mathf.Approximately(textW, _boxW))
            {
                _boxW = textW;
                SetBoxWidth(_name, textW + BoxSlack);
                SetBoxWidth(_detail, textW + BoxSlack);
            }

            float height = detail ? HeightTwoLines : HeightOneLine;
            float badgeW = count >= 10 ? 0.058f : 0.046f;
            float width = Pad + DotSize + Gap + textW + (badge ? Gap + badgeW : 0f) + Pad;
            width = Quantize(width, 0.005f);
            bool flat = GlassTheme.Flat, wooden = GlassTheme.Wooden;
            if (wooden)
                width = _woodW = Mathf.Max(width, _woodW);   // a new width is a new board: don't recut it for every FPS digit
            _height = height;

            _pill.SetSize(new Vector2(width, height), height * 0.5f);

            float left = -width * 0.5f;
            float dotX = left + Pad + DotSize * 0.5f;
            _dot.transform.localPosition = new Vector3(dotX, 0f, flat ? -FlatLift : -UIKit.DotLift);
            _dotRim.transform.localPosition = new Vector3(dotX, 0f, -FlatLift + 0.0015f);
            if (_dotRim.activeSelf != wooden)
                _dotRim.SetActive(wooden);

            float textX = left + Pad + DotSize + Gap;
            float textZ = flat ? -FlatLift : -UIKit.LabelLift;
            _name.rectTransform.localPosition = new Vector3(textX, detail ? NameY : 0f, textZ);
            if (detail)
                _detail.rectTransform.localPosition = new Vector3(textX, DetailY, textZ);

            bool patch = detail && flat;
            if (_patch.gameObject.activeSelf != patch)
                _patch.gameObject.SetActive(patch);
            if (patch)
            {
                float patchW = Quantize(Mathf.Min(detailW, textW) + 2f * PatchPad, 0.002f);
                _patch.SetSize(new Vector2(patchW, PatchHeight), PatchHeight * 0.5f);
                _patch.transform.localPosition = new Vector3(textX - PatchPad + patchW * 0.5f, DetailY, -PatchLift);
            }

            if (badge)
            {
                _badgePanel.SetSize(new Vector2(badgeW, BadgeHeight), BadgeHeight * 0.5f);
                float badgeZ = wooden ? -WoodArt.SignCubeLift : flat ? -PatchLift : -0.001f;
                _badge.transform.localPosition = new Vector3(width * 0.5f - Pad * (wooden ? 1f : 0.6f) - badgeW * 0.5f, 0f, badgeZ);
            }
        }

        /// <summary>Up to a whole number of steps, so tags share meshes.</summary>
        private static float Quantize(float width, float step) => Mathf.Ceil(width / step) * step;

        private static void SetBoxWidth(TextMeshPro t, float meters)
        {
            RectTransform rt = t.rectTransform;
            float s = rt.localScale.x;
            if (s <= 0f)
                return;
            Vector2 size = rt.sizeDelta;
            size.x = meters / s;
            rt.sizeDelta = size;
        }

        private static int DisplayFps(PlayerInfo info) => info.HasPacket && info.Fps >= 0 ? info.Fps : info.AvgFps;

        /// <summary>0 unknown, 1 good, 2 warn, 3 bad (thresholds follow the Low-FPS setting).</summary>
        private static int FpsClass(int fps) => fps < 0 ? 0 : fps >= GlassTheme.FpsAmberBelow ? 1 : fps >= GlassTheme.FpsRedBelow ? 2 : 3;

        private static void AppendFps(StringBuilder sb, int fps, int fpsClass, int hz)
        {
            if (fpsClass == 0)
            {
                sb.Append(FpsUnknown);
                return;
            }

            sb.Append(fpsClass == 1 ? FpsGoodOpen : fpsClass == 2 ? FpsWarnOpen : FpsBadOpen);
            AppendInt(sb, fps);
            if (hz > 0)
            {
                sb.Append('/');
                AppendInt(sb, hz);
            }
            sb.Append(FpsClose);
        }

        // StringBuilder.Append(int) allocates on .NET Framework/Mono; write digits by hand.
        private static void AppendInt(StringBuilder sb, int value)
        {
            if (value < 0)
            {
                sb.Append('-');
                value = -value;
            }
            if (value >= 10)
                AppendInt(sb, value / 10);
            sb.Append((char)('0' + value % 10));
        }

        private static int CountBits(int v)
        {
            int n = 0;
            while (v != 0)
            {
                v &= v - 1;
                n++;
            }
            return n;
        }
    }
}
