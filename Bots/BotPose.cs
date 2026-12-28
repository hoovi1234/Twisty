using Twisty.Network;
using UnityEngine;

namespace Twisty.Bots;

/// <summary>Rest pose of the gorilla, read once from the game's own player model (root space: head at the origin, facing +Z).</summary>
internal struct BotRest
{
    internal struct Arm
    {
        /// <summary>Shoulder joint in the body bone's space, and the upper arm's rest rotation there.</summary>
        public Vector3 Shoulder;
        public Quaternion Upper;
        /// <summary>Elbow in the upper arm's space, wrist in the forearm's, and the forearm's rest rotation in the upper arm's.</summary>
        public Vector3 Elbow, Wrist;
        public Quaternion Fore;
        /// <summary>Where the middle finger and the thumb start, in the hand's space: they say which way the hand points.</summary>
        public Vector3 Finger, Thumb;
    }

    public Vector3 Body;
    public Quaternion BodyRot, HeadRot;
    public Arm Left, Right;
}

/// <summary>What a bot needs to know about the map.</summary>
internal interface IBotWorld
{
    /// <summary>Height of the ground under a point, or the point's own height when there is none in reach.</summary>
    float Ground(Vector3 at);

    /// <summary>Whether something solid is within <paramref name="distance"/> of a point, along a unit direction.</summary>
    bool Blocked(Vector3 from, Vector3 dir, float distance);
}

/// <summary>
/// Moves a demonstration bot's gorilla: hands that plant on the ground and take turns stepping, arms that reach them (the
/// same two-bone solve the game's rigs use), a leaning body and a head that looks around. Pure maths with no engine calls, so
/// it can be run and drawn outside the game: do that when changing it. Metres at normal player size.
/// </summary>
internal sealed class BotPose
{
    private const float HeadHeight = 0.76f;      // above the ground its hands are on
    private const float PalmHeight = 0.046f;     // wrist above the ground with the palm flat
    private const float HandSide = 0.27f;
    private const float HandAhead = 0.05f;
    private const float RestSlack = 0.10f;       // a planted hand this far from its place takes a step
    private const float LeftBehind = 0.42f;
    private const float WaveSpeed = 8.5f;
    private const float Lead = 0.35f;            // someone else's bot walks on this long after the last word of it
    private const float ChaseRate = 8f;
    private const float JumpAt = 2.5f;

    internal struct ArmPose
    {
        public Quaternion Upper, Fore, Hand;
        public Vector3 Wrist;
        internal float Stretch;                  // how far past the arm's length the hand was asked to go
    }

    private struct Hand
    {
        public Vector3 At, From;
        public float Yaw, FromYaw;
        public float T;                          // 0..1 through a step
        public bool Stepping;
    }

    // ---- what the bot wants, set before Update ----
    /// <summary>The ground point under the bot, how high it hovers over it, and its velocity along the ground.</summary>
    public Vector3 Position, Velocity;
    public float Altitude;
    /// <summary>Radians, 0 facing +Z, turning right.</summary>
    public float Yaw;
    /// <summary>Where the head turns to, relative to the body (radians, right and down).</summary>
    public float LookYaw, LookPitch;
    public bool Waving, Flying;

    // ---- the result, world space ----
    public Vector3 Root;
    public Quaternion RootRot = Quaternion.identity, HeadRot = Quaternion.identity, BodyRot = Quaternion.identity;
    public ArmPose Left, Right;

    /// <summary>0..1: how far into waving and flying it is (the changes are eased).</summary>
    public float Wave { get; private set; }
    public float Fly { get; private set; }

    private BotRest _rest;
    private Hand _l, _r;
    private float _clock, _sway, _bob, _lean, _headYaw, _headPitch, _groundY, _speed;
    private bool _placed;

    public BotPose(in BotRest rest) => _rest = rest;

    /// <summary>Puts both hands down where it stands, without steps in between (spawned or moved).</summary>
    public void Place(IBotWorld world)
    {
        PlantAt(ref _l, -1f, world);
        PlantAt(ref _r, 1f, world);
        _groundY = (_l.At.y + _r.At.y) * 0.5f;
        _speed = 0f;
        _placed = true;
    }

