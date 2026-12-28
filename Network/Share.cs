using System;
using System.Collections.Generic;
using ExitGames.Client.Photon;
using Photon.Pun;
using Photon.Realtime;
using Twisty.Bots;
using Twisty.Config;
using Twisty.HandCam;
using Twisty.Input;
using Twisty.Players;
using Twisty.UI;
using UnityEngine;

namespace Twisty.Network;

/// <summary>
/// Twisty users in the same room see each other's menu (in its owner's theme, in the hand that holds it), hand camera and
/// demonstration bots. With <c>Share.Enabled</c>, on by default, this is the one place where Twisty itself says something to
/// the room, over the game's own Photon connection:
/// <list type="bullet">
/// <item>A custom property on the local player, <see cref="Key"/> with Twisty's version, so the others' Twisty knows. Everyone
/// in the room can read it.</item>
/// <item>An event, <see cref="Code"/>, with a <see cref="ShareState"/>, sent only to the players that have the property, and
/// only while there is something to see: <see cref="Rate"/> times a second while it changes (half that with many of them, to
/// go easy on the room), once a second while it doesn't.</item>
/// </list>
/// What comes in can be anything, so it is only used through <see cref="ShareState.TryRead"/>, and players you've muted aren't
/// shown. Runs after everything else in the frame, once the gorillas, the menu and the camera are where they will be drawn.
/// </summary>
[DefaultExecutionOrder(30000)]
internal sealed class Share : MonoBehaviour
{
    internal const float Rate = 10f;

    /// <summary>The player property. <see cref="CheatDetector"/> knows it, so it isn't flagged.</summary>
    internal const string Key = "Twisty";

    // The game uses 3, 8, 9, 50 to 53, 100 to 103 and 176 to 202, PUN 200 and up, and the menus MenuEventWatch knows 1 to 6, 53, 63, 68 and 69.
    private const byte Code = 142;

    private const float KeepEvery = 1f;          // said again this often though nothing changed, for who missed it or just came
    private const float PollEvery = 1f;
    private const int Farewells = 3;             // times it says that nothing is out any more, as a message can get lost
    private const float SlowestRetry = 60f;
    private const int Many = 4;

    private readonly Dictionary<int, RemoteUser> _users = new();
    private readonly List<int> _peers = new(20), _found = new(20), _gone = new(20);
    private readonly RaiseEventOptions _to = new() { TargetActors = Array.Empty<int>() };

    private LoadBalancingClient? _client;
    private Action<EventData>? _handler;
    private Room? _room;
    private float _nextPoll, _nextAnnounce, _announceWait = 2f;

    private readonly ShareState _mine = new();
    private ShareState _spare = new();
    private byte[] _buffer = new byte[ShareState.MaxLength], _last = new byte[ShareState.MaxLength];
    private readonly byte[]?[] _sized = new byte[]?[ShareState.MaxLength + 1];   // Photon sends whole arrays: one of each length
    private int _lastLength, _farewells;
    private float _nextSend, _keepAt;

    private static int s_builtFrame = -1;

    internal static Share? Instance { get; private set; }

    /// <summary>Other players in the room whose Twisty shares too.</summary>
    internal int Peers => _peers.Count;

    internal static bool On => Settings.ShareEnabled != null && Settings.ShareEnabled.Value;

    /// <summary>True once a frame: things of other people are built one at a time.</summary>
    internal static bool MayBuild()
    {
        if (s_builtFrame == Time.frameCount)
            return false;
        s_builtFrame = Time.frameCount;
        return true;
    }

    private void Awake()
    {
        Instance = this;
        _handler = OnEvent;
    }

    private void OnDestroy()
    {
        try
        {
            Listen(null);
            ForgetAll();
        }
        catch (Exception ex)
        {
            Log.Once("share.destroy", ex);
        }
        if (Instance == this)
            Instance = null;
    }

    private void LateUpdate()
    {
        try
        {
            Listen(PhotonNetwork.NetworkingClient);
            float now = Time.time;
            Room? room = PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode ? PhotonNetwork.CurrentRoom : null;
            if (!ReferenceEquals(room, _room))
            {
                _room = room;
                ForgetAll();
                _nextPoll = _nextAnnounce = now;
                _announceWait = 2f;
            }
            if (now >= _nextPoll)
            {
                _nextPoll = now + PollEvery;
                Announce(now);   // outside a room too: the property is what you join the next one with, or without
                if (room != null)
                    FindPeers(room);
            }
            if (room == null || !On)
                return;
            Send(now);
            ShowUsers(now);
        }
        catch (Exception ex)
        {
            Log.Once("share.update", ex);
        }
    }

