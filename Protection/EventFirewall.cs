using System.Collections.Generic;
using ExitGames.Client.Photon;
using Photon.Pun;
using Photon.Realtime;
using Twisty.Players;
using UnityEngine;

namespace Twisty.Protection;

/// <summary>
/// Looks at every Photon event before the game does (a prefix on <c>LoadBalancingClient.OnEvent</c>) and drops the
/// ones mod menus use to lag, crash or wreck your game:
/// <list type="bullet">
/// <item><b>Floods</b>: more than <see cref="Shield.FloodLimit"/> events a second from one player. Lag guns send
/// 400 or more. Movement updates (201, 206) don't count, and the first seconds in a room are exempt, when the server
/// replays what was cached.</item>
/// <item><b>Object floods</b>: more than <see cref="SpawnLimit"/> object spawns (202) a second from one player. A
/// normal player spawns a handful when they join; "prefab storms" spawn and delete them without end.</item>
/// <item><b>Broken events</b>: the game's room event (3) and signal event (186) with data the game can't read
/// (the lag guns send nothing, or a lone NaN). The game's handlers would throw on every one.</item>
/// <item><b>Rig deletes</b>: PUN Destroy (204) or DestroyPlayer (207) for another player's objects (ghost,
/// quarantine and "lag" guns).</item>
/// </list>
/// Senders are flagged (ATTACKING YOU, or DESTROY EXPLOIT). Join, leave, property and other server events are never
/// touched. Runs for every event, so it allocates nothing in the normal case.
/// </summary>
internal static class EventFirewall
{
    private const byte RoomEvent = 3, SignalEvent = 186;
    private const byte PunSerialize = 201, PunInstantiate = 202, PunDestroy = 204, PunSerializeReliable = 206, PunDestroyPlayer = 207;
    private const byte FirstServerCode = 220;
    private const float JoinGraceSeconds = 10f;
    private const float FloodBlockSeconds = 3f;
    private const int SpawnLimit = 30;

    private const string WhyFlood = "Lag attack: flood of network events";
    private const string WhySpawns = "Lag attack: flood of spawned objects";
    private const string WhyRoomEvent = "Lag/crash gun: broken room event";
    private const string WhySignal = "Lag/crash gun: broken signal event";
    private const string WhyDestroy = "Ghost gun: deleted a player's rig";
    private const string FlagFlood = "Flooded you with events";
    private const string FlagSpawns = "Flooded you with spawned objects";
    private const string FlagBroken = "Sent a lag/crash gun event";

    /// <summary>Set once the patch is in place, so <see cref="MenuEventWatch"/> leaves destroy events to it.</summary>
    internal static bool Installed;

    private sealed class Flood
    {
        public int Second = -1;
        public int Count;
        public int Spawns;
        public float BlockedUntil = -1f;
        public float SpawnsBlockedUntil = -1f;
    }

    private static readonly Dictionary<int, Flood> s_flood = new();
    private static Room? s_room;
    private static float s_joinedAt;

    /// <summary>False to drop the event. Never throws (the patch wraps it).</summary>
    internal static bool Allow(EventData e)
    {
        byte code = e.Code;
        if (code >= FirstServerCode)
            return true;
        int sender = e.Sender;
        if (sender <= 0)
            return true;
        Player? local = PhotonNetwork.LocalPlayer;
        if (local != null && sender == local.ActorNumber)
            return true;

        float now = Time.realtimeSinceStartup;
        Room? room = PhotonNetwork.CurrentRoom;
        if (!ReferenceEquals(room, s_room))
        {
            s_room = room;
            s_joinedAt = now;
            s_flood.Clear();
        }

        // Rig deletes are always checked, so DESTROY EXPLOIT is flagged even with the shield off.
        if (code is PunDestroy or PunDestroyPlayer)
            return AllowDestroy(e, code, sender, room);

        if (!Shield.BadEvents)
            return true;

        if (code == RoomEvent && !(e.CustomData is object[] { Length: >= 2 }))
        {
            // A Quest menu's own "I'm here" event uses the same code: drop it too, but call it what it is.
            return !MenuEventWatch.FlagMeUniversal(sender, code, e.CustomData) && Drop(sender, code, WhyRoomEvent, FlagBroken);
        }
        if (code == SignalEvent && !(e.CustomData is object[] { Length: >= 2 } sig && sig[0] is int && sig[1] is double))
            return Drop(sender, code, WhySignal, FlagBroken);

        if (code is PunSerialize or PunSerializeReliable || now - s_joinedAt < JoinGraceSeconds)
            return true;
        if (!s_flood.TryGetValue(sender, out Flood? flood))
        {
            flood = new Flood();
            s_flood[sender] = flood;
        }
        int second = (int)now;
        if (second != flood.Second)
        {
            flood.Second = second;
            flood.Count = 0;
            flood.Spawns = 0;
        }
        if (code == PunInstantiate)
        {
            if (++flood.Spawns > SpawnLimit)
                flood.SpawnsBlockedUntil = now + FloodBlockSeconds;
            return now >= flood.SpawnsBlockedUntil || Drop(sender, code, WhySpawns, FlagSpawns);
        }
        flood.Count++;
        if (flood.Count > Shield.FloodLimit)
            flood.BlockedUntil = now + FloodBlockSeconds;
        return now >= flood.BlockedUntil || Drop(sender, code, WhyFlood, FlagFlood);
    }

    /// <summary>Destroy (204) of a view, or DestroyPlayer (207) of an actor, that belongs to another player in the room.</summary>
    private static bool AllowDestroy(EventData e, byte code, int sender, Room? room)
    {
        if (room == null || e.CustomData is not Hashtable table)
            return true;
        // PUN keys these by byte 0; the menus build them with int 0.
        object? value = table.ContainsKey((byte)0) ? table[(byte)0] : table.ContainsKey(0) ? table[0] : null;
        if (value is not int id)
            return true;

        int victim;
        if (code == PunDestroyPlayer)
        {
            victim = id;
        }
        else
        {
            PhotonView? view = PhotonView.Find(id);
            victim = view != null ? view.OwnerActorNr : id / PhotonNetwork.MAX_VIEW_IDS;
        }
        if (victim <= 0 || victim == sender || room.GetPlayer(victim) == null)
            return true;   // its own objects, a room object, or someone who already left

        MenuEventWatch.Flag(sender, Suspicion.DestroyExploit, code, DestroyReason(victim, code));
        if (!Shield.BadEvents)
            return true;
        Shield.Note(WhyDestroy, sender);
        return false;
    }

    private static string DestroyReason(int victim, byte code)
    {
        Player? local = PhotonNetwork.LocalPlayer;
        string who = local != null && victim == local.ActorNumber
            ? "your"
            : (PlayerTracker.Instance?.GetByActor(victim)?.DisplayName ?? "a player") + "'s";
        return code == PunDestroyPlayer ? "Deleted " + who + " objects" : "Deleted " + who + " rig";
    }

    private static bool Drop(int sender, byte code, string why, string flag)
    {
        Shield.Note(why, sender);
        MenuEventWatch.Flag(sender, Suspicion.Attack, code, flag);
        return false;
    }
}
