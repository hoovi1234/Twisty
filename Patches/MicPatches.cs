using System;
using HarmonyLib;
using VoiceRecorder = Photon.Voice.Unity.Recorder;
using Twisty.Recording;

namespace Twisty.Patches;

// The game's voice recorder is about to open the microphone (joining a room, or a device change): Twisty's own
// LocalMic lets go of the device first, so the game always gets it. Read-only for the game: nothing is skipped.

[HarmonyPatch(typeof(VoiceRecorder), nameof(VoiceRecorder.StartRecording))]
internal static class RecorderStartPatch
{
    private static void Prefix()
    {
        try
        {
            LocalMic.BeforeGameRecords();
        }
        catch (Exception ex)
        {
            Log.Once("RecorderStartPatch", ex);
        }
    }
}

[HarmonyPatch(typeof(VoiceRecorder), nameof(VoiceRecorder.RestartRecording))]
internal static class RecorderRestartPatch
{
    private static void Prefix()
    {
        try
        {
            LocalMic.BeforeGameRecords();
        }
        catch (Exception ex)
        {
            Log.Once("RecorderRestartPatch", ex);
        }
    }
}