    // ------------------------------------------------------------------ who is there

    /// <summary>Sets or removes our own property, again (less and less often) if it didn't take.</summary>
    private void Announce(float now)
    {
        Player? me = PhotonNetwork.LocalPlayer;
        if (me == null || now < _nextAnnounce)
            return;
        string? want = On ? Constants.Version : null;
        string? has = me.CustomProperties.TryGetValue(Key, out object? value) ? value as string ?? "" : null;
        if (string.Equals(want, has, StringComparison.Ordinal))
        {
            _announceWait = 2f;
            return;
        }
        _nextAnnounce = now + _announceWait;
        _announceWait = Mathf.Min(_announceWait * 2f, SlowestRetry);
        me.SetCustomProperties(new Hashtable { { Key, want } });
    }

    private void FindPeers(Room room)
    {
        _found.Clear();
        if (On)
        {
            foreach (KeyValuePair<int, Player> pair in room.Players)
            {
                if (pair.Value != null && !pair.Value.IsLocal && pair.Value.CustomProperties.ContainsKey(Key))
                    _found.Add(pair.Key);
            }
        }

        bool same = _found.Count == _peers.Count;
        for (int i = 0; same && i < _found.Count; i++)
            same = _found[i] == _peers[i];
        if (!same)
        {
            _peers.Clear();
            _peers.AddRange(_found);
            _to.TargetActors = _peers.ToArray();
            _keepAt = 0f;   // whoever is new gets to see it now
            Log.Info($"[Share] {_peers.Count} other Twisty user(s) in the room.");
        }

        if (_users.Count == 0)
            return;
        _gone.Clear();
        foreach (KeyValuePair<int, RemoteUser> pair in _users)
        {
            if (!_peers.Contains(pair.Key))
                _gone.Add(pair.Key);
        }
        for (int i = 0; i < _gone.Count; i++)
        {
            _users[_gone[i]].Hide();
            _users.Remove(_gone[i]);
        }
    }

    private void ForgetAll()
    {
        foreach (KeyValuePair<int, RemoteUser> pair in _users)
            pair.Value.Hide();
        _users.Clear();
        _peers.Clear();
        _to.TargetActors = Array.Empty<int>();
        _farewells = 0;
        _lastLength = 0;
    }

    // ------------------------------------------------------------------ saying

    private void Send(float now)
    {
        if (_peers.Count == 0 || now < _nextSend)
            return;
        _nextSend = now + (_peers.Count > Many ? 2f : 1f) / Rate - Time.deltaTime * 0.5f;   // the frame nearest to it
        Collect(_mine);
        int length = _mine.Write(_buffer);
        if (_mine.Empty)
        {
            if (_farewells <= 0)
                return;
            _farewells--;
        }
        else
        {
            if (now < _keepAt && SameAsLast(length))
                return;
            _farewells = Farewells;
        }

        _keepAt = now + KeepEvery;
        byte[] data = _sized[length] ??= new byte[length];
        Buffer.BlockCopy(_buffer, 0, data, 0, length);
        PhotonNetwork.RaiseEvent(Code, data, _to, SendOptions.SendUnreliable);
        (_buffer, _last) = (_last, _buffer);
        _lastLength = length;
    }

    private bool SameAsLast(int length)
    {
        if (length != _lastLength)
            return false;
        for (int i = 0; i < length; i++)
        {
            if (_buffer[i] != _last[i])
                return false;
        }
        return true;
    }

