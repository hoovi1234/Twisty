using System;
using System.Collections.Generic;
using TMPro;
using Twisty.Config;
using Twisty.Input;
using Twisty.Players;
using Twisty.Protection;
using UnityEngine;
using UnityEngine.Rendering;

namespace Twisty.UI;

/// <summary>
/// Alerts in a corner of your view (head-locked, on top of the world), in the tablet's glass style:
/// <list type="bullet">
/// <item>A lobby check a few seconds after you join a room: who is flagged as a likely cheater, or that nothing
/// is.</item>
/// <item>A player who becomes a likely cheater later in the room.</item>
/// <item>Each crash, lag or kick attempt the <see cref="Shield"/> blocks (repeats of the same one are quiet for a
/// while).</item>
/// </list>
/// Up to three alerts show at once, newest nearest the corner. They sit on Twisty's UI layer, so the hand camera leaves
/// them out of photos and videos. Settings are in the <c>Hud</c> config section and on the desktop Shield tab.
/// </summary>
internal sealed class Hud : MonoBehaviour
{
    // ---- layout (camera-local metres; the toast faces the eye) ------------------------------------------------
    // Text is sized for a lowered render scale (TwistyFPS): at 0.6 m a 0.75 cm cap height is about 0.7 degrees,
    // roughly 10 px even at 70% resolution.
    private const float Distance = 0.6f;
    private const float CornerX = 0.22f, CornerTop = 0.12f, CornerBottom = -0.12f;
    private const float W = 0.25f, H = 0.078f, Gap = 0.008f, Pad = 0.014f;
    private const float TitleFont = 0.95f, LineFont = 0.75f, LineSpacing = 2f;
    private const int Slots = 3;

    // ---- timing --------------------------------------------------------------------------------------------
    private const float SummaryDelay = 12f;      // detections need a few seconds of packets first
    private const float ScanEvery = 0.5f;
    private const float InSeconds = 0.18f, OutSeconds = 0.14f;
    private const float AlertSeconds = 7f, CleanSeconds = 4f, AttackSeconds = 6f;
    private const float AttackQuietSeconds = 10f;

    private sealed class Slot
    {
        public Transform Root = null!;
        public Renderer Dot = null!;
        public TextMeshPro Title = null!, Line1 = null!, Line2 = null!;
        public bool Busy;
        public float Shown;
        public float Until;
        public float Y;   // current stack offset, eased toward its target
    }

    private GameObject? _root;
    private Transform? _rootT;
    private Transform? _parent;
    private readonly Slot[] _slots = new Slot[Slots];
    private readonly List<Slot> _order = new(Slots);   // busy slots, newest first
    private readonly List<Renderer> _cameraHidden = new(24);

    private string _room = "";
    private float _summaryAt = -1f;
    private bool _summaryDone;
    private float _nextScan;
    private readonly HashSet<PlayerInfo> _alerted = new();
    private readonly List<PlayerInfo> _flagged = new(10);

    private string? _lastAttackText, _lastAttackWho;
    private float _lastAttackAt = -999f;

    internal static Hud? Instance { get; private set; }

    private static bool On => Settings.HudEnabled == null || Settings.HudEnabled.Value;

    private void Awake()
    {
        Instance = this;
        Shield.Blocked += OnBlocked;
    }

    private void OnDestroy()
    {
        Shield.Blocked -= OnBlocked;
        if (_root != null)
            Destroy(_root);
        foreach (Material m in s_onTop.Values)
            Destroy(m);
        s_onTop.Clear();
        if (Instance == this)
            Instance = null;
    }

    // ------------------------------------------------------------------ public

    /// <summary>
    /// Hides the alerts from the hand camera's picture while it draws (they hang in front of your eyes and draw over
    /// everything, so outside 1ST they would cover the shot); false shows them again.
    /// </summary>
    internal void HideFromCamera(bool hide)
    {
        if (hide)
        {
            if (_root == null || !_root.activeInHierarchy)
                return;
            _root.GetComponentsInChildren(false, _cameraHidden);
        }
        for (int i = 0; i < _cameraHidden.Count; i++)
        {
            Renderer r = _cameraHidden[i];
            if (r != null)
                r.forceRenderingOff = hide;
        }
        if (!hide)
            _cameraHidden.Clear();
    }

