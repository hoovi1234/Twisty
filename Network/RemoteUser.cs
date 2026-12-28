using Twisty.Bots;
using Twisty.Players;
using Twisty.UI;
using UnityEngine;

namespace Twisty.Network;

/// <summary>
/// Another player in the room who uses Twisty: the last thing their game said, and the menu, camera and bots drawn from it.
/// Owned by <see cref="Share"/>.
/// </summary>
internal sealed class RemoteUser
{
    private const float QuietAt = 4f;            // heard nothing for this long: they left, crashed or stopped sharing
    private const float LookEvery = 0.5f;        // at most this often a new style is built
    private const float MuteEvery = 1f;
    private const int MaxPerSecond = 25;
    private const float RestFor = 10f;
    private const float MaxSize = 3.5f;          // of their menu and camera, for a gorilla of normal size (the settings go to 3.2)
    private const int MaxOthersBots = 12;        // of everyone together: each is a whole gorilla to pose and draw

    internal readonly int Actor;

    private ShareState _state = new();
    private float _heardAt = float.NegativeInfinity;
    private bool _news;                          // something came since the last frame
    private float _countFrom;
    private int _count;

    private bool _muted;
    private float _nextMuteCheck, _nextLook;
    private int _rows = 1;

    private RemoteLook? _look;
    private RemoteTablet? _menu;
    private RemoteCamera? _camera;
    private ShareGlide _menuGlide, _cameraGlide;
    private float _menuScale = 1f, _cameraScale = 1f;

    private readonly Bot?[] _bots = new Bot?[ShareState.MaxBots];
    private readonly int[] _ids = new int[ShareState.MaxBots];
    private static int s_bots;

    private float _restUntil;

    internal RemoteUser(int actor) => Actor = actor;

    internal bool Quiet(float now) => now - _heardAt > QuietAt;

    /// <summary>
    /// They sent <paramref name="data"/>, which <paramref name="spare"/> is used to read; whole and sensible, it becomes what
    /// they last said. More than anyone's Twisty sends is ignored.
    /// </summary>
    internal void Hear(byte[] data, int start, int length, float now, ref ShareState spare)
    {
        if (now - _countFrom >= 1f)
        {
            _countFrom = now;
            _count = 0;
        }
        if (++_count > MaxPerSecond || !spare.TryRead(data, start, length))
            return;
        (_state, spare) = (spare, _state);
        _heardAt = now;
        _news = true;
    }

    /// <summary>Per frame, once everyone's gorilla has moved.</summary>
    internal void Show(PlayerInfo? info, Vector3 viewer, float dt, float now)
    {
        if (info != null && now >= _nextMuteCheck)
        {
            _nextMuteCheck = now + MuteEvery;
            _muted = Moderation.IsMuted(info);
            PlayerTracker? tracker = PlayerTracker.Instance;
            _rows = Mathf.Clamp(tracker != null ? tracker.RoomPlayerCount - 1 : 1, 1, 10);
        }
        VRRig? rig = info?.Rig;
        if (info == null || rig == null || _muted || now < _restUntil || Quiet(now))
        {
            Hide();
            return;
        }

        bool news = _news;
        _news = false;
        ShowThings(info, rig, viewer, news, dt, now);
        ShowBots(info, news, dt, now);
    }

    /// <summary>Showing them failed: puts it all away and tries again a while later, instead of failing every frame.</summary>
    internal void Rest(float now)
    {
        _restUntil = now + RestFor;
        try
        {
            Hide();
        }
        catch (System.Exception ex)
        {
            Log.Once("share.rest", ex);
        }
    }

    /// <summary>Takes everything of theirs out of the world, at once.</summary>
    internal void Hide()
    {
        _menu?.Destroy();
        _menu = null;
        _camera?.Destroy();
        _camera = null;
        _look?.Destroy();
        _look = null;
        _menuGlide.Reset();
        _cameraGlide.Reset();
        for (int i = 0; i < _bots.Length; i++)
            RemoveBot(i);
    }

    // ------------------------------------------------------------------ menu and camera

