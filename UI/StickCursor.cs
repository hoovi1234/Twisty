using System;
using System.Collections.Generic;
using Twisty.Input;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// The menu's thumbstick cursor: a white dot in a thick black ring, moved by the stick of the controller the menu was
/// opened with, whose trigger clicks what is under it. It appears when the stick is moved and goes over everything the
/// laser can click on the menu: its face, the icon strip and the player card, where holding the trigger drags.
/// <see cref="LaserPointer"/> decides when a hand pointing at the menu takes over from it. No allocations per frame.
/// </summary>
internal sealed class StickCursor
{
    // Menu-local metres (the menu's own size and scale apply on top).
    private const float Size = 0.0092f;
    private const float DotSize = 0.0048f;
    private const float Speed = 0.36f;          // per second at full tilt
    private const float Curve = 1.9f;           // a light push creeps, for small buttons
    private const float EaseRate = 28f;
    private const float Reach = 0.0095f;        // crosses the gaps between the menu, the icon strip and the card
    private const float Lift = 0.0025f;
    private const float Standoff = 0.15f;       // it looks for what is under it from this far in front

    /// <summary>The stick counts as pushed past this (0..1).</summary>
    internal const float DeadZone = 0.2f;

    private readonly Transform _root;
    private readonly Transform _face;
    private readonly GameObject _go;
    private readonly Transform _t;
    private readonly Material _ringMat, _dotMat;

    private Vector2 _at;            // on the face's plane
    private Vector2 _velocity;
    private UiHit _hit;
    private GlassButton? _hover;
    private LaserSurface? _drag;
    private int _clickFrame = -1;

    /// <summary>It is out, and has the menu to itself.</summary>
    public bool Active { get; private set; }

    /// <summary>Seconds since the stick last moved it.</summary>
    public float Idle { get; private set; }

    /// <summary>It is dragging, or clicked this very frame: not the moment to take the menu away from it.</summary>
    public bool Busy => _drag != null || _clickFrame == Time.frameCount;

    /// <summary>Where it is on the glass, or null.</summary>
    public Vector3? Point => Active ? _hit.Point : null;

    public StickCursor(Transform root, Transform face)
    {
        _root = root;
        _face = face;
        _go = new GameObject("StickCursor");
        _t = _go.transform;
        _t.SetParent(root, false);
        _ringMat = GlassTheme.CreatePointerMaterial(Color.black, 0);
        _dotMat = GlassTheme.CreatePointerMaterial(Color.white, 1);
        Disc("Ring", Size, 0f, _ringMat);
        Disc("Dot", DotSize, -0.0002f, _dotMat);
        _go.SetActive(false);
    }

    private void Disc(string name, float size, float z, Material material)
    {
        var go = new GameObject(name);
        Transform t = go.transform;
        t.SetParent(_t, false);
        t.localPosition = new Vector3(0f, 0f, z);
        t.localScale = new Vector3(size, size, 1f);
        go.AddComponent<MeshFilter>().sharedMesh = GlassTheme.Circle;
        MeshRenderer r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        GlassTheme.Configure(r);
    }

    /// <summary>One frame, with the stick and trigger of the <paramref name="left"/> or right controller.</summary>
    public void Update(bool left, float dt)
    {
        Vector2 stick = HandInput.Stick(left);
        float push = stick.magnitude;
        bool moving = push > DeadZone;
        if (!Active)
        {
            if (!moving)
                return;
            Show(left);
        }

        if (moving)
        {
            Idle = 0f;
            float k = Mathf.Clamp01((push - DeadZone) / (1f - DeadZone));
            Vector2 want = stick * (Mathf.Pow(k, Curve) * Speed / push);
            _velocity = Vector2.Lerp(_velocity, want, 1f - Mathf.Exp(-EaseRate * dt));
            _at = Keep(_at + _velocity * dt);
        }
        else
        {
            Idle += dt;
            _velocity = Vector2.zero;   // stops where you let go
        }

        Aim();
        bool held = left ? HandInput.LeftTrigger : HandInput.RightTrigger;
        if (_drag != null)
            Drag(held);
        else
        {
            SetHover(_hit.Button, left);
            if (HandInput.TriggerDown(left) && _hit.Surface != null && _hit.Surface.Ready)
            {
                _clickFrame = Time.frameCount;
                _drag = LaserUi.Click(_hit, left);
                if (!Active)
                    return;   // the button put the menu away, or in the other hand
            }
        }
        Draw(held);
    }

    /// <summary>Puts it away until the stick is moved again; it comes back where it was.</summary>
    public void Hide()
    {
        if (!Active)
            return;
        Active = false;
        LaserSurface? drag = _drag;
        _drag = null;
        if (drag != null)
            drag.Release();
        SetHover(null, false);
        _hit = default;
        if (_go != null)
            _go.SetActive(false);
    }