    /// <summary>
    /// Takes someone else's bot to where its owner's was <paramref name="age"/> seconds ago, and on at the speed it had, so it
    /// doesn't lag behind; before <see cref="Update"/>, which works out the steps, arms and head here. False when it is so far
    /// off that it should be put at <paramref name="at"/> instead of walking there.
    /// </summary>
    internal bool Chase(in ShareBot to, float age, float dt, out Vector3 at)
    {
        var speed = new Vector3(to.Velocity.x, 0f, to.Velocity.y);
        at = to.Position + speed * Mathf.Min(age, Lead);
        if (age >= Lead)
            speed = Vector3.zero;
        float k = Rate(ChaseRate, dt);
        Velocity = speed;
        Altitude += (to.Altitude - Altitude) * k;
        LookYaw = to.LookYaw;
        LookPitch = to.LookPitch;
        Waving = to.Waving;
        Flying = to.Flying;
        if ((at - Position).sqrMagnitude > JumpAt * JumpAt)
            return false;
        Vector3 step = speed * dt;
        Position += step + (at - Position - step) * k;
        Yaw += Wrap(to.Yaw - Yaw) * k;
        return true;
    }

    public void Update(float dt, IBotWorld world)
    {
        if (!_placed)
            Place(world);
        _clock += dt;
        Wave = Toward(Wave, Waving ? 1f : 0f, dt / 0.35f);
        Fly = Toward(Fly, Flying ? 1f : 0f, dt / 0.45f);
        float wave = Smooth(Wave), fly = Smooth(Fly);

        Vector3 fwd = Dir(Yaw), right = new(fwd.z, 0f, -fwd.x), up = new(0f, 1f, 0f);
        float speed = Mathf.Sqrt(Velocity.x * Velocity.x + Velocity.z * Velocity.z);
        _speed += (speed - _speed) * Rate(8f, dt);

        // Hands: one steps at a time, the one that is furthest from its place. In the air they only follow along.
        if (fly > 0.5f)
        {
            PlantAt(ref _l, -1f, world);
            PlantAt(ref _r, 1f, world);
        }
        else
        {
            float stepTime = Mathf.Lerp(0.30f, 0.17f, _speed / 3.5f);
            float slack = Mathf.Max(RestSlack, 0.5f * speed * stepTime);
            float errL = Miss(_l, -1f), errR = Miss(_r, 1f);
            // Out of turn only when it would be left behind.
            if (!_l.Stepping && errL > (_r.Stepping ? LeftBehind : slack) && (_r.Stepping || errL >= errR || wave > 0f))
                Begin(ref _l);
            else if (!_r.Stepping && errR > (_l.Stepping ? LeftBehind : slack) && wave < 0.01f)
                Begin(ref _r);
            Advance(ref _l, -1f, dt, stepTime, world);
            Advance(ref _r, 1f, dt, stepTime, world);
            if (wave > 0.01f)
                PlantAt(ref _r, 1f, world);     // waving with it: it comes back down beside the bot
        }

        float liftL = _l.Stepping ? Mathf.Sin(Mathf.PI * _l.T) : 0f;
        float liftR = _r.Stepping ? Mathf.Sin(Mathf.PI * _r.T) : 0f;

        // Body: over the hand that is down, up a little mid-step, lower and leaning when fast.
        float swayTo = 0.035f * (liftL - liftR) - 0.06f * wave;
        _sway += (swayTo - _sway) * Rate(10f, dt);
        float bobTo = 0.02f * Mathf.Max(liftL, liftR) - 0.022f * Mathf.Min(_speed, 4f) + 0.006f * Mathf.Sin(_clock * 1.9f);
        _bob += (bobTo - _bob) * Rate(12f, dt);
        float leanTo = Mathf.Lerp(0.05f + 0.075f * Mathf.Min(_speed, 4f), 0.95f, fly);
        _lean += (leanTo - _lean) * Rate(7f, dt);
        // Between the two hands, but never too high for the lower one to reach the ground (steps, slopes).
        float groundTo = Mathf.Min((_l.At.y + _r.At.y) * 0.5f, Mathf.Min(_l.At.y, _r.At.y) + 0.06f);
        _groundY += (Mathf.Lerp(groundTo, Position.y, fly) - _groundY) * Rate(10f, dt);

        Root = new Vector3(Position.x, _groundY + HeadHeight + _bob + Altitude, Position.z) + right * _sway;
        RootRot = AxisAngle(up, Yaw);

        _headYaw += (Mathf.Clamp(LookYaw, -1.2f, 1.2f) - _headYaw) * Rate(6f, dt);
        _headPitch += (Mathf.Clamp(LookPitch, -0.6f, 0.7f) - _headPitch) * Rate(6f, dt);
        HeadRot = RootRot * AxisAngle(up, _headYaw) * AxisAngle(new Vector3(1f, 0f, 0f), _headPitch) * _rest.HeadRot;
        BodyRot = RootRot * AxisAngle(new Vector3(0f, 0f, 1f), -1.2f * _sway) * AxisAngle(new Vector3(1f, 0f, 0f), _lean) * _rest.BodyRot;

        // Where the hands go: on the ground, or lifted into the wave and the flying pose.
        Vector3 posL = _l.At + up * (PalmHeight + liftL * (0.07f + 0.025f * _speed));
        Vector3 posR = _r.At + up * (PalmHeight + liftR * (0.07f + 0.025f * _speed));
        Quaternion rotL = HandRot(_rest.Left, Dir(_l.Yaw, -0.6f * liftL), up, -1f);
        Quaternion rotR = HandRot(_rest.Right, Dir(_r.Yaw, -0.6f * liftR), up, 1f);

        if (wave > 0f)
        {
            float swing = Mathf.Sin(_clock * WaveSpeed);
            Vector3 at = Root + right * (0.42f + 0.07f * swing) + fwd * 0.20f + up * 0.17f;
            Vector3 fingers = up + right * (0.15f + 0.38f * swing);
            posR = Vector3.LerpUnclamped(posR, at, wave) + right * (0.10f * Mathf.Sin(Mathf.PI * wave));
            rotR = Nlerp(rotR, HandRot(_rest.Right, fingers, -fwd, 1f), wave);
        }
        if (fly > 0f)
        {
            float drift = 0.03f * Mathf.Sin(_clock * 2.3f);
            Vector3 ahead = Root + fwd * 0.60f + right * 0.17f + up * (-0.10f + drift);
            Vector3 behind = Root - fwd * 0.38f - right * 0.36f + up * (-0.36f - drift);
            posR = Vector3.LerpUnclamped(posR, ahead, fly);
            posL = Vector3.LerpUnclamped(posL, behind, fly);
            rotR = Nlerp(rotR, HandRot(_rest.Right, fwd, up, 1f), fly);
            rotL = Nlerp(rotL, HandRot(_rest.Left, -fwd - up * 0.5f, up - fwd * 0.5f, -1f), fly);
        }

        // Elbows point out and back, like a gorilla on its knuckles.
        Reach(_rest.Left, posL, rotL, -right * 0.8f - fwd, ref Left);
        Reach(_rest.Right, posR, rotR, Vector3.LerpUnclamped(right * 0.8f - fwd, right - up, wave), ref Right);
    }

