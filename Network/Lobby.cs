using System;
using GorillaNetworking;
using UnityEngine;

namespace Twisty.Network;

/// <summary>
/// Join by code, hop to another public room and disconnect, all through the game's own networking calls.
/// Main-thread only; <see cref="Tick"/> runs every frame to finish a hop.
/// </summary>
internal static class Lobby
{
    private const float HopTimeout = 15f;

    private static GorillaNetworkJoinTrigger? s_hopTrigger;
    private static float s_hopDeadline;

    /// <summary>The last outcome of a lobby action, for display. Never null.</summary>
    internal static string Status { get; private set; } = "";

    /// <summary>True from <see cref="Hop"/> until the new join has been requested (or the hop gave up).</summary>
    internal static bool Hopping => s_hopTrigger != null;

    internal static string Join(string code)
    {
        code = (code ?? "").Trim().ToUpperInvariant();
        if (code.Length == 0)
            return Report("Enter a room code.");
        for (int i = 0; i < code.Length; i++)
        {
            if (!char.IsLetterOrDigit(code[i]) || code[i] > 127)
                return Report("Room codes are letters and digits only.");
        }

        PhotonNetworkController? controller = PhotonNetworkController.Instance;
        if (controller == null)
            return Report("The game's network controller is not ready yet.");
        try
        {
            controller.AttemptToJoinSpecificRoom(code, JoinType.Solo);
            return Report("Joining " + code + "...");
        }
        catch (Exception ex)
        {
            Log.Once("Lobby.Join", ex);
            return Report("Join failed: " + ex.Message);
        }
    }

    internal static string Disconnect()
    {
        s_hopTrigger = null;
        NetworkSystem? ns = NetworkSystem.Instance;
        if (ns == null || !ns.InRoom)
            return Report("Not in a room.");
        try
        {
            _ = ns.ReturnToSinglePlayer();
            return Report("Disconnecting...");
        }
        catch (Exception ex)
        {
            Log.Once("Lobby.Disconnect", ex);
            return Report("Disconnect failed: " + ex.Message);
        }
    }

    /// <summary>
    /// Leaves the current room (if any) and joins a random public room for the same map and game mode, the way
    /// walking into the map's join trigger does. The new room can be the same one when it is the only match.
    /// </summary>
    internal static string Hop()
    {
        if (Hopping)
            return Status;

        PhotonNetworkController? controller = PhotonNetworkController.Instance;
        NetworkSystem? ns = NetworkSystem.Instance;
        if (controller == null || ns == null)
            return Report("The game's network controller is not ready yet.");

        GorillaNetworkJoinTrigger? trigger = HopTrigger(controller);
        if (trigger == null)
            return Report("No map to hop in. Walk into a map first.");

        s_hopTrigger = trigger;
        s_hopDeadline = Time.unscaledTime + HopTimeout;
        if (!ns.InRoom)
            return JoinPublic();

        try
        {
            _ = ns.ReturnToSinglePlayer();
            return Report("Leaving room...");
        }
        catch (Exception ex)
        {
            s_hopTrigger = null;
            Log.Once("Lobby.Hop.Leave", ex);
            return Report("Hop failed: " + ex.Message);
        }
    }

    /// <summary>Finishes a hop once the old room has been left. Cheap when idle.</summary>
    internal static void Tick()
    {
        if (s_hopTrigger == null)
            return;
        NetworkSystem? ns = NetworkSystem.Instance;
        if (ns == null)
        {
            s_hopTrigger = null;
            return;
        }
        if (!ns.InRoom && ns.netState == NetSystemState.Idle)
        {
            JoinPublic();
            return;
        }
        if (Time.unscaledTime > s_hopDeadline)
        {
            s_hopTrigger = null;
            Report("Hop timed out while leaving the room.");
        }
    }

    private static string JoinPublic()
    {
        GorillaNetworkJoinTrigger? trigger = s_hopTrigger;
        s_hopTrigger = null;
        PhotonNetworkController? controller = PhotonNetworkController.Instance;
        if (trigger == null || controller == null)
            return Report("Hop failed: the network controller went away.");
        try
        {
            controller.AttemptToJoinPublicRoom(trigger, JoinType.Solo, null, false);
            return Report("Joining a public room...");
        }
        catch (Exception ex)
        {
            Log.Once("Lobby.Hop.Join", ex);
            return Report("Hop failed: " + ex.Message);
        }
    }

    /// <summary>The join trigger of the map the player is in, else the map selected on the game's computer.</summary>
    private static GorillaNetworkJoinTrigger? HopTrigger(PhotonNetworkController controller)
    {
        GorillaNetworkJoinTrigger? trigger = controller.currentJoinTrigger;
        if (trigger != null && !ReferenceEquals(trigger, controller.privateTrigger))
            return trigger;
        if (!GorillaComputer.hasInstance)
            return null;
        GorillaComputer? computer = GorillaComputer.instance;
        return computer != null ? computer.GetSelectedMapJoinTrigger() : null;
    }

    private static string Report(string status)
    {
        Status = status;
        return status;
    }
}
