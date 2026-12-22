using System;
using System.Collections.Generic;
using ExitGames.Client.Photon;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace Twisty.Players;

/// <summary>
/// Listens (read-only) to the room's Photon events for two things the normal game never sends:
/// <list type="bullet">
/// <item><b>Mod-menu events</b> (MENU EVENT): the codes of the admin console (68), friend system (53), Patreon system
/// (63) and networked platforms (69) of Pixelyth, Seralyth and the other menus built on the same code. The game's own
/// events use 3, 50, 51, 100 to 103 and 176 to 202.</item>
/// <item><b>Destroy exploits</b> (DESTROY EXPLOIT): PUN's Destroy (204) or DestroyPlayer (207) for objects that belong
/// to another player still in the room. The game only destroys its own objects (and room objects); menus send these
/// to make players vanish for everyone or for one person (ghost, quarantine).</item>
/// <item><b>Property hacks</b> (PROPERTY HACK): Photon's PropertiesChanged (253) where the sender changed another
/// player's properties, or the room's <c>gameMode</c> without being the master. The game only ever sets the local
/// player's properties (all four <c>Player.SetCustomProperties</c> callers use the local player); menus such as
/// ii Reborn wipe or stuff other players' mod keys to fool mod checkers, and rewrite the game mode to kick players
/// off a map trigger. The edited player is marked so their planted keys don't flag them.</item>
/// <item><b>ME Universal</b> (MENU EVENT): a menu for rooted Quest headsets. Its events (codes 1 to 6) carry a table
/// signed <c>me = "ME universal"</c>, and it can write a <c>meUniversal</c> property on the room.</item>
/// </list>
/// Nothing is sent. Events from players Twisty isn't tracking yet are held for a few seconds.
/// </summary>
internal static class MenuEventWatch
{
    private const byte FriendCode = 53, PatreonCode = 63, ConsoleCode = 68, PlatformCode = 69;
    private const byte PunDestroy = 204, PunDestroyPlayer = 207;
    private const byte PropertiesChanged = EventCode.PropertiesChanged;   // 253
    private const string GameModeKey = "gameMode";
    private const byte MeUniversalFirst = 1, MeUniversalLast = 6;
    private const string MeUniversalKey = "me", MeUniversalMark = "ME universal", MeUniversalRoomKey = "meUniversal";
    private const float PendingSeconds = 15f;

    private static LoadBalancingClient? s_client;
    private static readonly Action<EventData> s_handler = OnEvent;

    private struct Pending
    {
        public int Actor;
        public Suspicion Flag;
        public byte Code;
        public string Reason;
        public float Time;
    }

    private static readonly Pending[] s_pending = new Pending[8];
    private static int s_pendingCount;

    /// <summary>Subscribes to the current Photon client (call every frame; cheap when nothing changed).</summary>
    internal static void Ensure()
    {
        LoadBalancingClient? client = PhotonNetwork.NetworkingClient;
        if (ReferenceEquals(client, s_client))
            return;
        Remove();
        if (client == null)
            return;
        client.EventReceived += s_handler;
        s_client = client;
    }

    internal static void Remove()
    {
        if (s_client != null)
        {
            try
            {
                s_client.EventReceived -= s_handler;
            }
            catch (Exception ex)
            {
                Log.Once("MenuEventWatch.Remove", ex);
            }
        }
        s_client = null;
        s_pendingCount = 0;
    }

    private static void OnEvent(EventData e)
    {
        byte code = e.Code;
        if (code is >= MeUniversalFirst and <= MeUniversalLast)
        {
            try
            {
                FlagMeUniversal(e.Sender, code, e.CustomData);
            }
            catch (Exception ex)
            {
                Log.Once("MenuEventWatch.MeUniversal", ex);
            }
            return;
        }
        if (code != ConsoleCode && code != FriendCode && code != PatreonCode && code != PlatformCode && code != PunDestroy && code != PunDestroyPlayer
            && code != PropertiesChanged)
            return;
        try
        {
            Handle(e, code);
        }
        catch (Exception ex)
        {
            Log.Once("MenuEventWatch.OnEvent", ex);
        }
    }

