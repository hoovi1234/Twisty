using System;
using System.Collections.Generic;
using Photon.Pun;
using Twisty.Utilities;
using UnityEngine;

namespace Twisty.Players;

/// <summary>
/// Keeps one <see cref="PlayerInfo"/> per remote player by polling <c>VRRigCache.ActiveRigs</c> every frame
/// (network events only speed up removal). Steady state is allocation free.
/// </summary>
[DefaultExecutionOrder(-100)]
public sealed class PlayerTracker : MonoBehaviour
{
    private const float SlowTickHz = 4f;
    private const int MaxNameLength = 16;

    public static PlayerTracker? Instance { get; private set; }

    private readonly List<PlayerInfo> _players = new(20);
    private readonly List<PlayerInfo> _bots = new(Bots.BotManager.Max);
    private readonly List<PlayerInfo> _shown = new(26);
    private readonly Dictionary<VRRig, PlayerInfo> _byRig = new(20);
    private readonly Dictionary<string, string> _pendingReports = new(StringComparer.Ordinal);

    private PlayerInfo? _selected;
    private int _frame;
    private bool _membershipDirty;
    private float _slowBudget;
    private int _slowIndex;
    private string _lastRoom = "";

    private NetworkSystem? _subscribedTo;
    private Action<NetPlayer>? _onPlayerLeft;
    private Action? _onLeftRoom;

    /// <summary>Remote players only, in join order. Iterate with a for loop (foreach over the interface allocates).</summary>
    public IReadOnlyList<PlayerInfo> Players => _players;

    /// <summary>
    /// The players and after them the demonstration bots, for what shows or picks them on this screen (nametags, laser,
    /// player lists). Anything that judges, records or sends the room uses <see cref="Players"/>.
    /// </summary>
    public IReadOnlyList<PlayerInfo> Shown => _shown;