    // ------------------------------------------------------------------ stepping

    /// <summary>Where a hand rests on the ground beside the bot (height left at the bot's).</summary>
    private Vector3 Home(float side)
    {
        Vector3 fwd = Dir(Yaw);
        return Position + new Vector3(fwd.z, 0f, -fwd.x) * (side * HandSide) + fwd * HandAhead;
    }

    private float Miss(in Hand h, float side)
    {
        Vector3 d = h.At - Home(side);
        d.y = 0f;
        return d.magnitude + Mathf.Abs(Wrap(h.Yaw - Yaw)) * 0.12f;
    }

    private void PlantAt(ref Hand h, float side, IBotWorld world)
    {
        h.At = Home(side);
        h.At.y = world.Ground(h.At);
        h.Yaw = Yaw;
        h.Stepping = false;
    }

    private static void Begin(ref Hand h)
    {
        h.From = h.At;
        h.FromYaw = h.Yaw;
        h.T = 0f;
        h.Stepping = true;
    }

    private void Advance(ref Hand h, float side, float dt, float stepTime, IBotWorld world)
    {
        if (!h.Stepping)
            return;
        // Aimed again every frame, as the bot may speed up or turn meanwhile: it lands half a stride ahead of its place.
        h.T = Mathf.Min(1f, h.T + dt / stepTime);
        Vector3 to = Home(side) + new Vector3(Velocity.x, 0f, Velocity.z) * ((1.5f - h.T) * stepTime);
        to.y = world.Ground(to);
        float k = Smooth(h.T);
        h.At = Vector3.LerpUnclamped(h.From, to, k);
        h.Yaw = h.FromYaw + Wrap(Yaw - h.FromYaw) * k;
        if (h.T >= 1f)
            h.Stepping = false;
    }

