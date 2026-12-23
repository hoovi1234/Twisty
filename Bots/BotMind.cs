using UnityEngine;

namespace Twisty.Bots;

/// <summary>What a bot does with itself.</summary>
internal enum BotMove
{
    Stand,
    Wave,
    Walk,
    Follow,
    Fly,
}

/// <summary>
/// Decides where a demonstration bot goes and fills in <see cref="BotPose"/>'s wishes: stands, waves, wanders around its
/// spot, follows you, or flies in circles. Keeps off walls and ledges. Pure maths like the pose, so it can be simulated.
/// </summary>
internal sealed class BotMind
{
    private const float WalkSpeed = 1.2f;
    private const float RunSpeed = 3.5f;
    private const float WanderRadius = 3f;
    private const float TurnRate = 3.2f;         // radians a second
    private const float StopAt = 1.6f, GoAt = 2.3f;
    private const float LostAt = 14f;
    private const float FlySpeed = 3f, FlyRadius = 1.7f, FlyHeight = 1.8f;
    private const float ChestHeight = 0.6f;
    private const float EyeHeight = 0.14f;       // above the pose's root
    private const float WallRange = 0.65f;
    private const float MaxDrop = 0.7f;
    private static readonly float[] s_ways = { 0f, 0.7f, -0.7f, 1.5f, -1.5f };

    private readonly System.Random _random;
    private BotMove _move;
    private Vector3 _home, _target;
    private bool _hasTarget, _going;
    private float _wait, _since, _speed;
    private float _angle, _turnSign = 1f, _flipAt = -99f, _clock;

    public BotMind(int seed) => _random = new System.Random(seed);

    public BotMove Move => _move;

    /// <summary>Following, but too far behind to walk there (you changed maps): the bot should be put next to you.</summary>
    public bool Lost { get; private set; }

    /// <summary>Starts doing something else from where it is.</summary>
    public void Set(BotMove move, BotPose pose)
    {
        _move = move;
        Settle(pose);
    }

    /// <summary>Takes the bot's current place as its spot (spawned, moved, or doing something new).</summary>
    public void Settle(BotPose pose)
    {
        _home = pose.Position;
        _hasTarget = false;
        _going = false;
        _wait = 0.4f;
        Lost = false;
        // Fly off to the left around a circle that starts where the bot is.
        _angle = pose.Yaw + Mathf.PI * 0.5f;
        if (_move == BotMove.Fly)
            _home -= BotPose.Dir(_angle) * FlyRadius;
    }

    public void Update(float dt, BotPose pose, Vector3 viewer, IBotWorld world)
    {
        if (!(dt > 0f))
            return;
        dt = Mathf.Min(dt, 0.1f);
        _clock += dt;
        Vector3 before = pose.Position;
        Vector3 toViewer = viewer - pose.Position;
        float viewerYaw = Mathf.Atan2(toViewer.x, toViewer.z);
        toViewer.y = 0f;
        float distance = toViewer.magnitude;
        bool look = true;

        pose.Waving = _move == BotMove.Wave && pose.Altitude < 0.05f;
        if (_move == BotMove.Fly)
        {
            Circle(dt, pose, world);
            look = false;
        }
        else if (pose.Altitude > 0f)
        {
            // Come down before anything else.
            pose.Altitude = Mathf.Max(0f, pose.Altitude - 2.4f * dt);
            pose.Flying = pose.Altitude > 0.3f;
            _speed = 0f;
        }
        else
        {
            pose.Flying = false;
            Vector3 goal = pose.Position;
            float speed = 0f;
            if (_move == BotMove.Wave)
            {
                if (distance > 0.3f && Mathf.Abs(BotPose.Wrap(viewerYaw - pose.Yaw)) > 0.25f)
                    pose.Yaw = Turn(pose.Yaw, viewerYaw, TurnRate * 0.7f * dt);
            }
            else if (_move == BotMove.Walk)
            {
                Wander(dt, pose, world);
                if (_hasTarget)
                {
                    goal = _target;
                    speed = WalkSpeed;
                    look = false;
                }
            }
            else if (_move == BotMove.Follow)
            {
                Lost = distance > LostAt;
                _going = distance > (_going ? StopAt : GoAt);
                if (_going)
                {
                    goal = viewer;
                    speed = Mathf.Clamp((distance - 1.2f) * 1.1f, 0.9f, RunSpeed);
                }
            }
            Steer(dt, pose, goal, speed, world);
        }

        float ground = world.Ground(pose.Position);
        pose.Position.y += Mathf.Clamp(ground - pose.Position.y, -5f * dt, 5f * dt);

        pose.Velocity = (pose.Position - before) * (1f / dt);
        pose.Velocity.y = 0f;

        float relative = BotPose.Wrap(viewerYaw - pose.Yaw);
        if (look && distance > 0.2f && distance < 9f && Mathf.Abs(relative) < 1.7f)
        {
            pose.LookYaw = relative;
            pose.LookPitch = Mathf.Atan2(pose.Root.y + EyeHeight - viewer.y, distance);
        }
        else
        {
            pose.LookYaw = 0f;
            pose.LookPitch = pose.Flying ? 0.15f : 0f;
        }
    }