    public PlayerInfo? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(_selected, value))
                return;
            _selected = value;
            try
            {
                SelectionChanged?.Invoke(value);
            }
            catch (Exception ex)
            {
                Log.Once("tracker.selectionChanged", ex);
            }
        }
    }

    public event Action<PlayerInfo?>? SelectionChanged;

    /// <summary>Raised (at most once per frame, from Update) when players join or leave.</summary>
    public event Action? PlayersChanged;

    /// <summary>Players in the room including the local player; 0 when not in a room.</summary>
    public int RoomPlayerCount
    {
        get
        {
            try
            {
                var ns = NetworkSystem.Instance;
                return ns != null && ns.InRoom ? ns.RoomPlayerCount : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }
    }

    /// <summary>Current room code, "" when not in a room.</summary>
    public string RoomCode
    {
        get
        {
            var ns = NetworkSystem.Instance;
            return ns != null && ns.InRoom ? ns.RoomName ?? "" : "";
        }
    }

    public PlayerInfo? Get(VRRig rig)
    {
        if (rig == null)
            return null;
        return _byRig.TryGetValue(rig, out var info) ? info : null;
    }

    /// <summary>The tracked remote player with this Photon actor number, or null.</summary>
    public PlayerInfo? GetByActor(int actor)
    {
        for (int i = 0; i < _players.Count; i++)
        {
            if (_players[i].ActorNumber == actor)
                return _players[i];
        }
        return null;
    }

    // ------------------------------------------------------------------
    // Unity lifecycle
    // ------------------------------------------------------------------

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(this);
            return;
        }

        Instance = this;
        _onPlayerLeft = HandlePlayerLeft;
        _onLeftRoom = HandleLeftRoom;
    }

    private void OnDestroy()
    {
        Unsubscribe();
        MenuEventWatch.Remove();
        if (Instance == this)
            Instance = null;
    }

    private const float RateGraceAfterJoin = 15f;
    private const float RateGraceAfterHitch = 3f;
    private const float HitchSeconds = 0.5f;
    private float _roomSince = -999f;
    private float _lastHitch = -999f;

    private void Update()
    {
        try
        {
            if (Time.unscaledDeltaTime > HitchSeconds)
                _lastHitch = Time.realtimeSinceStartup;
            EnsureSubscribed();
            MenuEventWatch.Ensure();
            DetectRoomChange();
            SyncWithRigCache();
            MenuEventWatch.FlushPending(this);
            SlowTick();
            FlushMembershipChange();
        }
        catch (Exception ex)
        {
            Log.Once("tracker.update", ex);
        }
    }

    // ------------------------------------------------------------------
    // Rig synchronisation
    // ------------------------------------------------------------------

    private void SyncWithRigCache()
    {
        _frame++;

        var rigs = VRRigCache.ActiveRigs;
        if (rigs != null)
        {
            for (int i = 0; i < rigs.Count; i++)
            {
                var info = GetOrTrack(rigs[i]);
                if (info == null)
                    continue;

                info.SeenFrame = _frame;
                CheapUpdate(info);
            }
        }

        // Sweep infos whose rig is no longer active.
        for (int i = _players.Count - 1; i >= 0; i--)
        {
            if (_players[i].SeenFrame != _frame)
                Remove(_players[i]);
        }
    }

    /// <summary>Returns the info for a remote, occupied rig, creating/replacing it when needed.</summary>
    private PlayerInfo? GetOrTrack(VRRig? rig)
    {
        if (rig == null || rig.isOfflineVRRig)
            return null;

        var creator = rig.Creator;
        if (creator == null || creator.IsLocal)
            return null;

        if (_byRig.TryGetValue(rig, out var info))
        {
            if (ReferenceEquals(info.Player, creator) && info.ActorNumber == creator.ActorNumber)
                return info;

            // Pooled rig now belongs to someone else.
            Remove(info);
        }

        info = new PlayerInfo(rig, creator)
        {
            ActorNumber = creator.ActorNumber,
            UserId = creator.UserId ?? "",
            TrackedSince = Time.time,
            SeenFrame = _frame,
            PlayerColor = rig.playerColor,
        };

        _players.Add(info);
        _byRig[rig] = info;
        MembershipChanged();

        CheapUpdate(info);
        ApplyPendingReport(info);
        return info;
    }

    private void Remove(PlayerInfo info)
    {
        MovementCheck.LogSummary(info);
        _players.Remove(info);
        if (info.Rig != null && _byRig.TryGetValue(info.Rig, out var mapped) && ReferenceEquals(mapped, info))
            _byRig.Remove(info.Rig);

        PlatformDetector.Forget(info.UserId);
        MembershipChanged();

        if (ReferenceEquals(_selected, info))
            Selected = null;
    }

    internal void AddBot(PlayerInfo info)
    {
        if (_bots.Contains(info))
            return;
        _bots.Add(info);
        MembershipChanged();
    }

    internal void RemoveBot(PlayerInfo info)
    {
        if (!_bots.Remove(info))
            return;
        MembershipChanged();
        if (ReferenceEquals(_selected, info))
            Selected = null;
    }

    private void MembershipChanged()
    {
        _membershipDirty = true;
        _shown.Clear();
        _shown.AddRange(_players);
        _shown.AddRange(_bots);
    }

    private void RemoveAll()
    {
        for (int i = _players.Count - 1; i >= 0; i--)
            Remove(_players[i]);
        _byRig.Clear();
    }

    private void FlushMembershipChange()
    {
        if (!_membershipDirty)
            return;
        _membershipDirty = false;

        try
        {
            PlayersChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Once("tracker.playersChanged", ex);
        }
    }

    // ------------------------------------------------------------------
    // Per-frame and periodic updates
    // ------------------------------------------------------------------

    /// <summary>Every frame: name and colour, recomputed only when the source changes.</summary>
    private static void CheapUpdate(PlayerInfo info)
    {
        var rig = info.Rig;
        var player = info.Player;

        string? visible = rig.playerNameVisible;
        string? nick = player?.NickName;
        if (!ReferenceEquals(visible, info.LastVisibleName) || !ReferenceEquals(nick, info.LastNickName))
        {
            info.LastVisibleName = visible;
            info.LastNickName = nick;

            string display = TextUtil.AlphaNumericUpper(string.IsNullOrEmpty(visible) ? nick : visible, MaxNameLength);
            if (display.Length == 0)
                display = "PLAYER";
            string raw = nick ?? "";

            if (!string.Equals(display, info.DisplayName, StringComparison.Ordinal) || !string.Equals(raw, info.RawNickName, StringComparison.Ordinal))
            {
                if (info.RawNickName.Length > 0 && raw.Length > 0 && !string.Equals(raw, info.RawNickName, StringComparison.Ordinal))
                    CheatDetector.OnNameChanged(info, Time.time);
                info.DisplayName = display;
                info.RawNickName = raw;
                info.Version++;
            }
        }

        Color color = rig.playerColor;
        if (color != info.PlayerColor)
        {
            CheatDetector.OnColorChanged(info, Time.time);
            info.PlayerColor = color;
            info.Version++;
        }

        if (info.PlatformDirty)
            UpdatePlatform(info);
    }

    /// <summary>Round-robin so every player is processed about <see cref="SlowTickHz"/> times per second.</summary>
    private void SlowTick()
    {
        int count = _players.Count;
        if (count == 0)
        {
            _slowBudget = 0f;
            return;
        }

        _slowBudget = Mathf.Min(_slowBudget + Time.unscaledDeltaTime * SlowTickHz * count, count);
        float now = Time.time;

        while (_slowBudget >= 1f)
        {
            _slowBudget -= 1f;
            _slowIndex = (_slowIndex + 1) % count;
            var info = _players[_slowIndex];

            try
            {
                SlowUpdate(info, now);
            }
            catch (Exception ex)
            {
                Log.Once("tracker.slowUpdate", ex);
            }
        }
    }

    private void SlowUpdate(PlayerInfo info, float now)
    {
        var player = info.Player;
        if (player != null)
        {
            string userId = player.UserId ?? "";
            if (!string.Equals(userId, info.UserId, StringComparison.Ordinal))
            {
                info.UserId = userId;
                info.Version++;
                ApplyPendingReport(info);
            }

            bool master = player.IsMasterClient;
            if (master != info.IsMaster)
            {
                info.IsMaster = master;
                info.Version++;
            }
        }

        UpdatePlatform(info);
        CheatDetector.Evaluate(info, now);
    }

    private static void UpdatePlatform(PlayerInfo info)
    {
        info.PlatformDirty = false;
        var result = PlatformDetector.Detect(info.Rig, info);
        if (result.SameAs(in info.Platform))
            return;

        info.Platform = result;
        info.Version++;
    }

    // ------------------------------------------------------------------
    // Room / network events (accelerators only; polling is authoritative)
    // ------------------------------------------------------------------

    private void DetectRoomChange()
    {
        string room = RoomCode;
        if (string.Equals(room, _lastRoom, StringComparison.Ordinal))
            return;

        bool leftPreviousRoom = _lastRoom.Length > 0;
        _lastRoom = room;
        _roomSince = Time.realtimeSinceStartup;
        _pendingReports.Clear();
        PlatformDetector.ClearAll();

        // Entering a room from single player keeps infos already created by early packets this frame.
        if (leftPreviousRoom)
            RemoveAll();
    }

    private void EnsureSubscribed()
    {
        var ns = NetworkSystem.Instance;
        if (ReferenceEquals(ns, _subscribedTo))
            return;

        Unsubscribe();
        if (ns == null)
            return;

        ns.OnPlayerLeft += _onPlayerLeft;
        ns.OnReturnedToSinglePlayer += _onLeftRoom;
        _subscribedTo = ns;
    }

    private void Unsubscribe()
    {
        var ns = _subscribedTo;
        _subscribedTo = null;
        if (ns == null)
            return;

        try
        {
            ns.OnPlayerLeft -= _onPlayerLeft;
            ns.OnReturnedToSinglePlayer -= _onLeftRoom;
        }
        catch (Exception ex)
        {
            Log.Once("tracker.unsubscribe", ex);
        }
    }

    private void HandlePlayerLeft(NetPlayer player)
    {
        try
        {
            var info = FindByPlayer(player);
            if (info != null)
                Remove(info);
        }
        catch (Exception ex)
        {
            Log.Once("tracker.playerLeft", ex);
        }
    }

    private void HandleLeftRoom()
    {
        try
        {
            _pendingReports.Clear();
            PlatformDetector.ClearAll();
            RemoveAll();
        }
        catch (Exception ex)
        {
            Log.Once("tracker.leftRoom", ex);
        }
    }

    // ------------------------------------------------------------------
    // Called by Harmony patches
    // ------------------------------------------------------------------

    internal void OnPacket(VRRig rig, in InputStruct data, Vector3 prevSyncPos)
    {
        var info = GetOrTrack(rig);
        if (info == null)
            return;

        float now = Time.time;
        if (!info.HasPacket)
        {
            info.HasPacket = true;
            info.FirstPacketTime = now;
        }

        info.PacketCount++;
        info.LastPacketTime = now;

        int fps = data.packedCompetitiveData & 0xFF;
        if (fps != info.Fps)
        {
            info.Fps = fps;
            info.Version++;
        }

        var container = rig.rigContainer;
        if (container != null)
        {
            var stats = container.PlayerStats;
            if (stats.FPS != info.AvgFps || stats.Ping != info.Ping || stats.TargetFPS != info.TargetFps)
            {
                info.AvgFps = stats.FPS;
                info.Ping = stats.Ping;
                info.TargetFps = stats.TargetFPS;
                info.Version++;
            }
        }

        UpdateMinFps(info, fps, now);
        CheatDetector.OnPacket(info, in data, prevSyncPos, rig.syncPos, now);
    }

    internal void OnGameReport(string reason, string userId, string nick)
    {
        if (string.IsNullOrEmpty(userId))
            return;

        string? localId = PhotonNetwork.LocalPlayer?.UserId;
        if (string.Equals(userId, localId, StringComparison.Ordinal))
            return; // the game also reports the local player; never about us

        // Rate reports right after joining or after a freeze are messages that arrived bunched up, not spam.
        float now = Time.realtimeSinceStartup;
        if (CheatDetector.IsRateReport(reason) && (now - _roomSince < RateGraceAfterJoin || now - _lastHitch < RateGraceAfterHitch))
            return;

        var info = FindByUserId(userId);
        if (info == null)
        {
            // Not tracked yet (rig not active); apply once it shows up. Bounded by room size.
            if (_pendingReports.Count < 64)
                _pendingReports[userId] = reason ?? "";
            return;
        }

        CheatDetector.OnGameReport(info, reason);
    }

    internal void OnTagBroadcast(NetPlayer tagged, NetPlayer tagger)
    {
        if (tagged == null || tagger == null || tagger.IsLocal)
            return;

        var taggerInfo = FindByPlayer(tagger);
        if (taggerInfo == null)
            return;

        VRRig? taggedRig = tagged.IsLocal ? VRRig.LocalRig : FindByPlayer(tagged)?.Rig;
        if (taggedRig == null)
            return;

        CheatDetector.OnTag(taggerInfo, taggedRig, Time.time);
    }

    internal void OnCosmeticsLoaded(VRRig rig)
    {
        var info = Get(rig);
        if (info != null)
        {
            PlatformDetector.Forget(info.UserId);
            info.InventoryVerdictCache = -1;
            info.PlatformDirty = true;
            return;
        }

        var userId = rig != null ? rig.Creator?.UserId : null;
        if (!string.IsNullOrEmpty(userId))
            PlatformDetector.Forget(userId!);
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static void UpdateMinFps(PlayerInfo info, int fps, float now)
    {
        int second = (int)now;
        var mins = info.FpsBucketMin;
        var seconds = info.FpsBucketSecond;
        int slot = second % mins.Length;

        if (seconds[slot] != second)
        {
            seconds[slot] = second;
            mins[slot] = fps;
        }
        else if (fps < mins[slot])
        {
            mins[slot] = fps;
        }

        int min = int.MaxValue;
        for (int i = 0; i < mins.Length; i++)
        {
            if (second - seconds[i] < mins.Length && mins[i] < min)
                min = mins[i];
        }

        if (min == int.MaxValue)
            min = -1;
        if (min != info.MinFps)
        {
            info.MinFps = min;
            info.Version++;
        }
    }

    private void ApplyPendingReport(PlayerInfo info)
    {
        if (_pendingReports.Count == 0 || string.IsNullOrEmpty(info.UserId))
            return;

        if (_pendingReports.TryGetValue(info.UserId, out var reason))
        {
            _pendingReports.Remove(info.UserId);
            CheatDetector.OnGameReport(info, reason);
        }
    }

    private PlayerInfo? FindByPlayer(NetPlayer? player)
    {
        if (player == null)
            return null;

        for (int i = 0; i < _players.Count; i++)
        {
            var info = _players[i];
            if (ReferenceEquals(info.Player, player) || info.ActorNumber == player.ActorNumber)
                return info;
        }

        return null;
    }

    private PlayerInfo? FindByUserId(string userId)
    {
        for (int i = 0; i < _players.Count; i++)
        {
            if (string.Equals(_players[i].UserId, userId, StringComparison.Ordinal))
                return _players[i];
        }

        return null;
    }
}
