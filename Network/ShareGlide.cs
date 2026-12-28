using UnityEngine;

namespace Twisty.Network;

/// <summary>
/// Moves a shared menu or camera smoothly through the few places a second it is known at, in the frame of what it is fixed to,
/// so that one in a hand stays with the hand in between. Pure maths with no engine calls, like <see cref="ShareState"/>.
/// </summary>
internal struct ShareGlide
{
    /// <summary>A little more than the time between two messages, so it is still moving when the next one comes.</summary>
    private const float Span = 1.25f / Share.Rate;
    private const float JumpAt = 2.5f;

    private Vector3 _from, _to, _pos;
    private Quaternion _fromRot, _toRot, _rot;
    private float _t;
    private bool _set;

    /// <summary>What it is fixed to now.</summary>
    internal ShareAnchor Anchor { get; private set; }

    /// <summary>It is gone: the next place is taken without moving there.</summary>
    internal void Reset() => _set = false;

    /// <summary>
    /// A new place. When it is now fixed to something else, <paramref name="was"/> and <paramref name="wasRot"/> are where the
    /// old thing is, and <paramref name="at"/> and <paramref name="atRot"/> the new one, so it carries on from where it shows.
    /// </summary>
    internal void Aim(in ShareItem item, Vector3 was, Quaternion wasRot, Vector3 at, Quaternion atRot)
    {
        if (_set && item.Anchor != Anchor)
        {
            Quaternion inv = Conjugate(atRot);
            _pos = inv * (was + wasRot * _pos - at);
            _rot = inv * (wasRot * _rot);
        }
        Anchor = item.Anchor;
        if (!_set || (item.Pos - _pos).sqrMagnitude > JumpAt * JumpAt)
        {
            _set = true;
            _pos = item.Pos;
            _rot = item.Rot;
        }
        _from = _pos;
        _fromRot = _rot;
        _to = item.Pos;
        _toRot = item.Rot;
        _t = 0f;
    }

    /// <summary>Where it is, given where the thing it is fixed to is now.</summary>
    internal void Move(float dt, Vector3 at, Quaternion atRot, out Vector3 pos, out Quaternion rot)
    {
        _t = Mathf.Min(1f, _t + dt / Span);
        _pos = Vector3.LerpUnclamped(_from, _to, _t);
        _rot = Between(_fromRot, _toRot, _t);
        pos = at + atRot * _pos;
        rot = atRot * _rot;
    }

    internal static Quaternion Conjugate(Quaternion q) => new(-q.x, -q.y, -q.z, q.w);

    private static Quaternion Between(Quaternion a, Quaternion b, float t)
    {
        float s = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w < 0f ? -t : t, r = 1f - t;
        float x = a.x * r + b.x * s, y = a.y * r + b.y * s, z = a.z * r + b.z * s, w = a.w * r + b.w * s;
        float n = Mathf.Sqrt(x * x + y * y + z * z + w * w);
        return n < 1e-4f ? b : new Quaternion(x / n, y / n, z / n, w / n);
    }
}