    private void ShowThings(PlayerInfo info, VRRig rig, Vector3 viewer, bool news, float dt, float now)
    {
        var style = (UiStyle)_state.Style;
        Color accent = _state.Accent;
        if (_look != null && _look.Theme.Style != style && now >= _nextLook)
        {
            _menu?.Destroy();
            _menu = null;
            _camera?.Destroy();
            _camera = null;
            _look.Destroy();
            _look = null;
        }
        if (_look == null)
        {
            if ((!_state.Menu.Out && !_state.Camera.Out) || !GlassTheme.Ready)
                return;
            _look = new RemoteLook(new ThemeLook(style, accent));
            _nextLook = now + LookEvery;
        }
        else if (_look.Theme.Accent != accent)
        {
            _look.SetAccent(accent);
        }

        if (_menu == null && _state.Menu.Out && Share.MayBuild())
        {
            _menu = new RemoteTablet(_look);
            _menuGlide.Reset();
        }
        if (_menu != null)
        {
            Place(_menu, ref _menuGlide, ref _menuScale, _state.Menu, rig, viewer, news, dt);
            _menu.Show(_state.Page, _rows, info.DisplayName);
        }

        if (_camera == null && _state.Camera.Out && Share.MayBuild())
        {
            _camera = new RemoteCamera(_look);
            _cameraGlide.Reset();
        }
        if (_camera != null)
        {
            Place(_camera, ref _cameraGlide, ref _cameraScale, _state.Camera, rig, viewer, news, dt);
            _camera.Show(_state.CameraMode, _state.Recording);
        }
    }

    private static void Place(RemoteThing thing, ref ShareGlide glide, ref float scale, in ShareItem item, VRRig rig, Vector3 viewer, bool news, float dt)
    {
        float size = Mathf.Min(item.Scale, MaxSize * Mathf.Max(rig.scaleFactor, 1f));
        if (item.Out && (news || thing.Closed))
        {
            if (thing.Closed)
            {
                glide.Reset();
                scale = size;
            }
            Frame(rig, glide.Anchor, out Vector3 was, out Quaternion wasRot);
            Frame(rig, item.Anchor, out Vector3 to, out Quaternion toRot);
            glide.Aim(item, was, wasRot, to, toRot);
        }
        if (!item.Out && thing.Closed)
            return;
        if (item.Out)
            scale = Mathf.Lerp(scale, size, 1f - Mathf.Exp(-10f * dt));
        Frame(rig, glide.Anchor, out Vector3 at, out Quaternion atRot);
        glide.Move(dt, at, atRot, out Vector3 pos, out Quaternion rot);
        thing.Place(item.Out, pos, rot, scale, viewer, dt);
    }

    /// <summary>
    /// Where an anchor is on a gorilla. It is the same parts of the same rig on both sides: the owner measures from their own
    /// copy, everyone else puts it back on theirs.
    /// </summary>
    internal static void Frame(VRRig rig, ShareAnchor anchor, out Vector3 pos, out Quaternion rot)
    {
        pos = Vector3.zero;
        rot = Quaternion.identity;
        if (anchor == ShareAnchor.World)
            return;
        Transform? t = anchor switch
        {
            ShareAnchor.LeftHand or ShareAnchor.AtLeftHand => rig.leftHand?.rigTarget,
            ShareAnchor.RightHand or ShareAnchor.AtRightHand => rig.rightHand?.rigTarget,
            _ => rig.transform,
        };
        if (t == null)
            t = rig.transform;
        pos = t.position;
        if (anchor is ShareAnchor.LeftHand or ShareAnchor.RightHand or ShareAnchor.Body)
            rot = t.rotation;
    }

    // ------------------------------------------------------------------ bots

    private void ShowBots(PlayerInfo info, bool news, float dt, float now)
    {
        BotManager? manager = BotManager.Instance;
        if (manager == null)
            return;
        // A slot belongs to one bot (its id) for as long as they have it.
        if (news)
        {
            for (int i = 0; i < _bots.Length; i++)
            {
                if (_bots[i] != null && Find(_ids[i]) < 0)
                    RemoveBot(i);
            }
        }
        float age = now - _heardAt;
        for (int s = 0; s < _state.BotCount; s++)
        {
            ref ShareBot to = ref _state.Bots[s];
            int slot = -1, free = -1;
            for (int i = 0; i < _bots.Length && slot < 0; i++)
            {
                if (_bots[i] == null)
                    free = i;
                else if (_ids[i] == to.Id)
                    slot = i;
            }
            bool arrived = slot < 0;
            if (arrived)
            {
                if (free < 0 || s_bots >= MaxOthersBots || !BotBody.Available || !Share.MayBuild())
                    continue;   // on a later frame
                slot = free;
                Bot made = Bot.Of(info, to, manager.Container);
                _bots[slot] = made;
                _ids[slot] = to.Id;
                s_bots++;
                PlayerTracker.Instance?.AddBot(made.Info);
            }
            _bots[slot]!.Follow(to, age, arrived, dt, now, manager);
        }
    }

    private int Find(int id)
    {
        for (int i = 0; i < _state.BotCount; i++)
        {
            if (_state.Bots[i].Id == id)
                return i;
        }
        return -1;
    }

    private void RemoveBot(int slot)
    {
        Bot? bot = _bots[slot];
        if (bot == null)
            return;
        _bots[slot] = null;
        s_bots--;
        PlayerTracker.Instance?.RemoveBot(bot.Info);
        bot.Destroy();
    }
}
