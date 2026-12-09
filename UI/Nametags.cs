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
/// Glass nametags above every remote player: colour swatch, NAME, "PLATFORM · 72 FPS" and a suspicion badge.
/// Tags are pooled, billboarded to the main camera every LateUpdate and rebuilt (text + layout) only when the
/// player's <see cref="PlayerInfo.Version"/> or the nametag settings change, at most 5 times per second per tag.
/// </summary>
public sealed class NametagManager : MonoBehaviour
{
    public static NametagManager? Instance { get; private set; }

    private const int MaskPlatform = 1, MaskFps = 2, MaskFlags = 4;

    private readonly Dictionary<PlayerInfo, Nametag> _tags = new(16);
    private readonly List<Nametag> _active = new(16);
    private readonly Stack<Nametag> _pool = new(16);
    private readonly StringBuilder _sb = new(64);

    private Transform? _container;
    private PlayerInfo? _highlighted;
    private int _frame;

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
                 | (Get(Settings.NametagShowFlags, true) ? MaskFlags : 0);
        float maxDist = Mathf.Max(1f, Get(Settings.NametagMaxDistance, 40f));
        float userScale = Mathf.Clamp(Get(Settings.NametagScale, 1f), 0.1f, 10f);
        PlayerInfo? selected = tracker.Selected;
        float now = Time.unscaledTime;

        // Mark: bind a tag to every tracked remote player.
        _frame++;
        IReadOnlyList<PlayerInfo> players = tracker.Players;
        for (int i = 0; i < players.Count; i++)
        {
            PlayerInfo info = players[i];
            if (info == null)
                continue;
            if (!_tags.TryGetValue(info, out Nametag? tag))
                tag = Acquire(info);
            tag.SeenFrame = _frame;
        }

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

    private Nametag Acquire(PlayerInfo info)
    {
        if (_container == null)
        {
            var go = new GameObject("Twisty Nametags");
            _container = go.transform;
            _container.SetParent(transform, false);
            _container.localPosition = Vector3.zero;
            _container.localRotation = Quaternion.identity;
            _container.localScale = Vector3.one;
        }

        Nametag tag = _pool.Count > 0 ? _pool.Pop() : new Nametag(_container);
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

        // Placement.
        private const float HeadOffset = 0.42f;      // above rig.head.rigTarget, × rig.scaleFactor
        private const float NearDistance = 3f;       // natural size up to here
        private const float MaxGrowth = 2.6f;        // grows with distance up to this factor (stays readable far away)
        private const float HighlightScale = 1.12f;
        private const float RefreshInterval = 0.2f;  // ≤ 5 Hz text/layout rebuilds

        private const int FpsGood = 72;
        private const int FpsOk = 45;

        private static readonly string FpsGoodOpen = "<color=#" + ColorUtility.ToHtmlStringRGB(GlassTheme.Good) + ">";
        private static readonly string FpsWarnOpen = "<color=#" + ColorUtility.ToHtmlStringRGB(GlassTheme.Warn) + ">";
        private static readonly string FpsBadOpen = "<color=#" + ColorUtility.ToHtmlStringRGB(GlassTheme.Bad) + ">";
        private const string FpsClose = " FPS</color>";
        private const string FpsUnknown = "-- FPS";

        internal PlayerInfo? Info;
        internal int SeenFrame;

        private readonly GameObject _root;
        private readonly Transform _rootT;
        private readonly GlassPanel _pill;
        private readonly GameObject _dot;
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
        private GlassTone _severityTone = GlassTone.Base;
        private Color _color = new(-1f, -1f, -1f, -1f);
        private string? _lastName;
        private int _badgeCount = -1;
        private float _height = HeightTwoLines;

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

            Vector2 nameBox = new(TextBoxWidth, 0.032f);
            _name = UIKit.Label(pillT, "Name", Vector3.zero, nameBox, 2.0f, TextAlignmentOptions.Left, GlassTheme.Text);
            _name.fontStyle = FontStyles.Bold;
            _name.richText = false;   // names come from the network
            _name.rectTransform.pivot = new Vector2(0f, 0.5f);

            Vector2 detailBox = new(TextBoxWidth, 0.022f);
            _detail = UIKit.Label(pillT, "Detail", Vector3.zero, detailBox, 1.3f, TextAlignmentOptions.Left, GlassTheme.TextDim);
            _detail.richText = true;  // only our own colour tags + constant platform labels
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
            VRRig? rig = info?.Rig;
            if (info == null || rig == null || rig.isOfflineVRRig || !rig.gameObject.activeInHierarchy)
            {
                SetVisible(false);
                return;
            }

            // Respect the game's own hiding (invisibility, hidden player meshes).
            GameObject? anchor = rig.nameTagAnchor;
            if (anchor != null && !anchor.activeInHierarchy)
            {
                SetVisible(false);
                return;
            }

            float sf = rig.scaleFactor;
            if (!(sf > 0.01f) || sf > 50f)
                sf = 1f;

            Transform? head = rig.head != null ? rig.head.rigTarget : null;
            Vector3 pos = head != null ? head.position : rig.transform.position;
            pos.y += HeadOffset * sf;

            Vector3 toTag = pos - camPos;
            float dist = toTag.magnitude;
            if (dist > maxDist || dist < 0.05f)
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
                ApplyPillTone();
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
            _version = info.Version;
            _mask = mask;

            bool showPlatform = (mask & MaskPlatform) != 0;
            bool showFps = (mask & MaskFps) != 0;
            bool showFlags = (mask & MaskFlags) != 0;

            // Name.
            string displayName = string.IsNullOrEmpty(info.DisplayName) ? "?" : info.DisplayName;
            if (!ReferenceEquals(displayName, _lastName))
            {
                _lastName = displayName;
                _name.text = displayName;
            }

            // Swatch colour.
            Color c = info.PlayerColor;
            c.a = 1f;
            if (c != _color)
            {
                _color = c;
                UIKit.SetDotColor(_dot, c);
            }

            // Detail line: "STEAM · 72 FPS".
            bool detail = showPlatform || showFps;
            if (detail != _detailShown)
            {
                _detailShown = detail;
                _detail.gameObject.SetActive(detail);
            }
            if (detail)
            {
                sb.Clear();
                if (showPlatform)
                    sb.Append(info.Platform.Short);
                if (showPlatform && showFps)
                    sb.Append(GlassTheme.Separator);
                if (showFps)
                    AppendFps(sb, info);
                _detail.SetText(sb);
            }

            // Badge: "!3" coloured by severity.
            int count = showFlags ? CountBits((int)info.Flags) : 0;
            bool badge = count > 0;
            if (badge != _badgeShown)
            {
                _badgeShown = badge;
                _badge.SetActive(badge);
            }
            if (badge)
            {
                if (count != _badgeCount)
                {
                    _badgeCount = count;
                    _badgeText.SetText("!{0}", count);
                }
                _badgePanel.SetTone(info.Level switch
                {
                    Severity.Likely => GlassTone.Danger,
                    Severity.Suspicious => GlassTone.Warn,
                    _ => GlassTone.Dark,
                });
            }

            _severityTone = info.Level switch
            {
                Severity.Likely => GlassTone.Danger,
                Severity.Suspicious => GlassTone.Warn,
                _ => GlassTone.Base,
            };
            ApplyPillTone();

            Layout(detail, badge, count);
        }