    // ------------------------------------------------------------------ arms

    /// <summary>The hand's rotation with its fingers along <paramref name="fingers"/> and the back of it toward <paramref name="back"/>.</summary>
    private static Quaternion HandRot(in BotRest.Arm arm, Vector3 fingers, Vector3 back, float side)
    {
        // The thumb side is the inner side: +right of a left hand, -right of a right one.
        Vector3 f = arm.Finger.normalized;
        Vector3 thumb = arm.Thumb - f * Vector3.Dot(arm.Thumb, f);
        Vector3 localBack = Vector3.Cross(f, thumb.normalized) * -side;
        return Basis(fingers, back) * Conj(Basis(f, localBack));
    }

    /// <summary>Two-bone reach: bends the rest pose to the right length, turns it to the target, then the elbow toward the hint.</summary>
    private void Reach(in BotRest.Arm arm, Vector3 target, Quaternion handRot, Vector3 elbowHint, ref ArmPose pose)
    {
        Vector3 a = Root + RootRot * _rest.Body + BodyRot * arm.Shoulder;
        Quaternion upper = BodyRot * arm.Upper;
        Quaternion fore = upper * arm.Fore;
        Vector3 ab = upper * arm.Elbow, bc = fore * arm.Wrist, ac = ab + bc, at = target - a;
        float lab = ab.magnitude, lbc = bc.magnitude, want = at.magnitude;
        float lat = Mathf.Clamp(want, 0.05f, lab + lbc - 0.001f);
        pose.Stretch = Mathf.Max(0f, want - lat);

        float shoulder = Mathf.Acos(Cos((lab * lab + lat * lat - lbc * lbc) / (2f * lab * lat))) - Angle(ac, ab);
        float elbow = Mathf.Acos(Cos((lab * lab + lbc * lbc - lat * lat) / (2f * lab * lbc))) - Angle(-ab, bc);
        Vector3 hinge = Vector3.Cross(ac, ab).normalized;
        Quaternion turn = FromTo(ac, at);
        Quaternion upperTurn = turn * AxisAngle(hinge, shoulder);
        // The elbow opens the other way round the same hinge.
        Quaternion foreTurn = upperTurn * AxisAngle(hinge, elbow);
        upper = upperTurn * upper;
        fore = foreTurn * fore;

        // Swing the elbow about the line to the hand until it is on the hint's side.
        Vector3 line = at.normalized;
        Vector3 now = upper * arm.Elbow;
        now -= line * Vector3.Dot(now, line);
        Vector3 to = elbowHint - line * Vector3.Dot(elbowHint, line);
        if (now.sqrMagnitude > 1e-6f && to.sqrMagnitude > 1e-6f)
        {
            float angle = Angle(now, to) * (Vector3.Dot(Vector3.Cross(now, to), line) < 0f ? -1f : 1f);
            Quaternion swing = AxisAngle(line, angle);
            upper = swing * upper;
            fore = swing * fore;
        }

        pose.Upper = upper;
        pose.Fore = fore;
        pose.Wrist = a + upper * arm.Elbow + fore * arm.Wrist;
        pose.Hand = handRot;
    }