    /// <summary>Flags the sender and returns true when <paramref name="data"/> is signed by the Quest menu ME Universal.</summary>
    internal static bool FlagMeUniversal(int sender, byte code, object? data)
    {
        if (data is not Hashtable table || !table.TryGetValue(MeUniversalKey, out object? mark)
            || mark is not string text || !text.StartsWith(MeUniversalMark, StringComparison.OrdinalIgnoreCase))
            return false;
        Player? local = PhotonNetwork.LocalPlayer;
        if (sender > 0 && (local == null || sender != local.ActorNumber))
            Flag(sender, Suspicion.MenuEvent, code, "Quest menu event: ME Universal");
        return true;
    }

    private static void Handle(EventData e, byte code)
    {
        int sender = e.Sender;
        Room? room = PhotonNetwork.CurrentRoom;
        Player? local = PhotonNetwork.LocalPlayer;
        if (sender <= 0 || room == null || (local != null && sender == local.ActorNumber))
            return;
        PlayerTracker? tracker = PlayerTracker.Instance;
        if (tracker == null)
            return;

        float now = Time.time;
        PlayerInfo? info = tracker.GetByActor(sender);

        if (code == PropertiesChanged)
        {
            HandleProperties(e, sender, info, room, local, tracker, now);
            return;
        }

        if (code is PunDestroy or PunDestroyPlayer)
        {
            if (Protection.EventFirewall.Installed)
                return;   // the firewall checks these before PUN acts on them, and flags them there
            int victim = DestroyTarget(e.CustomData, code);
            if (victim <= 0 || victim == sender || room.GetPlayer(victim) == null)
                return;   // its own objects, a room object, or someone who already left
            if (info != null && !CheatDetector.NeedsNetEventReason(info, Suspicion.DestroyExploit, code, now))
            {
                CheatDetector.OnNetEvent(info, Suspicion.DestroyExploit, code, null, now);
                return;
            }
            string who = local != null && victim == local.ActorNumber ? "your" : (tracker.GetByActor(victim)?.DisplayName ?? "a player") + "'s";
            Report(info, sender, Suspicion.DestroyExploit, code, code == PunDestroyPlayer ? "Deleted " + who + " objects" : "Deleted " + who + " rig", now);
            return;
        }

        if (info != null && !CheatDetector.NeedsNetEventReason(info, Suspicion.MenuEvent, code, now))
        {
            CheatDetector.OnNetEvent(info, Suspicion.MenuEvent, code, null, now);
            return;
        }
        string reason = code switch
        {
            ConsoleCode => "Menu console: " + Command(e.CustomData),
            FriendCode => "Menu friend event: " + Command(e.CustomData),
            PatreonCode => "Seralyth Patreon event",
            _ => "Menu platform event",
        };
        Report(info, sender, Suspicion.MenuEvent, code, reason, now);
    }

    /// <summary>
    /// A property change by <paramref name="sender"/>: fine for their own properties and for room properties other
    /// than the game mode (the game's master-side systems set those); anything else is a property hack.
    /// </summary>
    private static void HandleProperties(EventData e, int sender, PlayerInfo? info, Room room, Player? local, PlayerTracker tracker, float now)
    {
        int target = e[ParameterCode.TargetActorNr] is int t ? t : 0;
        if (target == sender || e[ParameterCode.Properties] is not Hashtable props)
            return;

        string reason;
        if (target == 0)
        {
            if (props.TryGetValue(MeUniversalRoomKey, out object? version) && version is string { Length: > 0 })
            {
                Flag(sender, Suspicion.MenuEvent, PropertiesChanged, "Quest menu room mark: ME Universal");
                return;
            }
            if (!props.ContainsKey(GameModeKey) || sender == room.MasterClientId)
                return;
            reason = "Changed the room's game mode";
        }
        else
        {
            bool mine = local != null && target == local.ActorNumber;
            PlayerInfo? victim = mine ? null : tracker.GetByActor(target);
            if (victim != null)
                CheatDetector.OnPropsTampered(victim);
            if (info != null && !CheatDetector.NeedsNetEventReason(info, Suspicion.PropertyHack, PropertiesChanged, now))
            {
                CheatDetector.OnNetEvent(info, Suspicion.PropertyHack, PropertiesChanged, null, now);
                return;
            }
            reason = PropertyReason(props, mine ? null : victim?.DisplayName ?? "a player");
        }
        Report(info, sender, Suspicion.PropertyHack, PropertiesChanged, reason, now);
    }

