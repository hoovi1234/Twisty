using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// Damped springs for the UI's motion. Every animated value (menu placement, open/close, button lift, the tab
/// indicator, the portrait card) is a spring rather than a fixed-time curve, so it eases, overshoots a little and
/// settles, and a new target mid-flight just bends the motion instead of restarting it.
/// <para>
/// <paramref name="omega"/> is the natural frequency (rad/s: higher is snappier) and <paramref name="zeta"/> the
/// damping ratio (1 = no overshoot, below 1 bounces). Integrated with semi-implicit Euler in sub-steps of at most
/// 1/240 s, so it stays stable at any frame rate. No allocations.
/// </para>
/// </summary>
internal static class UiMotion
{
    private const float MaxStep = 1f / 240f;

    /// <summary>Frame time for UI motion: unscaled, and capped so a hitch doesn't fling anything.</summary>
    public static float Dt => Mathf.Min(Time.unscaledDeltaTime, 0.05f);

    public static void Spring(ref float x, ref float v, float target, float omega, float zeta, float dt)
    {
        if (dt <= 0f)
            return;
        int n = Mathf.Clamp(Mathf.CeilToInt(dt / MaxStep), 1, 12);
        float h = dt / n;
        float k = omega * omega;
        float c = 2f * zeta * omega;
        for (int i = 0; i < n; i++)
        {
            v += (-c * v - k * (x - target)) * h;
            x += v * h;
        }
    }

    public static void Spring(ref Vector3 x, ref Vector3 v, Vector3 target, float omega, float zeta, float dt)
    {
        if (dt <= 0f)
            return;
        int n = Mathf.Clamp(Mathf.CeilToInt(dt / MaxStep), 1, 12);
        float h = dt / n;
        float k = omega * omega;
        float c = 2f * zeta * omega;
        for (int i = 0; i < n; i++)
        {
            v += (-c * v - k * (x - target)) * h;
            x += v * h;
        }
    }

    /// <summary>Spring on an angle in degrees, taking the short way round.</summary>
    public static void SpringAngle(ref float deg, ref float v, float targetDeg, float omega, float zeta, float dt)
    {
        float target = deg + Mathf.DeltaAngle(deg, targetDeg);
        Spring(ref deg, ref v, target, omega, zeta, dt);
        if (deg > 360f || deg < -360f)
            deg = Mathf.Repeat(deg, 360f);
    }

    /// <summary>True once a spring has come to rest at its target.</summary>
    public static bool Settled(float x, float v, float target, float eps) => Mathf.Abs(x - target) < eps && Mathf.Abs(v) < eps * 8f;
}
