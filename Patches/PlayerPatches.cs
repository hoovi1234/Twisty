using System;
using HarmonyLib;
using Photon.Pun;
using Twisty.Players;
using UnityEngine;

namespace Twisty.Patches;

// Read-only observation hooks. Every patch forwards to PlayerTracker and never changes game behaviour.
// Each class is applied independently by HarmonyPatches.Patch(), so a missing target only disables that hook.

/// <summary>Every received serialize from a remote rig (raw <see cref="InputStruct"/>).</summary>
[HarmonyPatch(typeof(VRRig), nameof(VRRig.SerializeReadShared))]
internal static class RigSerializeReadPatch
{
    private static void Prefix(VRRig __instance, out Vector3 __state)
    {
        __state = default;
        try
        {
            if (__instance != null && !__instance.isOfflineVRRig)
                __state = __instance.syncPos;
        }
        catch (Exception ex)
        {
            Log.Once("patch.serializeRead.prefix", ex);
        }
    }

    private static void Postfix(VRRig __instance, InputStruct data, Vector3 __state)
    {
        try
        {
            if (__instance == null || __instance.isOfflineVRRig)
                return;
            PlayerTracker.Instance?.OnPacket(__instance, in data, __state);
        }
        catch (Exception ex)
        {
            Log.Once("patch.serializeRead.postfix", ex);
        }
    }
}

/// <summary>Observes the game's own anti-cheat reports. Never blocks or alters them.</summary>
[HarmonyPatch(typeof(MonkeAgent), nameof(MonkeAgent.SendReport))]
internal static class MonkeAgentReportPatch
{
    private static void Prefix(string susReason, string susId, string susNick)
    {
        try
        {
            PlayerTracker.Instance?.OnGameReport(susReason, susId, susNick);
        }
        catch (Exception ex)
        {
            Log.Once("patch.sendReport", ex);
        }
    }
}

/// <summary>Tag broadcasts from the master client (received by every client).</summary>
[HarmonyPatch(typeof(GameModeSerializer), nameof(GameModeSerializer.BroadcastTag))]
internal static class TagBroadcastPatch
{
    private static void Postfix(NetPlayer taggedPlayer, NetPlayer taggingPlayer, PhotonMessageInfo info)
    {
        try
        {
            // Mirror the game's own validity check: only master-sent tags are applied.
            if (info.Sender == null || !info.Sender.IsMasterClient || taggedPlayer == null || taggingPlayer == null)
                return;
            PlayerTracker.Instance?.OnTagBroadcast(taggedPlayer, taggingPlayer);
        }
        catch (Exception ex)
        {
            Log.Once("patch.broadcastTag", ex);
        }
    }
}

/// <summary>A remote rig's PlayFab inventory arrived (used for platform detection).</summary>
[HarmonyPatch(typeof(VRRig), "IUserCosmeticsCallback.OnGetUserCosmetics")]
internal static class RigCosmeticsLoadedPatch
{
    private static void Postfix(VRRig __instance, bool __result)
    {
        try
        {
            if (!__result || __instance == null || __instance.isOfflineVRRig)
                return; // false = the game will retry later
            PlayerTracker.Instance?.OnCosmeticsLoaded(__instance);
        }
        catch (Exception ex)
        {
            Log.Once("patch.cosmeticsLoaded", ex);
        }
    }
}

/// <summary>
/// Hand-tap sounds sent as an RPC (buttons, held items). The game sends a volume of 0.33 at most and turns anything
/// louder down to 0.1; menus send 999999 for sound spam, so a volume above 1 marks the sender (SOUND EXPLOIT).
/// </summary>
[HarmonyPatch(typeof(VRRigSerializer), nameof(VRRigSerializer.RPC_PlayHandTap))]
internal static class HandTapPatch
{
    private const float MaxVolume = 1f;
    private const string Reason = "Played sounds far louder than the game allows";

    /// <summary>Not a Photon code: tells the flag's repeat check this was a hand tap.</summary>
    private const byte HandTapCode = 0xF3;

    private static void Prefix(float tapVolume, PhotonMessageInfo info)
    {
        try
        {
            if (!(tapVolume > MaxVolume))
                return;
            Photon.Realtime.Player? sender = info.Sender;
            if (sender == null || sender.IsLocal)
                return;
            MenuEventWatch.Flag(sender.ActorNumber, Suspicion.SoundExploit, HandTapCode, Reason);
        }
        catch (Exception ex)
        {
            Log.Once("patch.handTap", ex);
        }
    }
}
