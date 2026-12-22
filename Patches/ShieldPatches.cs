using System;
using System.Reflection;
using ExitGames.Client.Photon;
using GorillaLocomotion;
using GorillaNetworking;
using GorillaTagScripts;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using Photon.Voice;
using Photon.Voice.Unity;
using Twisty.Players;
using Twisty.Protection;
using UnityEngine;

namespace Twisty.Patches;

// Shield hooks. Unlike the observation hooks in PlayerPatches.cs these can change game behaviour on purpose: they
// make this game ignore what mod menus send to lag, crash or kick it. They never send anything. Each class is applied
// on its own, so a missing target disables only that protection. Every hook fails open (lets the game run).

/// <summary>
/// Every Photon event, before the game's handlers: the game's room connection goes to <see cref="EventFirewall"/>.
/// Voice runs on a second <see cref="LoadBalancingClient"/> with its own actor numbers; its events go to
/// <see cref="VoiceGuard.AllowEvent"/> (frame floods), and voice formats to <see cref="VoiceInfoPatch"/>.
/// </summary>
[HarmonyPatch(typeof(LoadBalancingClient), nameof(LoadBalancingClient.OnEvent))]
internal static class EventFirewallPatch
{
    private static bool Prepare(MethodBase? original)
    {
        if (original != null)
            EventFirewall.Installed = true;
        return true;
    }

    private static bool Prefix(LoadBalancingClient __instance, EventData photonEvent)
    {
        try
        {
            if (photonEvent == null)
                return true;
            return ReferenceEquals(__instance, PhotonNetwork.NetworkingClient)
                ? EventFirewall.Allow(photonEvent)
                : VoiceGuard.AllowEvent(__instance, photonEvent);
        }
        catch (Exception ex)
        {
            Log.Once("shield.firewall", ex);
            return true;
        }
    }
}

/// <summary>
/// A guardian grab only counts when the guardian's hand is actually near you. The game checks only that the sender is
/// the guardian, so menus grab from across the map and throw you into a room trigger (guardian kick) or the sky
/// (guardian crash).
/// </summary>
[HarmonyPatch(typeof(VRRig), nameof(VRRig.GrabbedByPlayer))]
internal static class RemoteGrabPatch
{
    private const string Why = "Kick/crash gun: guardian grab from far away";

    private static bool Prefix(VRRig grabbedByRig, bool grabbedWithLeftHand)
    {
        try
        {
            if (grabbedByRig == null || grabbedByRig.isOfflineVRRig)
                return true;
            int actor = PlayerTracker.Instance?.Get(grabbedByRig)?.ActorNumber ?? 0;
            GTPlayer? me = GTPlayer.Instance;
            if (!Shield.RemoteGrabs || me == null || me.bodyCollider == null)
            {
                Shield.MarkPushed(actor);
                return true;
            }

            Transform? hand = grabbedWithLeftHand ? grabbedByRig.leftHand?.rigTarget : grabbedByRig.rightHand?.rigTarget;
            Vector3 from = hand != null ? hand.position : grabbedByRig.transform.position;
            float scale = Mathf.Max(1f, Mathf.Max(grabbedByRig.scaleFactor, me.scale));
            float limit = 2.5f * scale + 1.5f;   // reach, plus slack for the grabber's network lag
            float distance = (from - me.bodyCollider.transform.position).magnitude;
            if (distance <= limit)
            {
                Shield.MarkPushed(actor);
                return true;
            }

            Shield.Note(Why, actor);
            if (actor > 0)
                MenuEventWatch.Flag(actor, Suspicion.Attack, RemoteGrabCode, "Grabbed you from " + Mathf.RoundToInt(distance) + " m away");
            return false;
        }
        catch (Exception ex)
        {
            Log.Once("shield.grab", ex);
            return true;
        }
    }

    /// <summary>Not a Photon code: tells the flag's repeat check this was a grab.</summary>
    internal const byte RemoteGrabCode = 0xF1;
}

/// <summary>A remote voice stream's format, before the game builds a decoder and speaker for it (<see cref="VoiceGuard"/>).</summary>
[HarmonyPatch(typeof(VoiceClient), "onVoiceInfo")]
internal static class VoiceInfoPatch
{
    private static bool Prefix(int playerId, VoiceInfo info, IVoiceTransport ___transport)
    {
        try
        {
            return VoiceGuard.Allow(info, playerId, ___transport);
        }
        catch (Exception ex)
        {
            Log.Once("shield.voice", ex);
            return true;
        }
    }
}

/// <summary>
/// Second line for the voice crash: a speaker never starts playback (which creates the <c>AudioClip</c>) for a format
/// that would crash Unity's audio, in case a stream reached it some other way.
/// </summary>
[HarmonyPatch(typeof(Speaker), "StartPlaying")]
internal static class SpeakerStartPatch
{
    private static bool Prefix(RemoteVoiceLink ___remoteVoiceLink, ref bool __result)
    {
        try
        {
            if (___remoteVoiceLink == null || VoiceGuard.IsSafe(___remoteVoiceLink.Info) || !Shield.BadEvents)
                return true;
            Shield.Note(VoiceGuard.Why, 0);
            __result = false;
            return false;
        }
        catch (Exception ex)
        {
            Log.Once("shield.speaker", ex);
            return true;
        }
    }
}