    // ------------------------------------------------------------------ maths (Unity's own versions of these are engine calls)

    internal static Vector3 Dir(float yaw, float pitch = 0f)
    {
        float c = Mathf.Cos(pitch);
        return new Vector3(Mathf.Sin(yaw) * c, Mathf.Sin(pitch), Mathf.Cos(yaw) * c);
    }

    internal static float Wrap(float a)
    {
        a %= 2f * Mathf.PI;
        if (a > Mathf.PI)
            a -= 2f * Mathf.PI;
        else if (a < -Mathf.PI)
            a += 2f * Mathf.PI;
        return a;
    }

    internal static Quaternion Conj(Quaternion q) => new(-q.x, -q.y, -q.z, q.w);

    internal static Quaternion AxisAngle(Vector3 axis, float radians)
    {
        float s = Mathf.Sin(radians * 0.5f);
        return new Quaternion(axis.x * s, axis.y * s, axis.z * s, Mathf.Cos(radians * 0.5f));
    }

    private static float Rate(float perSecond, float dt) => 1f - Mathf.Exp(-perSecond * dt);

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    private static float Toward(float v, float to, float by) => v < to ? Mathf.Min(to, v + by) : Mathf.Max(to, v - by);

    private static float Cos(float v) => Mathf.Clamp(v, -1f, 1f);

    private static float Angle(Vector3 a, Vector3 b)
    {
        float m = Mathf.Sqrt(a.sqrMagnitude * b.sqrMagnitude);
        return m < 1e-9f ? 0f : Mathf.Acos(Cos(Vector3.Dot(a, b) / m));
    }

    private static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        Vector3 axis = Vector3.Cross(a, b);
        if (axis.sqrMagnitude < 1e-12f)
            return Quaternion.identity;
        return AxisAngle(axis.normalized, Angle(a, b));
    }

    private static Quaternion Nlerp(Quaternion a, Quaternion b, float t)
    {
        float s = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w < 0f ? -1f : 1f;
        float u = 1f - t, v = t * s;
        float x = a.x * u + b.x * v, y = a.y * u + b.y * v, z = a.z * u + b.z * v, w = a.w * u + b.w * v;
        float m = Mathf.Sqrt(x * x + y * y + z * z + w * w);
        return m < 1e-6f ? b : new Quaternion(x / m, y / m, z / m, w / m);
    }

    /// <summary>The rotation that takes +Z to <paramref name="forward"/> and +Y as near as it can to <paramref name="up"/>.</summary>
    internal static Quaternion Basis(Vector3 forward, Vector3 up)
    {
        Vector3 z = forward.normalized;
        Vector3 x = Vector3.Cross(up, z).normalized;
        Vector3 y = Vector3.Cross(z, x);
        float trace = x.x + y.y + z.z;
        if (trace > 0f)
        {
            float s = Mathf.Sqrt(trace + 1f) * 2f;
            return new Quaternion((y.z - z.y) / s, (z.x - x.z) / s, (x.y - y.x) / s, 0.25f * s);
        }
        if (x.x > y.y && x.x > z.z)
        {
            float s = Mathf.Sqrt(1f + x.x - y.y - z.z) * 2f;
            return new Quaternion(0.25f * s, (y.x + x.y) / s, (z.x + x.z) / s, (y.z - z.y) / s);
        }
        if (y.y > z.z)
        {
            float s = Mathf.Sqrt(1f + y.y - x.x - z.z) * 2f;
            return new Quaternion((y.x + x.y) / s, 0.25f * s, (z.y + y.z) / s, (z.x - x.z) / s);
        }
        else
        {
            float s = Mathf.Sqrt(1f + z.z - x.x - y.y) * 2f;
            return new Quaternion((z.x + x.z) / s, (z.y + y.z) / s, 0.25f * s, (x.y - y.x) / s);
        }
    }
}