    /// <summary>Shows one alert. <paramref name="color"/> is the dot: Bad for cheaters and attacks, Good for clean.</summary>
    internal void Show(string title, string line1, string line2, Color color, float seconds, bool buzz)
    {
        if (!On || !EnsureBuilt())
            return;
        float now = Time.unscaledTime;

        // Reuse a free slot, else the oldest.
        Slot? slot = null;
        for (int i = 0; i < _slots.Length && slot == null; i++)
        {
            if (!_slots[i].Busy)
                slot = _slots[i];
        }
        if (slot == null)
        {
            slot = _order[_order.Count - 1];
            _order.RemoveAt(_order.Count - 1);
        }

        slot.Title.SetText(title);
        slot.Line1.SetText(line1);
        slot.Line2.SetText(line2);
        GlassTheme.TintDot(slot.Dot, color);
        slot.Busy = true;
        slot.Shown = now;
        slot.Until = now + seconds;
        slot.Y = 0f;
        _order.Insert(0, slot);
        TabletLayout.SetActive(slot.Root.gameObject, true);

        if (buzz)
        {
            HandInput.Haptic(true, 0.25f, 0.06f);
            HandInput.Haptic(false, 0.25f, 0.06f);
        }
    }

    // ------------------------------------------------------------------ frame loop

    private void Update()
    {
        try
        {
            WatchLobby();
        }
        catch (Exception ex)
        {
            Log.Once("Hud.Update", ex);
        }
    }

    private void LateUpdate()
    {
        try
        {
            if (_root == null)
                return;
            if (!On)
            {
                HideAll();
                return;
            }
            if (!Attach())
                return;
            Layout();
        }
        catch (Exception ex)
        {
            Log.Once("Hud.LateUpdate", ex);
        }
    }

    /// <summary>Keeps the HUD a child of the current main camera, so it moves exactly with your head.</summary>
    private bool Attach()
    {
        Camera? cam = Camera.main;
        if (cam == null)
            return false;
        Transform t = cam.transform;
        if (!ReferenceEquals(t, _parent))
        {
            _parent = t;
            _rootT!.SetParent(t, false);
            _rootT.localPosition = Vector3.zero;
            _rootT.localRotation = Quaternion.identity;
            _rootT.localScale = Vector3.one;
        }
        return true;
    }

    private void Layout()
    {
        float now = Time.unscaledTime;
        int corner = Settings.HudCorner != null ? Mathf.Clamp(Settings.HudCorner.Value, 0, 3) : 1;
        float sx = corner is 1 or 3 ? 1f : -1f;
        bool top = corner < 2;
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);

        for (int i = _order.Count - 1; i >= 0; i--)
        {
            Slot s = _order[i];
            if (now >= s.Until + OutSeconds)
            {
                s.Busy = false;
                _order.RemoveAt(i);
                TabletLayout.SetActive(s.Root.gameObject, false);
            }
        }

