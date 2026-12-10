using System;
using System.Collections.Generic;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// Fingertip pressing for the glass buttons under one root, with the tablet's rules: a press fires once on entering a
/// button's volume, only when the finger came from the front (armed last frame) or swept through the face plane
/// between frames (fast pokes), with a debounce; the nearest button in front of the finger shows hover.
/// No allocations in steady state.
/// </summary>
internal sealed class ButtonPresser
{
    private const float PressDebounce = 0.25f;
    private const float PressMargin = 0.004f;
    private const float HoverDepth = 0.025f;
    private const float ArmDepth = 0.06f;

    private HashSet<GlassButton> _inside = new();
    private HashSet<GlassButton> _insideNext = new();
    private HashSet<GlassButton> _armed = new();
    private HashSet<GlassButton> _armedNext = new();
    private GlassButton? _hover;
    private Vector3 _prevTip;
    private bool _hasPrevTip;
    private float _lastPress = -10f;

    /// <summary>Forgets the finger (call when the root hides or moves hands).</summary>
    public void Reset()
    {
        _inside.Clear();
        _armed.Clear();
        _hasPrevTip = false;
        SetHover(null);
    }

    /// <summary>
    /// Runs one frame. Returns the pressed button (already pressed), or null. <paramref name="canPress"/> false keeps
    /// hover and arming but fires nothing (e.g. while an open animation runs).
    /// </summary>
    public GlassButton? Update(Transform root, Vector3? tipN, bool canPress)
    {
        if (tipN == null)
        {
            Reset();
            return null;
        }

        Vector3 tip = tipN.Value;
        float now = Time.unscaledTime;
        canPress &= now - _lastPress >= PressDebounce;

        GlassButton? hover = null;
        float hoverDepth = float.MaxValue;
        GlassButton? fire = null;
        _insideNext.Clear();
        _armedNext.Clear();

        IReadOnlyList<GlassButton> all = GlassButton.All;
        for (int i = 0; i < all.Count; i++)
        {
            GlassButton btn = all[i];
            if (btn == null || !btn.Interactable || !btn.isActiveAndEnabled)
                continue;
            Transform bt = btn.transform;
            if (!bt.IsChildOf(root))
                continue;

            Vector3 lp = bt.InverseTransformPoint(tip);
            Vector2 half = btn.Size * 0.5f;
            bool inRect = Mathf.Abs(lp.x) <= half.x + PressMargin && Mathf.Abs(lp.y) <= half.y + PressMargin;
            bool inside = btn.HitTest(tip, PressMargin);
            bool swept = false;
            if (!inside && _hasPrevTip && lp.z >= 0f)
            {
                Vector3 pp = bt.InverseTransformPoint(_prevTip);
                if (pp.z < 0f && pp.z > -ArmDepth)
                {
                    float k = pp.z / (pp.z - lp.z);
                    Vector3 x = Vector3.LerpUnclamped(pp, lp, k);
                    swept = Mathf.Abs(x.x) <= half.x + PressMargin && Mathf.Abs(x.y) <= half.y + PressMargin;
                }
            }

            if (inside)
                _insideNext.Add(btn);
            if (inRect && lp.z < 0.002f && lp.z > -ArmDepth)
                _armedNext.Add(btn);
            if (inRect && lp.z > -HoverDepth && lp.z < 0.01f && Mathf.Abs(lp.z) < hoverDepth)
            {
                hoverDepth = Mathf.Abs(lp.z);
                hover = btn;
            }
            if (fire == null && canPress && (inside || swept) && !_inside.Contains(btn) && (_armed.Contains(btn) || swept))
                fire = btn;
        }

        (_inside, _insideNext) = (_insideNext, _inside);
        (_armed, _armedNext) = (_armedNext, _armed);
        _prevTip = tip;
        _hasPrevTip = true;
        SetHover(hover);

        if (fire == null)
            return null;
        _lastPress = now;
        _inside.Add(fire);   // a swept press can't refire next frame
        try
        {
            fire.Press();
        }
        catch (Exception ex)
        {
            Log.Once("ButtonPresser.Press", ex);
        }
        return fire;
    }

    private void SetHover(GlassButton? hover)
    {
        if (ReferenceEquals(hover, _hover))
            return;
        try
        {
            if (_hover != null)
                _hover.SetHover(false);
            hover?.SetHover(true);
        }
        catch (Exception ex)
        {
            Log.Once("ButtonPresser.Hover", ex);
        }
        _hover = hover;
    }
}