    /// <summary>What a change to someone else's properties did; <paramref name="victim"/> null means you.</summary>
    private static string PropertyReason(Hashtable props, string? victim)
    {
        int removed = 0, mods = 0;
        foreach (KeyValuePair<object, object> entry in (Dictionary<object, object>)props)
        {
            if (entry.Value == null)
                removed++;
            else if (entry.Key is string key && ModCatalog.TryName(key, out _))
                mods++;
        }
        if (removed > 0 && removed == props.Count)
            return victim == null ? "Wiped your mod properties" : "Wiped " + victim + "'s mod properties";
        if (mods >= ModCatalog.SpoofThreshold)
            return victim == null ? "Gave you " + mods + " fake mods" : "Gave " + victim + " " + mods + " fake mods";
        return victim == null ? "Changed your properties" : "Changed " + victim + "'s properties";
    }

    /// <summary>
    /// Flags <paramref name="sender"/> (held for a moment if they aren't tracked yet). Repeats of the same event code
    /// within two seconds only extend the flag, so floods don't rebuild the reason.
    /// </summary>
    internal static void Flag(int sender, Suspicion flag, byte code, string reason)
    {
        PlayerTracker? tracker = PlayerTracker.Instance;
        if (tracker == null)
            return;
        float now = Time.time;
        PlayerInfo? info = tracker.GetByActor(sender);
        if (info != null && !CheatDetector.NeedsNetEventReason(info, flag, code, now))
        {
            CheatDetector.OnNetEvent(info, flag, code, null, now);
            return;
        }
        Report(info, sender, flag, code, reason, now);
    }

    /// <summary>The actor whose object a Destroy (view ID / 1000 = its creator) or DestroyPlayer is aimed at, or 0.</summary>
    private static int DestroyTarget(object? data, byte code)
    {
        if (data is not Hashtable table)
            return 0;
        // PUN keys these by byte 0; the menus build them with int 0.
        object? value = table.ContainsKey((byte)0) ? table[(byte)0] : table.ContainsKey(0) ? table[0] : null;
        if (value is not int id)
            return 0;
        return code == PunDestroyPlayer ? id : id / PhotonNetwork.MAX_VIEW_IDS;
    }

    /// <summary>The command name the menus put first in their event data.</summary>
    private static string Command(object? data) =>
        data is object[] { Length: > 0 } args && args[0] is string cmd && cmd.Length > 0 ? cmd : "?";

    private static void Report(PlayerInfo? info, int sender, Suspicion flag, byte code, string reason, float now)
    {
        if (info != null)
        {
            CheatDetector.OnNetEvent(info, flag, code, reason, now);
            return;
        }
        // Not tracked yet (just joined): keep it for a moment.
        int slot = s_pendingCount < s_pending.Length ? s_pendingCount++ : 0;
        s_pending[slot] = new Pending { Actor = sender, Flag = flag, Code = code, Reason = reason, Time = now };
    }

    /// <summary>Hands held events to players that are tracked now, and drops old ones. Called by the tracker.</summary>
    internal static void FlushPending(PlayerTracker tracker)
    {
        if (s_pendingCount == 0)
            return;
        float now = Time.time;
        for (int i = s_pendingCount - 1; i >= 0; i--)
        {
            Pending p = s_pending[i];
            PlayerInfo? info = tracker.GetByActor(p.Actor);
            if (info == null && now - p.Time < PendingSeconds)
                continue;
            if (info != null)
                CheatDetector.OnNetEvent(info, p.Flag, p.Code, p.Reason, p.Time);
            s_pending[i] = s_pending[--s_pendingCount];
        }
    }
}
