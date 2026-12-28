using System;
using System.Collections.Generic;
using Twisty.Input;
using Twisty.Players;
using Twisty.UI;
using UnityEngine;

namespace Twisty.Bots;

/// <summary>
/// The demonstration bots: spawns, moves and removes your own pretend gorillas. The game knows nothing of them; other Twisty
/// users in the room are shown them by <see cref="Network.Share"/>, which also keeps theirs. Bots are left out of everything
/// that is about real players (<see cref="PlayerTracker.Players"/>); the nametags, laser, PLAYERS and INSPECT read
/// <see cref="PlayerTracker.Shown"/>, which has them too.
/// </summary>
[DefaultExecutionOrder(-90)]
internal sealed class BotManager : MonoBehaviour, IBotWorld
{
    internal const int Max = 6;

    private const float Around = 0.9f;           // room kept between two bots
    private const float StepUp = 0.6f;           // ground this far above a bot's still counts as its ground
    private const float StepDown = 3f;

    private static readonly float[] s_spots = { 0f, 32f, -32f, 64f, -64f, 100f, -100f, 180f };

    private readonly List<Bot> _bots = new(Max);
    private Transform? _container;
    private int _number;

    internal static BotManager? Instance { get; private set; }

    /// <summary>Iterate with a for loop.</summary>
    internal IReadOnlyList<Bot> Bots => _bots;

    /// <summary>The bot the menu's buttons are about: the last one spawned or picked.</summary>
    internal Bot? Current { get; set; }

    internal bool CanSpawn => _bots.Count < Max && BotBody.Available;

    private void Awake() => Instance = this;

    private void OnDestroy()
    {
        try
        {
            RemoveAll();
        }
        catch (Exception ex)
        {
            Log.Once("bots.destroy", ex);
        }
        if (_container != null)
            Destroy(_container.gameObject);
        if (Instance == this)
            Instance = null;
    }

    private void Update()
    {
        if (_bots.Count == 0)
            return;
        try
        {
            Transform? head = HandInput.Head;
            if (head == null)
                return;
            Vector3 viewer = head.position;
            float dt = Time.deltaTime, now = Time.time;
            for (int i = 0; i < _bots.Count; i++)
            {
                Bot bot = _bots[i];
                if (bot.Lost)
                    Bring(bot);
                bot.Update(dt, now, viewer, this);
            }
        }
        catch (Exception ex)
        {
            Log.Once("bots.update", ex);
        }
    }

    // ------------------------------------------------------------------ managing them

    /// <summary>Makes a bot in front of you, facing you. Null when there are enough or the game isn't ready.</summary>
    internal Bot? Spawn()
    {
        if (!CanSpawn)
            return null;
        try
        {
            int number = _number++;
            var bot = new Bot(FreeName(number), number, Container);
            Bring(bot);
            _bots.Add(bot);
            Current = bot;
            PlayerTracker.Instance?.AddBot(bot.Info);
            return bot;
        }
        catch (Exception ex)
        {
            Log.Once("bots.spawn", ex);
            return null;
        }
    }

    /// <summary>Holds every bot, other people's too.</summary>
    internal Transform Container
    {
        get
        {
            if (_container == null)
            {
                _container = new GameObject("Twisty Bots").transform;
                DontDestroyOnLoad(_container.gameObject);
            }
            return _container;
        }
    }

    internal void Remove(Bot bot)
    {
        int i = _bots.IndexOf(bot);
        if (i < 0)
            return;
        _bots.RemoveAt(i);
        if (ReferenceEquals(Current, bot))
            Current = _bots.Count > 0 ? _bots[Mathf.Min(i, _bots.Count - 1)] : null;
        PlayerTracker.Instance?.RemoveBot(bot.Info);
        bot.Destroy();
    }

    internal void RemoveAll()
    {
        for (int i = _bots.Count - 1; i >= 0; i--)
            Remove(_bots[i]);
    }

    /// <summary>Puts a bot in front of you, where there is ground and room for it.</summary>
    internal void Bring(Bot bot)
    {
        Transform? head = HandInput.Head;
        if (head == null)
            return;
        Vector3 from = head.position;
        Vector3 ahead = Vector3.ProjectOnPlane(head.forward, Vector3.up);
        if (ahead.sqrMagnitude < 0.01f)
            ahead = Vector3.ProjectOnPlane(head.up, Vector3.up);
        ahead = ahead.sqrMagnitude < 1e-4f ? Vector3.forward : ahead.normalized;

        // No room anywhere close: on whatever is below, a long way down if you are up a tree, and where you stand if there
        // is a wall in front of you.
        Vector3 spot = Blocked(from, ahead, 1.7f) ? from : from + ahead * 1.3f;
        spot = Hit(spot, Vector3.down, 40f, out RaycastHit below) ? below.point : spot + Vector3.down * 0.8f;
        for (int i = 0; i < s_spots.Length * 2; i++)
        {
            float distance = i < s_spots.Length ? 2f : 1.3f;
            Vector3 dir = Quaternion.AngleAxis(s_spots[i % s_spots.Length], Vector3.up) * ahead;
            if (Blocked(from, dir, distance + 0.4f) || !Hit(from + dir * distance, Vector3.down, StepDown, out RaycastHit ground)
                || !HasRoom(bot, ground.point))
                continue;
            spot = ground.point;
            break;
        }
        Vector3 toYou = from - spot;
        bot.Place(spot, Mathf.Atan2(toYou.x, toYou.z), this);
    }

    private bool HasRoom(Bot bot, Vector3 at)
    {
        for (int i = 0; i < _bots.Count; i++)
        {
            if (!ReferenceEquals(_bots[i], bot) && (_bots[i].Position - at).sqrMagnitude < Around * Around)
                return false;
        }
        return true;
    }

    /// <summary>A name (<see cref="Bot.Names"/>) none of your bots has; there are more than you can have bots.</summary>
    private int FreeName(int number)
    {
        for (int i = 0; i < Bot.Names.Length; i++)
        {
            int name = (number + i) % Bot.Names.Length;
            bool taken = false;
            for (int j = 0; j < _bots.Count && !taken; j++)
                taken = string.Equals(_bots[j].Info.DisplayName, Bot.Names[name], StringComparison.Ordinal);
            if (!taken)
                return name;
        }
        return 0;
    }

    // ------------------------------------------------------------------ the map

    public float Ground(Vector3 at) => Hit(at + Vector3.up * StepUp, Vector3.down, StepUp + StepDown, out RaycastHit hit) ? hit.point.y : at.y;

    public bool Blocked(Vector3 from, Vector3 dir, float distance)
    {
        // Sideways and up a bot is as wide as this; down only the point under it counts.
        if (dir.y < -0.5f)
            return Hit(from, dir, distance, out _);
        return Physics.SphereCast(from, 0.15f, dir, out _, distance, LaserPointer.LocomotionMask(), QueryTriggerInteraction.Ignore);
    }

    private static bool Hit(Vector3 from, Vector3 dir, float distance, out RaycastHit hit) =>
        Physics.Raycast(from, dir, out hit, distance, LaserPointer.LocomotionMask(), QueryTriggerInteraction.Ignore);
}
