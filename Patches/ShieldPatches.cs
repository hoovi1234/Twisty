using System;
using System.Reflection;
using ExitGames.Client.Photon;
using GorillaLocomotion;
using GorillaNetworking;
using HarmonyLib;
using Photon.Realtime;
using Twisty.Players;
using Twisty.Protection;
using UnityEngine;

namespace Twisty.Patches;

// Shield hooks. Unlike the observation hooks in PlayerPatches.cs these can change game behaviour on purpose: they
// make this game ignore what mod menus send to lag, crash or kick it. They never send anything. Each class is applied
// on its own, so a missing target disables only that protection. Every hook fails open (lets the game run).

/// <summary>Every Photon event, before the game's handlers (<see cref="EventFirewall"/>).</summary>
[HarmonyPatch(typeof(LoadBalancingClient), nameof(LoadBalancingClient.OnEvent))]
internal static class EventFirewallPatch
{
    private static bool Prepare(MethodBase? original)
    {
        if (original != null)
            EventFirewall.Installed = true;
        return true;
    }

    private static bool Prefix(EventData photonEvent)
    {
        try
        {
            return photonEvent == null || EventFirewall.Allow(photonEvent);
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
