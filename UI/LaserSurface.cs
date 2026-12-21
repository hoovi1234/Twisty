using System;
using System.Collections.Generic;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// A glass face the laser can point at: the floating menu, the player portrait card, the camera. The beam stops on it
/// and draws a cursor there; the glass buttons under it are clicked with the trigger. A surface can also take a drag
/// (trigger held on it away from any button), which the portrait uses to spin the player model.
/// <para>
/// The face is the local XY plane at z = 0, <see cref="Size"/> metres in local space, seen from local -Z. Hit tests
/// are pure math against the registry (no colliders), with no allocations.
/// </para>
/// </summary>
internal sealed class LaserSurface : MonoBehaviour
{
    private static readonly List<LaserSurface> s_all = new(8);

    /// <summary>Active surfaces. Do not modify.</summary>
    public static IReadOnlyList<LaserSurface> All => s_all;

    /// <summary>Size of the face in local metres.</summary>
    public Vector2 Size;

    /// <summary>Clicks are ignored until this time (unscaled), e.g. while an open animation plays.</summary>
    public float ReadyAt;

    /// <summary>Glow kicked on every click on this surface, if any.</summary>
    public GlassHalo? Halo;

    /// <summary>The trigger went down on the face, away from any button (local point on the face).</summary>
    public Action<Vector2>? Pressed;

    /// <summary>Each frame while the trigger stays held after <see cref="Pressed"/>: where the ray meets the face's plane.</summary>
    public Action<Vector2>? Dragged;

    /// <summary>The trigger was let go after <see cref="Pressed"/>.</summary>
    public Action? Released;

    public bool Ready => Time.unscaledTime >= ReadyAt;

    private void OnEnable()
    {
        if (!s_all.Contains(this))
            s_all.Add(this);
    }

    private void OnDisable() => s_all.Remove(this);

    /// <summary>
    /// Where a world ray meets this face's plane, coming from the front. <paramref name="distance"/> is in world metres
    /// along the (unit) <paramref name="dir"/>; <paramref name="local"/> is the point in local metres (unbounded).
    /// </summary>
    public static bool RayPlane(Transform t, Vector3 origin, Vector3 dir, out float distance, out Vector2 local)
    {
        distance = 0f;
        local = default;
        Vector3 lo = t.InverseTransformPoint(origin);
        Vector3 ld = t.InverseTransformVector(dir);
        if (lo.z >= 0f || ld.z <= 1e-6f)
            return false;   // behind the face, or not heading toward it
        float k = -lo.z / ld.z;
        distance = k;
        local = new Vector2(lo.x + ld.x * k, lo.y + ld.y * k);
        return true;
    }

    public bool Raycast(Vector3 origin, Vector3 dir, float maxDistance, out float distance, out Vector2 local)
    {
        if (!RayPlane(transform, origin, dir, out distance, out local) || distance > maxDistance)
            return false;
        return Mathf.Abs(local.x) <= Size.x * 0.5f && Mathf.Abs(local.y) <= Size.y * 0.5f;
    }
}

/// <summary>What the laser points at on the UI this frame.</summary>
internal struct UiHit
{
    public LaserSurface? Surface;
    public GlassButton? Button;
    public Vector3 Point;
    /// <summary>The face's normal toward the viewer.</summary>
    public Vector3 Normal;
    public float Distance;
}

/// <summary>Ray tests against every laser surface and the glass buttons on them.</summary>
internal static class LaserUi
{
    /// <summary>Max reach of the UI ray (world metres).</summary>
    public const float MaxDistance = 8f;

    /// <summary>Extra room around a button that still counts as on it (button-local metres).</summary>
    private const float ButtonMargin = 0.0015f;

    /// <summary>A button this far behind the nearest face (world metres) is hidden by it.</summary>
    private const float Occlusion = 0.03f;

    public static bool Raycast(Vector3 origin, Vector3 dir, out UiHit hit)
    {
        hit = default;
        IReadOnlyList<LaserSurface> surfaces = LaserSurface.All;
        if (surfaces.Count == 0)
            return false;   // nothing out: every clickable button sits on an active surface
        float surfaceDist = float.MaxValue;
        LaserSurface? surface = null;
        for (int i = 0; i < surfaces.Count; i++)
        {
            LaserSurface s = surfaces[i];
            if (s == null || !s.isActiveAndEnabled)
                continue;
            if (s.Raycast(origin, dir, MaxDistance, out float d, out _) && d < surfaceDist)
            {
                surfaceDist = d;
                surface = s;
            }
        }

        GlassButton? best = null;
        float bestDist = float.MaxValue;
        float bestArea = float.MaxValue;
        IReadOnlyList<GlassButton> buttons = GlassButton.All;
        for (int i = 0; i < buttons.Count; i++)
        {
            GlassButton b = buttons[i];
            if (b == null || !b.Interactable || !b.isActiveAndEnabled || b.Surface == null)
                continue;
            if (!LaserSurface.RayPlane(b.transform, origin, dir, out float d, out Vector2 local) || d > MaxDistance)
                continue;
            Vector2 half = b.Size * 0.5f;
            if (Mathf.Abs(local.x) > half.x + ButtonMargin || Mathf.Abs(local.y) > half.y + ButtonMargin)
                continue;
            if (d > surfaceDist + Occlusion)
                continue;
            float area = b.Size.x * b.Size.y;
            // Nearest wins; buttons nested at (almost) the same depth go to the smallest, the innermost.
            if (best == null || d < bestDist - 0.001f || (Mathf.Abs(d - bestDist) <= 0.001f && area < bestArea))
            {
                best = b;
                bestDist = d;
                bestArea = area;
            }
        }

        if (best != null)
        {
            Transform bt = best.transform;
            hit.Button = best;
            hit.Surface = best.Surface;
            hit.Distance = bestDist;
            hit.Point = origin + dir * bestDist;
            hit.Normal = -bt.forward;
            return true;
        }
        if (surface != null)
        {
            hit.Surface = surface;
            hit.Distance = surfaceDist;
            hit.Point = origin + dir * surfaceDist;
            hit.Normal = -surface.transform.forward;
            return true;
        }
        return false;
    }
}