/// <summary>The master's arcade game state, before the game simulates its way to the present (<see cref="ArcadeGuard"/>).</summary>
[HarmonyPatch(typeof(ArcadeMachine), nameof(ArcadeMachine.ArcadeGame_JoinGameData_RPC))]
internal static class ArcadeJoinPatch
{
    private static bool Prefix(double anchorFrameTimestamp, PhotonMessageInfo info)
    {
        try
        {
            return ArcadeGuard.Allow(anchorFrameTimestamp, info.Sender);
        }
        catch (Exception ex)
        {
            Log.Once("shield.arcade", ex);
            return true;
        }
    }
}

/// <summary>A piece of a zone's shared state, before the game copies it into its buffer (<see cref="ZoneDataGuard"/>).</summary>
[HarmonyPatch(typeof(GameEntityManager), nameof(GameEntityManager.SendTableDataRPC))]
internal static class ZoneDataPatch
{
    private static bool Prefix(int totalBytes, PhotonMessageInfo info)
    {
        try
        {
            return ZoneDataGuard.AllowZone(totalBytes, info.Sender);
        }
        catch (Exception ex)
        {
            Log.Once("shield.zonedata", ex);
            return true;
        }
    }
}

/// <summary>A piece of the Monke Blocks table (<see cref="ZoneDataGuard"/>).</summary>
[HarmonyPatch(typeof(BuilderTableNetworking), nameof(BuilderTableNetworking.SendTableDataRPC))]
internal static class BlocksDataPatch
{
    private static bool Prefix(byte[] bytes, PhotonMessageInfo info)
    {
        try
        {
            return ZoneDataGuard.AllowBlocks(bytes, info.Sender);
        }
        catch (Exception ex)
        {
            Log.Once("shield.blocksdata", ex);
            return true;
        }
    }
}

/// <summary>Being thrown by a guardian counts as a push (anti-kick).</summary>
[HarmonyPatch(typeof(VRRig), nameof(VRRig.DroppedByPlayer))]
internal static class ThrownPatch
{
    private static void Prefix(VRRig grabbedByRig)
    {
        try
        {
            Shield.MarkPushed(grabbedByRig != null ? PlayerTracker.Instance?.Get(grabbedByRig)?.ActorNumber ?? 0 : 0);
        }
        catch (Exception ex)
        {
            Log.Once("shield.thrown", ex);
        }
    }
}

/// <summary>Knockback (blasters, hits, explosions) counts as a push (anti-kick).</summary>
[HarmonyPatch(typeof(GTPlayer), nameof(GTPlayer.ApplyKnockback))]
internal static class KnockbackPatch
{
    private static void Postfix() => Shield.MarkPushed();
}

/// <summary>Clamped knockback (Super Infection) counts as a push (anti-kick).</summary>
[HarmonyPatch(typeof(GTPlayer), nameof(GTPlayer.ApplyClampedKnockback))]
internal static class ClampedKnockbackPatch
{
    private static void Postfix() => Shield.MarkPushed();
}

/// <summary>A launch (the guardian's, or the master's) counts as a push (anti-kick).</summary>
[HarmonyPatch(typeof(GTPlayer), nameof(GTPlayer.DoLaunch))]
internal static class LaunchPatch
{
    private static void Postfix() => Shield.MarkPushed();
}

/// <summary>Anti-kick: a room-join trigger right after someone pushed you doesn't move you to another room.</summary>
[HarmonyPatch(typeof(GorillaNetworkJoinTrigger), nameof(GorillaNetworkJoinTrigger.OnBoxTriggered))]
internal static class JoinTriggerPatch
{
    private static bool Prefix() => KickGuard.Allow();
}

/// <summary>Anti-kick: a disconnect trigger right after someone pushed you doesn't disconnect you.</summary>
[HarmonyPatch(typeof(GorillaNetworkDisconnectTrigger), nameof(GorillaNetworkDisconnectTrigger.OnBoxTriggered))]
internal static class DisconnectTriggerPatch
{
    private static bool Prefix() => KickGuard.Allow();
}

/// <summary>Anti-kick: a leave-room trigger right after someone pushed you doesn't take you out of the room.</summary>
[HarmonyPatch(typeof(GorillaNetworkLeaveRoomTrigger), nameof(GorillaNetworkLeaveRoomTrigger.OnBoxTriggered))]
internal static class LeaveRoomTriggerPatch
{
    private static bool Prefix() => KickGuard.Allow();
}

internal static class KickGuard
{
    private const string Why = "Kick: pushed into a room trigger, you stayed";

    internal static bool Allow()
    {
        try
        {
            NetworkSystem? ns = NetworkSystem.Instance;
            if (ns == null || !ns.InRoom || !Shield.HoldTriggers)
                return true;
            Shield.Note(Why, Shield.LastPusher);
            return false;
        }
        catch (Exception ex)
        {
            Log.Once("shield.trigger", ex);
            return true;
        }
    }
}
