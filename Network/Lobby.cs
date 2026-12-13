using System;
using System.Collections.Generic;
using GorillaGameModes;
using GorillaNetworking;
using Twisty.UI;
using UnityEngine;

namespace Twisty.Network;

/// <summary>
/// Join by code, hop to another public room and disconnect, all through the game's own networking calls; and the
/// queue and game mode the next join uses, through the game's computer (the same calls as its QUEUE screen and a
/// map's mode buttons). Main-thread only; <see cref="Tick"/> runs every frame to finish a hop.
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

    // ------------------------------------------------------------------ queue and game mode

    /// <summary>The game's queues, in its computer's order (OPTION 1, 2, 3 on the QUEUE screen).</summary>
    internal static readonly string[] Queues = { "DEFAULT", "MINIGAMES", "COMPETITIVE" };

    private const int Competitive = 2;

    private static readonly List<GameModeType> s_modes = new(12);
    private static readonly List<string> s_modeKeys = new(12);
    private static readonly List<string> s_modeNames = new(12);
    private static int s_modesKey = int.MinValue;
    private static bool s_hasSuper, s_superOn;
    private static string? s_roomRaw;
    private static string s_roomLine = "", s_roomQueue = "", s_roomType = "";

    private static GorillaComputer? Computer => GorillaComputer.hasInstance ? GorillaComputer.instance : null;

    /// <summary>The queue the next join uses ("" before the game's computer exists; a troop's name in a troop's queue).</summary>
    internal static string Queue
    {
        get
        {
            GorillaComputer? c = Computer;
            return c != null && c.currentQueue != null ? c.currentQueue : "";
        }
    }

    /// <summary>
    /// True when the computer would take that queue now: not while the game limits its online screens, and
    /// COMPETITIVE only once you have beaten the obstacle course in City.
    /// </summary>
    internal static bool CanPickQueue(int index)
    {
        GorillaComputer? c = Computer;
        return c != null && !c.limitOnlineScreens && (uint)index < (uint)Queues.Length && (index != Competitive || c.allowedInCompetitive);
    }

    /// <summary>Picks the queue for the next join, as OPTION 1/2/3 on the computer's QUEUE screen does.</summary>
    internal static string SetQueue(int index)
    {
        if ((uint)index >= (uint)Queues.Length)
            return Status;
        GorillaComputer? c = Computer;
        if (c == null)
            return Report("The game's computer isn't ready yet.");
        if (c.limitOnlineScreens)
            return Report("The game doesn't let you change the queue right now.");
        if (index == Competitive && !c.allowedInCompetitive)
            return Report("Competitive opens once you beat the obstacle course in City.");
        try
        {
            c.JoinQueue(Queues[index]);
            c.UpdateScreen();
        }
        catch (Exception ex)
        {
            Log.Once("Lobby.SetQueue", ex);
            return Report("Couldn't change the queue: " + ex.Message);
        }
        return Report(AppliesNote("Queue: " + Queues[index]));
    }

    /// <summary>
    /// Refreshes <see cref="ModeCount"/> and the mode labels when the map you would join, the room's privacy or the
    /// SUPER choice changed; cheap otherwise. The list is the one that map's own mode buttons show.
    /// </summary>
    internal static void UpdateModes()
    {
        GTZone zone = ModeZone(out bool isPrivate);
        bool superFlag = PlayerPrefFlags.Check(PlayerPrefFlags.Flag.GAME_MODE_SELECTOR_IS_SUPER);
        int key = ((int)zone << 2) | (isPrivate ? 1 : 0) | (superFlag ? 2 : 0);
        if (key == s_modesKey)
            return;
        HashSet<GameModeType>? modes = ModesFor(zone, isPrivate);
        if (modes == null)
            return;   // not ready yet: try again next time
        s_modesKey = key;
        s_modes.Clear();
        s_modeKeys.Clear();
        s_modeNames.Clear();
        s_hasSuper = modes.Contains(GameModeType.SuperCasual) || modes.Contains(GameModeType.SuperInfect);
        s_superOn = s_hasSuper && superFlag;
        GameModeZoneMapping map = Mapping!;
        foreach (GameModeType mode in modes)
        {
            // Like the game's mode buttons: SUPER on shows the SUPER modes instead of CASUAL and INFECTION.
            bool skip = s_superOn
                ? mode is GameModeType.Casual or GameModeType.Infection
                : mode is GameModeType.SuperCasual or GameModeType.SuperInfect;
            if (skip)
                continue;
            s_modes.Add(mode);
            s_modeKeys.Add(mode.ToString());
            string name = map.GetModeName(mode);
            s_modeNames.Add(string.IsNullOrEmpty(name) ? mode.ToString().ToUpperInvariant() : name.ToUpperInvariant());
        }
        ModesVersion++;
    }

    /// <summary>Bumped whenever the mode list changes.</summary>
    internal static int ModesVersion { get; private set; }

    internal static int ModeCount => s_modes.Count;

    internal static string ModeName(int i) => s_modeNames[i];

    /// <summary>True when the map you would join has SUPER modes (the game's SUPER switch).</summary>
    internal static bool HasSuper => s_hasSuper;

    internal static bool SuperOn => s_superOn;

    /// <summary>True when mode <paramref name="i"/> is the one the next join asks for.</summary>
    internal static bool ModePicked(int i)
    {
        GorillaComputer? c = Computer;
        string? picked = c != null && c.currentGameMode != null ? c.currentGameMode.Value : null;
        return picked != null && (uint)i < (uint)s_modeKeys.Count && string.Equals(picked, s_modeKeys[i], StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Picks the game mode for the next join, as pressing it on the map's mode buttons does (in a party, the game
    /// asks the party to switch, as it does for those buttons).
    /// </summary>
    internal static string PickMode(int i)
    {
        if ((uint)i >= (uint)s_modeKeys.Count)
            return Status;
        GorillaComputer? c = Computer;
        if (c == null)
            return Report("The game's computer isn't ready yet.");
        try
        {
            c.OnModeSelectButtonPress(s_modeKeys[i], c.leftHanded);
        }
        catch (Exception ex)
        {
            Log.Once("Lobby.PickMode", ex);
            return Report("Couldn't change the game mode: " + ex.Message);
        }
        return Report(AppliesNote("Game mode: " + s_modeNames[i]));
    }

    /// <summary>The game's SUPER switch: swaps CASUAL and INFECTION for their SUPER versions and moves your pick across.</summary>
    internal static string ToggleSuper()
    {
        GorillaComputer? c = Computer;
        if (c == null)
            return Report("The game's computer isn't ready yet.");
        GTZone zone = ModeZone(out bool isPrivate);
        HashSet<GameModeType>? modes = ModesFor(zone, isPrivate);
        if (modes == null)
            return Report("The game modes aren't ready yet.");
        bool on = !s_superOn;
        try
        {
            PlayerPrefFlags.Set(PlayerPrefFlags.Flag.GAME_MODE_SELECTOR_IS_SUPER, on);
            // The same pick as the game's own SUPER button.
            GameModeType last = c.lastPressedGameModeType;
            GameModeType pick = last;
            if (last is GameModeType.Casual or GameModeType.SuperCasual
                && modes.Contains(GameModeType.Casual) && modes.Contains(GameModeType.SuperCasual))
                pick = on ? GameModeType.SuperCasual : GameModeType.Casual;
            else if (last is GameModeType.Infection or GameModeType.SuperInfect
                && modes.Contains(GameModeType.Infection) && modes.Contains(GameModeType.SuperInfect))
                pick = on ? GameModeType.SuperInfect : GameModeType.Infection;
            c.OnModeSelectButtonPress(pick.ToString(), c.leftHanded);
        }
        catch (Exception ex)
        {
            Log.Once("Lobby.ToggleSuper", ex);
            return Report("Couldn't switch SUPER: " + ex.Message);
        }
        s_modesKey = int.MinValue;
        UpdateModes();
        return Report(AppliesNote(on ? "SUPER modes on" : "SUPER modes off"));
    }

    /// <summary>"INFECTION" + separator + "DEFAULT" for the room you're in, "" when not in one. Cached; cheap when unchanged.</summary>
    internal static string RoomMode
    {
        get
        {
            NetworkSystem? ns = NetworkSystem.Instance;
            string raw = ns != null && ns.InRoom ? ns.GameModeString ?? "" : "";
            if (!ReferenceEquals(raw, s_roomRaw))
            {
                s_roomRaw = raw;
                ParseRoomMode(raw);
            }
            return s_roomLine;
        }
    }

    /// <summary>True in a room whose game mode or queue isn't what the next join asks for (so HOP would switch).</summary>
    internal static bool NextJoinDiffers
    {
        get
        {
            if (RoomMode.Length == 0 || s_roomType.Length == 0)
                return false;
            GorillaComputer? c = Computer;
            if (c == null || c.currentGameMode == null)
                return false;
            return !string.Equals(c.currentGameMode.Value, s_roomType, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(c.currentQueue, s_roomQueue, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>The room's "gameMode" property is "zone;queue;gameType;modId;modFileId".</summary>
    private static void ParseRoomMode(string raw)
    {
        s_roomQueue = "";
        s_roomType = "";
        if (raw.Length == 0)
        {
            s_roomLine = "";
            return;
        }
        string[] parts = raw.Split(';');
        if (parts.Length < 3)
        {
            s_roomLine = raw.ToUpperInvariant();
            return;
        }
        s_roomQueue = parts[1];
        s_roomType = parts[2];
        string name = s_roomType.ToUpperInvariant();
        GameModeZoneMapping? map = Mapping;
        if (map != null && Enum.TryParse(s_roomType, true, out GameModeType type))
        {
            string known = map.GetModeName(type);
            if (!string.IsNullOrEmpty(known))
                name = known.ToUpperInvariant();
        }
        s_roomLine = s_roomQueue.Length > 0 ? name + GlassTheme.Separator + s_roomQueue.ToUpperInvariant() : name;
    }

    private static string AppliesNote(string what)
    {
        NetworkSystem? ns = NetworkSystem.Instance;
        return ns != null && ns.InRoom ? what + ". It applies when you next join: HOP to switch now." : what + ". It applies when you next join.";
    }

    /// <summary>The map whose modes apply: the one HOP would join (its join trigger), else where you stand; as the game picks it.</summary>
    private static GTZone ModeZone(out bool isPrivate)
    {
        NetworkSystem? ns = NetworkSystem.Instance;
        isPrivate = ns != null && ns.SessionIsPrivate;
        GorillaComputer? c = Computer;
        if (c != null && c.IsPlayerInVirtualStump())
            return GTZone.customMaps;
        // HopTrigger's choice, without its allocation: this runs on every refresh.
        PhotonNetworkController? controller = PhotonNetworkController.Instance;
        GorillaNetworkJoinTrigger? trigger = controller != null ? controller.currentJoinTrigger : null;
        if (trigger == null || (controller != null && ReferenceEquals(trigger, controller.privateTrigger)))
            trigger = c != null ? SelectedMapTrigger(c) : null;
        if (trigger != null && trigger.zone != GTZone.none)
            return trigger.zone;
        VRRig? rig = VRRig.LocalRig;
        return rig != null && rig.zoneEntity != null ? rig.zoneEntity.currentZone : GTZone.none;
    }

    private static string? s_mapName;
    private static int s_mapIndex = -1;
    private static GorillaNetworkJoinTrigger? s_mapTrigger;

    /// <summary>The computer's selected map's join trigger, looked up again only when the selection changes (the lookup allocates).</summary>
    private static GorillaNetworkJoinTrigger? SelectedMapTrigger(GorillaComputer computer)
    {
        bool gone = s_mapTrigger is not null && s_mapTrigger == null;   // destroyed with its scene
        if (gone || !ReferenceEquals(computer.groupMapJoin, s_mapName) || computer.groupMapJoinIndex != s_mapIndex)
        {
            s_mapName = computer.groupMapJoin;
            s_mapIndex = computer.groupMapJoinIndex;
            try
            {
                s_mapTrigger = computer.GetSelectedMapJoinTrigger();
            }
            catch (Exception ex)
            {
                Log.Once("Lobby.SelectedMap", ex);
                s_mapTrigger = null;
            }
        }
        return s_mapTrigger;
    }

    /// <summary>The game's table of which modes each map offers; null until the game has loaded it.</summary>
    private static GameModeZoneMapping? Mapping
    {
        get
        {
            GameMode? gm = GameMode.instance;
            return gm != null && gm.gameModeZoneMapping != null ? gm.gameModeZoneMapping : null;
        }
    }

    private static HashSet<GameModeType>? ModesFor(GTZone zone, bool isPrivate)
    {
        GameModeZoneMapping? map = Mapping;
        if (map == null)
            return null;
        try
        {
            return map.GetModesForZone(zone, isPrivate);
        }
        catch (Exception ex)
        {
            Log.Once("Lobby.Modes", ex);
            return null;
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