    public void Destroy()
    {
        UnityEngine.Object.Destroy(_ringMat);
        UnityEngine.Object.Destroy(_dotMat);
    }

    private void Show(bool left)
    {
        Active = true;
        _velocity = Vector2.zero;
        // It takes over from this hand's laser where that points; otherwise it is where you left it.
        LaserPointer? laser = LaserPointer.Instance;
        if (laser != null && laser.PointingLeft == left && laser.UiPointOn(_root) is { } at)
        {
            Vector3 p = _face.InverseTransformPoint(at);
            _at = new Vector2(p.x, p.y);
        }
        _at = Keep(_at);
        _go.SetActive(true);
        HandInput.Haptic(left, 0.08f, 0.015f);
    }

    /// <summary>What is under it: the same test as the laser's, straight at the menu.</summary>
    private void Aim()
    {
        Vector3 from = _face.TransformPoint(new Vector3(_at.x, _at.y, -Standoff));
        Vector3 dir = _face.forward;
        if (_drag != null)
        {
            // Held to the card's plane, past its edges too, like a laser drag.
            if (LaserSurface.RayPlane(_drag.transform, from, dir, out float distance, out _))
            {
                _hit.Point = from + dir * distance;
                _hit.Normal = -_drag.transform.forward;
            }
            return;
        }
        if (LaserUi.Raycast(from, dir, out _hit, _root))
            return;
        _hit.Point = _face.TransformPoint(new Vector3(_at.x, _at.y, 0f));   // between two panels
        _hit.Normal = -dir;
    }

    private void Drag(bool held)
    {
        LaserSurface drag = _drag!;
        if (!held || !drag.isActiveAndEnabled)
        {
            _drag = null;
            drag.Release();
            return;
        }
        Vector3 local = drag.transform.InverseTransformPoint(_hit.Point);
        drag.Drag(new Vector2(local.x, local.y));
    }

    private void Draw(bool pressed)
    {
        float scale = _root.lossyScale.x;
        float lift = Lift + (GlassTheme.Wooden ? WoodArt.CubeLift : 0f);   // in front of Wood's buttons, which stand out
        _t.SetPositionAndRotation(_hit.Point + _hit.Normal * (lift * scale), Quaternion.LookRotation(-_hit.Normal, _face.up));
        float s = pressed ? 0.82f : 1f;
        _t.localScale = new Vector3(s, s, s);
    }

    private void SetHover(GlassButton? button, bool left)
    {
        if (ReferenceEquals(button, _hover))
            return;
        GlassButton? before = _hover;
        _hover = button;
        if (before != null)
            before.SetHover(false);
        if (button == null)
            return;
        button.SetHover(true);
        HandInput.Haptic(left, 0.05f, 0.01f);
        UiSound.Hover();
    }

    /// <summary>
    /// The nearest place to <paramref name="p"/> it can be: on one of the menu's faces, or in the gap between two.
    /// </summary>
    private Vector2 Keep(Vector2 p)
    {
        bool on = false;
        float nearest = float.MaxValue;
        Vector2 near = p, min = new(float.MaxValue, float.MaxValue), max = new(float.MinValue, float.MinValue);
        IReadOnlyList<LaserSurface> all = LaserSurface.All;
        for (int i = 0; i < all.Count; i++)
        {
            LaserSurface s = all[i];
            if (s == null || !s.isActiveAndEnabled || !s.transform.IsChildOf(_root))
                continue;
            Vector2 half = s.Size * 0.5f;
            Vector2 a = _face.InverseTransformPoint(s.transform.TransformPoint(new Vector3(-half.x, -half.y, 0f)));
            Vector2 b = _face.InverseTransformPoint(s.transform.TransformPoint(new Vector3(half.x, half.y, 0f)));
            Vector2 lo = Vector2.Min(a, b), hi = Vector2.Max(a, b);
            min = Vector2.Min(min, lo);
            max = Vector2.Max(max, hi);
            var c = new Vector2(Mathf.Clamp(p.x, lo.x, hi.x), Mathf.Clamp(p.y, lo.y, hi.y));
            on |= Mathf.Abs(c.x - p.x) <= Reach && Mathf.Abs(c.y - p.y) <= Reach;
            float d = (c - p).sqrMagnitude;
            if (d < nearest)
            {
                nearest = d;
                near = c;
            }
        }
        return on ? new Vector2(Mathf.Clamp(p.x, min.x, max.x), Mathf.Clamp(p.y, min.y, max.y)) : near;
    }
}