        private void ApplyPillTone() => _pill.SetTone(_highlighted ? GlassTone.Accent : _severityTone);

        private void Layout(bool detail, bool badge, int count)
        {
            float textScale = _name.rectTransform.localScale.x;
            float nameW = _name.GetPreferredValues().x * textScale;
            float detailW = detail ? _detail.GetPreferredValues().x * _detail.rectTransform.localScale.x : 0f;
            float textW = Mathf.Clamp(Mathf.Max(nameW, detailW), MinTextWidth, MaxTextWidth);

            float height = detail ? HeightTwoLines : HeightOneLine;
            float badgeW = count >= 10 ? 0.058f : 0.046f;
            float width = Pad + DotSize + Gap + textW + (badge ? Gap + badgeW : 0f) + Pad;
            width = Mathf.Ceil(width / 0.005f) * 0.005f;   // quantize so 9-slice meshes are shared
            _height = height;

            _pill.SetSize(new Vector2(width, height), height * 0.5f);

            float left = -width * 0.5f;
            _dot.transform.localPosition = new Vector3(left + Pad + DotSize * 0.5f, 0f, -UIKit.DotLift);

            float textX = left + Pad + DotSize + Gap;
            _name.rectTransform.localPosition = new Vector3(textX, detail ? NameY : 0f, -UIKit.LabelLift);
            if (detail)
                _detail.rectTransform.localPosition = new Vector3(textX, DetailY, -UIKit.LabelLift);

            if (badge)
            {
                _badgePanel.SetSize(new Vector2(badgeW, BadgeHeight), BadgeHeight * 0.5f);
                _badge.transform.localPosition = new Vector3(width * 0.5f - Pad * 0.6f - badgeW * 0.5f, 0f, -0.001f);
            }
        }

        private static void AppendFps(StringBuilder sb, PlayerInfo info)
        {
            int fps = info.HasPacket && info.Fps >= 0 ? info.Fps : info.AvgFps;
            if (fps < 0)
            {
                sb.Append(FpsUnknown);
                return;
            }

            sb.Append(fps >= FpsGood ? FpsGoodOpen : fps >= FpsOk ? FpsWarnOpen : FpsBadOpen);
            AppendInt(sb, fps);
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
