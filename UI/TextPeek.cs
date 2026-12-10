using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// Shows the whole text of a cut-off tablet label (a long player name, mod property names, a flag reason) while
/// the fingertip hovers over it, or the mouse does on the desktop mirror. The tablet darkens behind a card with the
/// full string, and both go away as soon as the pointer leaves the label.
/// <para>Lives in its own render band (<see cref="OverlayBand"/>) so it draws over every tablet panel and label.
/// Per-frame cost is one rect test per truncated, visible label, with no allocations.</para>
/// </summary>
internal sealed class TextPeek
{
    /// <summary>Hover must rest on the same label this long before the peek opens (quick pokes don't flash it).</summary>
    private const float ShowDelay = 0.2f;
    /// <summary>The peek stays this long after the pointer leaves, so crossing a gap between letters doesn't flicker it.</summary>
    private const float HideDelay = 0.12f;
    private const float CardPad = 0.008f;
    private const float CardFont = 0.8f;
    private const float Z = -0.008f;   // in front of buttons and labels (tablet-local metres)

    private readonly Transform _face;
    private readonly GameObject _root;
    private readonly GameObject _card;
    private readonly TextMeshPro _text;
    private readonly float _cardW;
    private readonly List<TextMeshPro> _labels = new(256);

    private TextMeshPro? _candidate;
    private float _candidateSince;
    private TextMeshPro? _shown;
    private float _lastSeen;

    public TextPeek(Transform face)
    {
        _face = face;
        _root = new GameObject("TextPeek");
        Transform rootT = _root.transform;
        rootT.SetParent(face, false);
        rootT.localPosition = new Vector3(0f, 0f, Z);
        _root.AddComponent<OverlayBand>();

        UIKit.Panel(rootT, "Scrim", Vector3.zero, new Vector2(TabletLayout.Width, TabletLayout.Height), GlassTone.Scrim,
            TabletLayout.OuterRadius);
        _cardW = TabletLayout.InnerWidth - 0.016f;
        _card = UIKit.Panel(rootT, "Card", new Vector3(0f, 0f, -0.001f), new Vector2(_cardW, 0.03f), GlassTone.Raised, 0.010f);
        _text = UIKit.Label(_card.transform, "Text", Vector3.zero, new Vector2(_cardW - 2f * CardPad, 0.03f), CardFont,
            TextAlignmentOptions.Center, GlassTheme.Text);
        _text.textWrappingMode = TextWrappingModes.Normal;
        _text.overflowMode = TextOverflowModes.Overflow;
        _text.richText = false;
        _root.SetActive(false);
    }

    /// <summary>True while the full-text card is shown.</summary>
    public bool Visible => _shown != null;

    /// <summary>Re-collects the tablet's labels. Call after pages are built (pages are created lazily).</summary>
    public void Rescan(Transform tabletRoot)
    {
        _labels.Clear();
        tabletRoot.GetComponentsInChildren(true, _labels);
        for (int i = _labels.Count - 1; i >= 0; i--)
        {
            if (_labels[i].transform.IsChildOf(_root.transform))
                _labels.RemoveAt(i);
        }
    }

    /// <summary>
    /// Feeds the pointer for this frame: a world point near the tablet face, or null when there is none.
    /// <paramref name="maxDepth"/> is how far in front of the face (metres, tablet-local) still counts as hovering.
    /// Returns true when the peek just opened (for a haptic tick).
    /// </summary>
    public bool Update(Vector3? worldPoint, float maxDepth)
    {
        float now = Time.unscaledTime;
        TextMeshPro? hit = worldPoint.HasValue ? LabelAt(worldPoint.Value, maxDepth) : null;

        if (hit != null)
        {
            _lastSeen = now;
            if (!ReferenceEquals(hit, _candidate))
            {
                _candidate = hit;
                _candidateSince = now;
            }
            if (!ReferenceEquals(hit, _shown) && now - _candidateSince >= ShowDelay)
            {
                Show(hit);
                return true;
            }
            return false;
        }

        _candidate = null;
        if (_shown != null && now - _lastSeen >= HideDelay)
            Hide();
        return false;
    }

    public void Hide()
    {
        _shown = null;
        _candidate = null;
        if (_root.activeSelf)
            _root.SetActive(false);
    }

    private TextMeshPro? LabelAt(Vector3 world, float maxDepth)
    {
        Vector3 f = _face.InverseTransformPoint(world);
        if (f.z < -maxDepth || f.z > 0.01f
            || Mathf.Abs(f.x) > TabletLayout.Width * 0.5f || Mathf.Abs(f.y) > TabletLayout.Height * 0.5f)
            return null;

        for (int i = 0; i < _labels.Count; i++)
        {
            TextMeshPro t = _labels[i];
            if (t == null || !t.isActiveAndEnabled || t.overflowMode == TextOverflowModes.Overflow || !t.isTextTruncated)
                continue;
            RectTransform rt = t.rectTransform;
            Vector3 lp = rt.InverseTransformPoint(world);
            Rect r = rt.rect;
            if (lp.x >= r.xMin && lp.x <= r.xMax && lp.y >= r.yMin && lp.y <= r.yMax)
                return t;
        }
        return null;
    }

    private void Show(TextMeshPro label)
    {
        _shown = label;
        try
        {
            string full = label.text ?? "";
            _text.SetText(full);
            float s = UIKit.TextScale;
            float textW = _cardW - 2f * CardPad;
            float textH = Mathf.Max(0.012f, _text.GetPreferredValues(full, textW / s, 0f).y * s);
            float cardH = Mathf.Min(textH + 2f * CardPad, TabletLayout.Height - 0.02f);
            UIKit.SetPanelSize(_card, new Vector2(_cardW, cardH));
            UIKit.SetLabelRect(_text, new Vector2(textW, cardH - 2f * CardPad));

            // Centre the card on the label's row, kept inside the tablet, and a little above the finger's target.
            float y = _face.InverseTransformPoint(label.transform.position).y + cardH * 0.5f + 0.012f;
            float limit = TabletLayout.Height * 0.5f - 0.008f - cardH * 0.5f;
            Transform cardT = _card.transform;
            cardT.localPosition = new Vector3(0f, Mathf.Clamp(y, -limit, limit), cardT.localPosition.z);
            if (!_root.activeSelf)
                _root.SetActive(true);
        }
        catch (Exception ex)
        {
            Log.Once("TextPeek.Show", ex);
            Hide();
        }
    }
}
