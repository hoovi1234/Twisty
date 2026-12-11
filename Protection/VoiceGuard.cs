using Photon.Pun;
using Photon.Realtime;
using Photon.Voice;
using Twisty.Players;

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
/// </summary>
internal static class VoiceGuard
{
    internal const string Why = "Voice crash: broken voice chat setup";
    private const string FlagReason = "Sent a voice chat crash";

    /// <summary>Not a Photon code: tells the flag's repeat check this was voice.</summary>
    private const byte VoiceCode = 0xF2;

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
