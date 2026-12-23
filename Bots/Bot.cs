using Twisty.Config;
using Twisty.Players;
using UnityEngine;

namespace Twisty.Bots;

/// <summary>What the checker is made to say about a bot.</summary>
internal enum BotVerdict
{
    Clean,
    Suspicious,
    Cheater,
}

/// <summary>One demonstration bot: its gorilla, what it does, and the made-up numbers the checker shows for it.</summary>
internal sealed class Bot
{
    private const float StatsEvery = 0.5f;
    // From the rig's position to the eyes and the middle of the body, as on the game's player model (VRRig.headBodyOffset).
    private static readonly Vector3 s_eyes = new(0f, 0.14f, 0.11f), s_middle = new(0f, -0.21f, -0.05f);

    private static readonly Color[] s_colors =
    {
        new(1f, 0.45f, 0f), new(0.1f, 0.6f, 1f), new(0.25f, 0.85f, 0.25f), new(1f, 0.2f, 0.55f), new(0.6f, 0.3f, 1f),
        new(1f, 0.85f, 0.1f), new(0f, 0.85f, 0.8f), new(0.9f, 0.1f, 0.1f), new(1f, 1f, 1f), new(0.12f, 0.12f, 0.14f),
    };

    private readonly BotBody _body;
    private readonly BotPose _pose;
    private readonly BotMind _mind;
    private readonly int _fps, _ping;
    private int _color;
    private float _nextStats, _speed;

    /// <summary>What the menu, nametags and laser see. It has no rig, no Photon player and no user ID.</summary>
    public PlayerInfo Info { get; }

    public BotVerdict Verdict { get; private set; }

    public BotMove Move => _mind.Move;

    public Vector3 Position => _pose.Position;

    /// <summary>Following you, but you are too far away to walk to.</summary>
    public bool Lost => _mind.Lost;

    public Vector3 Root => _pose.Root;
    public Vector3 Head => _pose.Root + _pose.RootRot * s_eyes;
    public Vector3 Middle => _pose.Root + _pose.RootRot * s_middle;
    public Vector3 Forward => _pose.RootRot * Vector3.forward;
    public SkinnedMeshRenderer Skin => _body.Skin;

    /// <summary>The buttons it holds, for the LIVE tab (bit 3 is the right grip): it flies with the grip held.</summary>
    public int Held => _pose.Flying ? 1 << 3 : 0;

    public Bot(string name, int number, int color, Transform parent)
    {
        _body = new BotBody(name, parent);
        _pose = new BotPose(_body.Rest);
        _mind = new BotMind(number * 7919 + 17);
        bool steam = number % 2 == 0;
        _fps = steam ? 90 : 72;
        _ping = 35 + number * 13 % 50;
        Info = new PlayerInfo(null!, null)
        {
            Bot = this,
            ActorNumber = -1000 - number,        // never a real player's; keeps bots apart in the AI answers
            DisplayName = name,
            RawNickName = name,
            Platform = new PlatformResult { Platform = steam ? GTPlatform.Steam : GTPlatform.Quest, Source = "demo bot", Confident = true },
            PlatformDirty = false,
            HasPacket = true,
            TrackedSince = Time.time,
        };
        SetColor(color);
        Stats(Time.time);
    }

    public void Destroy() => _body.Destroy();

    /// <summary>Puts it somewhere at once, facing <paramref name="yaw"/>.</summary>
    public void Place(Vector3 ground, float yaw, IBotWorld world)
    {
        _pose.Position = ground;
        _pose.Yaw = yaw;
        _pose.Velocity = Vector3.zero;
        if (Move != BotMove.Fly)
            _pose.Altitude = 0f;
        _pose.Place(world);
        _mind.Settle(_pose);
        _pose.Update(0.02f, world);
        _body.Apply(_pose, Smooth(_pose.Fly));
    }

    public void SetMove(BotMove move)
    {
        _mind.Set(move, _pose);
        Judge();
    }

    public void SetVerdict(BotVerdict verdict)
    {
        Verdict = verdict;
        Judge();
    }

    public void NextColor() => SetColor(_color + 1);

    private void SetColor(int index)
    {
        _color = index % s_colors.Length;
        _body.SetColor(s_colors[_color]);
        Info.PlayerColor = s_colors[_color];
        Info.Version++;
    }

    public void Update(float dt, float now, Vector3 viewer, IBotWorld world)
    {
        _mind.Update(dt, _pose, viewer, world);
        _pose.Update(dt, world);
        _body.Apply(_pose, Smooth(_pose.Fly));

        _speed = Mathf.Lerp(_speed, _pose.Velocity.magnitude, 1f - Mathf.Exp(-8f * dt));
        Info.SpeedNow = _speed;
        Info.SpeedPeak.Add(_speed, now);
        float reach = Mathf.Max((_pose.Left.Wrist - _pose.Root).magnitude, (_pose.Right.Wrist - _pose.Root).magnitude);
        Info.ReachNow = reach;
        Info.ReachPeak.Add(reach, now);
        if (now >= _nextStats)
            Stats(now);
    }

    /// <summary>Made-up FPS and ping that wobble a little, low when it plays the suspicious one.</summary>
    private void Stats(float now)
    {
        _nextStats = now + StatsEvery;
        int fps = Verdict == BotVerdict.Suspicious ? LowFps : _fps;
        Info.AvgFps = fps;
        Info.MinFps = Mathf.Max(1, fps - 3);
        Info.Fps = Mathf.Max(1, fps - Random.Range(0, 4));
        Info.Ping = _ping + Random.Range(-3, 4);
        Info.Version++;
    }

    private static int LowFps => Mathf.Max(5, (Settings.LowFpsThreshold != null ? Settings.LowFpsThreshold.Value : 72) - 8);

    /// <summary>Gives it the flags of the part it plays. The reasons say it is a demonstration.</summary>
    private void Judge()
    {
        Set(Suspicion.LowFps, Verdict == BotVerdict.Suspicious, "Demo bot: low FPS");
        Set(Suspicion.CheatMenu, Verdict == BotVerdict.Cheater, "Demo bot: menu");
        Set(Suspicion.Flying, Verdict != BotVerdict.Clean && Move == BotMove.Fly, "Demo bot: flying");
        Set(Suspicion.Speed, Verdict == BotVerdict.Cheater && Move != BotMove.Fly, "Demo bot: speed");
        Stats(Time.time);
    }

    private void Set(Suspicion flag, bool on, string reason)
    {
        if (on)
            Info.SetFlag(flag, reason);
        else
            Info.ClearFlag(flag);
    }

    private static float Smooth(float t) => t * t * (3f - 2f * t);
}
