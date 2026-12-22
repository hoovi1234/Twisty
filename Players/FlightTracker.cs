using System;
using UnityEngine;

namespace Twisty.Players;

/// <summary>
/// Physics of one player between surfaces. Fed only while nothing is within the player's reach, when the game lets
/// nothing but gravity act on them, so their path must be a parabola:
/// <list type="bullet">
/// <item><b>Launch speed</b>: the speed they left with. A jump sets it to at most the game mode's jump limit, and it can
/// only drop on the way up.</item>
/// <item><b>Hover</b>: how much of the fall gravity demands didn't happen, over <see cref="HoverSeconds"/>.</item>
/// </list>
/// Pure arithmetic on synced positions and the sender's own timestamps, so it can be tested outside the game.
/// </summary>
internal sealed class FlightTracker
{
    /// <summary>Length of one hover measurement. Gravity alone makes that a 7.7 m drop from the starting speed.</summary>
    internal const double HoverSeconds = 1.25;
    /// <summary>Share of the expected fall that must be missing. Head movement and packet noise stay under about 0.2.</summary>
    internal const float HoverMissing = 0.5f;
    private const double BaseSeconds = 0.2;     // interval the starting velocity is averaged over
    private const double MaxGap = 0.5;          // longer silence: freeze or packet loss, start over

    private int _stage;             // 0 idle, 1 measuring the starting velocity, 2 measuring the fall
    private bool _fromSurface;
    private double _t0, _t1, _last;
    private Vector3 _p0, _p1;
    private float _v1;              // vertical speed at _t1

    /// <summary>Where the current measurement began.</summary>
    internal Vector3 Start => _p0;

    /// <summary>Speed at the start of this flight, set when <see cref="Add"/> returns <see cref="Result.Launch"/>.</summary>
    internal float LaunchSpeed { get; private set; }

    /// <summary>Missing share of the fall (0 = falls normally, 1 = no gravity), set with <see cref="Result.Fall"/>.</summary>
    internal float Missing { get; private set; }

    internal enum Result { None, Launch, Fall }

    internal void Reset() => _stage = 0;

    /// <param name="fromSurface">The player touched or could touch something until this packet, so this is a jump.</param>
    internal Result Add(double time, Vector3 position, float gravity, bool fromSurface)
    {
        if (_stage == 0 || time < _last || time - _last > MaxGap)
        {
            Begin(time, position, _stage == 0 && fromSurface);
            return Result.None;
        }
        _last = time;

        if (_stage == 1)
        {
            float dt = (float)(time - _t0);
            if (dt < BaseSeconds)
                return Result.None;
            Vector3 v = (position - _p0) / dt;      // the speed halfway through the interval
            _v1 = v.y - gravity * dt * 0.5f;
            _t1 = time;
            _p1 = position;
            _stage = 2;
            if (!_fromSurface)
                return Result.None;
            // At the first packet, before gravity took half this interval's share. Falling speed says nothing about the jump.
            float up = v.y > 0f ? v.y + gravity * dt * 0.5f : 0f;
            LaunchSpeed = (float)Math.Sqrt(v.x * v.x + v.z * v.z + up * up);
            return Result.Launch;
        }

        double span = time - _t1;
        if (span < HoverSeconds)
            return Result.None;
        float t = (float)span;
        float fall = 0.5f * gravity * t * t;
        Missing = (position.y - (_p1.y + _v1 * t - fall)) / fall;
        return Result.Fall;
    }

    /// <summary>Starts the next measurement of the same flight.</summary>
    internal void Continue(double time, Vector3 position) => Begin(time, position, false);

    private void Begin(double time, Vector3 position, bool fromSurface)
    {
        _stage = 1;
        _fromSurface = fromSurface;
        _t0 = _last = time;
        _p0 = position;
    }
}
