using Twisty.Config;
using Twisty.Network;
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

    // Made up, and plainly bots, so nobody can take one for a real player. Shared by index: ShareState.BotNames is how many.
    internal static readonly string[] Names =
    {
        "BOTBANANA", "BOTNOODLE", "BOTPEANUT", "BOTMANGO", "BOTWAFFLE", "BOTPICKLE", "BOTCOCONUT", "BOTTURNIP", "BOTMUFFIN", "BOTPEPPER",
    };

    private readonly BotBody _body;
    private readonly BotPose _pose;
    private readonly BotMind _mind;
    private readonly int _fps, _ping;
    private readonly int _number, _name;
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

    /// <summary>One of your own.</summary>
    public Bot(int name, int number, Transform parent) : this(name, number, number, parent, -1000 - number, "demo bot")
    {
    }

    /// <summary>
    /// <paramref name="actor"/> stands in for the actor number: never a real player's, and it keeps bots apart in the desktop window's list.
    /// <paramref name="source"/> is what INSPECT says it was detected by.
    /// </summary>
    private Bot(int nameIndex, int number, int color, Transform parent, int actor, string source)
    {
        _name = nameIndex;
        _number = number;
        string name = Names[nameIndex];
        _body = new BotBody(name, parent);
        _pose = new BotPose(_body.Rest);
        _mind = new BotMind(number * 7919 + 17);
        bool steam = number % 2 == 0;
        _fps = steam ? 90 : 72;
        _ping = 35 + number * 13 % 50;
        Info = new PlayerInfo(null!, null)
        {
            Bot = this,
            ActorNumber = actor,
            DisplayName = name,
            RawNickName = name,
            Platform = new PlatformResult { Platform = steam ? GTPlatform.Steam : GTPlatform.Quest, Source = source, Confident = true },
            PlatformDirty = false,
            HasPacket = true,
            TrackedSince = Time.time,
        };
        SetColor(color);
        Stats(Time.time);
    }

    /// <summary>Another Twisty user's bot, shown here too. It has no mind: <see cref="Follow"/> takes it where its owner's is.</summary>
    internal static Bot Of(PlayerInfo owner, in ShareBot from, Transform parent) =>
        new(from.Name, from.Id, from.Color, parent, -1_000_000 - owner.ActorNumber * 256 - from.Id, owner.DisplayName + "'S DEMO BOT");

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
        Show(dt, now, world);
    }

    /// <summary>What another Twisty user needs to show it too.</summary>
    internal void Describe(ref ShareBot to)
    {
        to.Id = (byte)_number;
        to.Name = (byte)_name;
        to.Color = (byte)_color;
        to.Move = (byte)Move;
        to.Verdict = (byte)Verdict;
        to.Waving = _pose.Waving;
        to.Flying = _pose.Flying;
        to.Position = _pose.Position;
        to.Velocity = new Vector2(_pose.Velocity.x, _pose.Velocity.z);
        to.Yaw = _pose.Yaw;
        to.Altitude = _pose.Altitude;
        to.LookYaw = _pose.LookYaw;
        to.LookPitch = _pose.LookPitch;
    }

    /// <summary>
    /// Someone else's bot, as it was <paramref name="age"/> seconds ago (<see cref="BotPose.Chase"/>);
    /// <paramref name="arrived"/> the first time.
    /// </summary>
    internal void Follow(in ShareBot to, float age, bool arrived, float dt, float now, IBotWorld world)
    {
        if (arrived || Move != (BotMove)to.Move)
            SetMove((BotMove)to.Move);
        if (Verdict != (BotVerdict)to.Verdict)
            SetVerdict((BotVerdict)to.Verdict);
        if (_color != to.Color)
            SetColor(to.Color);

        if (!_pose.Chase(to, age, dt, out Vector3 at) || arrived)
        {
            Place(at, to.Yaw, world);
            _pose.Altitude = to.Altitude;
        }
        Show(dt, now, world);
    }

    private void Show(float dt, float now, IBotWorld world)
    {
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
        Info.TargetFps = _fps;
        Info.Tweaks = Tweaked ? HeadsetTweaks.Demo : 0;
        Info.Version++;
    }

    /// <summary>A Quest one that plays someone suspicious has changed settings on its headset too.</summary>
    private bool Tweaked => Verdict == BotVerdict.Suspicious && !Info.OnPc;

    private static int LowFps => Mathf.Max(5, (Settings.LowFpsThreshold != null ? Settings.LowFpsThreshold.Value : 72) - 8);

    /// <summary>Gives it the flags of the part it plays. The reasons say it is a demonstration.</summary>
    private void Judge()
    {
        Set(Suspicion.LowFps, Verdict == BotVerdict.Suspicious, "Demo bot: low FPS");
        Set(Suspicion.AdbTweaks, Tweaked, "Demo bot: " + HeadsetTweaks.Names(HeadsetTweaks.Demo));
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