    // ------------------------------------------------------------------ walking

    private void Wander(float dt, BotPose pose, IBotWorld world)
    {
        if (!_hasTarget)
        {
            _wait -= dt;
            if (_wait > 0f)
                return;
            float a = Next() * 2f * Mathf.PI, r = WanderRadius * Mathf.Sqrt(Next());
            Vector3 to = _home + BotPose.Dir(a) * r;
            Vector3 way = to - pose.Position;
            way.y = 0f;
            if (way.magnitude < 0.8f || !Free(pose.Position, way.normalized, world))
            {
                _wait = 0.15f;      // looks for another place in a moment
                return;
            }
            _target = to;
            _hasTarget = true;
            _since = _clock;
            return;
        }

        Vector3 left = _target - pose.Position;
        left.y = 0f;
        if (left.magnitude < 0.25f || _clock - _since > 9f)
        {
            _hasTarget = false;
            _wait = 0.8f + 2.2f * Next();
        }
    }

    /// <summary>Turns toward the goal and walks the way it faces, around what is in the way.</summary>
    private void Steer(float dt, BotPose pose, Vector3 goal, float speed, IBotWorld world)
    {
        Vector3 way = goal - pose.Position;
        way.y = 0f;
        if (speed > 0f && way.sqrMagnitude > 1e-4f)
        {
            float yaw = Mathf.Atan2(way.x, way.z);
            bool free = false;
            for (int i = 0; i < s_ways.Length && !free; i++)
            {
                if (!Free(pose.Position, BotPose.Dir(yaw + s_ways[i]), world))
                    continue;
                yaw += s_ways[i];
                free = true;
            }
            if (!free)
                _hasTarget = false;
            pose.Yaw = Turn(pose.Yaw, yaw, TurnRate * dt);
            float off = Mathf.Abs(BotPose.Wrap(yaw - pose.Yaw));
            speed = free ? speed * Mathf.Clamp01(1.25f - off) : 0f;
        }
        else
        {
            speed = 0f;
        }
        _speed += Mathf.Clamp(speed - _speed, -7f * dt, 4f * dt);
        if (_speed < 0.02f)
            return;
        Vector3 dir = BotPose.Dir(pose.Yaw);
        if (Free(pose.Position, dir, world))
            pose.Position += dir * (_speed * dt);
        else
            _speed = 0f;
    }

    /// <summary>No wall within reach that way, and no ledge.</summary>
    private static bool Free(Vector3 at, Vector3 dir, IBotWorld world)
    {
        if (world.Blocked(at + new Vector3(0f, ChestHeight, 0f), dir, WallRange))
            return false;
        return world.Blocked(at + dir * 0.5f + new Vector3(0f, 0.5f, 0f), new Vector3(0f, -1f, 0f), 0.5f + MaxDrop);
    }

    // ------------------------------------------------------------------ flying

    private void Circle(float dt, BotPose pose, IBotWorld world)
    {
        pose.Flying = true;
        Vector3 chest = pose.Position + new Vector3(0f, pose.Altitude + ChestHeight, 0f);
        bool ceiling = world.Blocked(chest, new Vector3(0f, 1f, 0f), 0.75f);
        float up = FlyHeight + 0.18f * Mathf.Sin(_clock * 1.1f);
        pose.Altitude += ceiling ? -0.6f * dt : Mathf.Clamp(up - pose.Altitude, -1.2f * dt, 1.6f * dt);
        pose.Altitude = Mathf.Max(0.35f, pose.Altitude);

        _speed += Mathf.Clamp(FlySpeed - _speed, -7f * dt, 3f * dt);
        if (world.Blocked(chest, Ahead(), 0.8f))
        {
            _speed = 0f;
            if (_clock - _flipAt > 0.8f)
            {
                _turnSign = -_turnSign;     // something in the way: back around the other side
                _flipAt = _clock;
            }
        }
        _angle -= _turnSign * _speed / FlyRadius * dt;
        Vector3 to = _home + BotPose.Dir(_angle) * FlyRadius;
        to.y = pose.Position.y;
        pose.Position = to;
        Vector3 dir = Ahead();
        pose.Yaw = Turn(pose.Yaw, Mathf.Atan2(dir.x, dir.z), 6f * dt);
    }

    /// <summary>Toward the point of the circle it reaches in a moment.</summary>
    private Vector3 Ahead() => (BotPose.Dir(_angle - _turnSign * 0.45f) - BotPose.Dir(_angle)).normalized;

    private static float Turn(float yaw, float to, float by) => BotPose.Wrap(yaw + Mathf.Clamp(BotPose.Wrap(to - yaw), -by, by));

    private float Next() => (float)_random.NextDouble();
}
