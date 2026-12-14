using System.Collections.Generic;
using ExitGames.Client.Photon;
using Photon.Pun;
using Photon.Realtime;
using Photon.Voice;
using Twisty.Players;
using UnityEngine;

namespace Twisty.Protection;

/// <summary>
/// Voice crash guard. Before a remote voice stream starts, Photon Voice receives its format (codec, sample rate,
/// channels, frame length) from the speaker, and the game builds a decoder and a Unity <c>AudioClip</c> from it
/// without checking it. Crash menus send formats no real client can (hundreds of channels, a zero or negative sample
/// rate), and creating the clip crashes the game natively, which no exception handler can catch.
/// <para>
/// The game only ever sends Opus voice, so anything that isn't a valid Opus format is dropped before the game sees it
/// (<c>Patches/ShieldPatches.cs</c>: <c>VoiceInfoPatch</c>, with <c>SpeakerStartPatch</c> as a second line).
/// </para>
/// <para>
/// It also stops voice floods (<see cref="AllowEvent"/>): a speaker sends one frame every 20 ms or so, and the
/// "deafen" guns send thousands of tiny fake frames at once, which jams voice chat for half a minute.
/// </para>
/// </summary>
internal static class VoiceGuard
{
    internal const string Why = "Voice crash: broken voice chat setup";
    private const string FlagReason = "Sent a voice chat crash";

    /// <summary>Not a Photon code: tells the flag's repeat check this was voice.</summary>
    private const byte VoiceCode = 0xF2;

    /// <summary>Photon Voice's frame events (202 for the first transport, 203 for the one the game uses).</summary>
    private const byte FrameCode = 202, FrameCode2 = 203;

    /// <summary>Frames a second from one speaker before it counts as a flood; real voice is about 50.</summary>
    private const int FrameFloodLimit = 250;
    private const float FloodBlockSeconds = 3f;
    private const float HitchSeconds = 0.25f;
    internal const string WhyFlood = "Deafen gun: flood of fake voice frames";
    private const string FlagFlood = "Flooded your voice chat (deafen)";

    /// <summary>Not a Photon code: tells the flag's repeat check this was a voice flood.</summary>
    private const byte VoiceFloodCode = 0xF4;

    private sealed class Flood
    {
        public int Second = -1;
        public int Count;
        public float BlockedUntil = -1f;
        public int Actor;   // the room player behind this voice player, 0 until found
    }

    private static readonly Dictionary<int, Flood> s_flood = new();
    private static Room? s_voiceRoom;

    /// <summary>
    /// An event on the voice connection, before Photon Voice reads it. False to drop it: frames from a speaker who sent
    /// more than <see cref="FrameFloodLimit"/> in a second are dropped for a few seconds and the sender is flagged.
    /// Called for every voice event, so it allocates nothing in the normal case.
    /// </summary>
    internal static bool AllowEvent(LoadBalancingClient client, EventData e)
    {
        byte code = e.Code;
        if ((code != FrameCode && code != FrameCode2) || !Shield.BadEvents)
            return true;
        int sender = e.Sender;
        Player? local = client.LocalPlayer;
        if (sender <= 0 || (local != null && sender == local.ActorNumber))
            return true;

        Room? room = client.CurrentRoom;
        if (!ReferenceEquals(room, s_voiceRoom))
        {
            s_voiceRoom = room;
            s_flood.Clear();
        }
        if (!s_flood.TryGetValue(sender, out Flood? flood))
        {
            flood = new Flood();
            s_flood[sender] = flood;
        }

        float now = Time.realtimeSinceStartup;
        int second = (int)now;
        if (second != flood.Second)
        {
            flood.Second = second;
            flood.Count = 0;
        }
        // After a freeze (a map loading) the frames queued meanwhile arrive at once: don't count those.
        if (Time.unscaledDeltaTime < HitchSeconds && ++flood.Count > FrameFloodLimit)
            flood.BlockedUntil = now + FloodBlockSeconds;
        if (now >= flood.BlockedUntil)
            return true;

        if (flood.Actor == 0)
            flood.Actor = RoomActor(room?.GetPlayer(sender));
        Shield.Note(WhyFlood, flood.Actor);
        if (flood.Actor > 0)
            MenuEventWatch.Flag(flood.Actor, Suspicion.Attack, VoiceFloodCode, FlagFlood);
        return false;
    }

    /// <summary>The game-room actor with the same user ID as a voice-room player, or 0.</summary>
    private static int RoomActor(Player? voicePlayer)
    {
        string? userId = voicePlayer?.UserId;
        Room? room = PhotonNetwork.CurrentRoom;
        if (string.IsNullOrEmpty(userId) || room == null)
            return 0;
        foreach (KeyValuePair<int, Player> entry in room.Players)
        {
            if (!entry.Value.IsLocal && entry.Value.UserId == userId)
                return entry.Key;
        }
        return 0;
    }

    /// <summary>True when <paramref name="info"/> is an Opus voice format the game itself could have sent.</summary>
    internal static bool IsSafe(in VoiceInfo info) =>
        info.Codec == Codec.AudioOpus
        && info.Channels is 1 or 2
        && info.SamplingRate is 8000 or 12000 or 16000 or 24000 or 48000
        && info.FrameDurationUs is 2500 or 5000 or 10000 or 20000 or 40000 or 60000;

    /// <summary>
    /// Checks a voice format arriving from voice-room player <paramref name="voicePlayer"/>. False to drop it; the
    /// sender is then noted and flagged.
    /// </summary>
    internal static bool Allow(in VoiceInfo info, int voicePlayer, object? transport)
    {
        if (IsSafe(info) || !Shield.BadEvents)
            return true;
        int actor = Sender(info, voicePlayer, transport);
        Shield.Note(Why, actor);
        if (actor > 0)
            MenuEventWatch.Flag(actor, Suspicion.Attack, VoiceCode, FlagReason);
        return false;
    }

    /// <summary>
    /// The room player who sent a voice stream, or 0 when unsure. Voice runs on its own connection with its own actor
    /// numbers; the stream names the speaker's voice view (<c>UserData</c> is its view ID), and when both connections
    /// show user IDs they must agree, so a menu can't pin its attack on someone else.
    /// </summary>
    private static int Sender(in VoiceInfo info, int voicePlayer, object? transport)
    {
        if (info.UserData is not int viewId || viewId <= 0)
            return 0;
        PhotonView? view = PhotonView.Find(viewId);
        int actor = view != null ? view.OwnerActorNr : viewId / PhotonNetwork.MAX_VIEW_IDS;
        Room? room = PhotonNetwork.CurrentRoom;
        Player? player = room?.GetPlayer(actor);
        if (player == null || player.IsLocal)
            return 0;

        string? voiceUser = (transport as LoadBalancingClient)?.CurrentRoom?.GetPlayer(voicePlayer)?.UserId;
        if (!string.IsNullOrEmpty(voiceUser) && !string.IsNullOrEmpty(player.UserId) && voiceUser != player.UserId)
            return 0;
        return actor;
    }
}