        for (int i = 0; i < _order.Count; i++)
        {
            Slot s = _order[i];
            float target = i * (H + Gap);
            s.Y = s.Y <= 0f && i == 0 ? target : Mathf.Lerp(s.Y, target, 1f - Mathf.Exp(-18f * dt));
            float x = sx * (CornerX - W * 0.5f);
            float y = top ? CornerTop - H * 0.5f - s.Y : CornerBottom + H * 0.5f + s.Y;
            var local = new Vector3(x, y, Distance);

            // Pop in, shrink out.
            float k;
            if (now < s.Shown + InSeconds)
            {
                float t = (now - s.Shown) / InSeconds;
                k = Mathf.Lerp(0.88f, 1f, 1f - (1f - t) * (1f - t) * (1f - t));
            }
            else if (now > s.Until)
            {
                k = Mathf.Lerp(1f, 0.85f, Mathf.Clamp01((now - s.Until) / OutSeconds));
            }
            else
            {
                k = 1f;
            }
            s.Root.localPosition = local;
            s.Root.localRotation = Quaternion.LookRotation(local, Vector3.up);
            s.Root.localScale = new Vector3(k, k, k);
        }
    }

    private void HideAll()
    {
        for (int i = 0; i < _order.Count; i++)
        {
            _order[i].Busy = false;
            TabletLayout.SetActive(_order[i].Root.gameObject, false);
        }
        _order.Clear();
    }

    // ------------------------------------------------------------------ lobby and cheaters

    private void WatchLobby()
    {
        NetworkSystem? ns = NetworkSystem.Instance;
        string room = ns != null && ns.InRoom ? ns.RoomName ?? "" : "";
        float now = Time.unscaledTime;
        if (!string.Equals(room, _room, StringComparison.Ordinal))
        {
            _room = room;
            _alerted.Clear();
            _summaryDone = false;
            _summaryAt = room.Length > 0 ? now + SummaryDelay : -1f;
        }
        if (room.Length == 0 || !On)
            return;

        PlayerTracker? tracker = PlayerTracker.Instance;
        if (tracker == null)
            return;
        if (!_summaryDone)
        {
            if (now >= _summaryAt)
            {
                _summaryDone = true;
                Summary(tracker);
            }
            return;
        }
        if (now < _nextScan)
            return;
        _nextScan = now + ScanEvery;

        IReadOnlyList<PlayerInfo> players = tracker.Players;
        for (int i = 0; i < players.Count; i++)
        {
            PlayerInfo p = players[i];
            if (p.Level < AlertLevel || _alerted.Contains(p))
                continue;
            _alerted.Add(p);
            AlertAbout(p);
        }
    }

    /// <summary>The alert for a newly flagged player (or demonstration bot), when those alerts are on.</summary>
    internal void AlertAbout(PlayerInfo p)
    {
        if (p.Level < AlertLevel || (Settings.HudCheaterAlerts != null && !Settings.HudCheaterAlerts.Value))
            return;
        Suspicion flag = TopFlag(p);
        Show((p.Level >= Severity.Likely ? "CHEATER: " : "FLAGGED: ") + p.DisplayName,
            SuspicionInfo.Label(flag), p.GetReason(flag).ToUpperInvariant(),
            p.Level >= Severity.Likely ? GlassTheme.Bad : GlassTheme.Warn, AlertSeconds, true);
    }

    /// <summary>A few seconds after joining: who is flagged, or that nobody is.</summary>
    private void Summary(PlayerTracker tracker)
    {
        _flagged.Clear();
        IReadOnlyList<PlayerInfo> players = tracker.Players;
        bool allLikely = true;
        for (int i = 0; i < players.Count; i++)
        {
            PlayerInfo p = players[i];
            if (p.Level < AlertLevel)
                continue;
            _flagged.Add(p);
            _alerted.Add(p);
            allLikely &= p.Level >= Severity.Likely;
        }
        if (Settings.HudLobbyAlerts != null && !Settings.HudLobbyAlerts.Value)
            return;

        if (_flagged.Count == 0)
        {
            Show("LOBBY LOOKS CLEAN", players.Count + " PLAYERS, NOBODY FLAGGED", "", GlassTheme.Good, CleanSeconds, false);
            return;
        }
        _flagged.Sort((a, b) => b.Score.CompareTo(a.Score));
        int n = _flagged.Count;
        string title = n + (allLikely ? n == 1 ? " CHEATER IN THIS LOBBY" : " CHEATERS IN THIS LOBBY" : " FLAGGED IN THIS LOBBY");
        string line2 = n >= 2 ? Entry(_flagged[1]) + (n > 2 ? "  +" + (n - 2) + " MORE" : "") : "";
        Show(title, Entry(_flagged[0]), line2, allLikely ? GlassTheme.Bad : GlassTheme.Warn, AlertSeconds, true);
    }

    private static string Entry(PlayerInfo p) => p.DisplayName + GlassTheme.Separator + SuspicionInfo.Label(TopFlag(p));

    private static Severity AlertLevel =>
        Settings.HudAlertLevel != null && Settings.HudAlertLevel.Value <= 2 ? Severity.Suspicious : Severity.Likely;

    /// <summary>The player's most severe active flag (first in bit order among equals).</summary>
    private static Suspicion TopFlag(PlayerInfo p)
    {
        Suspicion best = Suspicion.None;
        Severity bestLevel = Severity.Clean;
        Suspicion[] all = SuspicionInfo.All;
        for (int i = 0; i < all.Length; i++)
        {
            if (!p.HasFlag(all[i]))
                continue;
            Severity s = SuspicionInfo.SeverityOf(all[i]);
            if (s > bestLevel)
            {
                bestLevel = s;
                best = all[i];
            }
        }
        return best;
    }

    // ------------------------------------------------------------------ attacks

    /// <summary>
    /// A block from the Shield ("Lag attack: flood of network events"). Runs for every blocked event, so repeats of
    /// the same attack from the same player stay quiet for a while.
    /// </summary>
    private void OnBlocked(string text, string who)
    {
        try
        {
            if (!On || (Settings.HudAttackAlerts != null && !Settings.HudAttackAlerts.Value))
                return;
            float now = Time.unscaledTime;
            if (ReferenceEquals(text, _lastAttackText) && string.Equals(who, _lastAttackWho, StringComparison.Ordinal)
                && now - _lastAttackAt < AttackQuietSeconds)
                return;
            _lastAttackText = text;
            _lastAttackWho = who;
            _lastAttackAt = now;

            int colon = text.IndexOf(':');
            string title = (colon > 0 ? text.Substring(0, colon) : text).ToUpperInvariant() + " BLOCKED";
            string what = colon > 0 ? text.Substring(colon + 1).Trim().ToUpperInvariant() : "";
            Show(title, what, who.Length > 0 ? "FROM " + who : "", GlassTheme.Bad, AttackSeconds, true);
        }
        catch (Exception ex)
        {
            Log.Once("Hud.OnBlocked", ex);
        }
    }

    // ------------------------------------------------------------------ building

    private bool EnsureBuilt()
    {
        if (_root != null)
            return true;
        if (!GlassTheme.TryInit())
            return false;
        try
        {
            Build();
            return true;
        }
        catch (Exception ex)
        {
            Log.Once("Hud.Build", ex);
            if (_root != null)
                Destroy(_root);
            _root = null;
            return false;
        }
    }

    private void Build()
    {
        _root = new GameObject("TwistyHud");
        DontDestroyOnLoad(_root);
        _rootT = _root.transform;
        _root.AddComponent<OverlayBand>();

        for (int i = 0; i < Slots; i++)
        {
            var slot = new Slot();
            var t = new GameObject("Alert" + i).transform;
            t.SetParent(_rootT, false);
            slot.Root = t;
            Transform panel = UIKit.Panel(t, "Panel", Vector3.zero, new Vector2(W, H), GlassTone.Dark, 0.012f).transform;
            float l = -W * 0.5f + Pad, width = W - 2f * Pad;
            float titleY = H * 0.5f - Pad - 0.005f;
            GameObject dot = UIKit.Dot(panel, "Dot", new Vector3(l + 0.006f, titleY, TabletLayout.ZContent), 0.012f, GlassTheme.Bad);
            slot.Dot = TabletLayout.DotRenderer(dot)!;
            slot.Title = TabletLayout.Text(panel, "Title", l + 0.017f, titleY, width - 0.017f, 0.018f, TitleFont, TextAlignmentOptions.Left, GlassTheme.Text);
            // Both lines at full brightness: dim text loses too much contrast once the render scale drops.
            slot.Line1 = TabletLayout.Text(panel, "Line1", l, titleY - 0.022f, width, 0.015f, LineFont, TextAlignmentOptions.Left, GlassTheme.Text);
            slot.Line2 = TabletLayout.Text(panel, "Line2", l, titleY - 0.041f, width, 0.015f, LineFont, TextAlignmentOptions.Left, GlassTheme.Text);
            slot.Line1.characterSpacing = LineSpacing;
            slot.Line2.characterSpacing = LineSpacing;
            MakeOnTop(t);
            t.gameObject.SetActive(false);
            _slots[i] = slot;
        }
    }

    // ---- drawn over everything: copies of the UI materials that ignore depth and draw last ----------------------

    private static readonly Dictionary<Material, Material> s_onTop = new();
    private static readonly int IdZTest = Shader.PropertyToID("_ZTest");
    private static readonly int IdGuiZTest = Shader.PropertyToID("unity_GUIZTestMode");

    private static void MakeOnTop(Transform root)
    {
        foreach (TextMeshPro tmp in root.GetComponentsInChildren<TextMeshPro>(true))
        {
            if (tmp.fontSharedMaterial != null)
                tmp.fontSharedMaterial = OnTop(tmp.fontSharedMaterial, text: true);
        }
        foreach (MeshRenderer r in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (r.GetComponent<TextMeshPro>() == null && r.sharedMaterial != null)
                r.sharedMaterial = OnTop(r.sharedMaterial, text: false);
        }
    }

    private static Material OnTop(Material m, bool text)
    {
        if (s_onTop.TryGetValue(m, out Material? copy))
            return copy;
        copy = new Material(m) { name = m.name + "_Hud", hideFlags = HideFlags.HideAndDontSave };
        copy.renderQueue = m.renderQueue + 150;   // after the world, the tablet, overlays and the laser
        copy.SetFloat(IdZTest, (float)CompareFunction.Always);
        copy.SetFloat(IdGuiZTest, (float)CompareFunction.Always);
        if (text)
            Legible(copy);
        s_onTop[m] = copy;
        return copy;
    }

    /// <summary>
    /// Alert text is read at a glance, often at a lowered render scale: at least bold, with a wider, darker outline
    /// than the tablet's so letter edges stay apart over bright scenery.
    /// </summary>
    private static void Legible(Material m)
    {
        if (m.HasProperty(ShaderUtilities.ID_FaceDilate))
            m.SetFloat(ShaderUtilities.ID_FaceDilate, Mathf.Max(m.GetFloat(ShaderUtilities.ID_FaceDilate), 0.25f));
        if (m.HasProperty(ShaderUtilities.ID_OutlineWidth))
        {
            m.SetFloat(ShaderUtilities.ID_OutlineWidth, 0.2f);
            m.SetColor(ShaderUtilities.ID_OutlineColor, new Color(0f, 0f, 0f, 0.9f));
            m.EnableKeyword(ShaderUtilities.Keyword_Outline);
        }
        ShaderUtilities.UpdateShaderRatios(m);
    }
}