    /// <summary>What of yours is out right now.</summary>
    private static void Collect(ShareState to)
    {
        to.Clear();
        to.Style = (byte)GlassTheme.Style;
        to.Accent = GlassTheme.Accent;

        VRRig? rig = VRRig.LocalRig;
        if (rig != null)
        {
            TabletController? menu = TabletController.Instance;
            if (menu != null && menu.TryGetPlace(out Vector3 pos, out Quaternion rot, out float scale))
            {
                // Locked to a hand it turns with it. Otherwise it faces its owner, so it only goes where the hand, or they, go.
                ShareAnchor anchor = !menu.InHand ? ShareAnchor.AtBody
                    : menu.HandLocked ? (menu.InLeftHand ? ShareAnchor.LeftHand : ShareAnchor.RightHand)
                    : menu.InLeftHand ? ShareAnchor.AtLeftHand : ShareAnchor.AtRightHand;
                Set(ref to.Menu, rig, anchor, pos, rot, scale);
                to.Page = (byte)menu.CurrentPage;
            }
            HandCamera? camera = HandCamera.Instance;
            if (camera != null && camera.TryGetPlace(out pos, out rot, out scale))
            {
                bool left = camera.IsHeldBy(true), right = camera.IsHeldBy(false);
                ShareAnchor anchor = left && right ? ShareAnchor.AtLeftHand : left ? ShareAnchor.LeftHand : right ? ShareAnchor.RightHand
                    : camera.CurrentMode == HandCamera.Mode.Lock ? ShareAnchor.Body : ShareAnchor.World;
                Set(ref to.Camera, rig, anchor, pos, rot, scale);
                to.CameraMode = (byte)camera.CurrentMode;
                to.Recording = HandCamera.Recording;
            }
        }

        IReadOnlyList<Bot>? bots = BotManager.Instance?.Bots;
        for (int i = 0; bots != null && i < bots.Count && i < ShareState.MaxBots; i++)
            bots[i].Describe(ref to.Bots[to.BotCount++]);
    }

    private static void Set(ref ShareItem item, VRRig rig, ShareAnchor anchor, Vector3 pos, Quaternion rot, float scale)
    {
        RemoteUser.Frame(rig, anchor, out Vector3 at, out Quaternion atRot);
        Quaternion inv = ShareGlide.Conjugate(atRot);
        item.Anchor = anchor;
        item.Scale = scale;
        item.Pos = inv * (pos - at);
        item.Rot = inv * rot;
        item.Out = ShareState.Fits(item);
    }

    // ------------------------------------------------------------------ hearing

    private void Listen(LoadBalancingClient? client)
    {
        if (ReferenceEquals(client, _client))
            return;
        if (_client != null)
            _client.EventReceived -= _handler;
        _client = client;
        if (client != null)
            client.EventReceived += _handler;
    }

    private void OnEvent(EventData e)
    {
        if (e.Code != Code)
            return;
        try
        {
            Hear(e);
        }
        catch (Exception ex)
        {
            Log.Once("share.hear", ex);
        }
    }

    private void Hear(EventData e)
    {
        Room? room = PhotonNetwork.CurrentRoom;
        Player? me = PhotonNetwork.LocalPlayer;
        int sender = e.Sender;
        if (!On || room == null || !ReferenceEquals(room, _room) || sender <= 0 || me == null || sender == me.ActorNumber)
            return;
        Player? from = room.GetPlayer(sender);
        if (from == null || !from.CustomProperties.ContainsKey(Key))
            return;
        byte[] data;
        int start = 0, length;
        switch (e.CustomData)
        {
            case byte[] whole:
                data = whole;
                length = whole.Length;
                break;
            case ByteArraySlice slice when slice.Buffer != null:
                data = slice.Buffer;
                start = slice.Offset;
                length = slice.Count;
                break;
            default:
                return;
        }
        if (!_users.TryGetValue(sender, out RemoteUser? user))
        {
            user = new RemoteUser(sender);
            _users[sender] = user;
        }
        user.Hear(data, start, length, Time.time, ref _spare);
    }

    private void ShowUsers(float now)
    {
        PlayerTracker? tracker = PlayerTracker.Instance;
        Transform? head = HandInput.Head;
        if (tracker == null || head == null || _users.Count == 0)
            return;
        Vector3 viewer = head.position;
        float dt = Mathf.Min(Time.deltaTime, 0.1f);
        foreach (KeyValuePair<int, RemoteUser> pair in _users)
        {
            try
            {
                pair.Value.Show(tracker.GetByActor(pair.Key), viewer, dt, now);
            }
            catch (Exception ex)
            {
                Log.Once("share.show", ex);
                pair.Value.Rest(now);
            }
        }
    }
}
